/* Isolate forkpty() in a single-threaded executable, never in the .NET host.
 * Input records: opcode (1 byte), BE length (4 bytes), payload.
 * 1 = raw input (1..4096), 2 = resize (BE columns, BE rows, 2 bytes each).
 * Default output is LCP1 unframed terminal bytes.
 * LCP2 opt-in output: same five-byte header, 1 = terminal data,
 * 3 = reply to LCP2 input 3 (4-byte opaque correlation token + mode).
 * Mode 0 = unknown, 1 = canonical, 2 = noncanonical.
 * Device and broker diagnostics go to stderr, never the output frame channel.
 */
#define _DARWIN_C_SOURCE 1
#define _POSIX_C_SOURCE 200809L
#if defined(__APPLE__)
#include <util.h>
#else
#include <pty.h>
#endif
#include <errno.h>
#include <fcntl.h>
#include <poll.h>
#include <signal.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <sys/ioctl.h>
#include <sys/types.h>
#include <sys/wait.h>
#include <string.h>
#include <termios.h>
#include <time.h>
#include <unistd.h>

#define INPUT_CAPACITY 4096
#define OUTPUT_CAPACITY 8192
#define MAX_DIMENSION 1000

static volatile sig_atomic_t stopping;

static void stop_signal(int ignored) {
    (void)ignored;
    stopping = 1;
}

static int nonblocking(int fd) {
    int flags = fcntl(fd, F_GETFL, 0);
    return flags >= 0 && fcntl(fd, F_SETFL, flags | O_NONBLOCK) >= 0;
}

static int would_block(void) {
    return errno == EAGAIN || errno == EWOULDBLOCK || errno == EINTR;
}

static int number(const char *value) {
    char *end;
    errno = 0;
    long result = strtol(value, &end, 10);
    return errno != 0 || *value == '\0' || *end != '\0' ||
        result < 1 || result > MAX_DIMENSION ? 0 : (int)result;
}

static int64_t ms_now(void) {
    struct timespec ts;
    if (clock_gettime(CLOCK_MONOTONIC, &ts) < 0) return 0;
    return (int64_t)ts.tv_sec * 1000 + ts.tv_nsec / 1000000;
}

static void kill_group(pid_t group, int sig) {
    if (group > 1 && group != getpgrp()) (void)kill(-group, sig);
}

static void close_child(pid_t child, int master, int already_reaped) {
    if (!already_reaped) {
        // The foreground process group often differs from the login shell's
        // process group. HUP both sides of this controlling PTY on closure.
        pid_t foreground = tcgetpgrp(master);
        kill_group(foreground, SIGHUP);
        kill_group(child, SIGHUP);
        (void)kill(child, SIGHUP); /* covers forkpty setup before setsid */
        for (int i = 0; i < 20; i++) {
            int status;
            pid_t done = waitpid(child, &status, WNOHANG);
            if (done == child || (done < 0 && errno == ECHILD)) {
                already_reaped = 1;
                break;
            }
            (void)poll(NULL, 0, 10);
        }
        if (!already_reaped) {
            kill_group(foreground, SIGKILL);
            kill_group(child, SIGKILL);
            (void)kill(child, SIGKILL);
        }
    }
    (void)close(master);
    if (!already_reaped) {
        int status;
        while (waitpid(child, &status, 0) < 0 && errno == EINTR) {}
    }
}

static void output_header(unsigned char *frame, unsigned char kind, uint32_t length) {
    frame[0] = kind;
    frame[1] = (unsigned char)(length >> 24);
    frame[2] = (unsigned char)(length >> 16);
    frame[3] = (unsigned char)(length >> 8);
    frame[4] = (unsigned char)length;
}

static unsigned char input_mode(int master, int reaped) {
    struct termios settings;
    if (reaped) return 0;
    int result;
    do { result = tcgetattr(master, &settings); } while (result < 0 && errno == EINTR);
    return result != 0 ? 0 : (settings.c_lflag & ICANON) ? 1 : 2;
}

int main(int argc, char **argv) {
    int framed = 0;
#if defined(__linux__)
    if (argc > 1 && strcmp(argv[1], "--lcp2") == 0) {
        framed = 1;
        --argc;
        ++argv;
    }
    // A non-spawning capability probe lets the managed host choose
    // a legacy fallback before it has attempted to launch a child.
    if (argc == 2 && strcmp(argv[1], "--capabilities") == 0) {
        return fputs("LCP2\n", stdout) < 0 ? 125 : 0;
    }
#endif
    /* dimensions, absolute executable, then its literal argv */
    if (argc < 4 || argv[3][0] != '/') return 125;
    int columns = number(argv[1]), rows = number(argv[2]);
    if (columns == 0 || rows == 0) return 125;
    struct winsize size = { 0 };
    size.ws_col = (unsigned short)columns;
    size.ws_row = (unsigned short)rows;

    struct sigaction stop = { 0 };
    stop.sa_handler = stop_signal;
    (void)sigemptyset(&stop.sa_mask);
    (void)sigaction(SIGHUP, &stop, NULL);
    (void)sigaction(SIGTERM, &stop, NULL);
    (void)sigaction(SIGINT, &stop, NULL);
    (void)signal(SIGPIPE, SIG_IGN);

    int master = -1;
    pid_t child = forkpty(&master, NULL, NULL, &size);
    if (child < 0) {
        perror("forkpty");
        return 125;
    }
    if (child == 0) {
        (void)signal(SIGHUP, SIG_DFL);
        (void)signal(SIGTERM, SIG_DFL);
        (void)signal(SIGINT, SIG_DFL);
        (void)signal(SIGPIPE, SIG_DFL);
        execv(argv[3], argv + 3);
        perror("exec");
        _exit(127);
    }

    if (!nonblocking(STDIN_FILENO) || !nonblocking(STDOUT_FILENO) || !nonblocking(master)) {
        perror("nonblocking");
        close_child(child, master, 0);
        return 125;
    }

    // The host does not advertise PTY readiness until this allocation handshake.
    // The stdio pipe is initially empty, so this short write is atomic.
    ssize_t hello;
    do { hello = write(STDOUT_FILENO, framed ? "LCP2" : "LCP1", 4); } while (hello < 0 && errno == EINTR);
    if (hello != 4) {
        close_child(child, master, 0);
        return 125;
    }

#if defined(__linux__)
    // Optional, fixed-size diagnostic on the broker's own pipe only.
    // forkpty has already redirected all three child descriptors to the slave.
    if (framed) {
        uint32_t pid = (uint32_t)child;
        unsigned char record[8] = { 'L', 'C', 'S', '1', (unsigned char)(pid >> 24),
            (unsigned char)(pid >> 16), (unsigned char)(pid >> 8), (unsigned char)pid };
        ssize_t sent = write(STDERR_FILENO, record, sizeof record);
        (void)sent; /* No usable stamp just means no foreground hint. */
    }
#endif

    unsigned char header[5], input[INPUT_CAPACITY], output[OUTPUT_CAPACITY + 5];
    size_t h_have = 0, i_wanted = 0, i_have = 0, i_sent = 0;
    size_t o_have = 0, o_sent = 0;
    int reaped = 0, status = 0, master_eof = 0, failure = 0;
    int64_t drain_deadline = 0;

    while (!stopping) {
        if (!reaped) {
            pid_t ended = waitpid(child, &status, WNOHANG);
            if (ended == child) {
                reaped = 1;
                drain_deadline = ms_now() + 500;
            } else if (ended < 0 && errno != EINTR) {
                failure = 1;
                break;
            }
        }
        if ((master_eof && o_have == o_sent && reaped) ||
            (reaped && ms_now() >= drain_deadline)) break;

        int input_ready = i_wanted > 0 && i_have == i_wanted;
        if (input_ready && header[0] == 3 && o_have == o_sent) {
            output_header(output, 3, 5);
            memcpy(output + 5, input, 4);
            output[9] = input_mode(master, reaped);
            o_have = 10;
            o_sent = 0;
            h_have = i_wanted = i_have = i_sent = 0;
            input_ready = 0;
        }
        struct pollfd fds[3] = {
            { .fd = reaped ? -1 : STDIN_FILENO, .events = input_ready ? 0 : POLLIN },
            { .fd = master_eof ? -1 : master, .events =
                (o_have == o_sent ? POLLIN : 0) | (input_ready && header[0] == 1 && !reaped ? POLLOUT : 0) },
            { .fd = STDOUT_FILENO, .events = o_have > o_sent ? POLLOUT : 0 }
        };
        int ready = poll(fds, 3, 50);
        if (ready < 0) {
            if (errno == EINTR) continue;
            failure = 1;
            break;
        }
        if (fds[0].revents & (POLLHUP | POLLERR | POLLNVAL)) break;
        if (fds[2].revents & (POLLHUP | POLLERR | POLLNVAL)) break;

        if (fds[0].revents & POLLIN) {
            if (h_have < sizeof(header)) {
                ssize_t got = read(STDIN_FILENO, header + h_have, sizeof(header) - h_have);
                if (got == 0) break;
                if (got < 0 && !would_block()) { failure = 1; break; }
                if (got > 0 && (h_have += (size_t)got) == sizeof(header)) {
                    i_wanted = ((uint32_t)header[1] << 24) | ((uint32_t)header[2] << 16) |
                        ((uint32_t)header[3] << 8) | header[4];
                    if ((header[0] == 1 && (i_wanted == 0 || i_wanted > sizeof(input))) ||
                        (header[0] == 2 && i_wanted != 4) ||
                        (header[0] == 3 && (!framed || i_wanted != 4)) ||
                        (header[0] != 1 && header[0] != 2 && header[0] != 3)) {
                        failure = 1;
                        break;
                    }
                }
            } else if (i_have < i_wanted) {
                ssize_t got = read(STDIN_FILENO, input + i_have, i_wanted - i_have);
                if (got == 0) break;
                if (got < 0 && !would_block()) { failure = 1; break; }
                if (got > 0 && (i_have += (size_t)got) == i_wanted && header[0] == 2) {
                    columns = (input[0] << 8) | input[1];
                    rows = (input[2] << 8) | input[3];
                    if (columns < 1 || columns > MAX_DIMENSION || rows < 1 || rows > MAX_DIMENSION) {
                        failure = 1;
                        break;
                    }
                    size.ws_col = (unsigned short)columns;
                    size.ws_row = (unsigned short)rows;
                    int result;
                    do { result = ioctl(master, TIOCSWINSZ, &size); } while (result < 0 && errno == EINTR);
                    if (result < 0 && errno != EIO && errno != ENOTTY) { failure = 1; break; }
                    h_have = i_wanted = i_have = i_sent = 0;
                }
            }
        }
        if (input_ready && header[0] == 1 && (fds[1].revents & POLLOUT)) {
            ssize_t sent = write(master, input + i_sent, i_wanted - i_sent);
            if (sent < 0 && !would_block()) {
                if (errno == EIO) master_eof = 1;
                else { failure = 1; break; }
            }
            if (sent > 0 && (i_sent += (size_t)sent) == i_wanted)
                h_have = i_wanted = i_have = i_sent = 0;
        }
        if (o_have == o_sent && (fds[1].revents & (POLLIN | POLLHUP | POLLERR | POLLNVAL))) {
            size_t prefix = framed ? 5 : 0;
            ssize_t got = read(master, output + prefix, OUTPUT_CAPACITY);
            if (got == 0 || (got < 0 && errno == EIO)) master_eof = 1;
            else if (got < 0 && !would_block()) { failure = 1; break; }
            else if (got > 0) {
                if (framed) output_header(output, 1, (uint32_t)got);
                o_have = (size_t)got + prefix;
                o_sent = 0;
            }
        }
        if (o_have > o_sent && (fds[2].revents & POLLOUT)) {
            ssize_t sent = write(STDOUT_FILENO, output + o_sent, o_have - o_sent);
            if (sent < 0 && !would_block()) break;
            if (sent > 0) o_sent += (size_t)sent;
        }
    }

    close_child(child, master, reaped);
    if (failure) return 125;
    if (!reaped) return 0;
    if (WIFEXITED(status)) return WEXITSTATUS(status);
    return WIFSIGNALED(status) ? 128 + WTERMSIG(status) : 125;
}
