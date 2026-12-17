#define _GNU_SOURCE
#include <errno.h>
#include <dirent.h>
#include <signal.h>
#include <fcntl.h>
#include <linux/magic.h>
#include <stddef.h>
#include <stdio.h>
#include <stdint.h>
#include <stdlib.h>
#include <string.h>
#include <strings.h>
#include <sys/stat.h>
#include <sys/vfs.h>
#include <sys/sysmacros.h>
#include <inttypes.h>
#include <unistd.h>

enum { LIMIT=65536, MAX_PATH_BYTES=4095, MAX_COMPONENT_BYTES=255 };
#ifndef STATX_MNT_ID
#define STATX_MNT_ID 0x00001000U
static inline uint64_t statx_mnt_id(const struct statx *st) {
    /* Linux UAPI struct statx places stx_mnt_id at fixed byte offset 144 (0x90). */
    _Static_assert(offsetof(struct statx, stx_dev_minor) + 4 == 144, "unexpected struct statx offset");
    _Static_assert(sizeof(struct statx) >= 152, "unexpected struct statx size");
    uint64_t id;
    memcpy(&id, (const unsigned char *)st + 144, sizeof id);
    return id;
}
#else
static inline uint64_t statx_mnt_id(const struct statx *st) {
    return st->stx_mnt_id;
}
#endif
#define MASK (STATX_BASIC_STATS | STATX_MNT_ID)
static int utf8(const unsigned char *s) {
    while (*s) {
        uint32_t cp=*s++; unsigned n=0; uint32_t min=0;
        if (cp < 0x80) continue;
        if (cp >= 0xc2 && cp <= 0xdf) { cp &= 31; n=1; min=0x80; }
        else if (cp >= 0xe0 && cp <= 0xef) { cp &= 15; n=2; min=0x800; }
        else if (cp >= 0xf0 && cp <= 0xf4) { cp &= 7; n=3; min=0x10000; }
        else return 0;
        while (n--) { if ((*s & 0xc0)!=0x80) return 0; cp=(cp<<6)|(*s++&63); }
        if (cp<min || cp>0x10ffff || (cp>=0xd800 && cp<=0xdfff)) return 0;
    }
    return 1;
}
/* Takes ownership of start. Final may be file only for a nonempty relative path. */
static int walk(int start, const char *path, int file) {
    while (*path) {
        const char *slash=strchr(path,'/');
        size_t n=slash ? (size_t)(slash-path) : strlen(path);
        char part[MAX_COMPONENT_BYTES+1];
        if (!n || n>MAX_COMPONENT_BYTES || (slash && slash[1]=='\0') ||
            (n==1 && path[0]=='.') || (n==2 && path[0]=='.' && path[1]=='.')) {
            close(start); errno=EINVAL; return -1;
        }
        memcpy(part,path,n); part[n]='\0';
        int next=openat(start,part,O_PATH|O_NOFOLLOW|O_CLOEXEC|
                        ((slash || !file) ? O_DIRECTORY : 0));
        int err=errno; close(start); start=next;
        if (next<0) { errno=err; return -1; }
        if (!slash) break;
        path=slash+1;
    }
    return start;
}
static int regular(int fd, struct statx *st) {
    return statx(fd,"",AT_EMPTY_PATH|AT_STATX_DONT_SYNC,MASK,st)==0 &&
           (st->stx_mask & MASK)==MASK && (st->stx_mode & S_IFMT)==S_IFREG;
}
static int equal(const struct statx *a,const struct statx *b) {
    return a->stx_ino==b->stx_ino && a->stx_dev_major==b->stx_dev_major &&
           a->stx_dev_minor==b->stx_dev_minor && statx_mnt_id(a)==statx_mnt_id(b) &&
           a->stx_size==b->stx_size &&
           a->stx_mtime.tv_sec==b->stx_mtime.tv_sec &&
           a->stx_mtime.tv_nsec==b->stx_mtime.tv_nsec &&
           a->stx_ctime.tv_sec==b->stx_ctime.tv_sec &&
           a->stx_ctime.tv_nsec==b->stx_ctime.tv_nsec;
}
/* CLI: --read ROOT REL (raw), --read-identity ROOT REL DEV:INO, --scan ROOT.
 * Scan is repeated uint32 LE path-length, uint32 LE body-length, then UTF8
 * root-relative path bytes and raw body bytes. Terminal record: 0,status (0
 * traversal complete; 1 budget/I/O/race made it incomplete). Exit 0 only if a
 * terminal record was flushed; any nonzero exit invalidates the stream.
 */
enum { ENTRY_MAX=4096, DEPTH_MAX=16, FILE_MAX=512, TOTAL_MAX=8*1024*1024 };
struct scan {
    int procfd, entries, files, status, stop;
    uint64_t mount;
    size_t total, attempted;
    unsigned char bytes[LIMIT+1];
};
static int proc_fd(void) {
    struct statfs vfs;
    int proc=open("/proc",O_PATH|O_DIRECTORY|O_NOFOLLOW|O_CLOEXEC);
    if (proc<0) return -1;
    if (fstatfs(proc,&vfs)<0 || vfs.f_type!=PROC_SUPER_MAGIC) { close(proc); return -1; }
    int self=openat(proc,"self",O_PATH|O_DIRECTORY|O_CLOEXEC);
    close(proc);
    if (self<0) return -1;
    if (fstatfs(self,&vfs)<0 || vfs.f_type!=PROC_SUPER_MAGIC) { close(self); return -1; }
    int fd=walk(self,"fd",0);
    if (fd<0) return -1;
    if (fstatfs(fd,&vfs)<0 || vfs.f_type!=PROC_SUPER_MAGIC) { close(fd); return -1; }
    return fd;
}
static int metadata(int fd, struct statx *st) {
    return statx(fd,"",AT_EMPTY_PATH|AT_STATX_DONT_SYNC,MASK,st)==0 &&
           (st->stx_mask & MASK)==MASK;
}
static int snapshot(struct scan *state,int probe,const struct statx *before,size_t *count) {
    struct statx opened,after; size_t used=0;
    if (before->stx_size>LIMIT || before->stx_nlink!=1) return 0;
    char entry[32];
    int k=snprintf(entry,sizeof entry,"%d",probe);
    if (k<=0 || (size_t)k>=sizeof entry) return 0;
    int file=openat(state->procfd,entry,O_RDONLY|O_NONBLOCK|O_CLOEXEC);
    if (file<0) return 0;
    if (!regular(file,&opened) || opened.stx_nlink!=1 || !equal(before,&opened)) { close(file); return 0; }
    size_t bound=(size_t)opened.stx_size+1;
    if (bound>TOTAL_MAX-state->attempted) { close(file); state->stop=1; return 0; }
    while (used<bound) {
        ssize_t n=read(file,state->bytes+used,bound-used);
        if (n<0 && errno==EINTR) continue;
        if (n<0) { close(file); return 0; }
        if (!n) break;
        used+=(size_t)n; state->attempted+=(size_t)n;
    }
    int ok=used<=LIMIT && used==opened.stx_size && regular(file,&after) &&
           after.stx_nlink==1 && equal(&opened,&after);
    close(file);
    if (ok) *count=used;
    return ok;
}
static int emit(uint32_t n,uint32_t body,const char *name,const unsigned char *bytes) {
    unsigned char header[8];
    for (unsigned i=0;i<4;++i) { header[i]=(unsigned char)(n>>(8*i)); header[4+i]=(unsigned char)(body>>(8*i)); }
    return fwrite(header,1,8,stdout)==8 &&
           (!n || (fwrite(name,1,n,stdout)==n && fwrite(bytes,1,body,stdout)==body));
}
static int skip_name(const char *name) {
    return !strcmp(name,".") || !strcmp(name,"..") || !strcasecmp(name,".git");
}
static int scan_dir(struct scan *state,int pinned,char *path,size_t prefix,unsigned depth) {
    if (depth>=DEPTH_MAX) { state->status=1; return 1; }
    int reader=openat(pinned,".",O_RDONLY|O_DIRECTORY|O_NOFOLLOW|O_NONBLOCK|O_CLOEXEC);
    if (reader<0) { state->status=1; return 1; }
    DIR *dir=fdopendir(reader);
    if (!dir) { close(reader); state->status=1; return 1; }
    int ok=1;
    while (!state->stop) {
        errno=0;
        struct dirent *e=readdir(dir);
        if (!e) { if (errno) state->status=1; break; }
        const char *name=e->d_name;
        if (!strcmp(name,".") || !strcmp(name,"..")) continue;
        if (++state->entries>ENTRY_MAX) { state->status=state->stop=1; break; }
        if (skip_name(name) || !utf8((const unsigned char *)name)) continue;
        size_t n=strlen(name), end=prefix+(prefix!=0)+n;
        if (!n || n>MAX_COMPONENT_BYTES || end>MAX_PATH_BYTES) { state->status=1; continue; }
        if (prefix) path[prefix]='/';
        memcpy(path+prefix+(prefix!=0),name,n+1);
        int probe=openat(pinned,name,O_PATH|O_NOFOLLOW|O_CLOEXEC);
        struct statx st;
        if (probe<0) { state->status=1; continue; }
        if (!metadata(probe,&st)) state->status=1;
        else if (statx_mnt_id(&st)!=state->mount) { /* Excluded mount boundary. */ }
        else if ((st.stx_mode&S_IFMT)==S_IFDIR)
            ok=scan_dir(state,probe,path,end,depth+1);
        else if ((st.stx_mode&S_IFMT)==S_IFREG && st.stx_nlink==1) {
            size_t used;
            if (st.stx_size>LIMIT) state->status=1;
            else if (state->files>=FILE_MAX || st.stx_size>TOTAL_MAX-state->total)
                state->status=state->stop=1;
            else if (!snapshot(state,probe,&st,&used)) state->status=1;
            else {
                ++state->files; state->total+=used;
                ok=emit((uint32_t)end,(uint32_t)used,path,state->bytes);
            }
        }
        close(probe);
        if (!ok) break;
    }
    if (closedir(dir)<0) state->status=1;
    return ok;
}
/* Resolve read target without crossing any mount below the authenticated root. */
static int read_probe(int anchor,const char *p,uint64_t mount) {
    int parent=dup(anchor);
    if (parent<0) return -1;
    for (;;) {
        const char *slash=strchr(p,'/');
        size_t n=slash ? (size_t)(slash-p) : strlen(p);
        char name[MAX_COMPONENT_BYTES+1]; struct statx st;
        if (!n || n>MAX_COMPONENT_BYTES) { close(parent); return -1; }
        memcpy(name,p,n); name[n]='\0';
        if (skip_name(name)) { close(parent); return -1; }
        int fd=openat(parent,name,O_PATH|O_CLOEXEC|O_NOFOLLOW|(slash?O_DIRECTORY:0));
        close(parent);
        if (fd<0) return -1;
        if (!metadata(fd,&st) || statx_mnt_id(&st)!=mount) { close(fd); return -1; }
        if (!slash) return fd;
        parent=fd; p=slash+1;
    }
}
/* Fixed-cap document revision protocol. Root and containing-directory identity
 * are pinned, but a securely reopened regular leaf can be replaced. */
enum { DOCX_LIMIT=16*1024*1024, DOCX_ID_LIMIT=255 };
static int directory_id(int fd,char *out,size_t size) {
    struct statx st;
    unsigned mask=MASK|STATX_BTIME;
    if (statx(fd,"",AT_EMPTY_PATH|AT_STATX_DONT_SYNC,mask,&st)<0 ||
        (st.stx_mask&mask)!=mask || !S_ISDIR(st.stx_mode)) return 0;
    int n=snprintf(out,size,"%u:%u:%ju:%ju:%jd:%u",st.stx_dev_major,st.stx_dev_minor,
        (uintmax_t)st.stx_ino,(uintmax_t)statx_mnt_id(&st),
        (intmax_t)st.stx_btime.tv_sec,st.stx_btime.tv_nsec);
    return n>0 && (size_t)n<size;
}
static int docx_parent(int root,const char *relative,uint64_t mount,const char **leaf) {
    const char *slash=strrchr(relative,'/');
    *leaf=slash ? slash+1 : relative;
    if (!**leaf || strlen(*leaf)>MAX_COMPONENT_BYTES || skip_name(*leaf)) return -1;
    if (!slash) return dup(root);
    char prefix[MAX_PATH_BYTES+1]; size_t n=(size_t)(slash-relative);
    memcpy(prefix,relative,n); prefix[n]='\0';
    return read_probe(root,prefix,mount);
}
static int read_docx(struct scan *state,int root,const char *absolute,const char *relative,const char *expected) {
    int rc=4,parent=-1,probe=-1,fd=-1,current_root=-1,current_parent=-1,current_leaf=-1;
    unsigned char *bytes=NULL;
    struct statx before,opened,after,current;
    const char *leaf;
    char token[DOCX_ID_LIMIT+1], current_token[DOCX_ID_LIMIT+1], entry[32];
    parent=docx_parent(root,relative,state->mount,&leaf);
    if (parent<0 || !directory_id(root,token,sizeof token)) goto done;
    size_t n=strlen(token); token[n++]='/';
    if (!directory_id(parent,token+n,sizeof token-n) || (expected && strcmp(expected,token))) goto done;
    probe=openat(parent,leaf,O_PATH|O_NOFOLLOW|O_CLOEXEC);
    if (probe<0 || !regular(probe,&before) || before.stx_nlink!=1 ||
        statx_mnt_id(&before)!=state->mount || before.stx_size==0 || before.stx_size>DOCX_LIMIT) goto done;
    int printed=snprintf(entry,sizeof entry,"%d",probe);
    if (printed<=0 || (size_t)printed>=sizeof entry) goto done;
    fd=openat(state->procfd,entry,O_RDONLY|O_NONBLOCK|O_CLOEXEC);
    if (fd<0 || !regular(fd,&opened) || opened.stx_nlink!=1 || !equal(&before,&opened)) goto done;
    size_t bound=(size_t)opened.stx_size+1, used=0;
    bytes=malloc(bound);
    if (!bytes) goto done;
    while (used<bound) {
        ssize_t got=read(fd,bytes+used,bound-used);
        if (got<0 && errno==EINTR) continue;
        if (got<0) goto done;
        if (!got) break;
        used+=(size_t)got;
    }
    if (used!=opened.stx_size || !regular(fd,&after) || after.stx_nlink!=1 || !equal(&opened,&after)) goto done;
    int base=open("/",O_PATH|O_DIRECTORY|O_NOFOLLOW|O_CLOEXEC);
    if (base<0) goto done;
    current_root=walk(base,absolute+1,0);
    if (current_root<0 || !directory_id(current_root,current_token,sizeof current_token)) goto done;
    n=strlen(current_token); current_token[n++]='/';
    current_parent=docx_parent(current_root,relative,state->mount,&leaf);
    if (current_parent<0 || !directory_id(current_parent,current_token+n,sizeof current_token-n) ||
        strcmp(token,current_token)) goto done;
    current_leaf=openat(current_parent,leaf,O_PATH|O_NOFOLLOW|O_CLOEXEC);
    if (current_leaf<0 || !regular(current_leaf,&current) || current.stx_nlink!=1 || !equal(&after,&current)) goto done;
    rc=emit((uint32_t)strlen(token),(uint32_t)used,token,bytes) && fflush(stdout)==0 ? 0 : 5;
done:
    free(bytes);
    if (current_leaf>=0) close(current_leaf);
    if (current_parent>=0) close(current_parent);
    if (current_root>=0) close(current_root);
    if (fd>=0) close(fd);
    if (probe>=0) close(probe);
    if (parent>=0) close(parent);
    return rc;
}
int main(int argc,char **argv) {
    struct scan state={0}; struct statx rootstat;
    char path[MAX_PATH_BYTES+1];
    int scan=argc==3 && !strcmp(argv[1],"--scan");
    int owned=argc==5 && !strcmp(argv[1],"--read-identity");
    int docx=(argc==4 || argc==5) && !strcmp(argv[1],"--read-docx");
    int read=docx || owned || (argc==4 && !strcmp(argv[1],"--read"));
    if ((!scan && !read) || argv[2][0]!='/' || !argv[2][1] ||
        strlen(argv[2])>MAX_PATH_BYTES || !utf8((const unsigned char *)argv[2]) ||
        (read && (!argv[3][0] || argv[3][0]=='/' || strlen(argv[3])>MAX_PATH_BYTES ||
                  !utf8((const unsigned char *)argv[3])))) return 2;
    signal(SIGPIPE,SIG_IGN);
    int base=open("/",O_PATH|O_DIRECTORY|O_NOFOLLOW|O_CLOEXEC);
    if (base<0) return 3;
    int anchor=walk(base,argv[2]+1,0);
    if (anchor<0) return 4;
    if (!metadata(anchor,&rootstat) || (state.procfd=proc_fd())<0) return 3;
    state.mount=statx_mnt_id(&rootstat);
    if (docx) return read_docx(&state,anchor,argv[2],argv[3],argc==5?argv[4]:NULL);
    if (scan) {
        if (!scan_dir(&state,anchor,path,0,0) || !emit(0,(uint32_t)state.status,NULL,NULL) ||
            fflush(stdout)<0) return 5;
    } else {
        struct statx st; size_t used;
        int fd=read_probe(anchor,argv[3],state.mount);
        if (fd<0 || !regular(fd,&st)) return 4;
        if (owned) {
            char identity[64];
            int length=snprintf(identity,sizeof identity,"%ju:%ju",
                (uintmax_t)makedev(st.stx_dev_major,st.stx_dev_minor),(uintmax_t)st.stx_ino);
            if (length<=0 || (size_t)length>=sizeof identity || strcmp(identity,argv[4])) return 4;
        }
        if (!snapshot(&state,fd,&st,&used)) return 4;
        close(fd);
        if (fwrite(state.bytes,1,used,stdout)!=used || fflush(stdout)<0) return 5;
    }
    close(anchor); close(state.procfd);
    return 0;
}
