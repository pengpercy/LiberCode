import { createInterface } from 'node:readline';
import { createHash, randomBytes, timingSafeEqual } from 'node:crypto';
import { constants } from 'node:fs';
import { mkdir, open } from 'node:fs/promises';
import { join, resolve } from 'node:path';

const apiKey = process.env.LIBERCODE_CURSOR_KEY;
delete process.env.LIBERCODE_CURSOR_KEY;
const write = process.stdout.write.bind(process.stdout);
const emit = (data) => write(`${JSON.stringify(data)}\n`);
// The caller reads protocol frames on stdout. Cursor and its dependencies may log during import.
process.stdout.write = process.stderr.write.bind(process.stderr);

async function input() {
    const lines = createInterface({ input: process.stdin, terminal: false });
    try {
        for await (const line of lines) return JSON.parse(line);
    } finally {
        lines.close();
    }
    throw new Error('Missing request');
}

// Keep a single stdin reader for the one request plus an optional host abort.
// End-of-input also cancels, e.g. when the desktop process disappears.
function turnInput() {
    const lines = createInterface({ input: process.stdin, terminal: false });
    let first = true;
    let request, rejectRequest, abort;
    const received = new Promise((resolve, reject) => { request = resolve; rejectRequest = reject; });
    const aborted = new Promise((resolve) => { abort = resolve; });
    lines.on('line', (line) => {
        if (first) {
            first = false;
            try { request(JSON.parse(line)); } catch (error) { rejectRequest(error); }
        } else {
            try { if (JSON.parse(line)?.type === 'abort') abort(); } catch {}
        }
    });
    lines.on('close', () => {
        if (first) rejectRequest(new Error('Missing request'));
        abort();
    });
    return { received, aborted, close: () => lines.close() };
}

async function cleanupWithin(action, timeout) {
    let timer;
    try {
        return await Promise.race([
            Promise.resolve().then(action).then(() => true, () => false),
            new Promise((resolve) => { timer = setTimeout(() => resolve(false), timeout); }),
        ]);
    } finally {
        clearTimeout(timer);
    }
}

// Only forward a classification; the SDK error object may contain private request data.
function cursorFailure(error) {
    const code = error?.code;
    const limit = error?.name === 'RateLimitError' || error?.status === 429 ||
        (typeof code === 'string' && /^(?:resource_exhausted|rate_limited(?:_changeable)?|\w*_usage_limit|\w*_rate_limit(?:_exceeded)?)$/i.test(code));
    return { type: 'error', code: limit ? 'usage-limit' : error?.name === 'AuthenticationError' ? 'authentication' : 'sdk' };
}

async function consumeRun(run, isAborted, emit) {
    let hasText = false;
    for await (const event of run.stream()) {
        if (isAborted()) break;
        if (event.type === 'assistant') {
            for (const part of event.message.content) {
                if (part.type === 'text') {
                    hasText = true;
                    emit({ type: 'text', text: part.text });
                }
            }
        } else if (event.type === 'thinking') {
            emit({ type: 'reasoning', text: event.text });
        } else if (event.type === 'tool_call') {
            emit({ type: event.status === 'running' ? 'tool-start' : 'tool-end', name: event.name });
        }
    }
    const result = await run.wait();
    if (isAborted()) return { type: 'error', code: 'cancelled' };
    if (result.status !== 'finished') return cursorFailure(result.error);
    if (!hasText && result.result) emit({ type: 'text', text: result.result });
    return { type: 'completed' };
}

function isNativeAgentId(id) {
    return typeof id === 'string' && id.length > 0 && id.length <= 160 && /^[A-Za-z0-9]/.test(id) &&
        !/[^A-Za-z0-9_-]/.test(id) && !id.startsWith('bc-');
}

// Cursor's opaque JSONL state has no locally verifiable account claim. Bind it to
// the exact credential and owner that created it, not a display name or an SDK
// worker PID. Token rotation is intentionally not assumed to prove account ownership.
function agentBinding(request, id, salt) {
    return createHash('sha256').update(JSON.stringify([
        'libercode-cursor-owner-v1', salt, apiKey, process.env.CURSOR_BACKEND_URL ?? '',
        request.providerInstanceId, request.conversationOwnerId, resolve(request.cwd), id,
    ])).digest();
}

async function bindAgent(request, id, resume) {
    if (!apiKey) return false;
    const directory = join(resolve(request.storeDirectory), '..', 'cursor-ownership-v1');
    const path = join(directory, createHash('sha256').update(id).digest('hex'));
    let file;
    try {
        if (!resume) {
            await mkdir(directory, { recursive: true, mode: 0o700 });
            file = await open(path, 'wx', 0o600);
            const salt = randomBytes(32).toString('hex');
            await file.writeFile(salt + agentBinding(request, id, salt).toString('hex'), 'ascii');
            await file.sync();
            return true;
        }
        file = await open(path, constants.O_RDONLY | (constants.O_NONBLOCK ?? 0));
        if (!(await file.stat()).isFile()) return false;
        const buffer = Buffer.alloc(129);
        const { bytesRead } = await file.read(buffer, 0, buffer.length, 0);
        if (bytesRead !== 128) return false;
        const record = buffer.toString('ascii', 0, bytesRead);
        if (!/^[0-9a-f]{128}$/.test(record)) return false;
        return timingSafeEqual(agentBinding(request, id, record.slice(0, 64)),
            Buffer.from(record.slice(64), 'hex'));
    } catch {
        return false; // Missing, corrupt, colliding, or inaccessible records never authorize a resume.
    } finally {
        await file?.close();
    }
}

async function turn(Agent, JsonlLocalAgentStore, io = turnInput(), emitTurn = emit, acknowledgeStart = false) {
    let agent, run;
    let aborted = false;
    let finished = false;
    const cancelled = io.aborted.then(() => {
        aborted = true;
        return { type: 'error', code: 'cancelled' };
    });
    let terminal;
    try {
        const request = await io.received;
        if ((request.runtimeMode !== 'Auto' && request.runtimeMode !== 'FullAccess') || request.agentId?.startsWith('bc-'))
            return { type: 'error', code: 'permissions' };
        if (aborted) return { type: 'error', code: 'cancelled' };
        if (request.agentId && (!isNativeAgentId(request.agentId) || !await bindAgent(request, request.agentId, true)))
            return { type: 'error', code: 'ownership-unverified' };
        if (aborted) return { type: 'error', code: 'cancelled' };
        const model = request.modelId ? { id: request.modelId } : undefined;
        const options = {
            apiKey,
            model,
            ...(request.orchestrator ? { mcpServers: { libercode: request.orchestrator } } : {}),
            local: {
                cwd: request.cwd,
                store: new JsonlLocalAgentStore(request.storeDirectory),
                autoReview: request.runtimeMode === 'Auto',
                sandboxOptions: { enabled: true },
            },
        };
        agent = request.agentId ? await Agent.resume(request.agentId, options) : await Agent.create(options);
        if (!agent || !isNativeAgentId(agent.agentId) || (request.agentId && agent.agentId !== request.agentId))
            return { type: 'error', code: 'resume-mismatch' };
        if (!request.agentId && !await bindAgent(request, agent.agentId, false))
            return { type: 'error', code: 'ownership-unverified' };
        if (aborted) return { type: 'error', code: 'cancelled' };
        emitTurn({ type: 'agent', id: agent.agentId });
        const message = request.images?.length ? { text: request.prompt, images: request.images } : request.prompt;
        run = await agent.send(message, { mode: request.mode, model });
        if (aborted) return { type: 'error', code: 'cancelled' };
        if (acknowledgeStart) emitTurn({ type: 'started' });
        terminal = await Promise.race([
            consumeRun(run, () => aborted, emitTurn).then((result) => { finished = true; return result; }),
            cancelled,
        ]);
    } finally {
        if (run && !finished) await cleanupWithin(() => run.cancel(), 750);
        const disposed = !agent || await cleanupWithin(() => agent[Symbol.asyncDispose](), 1000);
        io.close();
        // A completed run is never retried. If cleanup fails, report one terminal error
        // instead of a success followed by a second error from the outer handler.
        if (!disposed && terminal?.type === 'completed') terminal = { type: 'error', code: 'sdk' };
    }
    return terminal;
}

async function worker(Agent, JsonlLocalAgentStore) {
    const lines = createInterface({ input: process.stdin, terminal: false });
    let busy, stopping = false;
    let stop;
    const done = new Promise((resolve) => { stop = resolve; });
    const close = () => {
        stopping = true;
        if (busy) busy.abort();
        else stop();
    };
    lines.on('close', close);
    lines.on('line', (line) => {
        let frame;
        try { frame = JSON.parse(line); } catch { close(); return; }
        if (frame?.type === 'shutdown') { close(); return; }
        if (frame?.type === 'abort') { close(); return; }
        if (stopping) return;
        // Never queue, overlap, or replay a turn inside a worker.
        if (frame?.type !== 'turn' || !frame.request || typeof frame.id !== 'string' || busy) { close(); return; }
        let abort;
        const aborted = new Promise((resolve) => { abort = resolve; });
        const current = { abort };
        busy = current;
        const emitTurn = (data) => {
            if (busy === current && !stopping) emit({ ...data, turnId: frame.id });
        };
        void (async () => {
            let terminal;
            try {
                terminal = await turn(Agent, JsonlLocalAgentStore, {
                    received: Promise.resolve(frame.request), aborted, close() {},
                }, emitTurn, true);
            } catch (error) {
                terminal = cursorFailure(error);
            }
            busy = undefined;
            if (terminal.type === 'completed' && !stopping) {
                // Idle is acknowledged only after the per-turn agent has disposed.
                emit({ ...terminal, turnId: frame.id, idle: true });
            } else {
                emit({ ...terminal, turnId: frame.id });
                process.exitCode = 1;
                close();
            }
        })();
    });
    try { await done; } finally { lines.close(); }
}

try {
    const { Agent, Cursor, JsonlLocalAgentStore } = await import('@cursor/sdk');
    const action = process.argv[2];
    if (action === 'check') {
        emit({ type: 'ready' });
    } else if (action === 'login') {
        const request = await input();
        const result = await Cursor.auth.login({
            openBrowser: false,
            store: null,
            apiKeyName: `LiberCode - ${request.displayName}`,
            onLoginUrl: (url) => emit({ type: 'authorization', url }),
        });
        emit({ type: 'credential', key: result.apiKey, expiresAt: result.apiKeyExpiresAtMs });
    } else if (action === 'worker') {
        await worker(Agent, JsonlLocalAgentStore);
    } else if (action === 'turn') {
        const terminal = await turn(Agent, JsonlLocalAgentStore);
        emit(terminal);
        if (terminal.type === 'error') process.exitCode = 1;
    } else {
        throw new Error('Unknown Cursor SDK action');
    }
} catch (error) {
    // Do not send error bodies because a vendor client may include credential or request data.
    emit(cursorFailure(error));
    process.exitCode = 1;
}
// The SDK can keep background handles alive after a sign-in or run completes.
await new Promise((resolve) => write('', resolve));
process.exit(process.exitCode ?? 0);
