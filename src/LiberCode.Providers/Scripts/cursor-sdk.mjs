import { createInterface } from 'node:readline';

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

async function consumeRun(run, isAborted) {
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
    if (result.status !== 'finished') return { type: 'error', code: 'sdk' };
    if (!hasText && result.result) emit({ type: 'text', text: result.result });
    return { type: 'completed' };
}

async function turn(Agent, JsonlLocalAgentStore) {
    const io = turnInput();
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
        if (aborted) return { type: 'error', code: 'cancelled' };
        emit({ type: 'agent', id: agent.agentId });
        const message = request.images?.length ? { text: request.prompt, images: request.images } : request.prompt;
        run = await agent.send(message, { mode: request.mode, model });
        if (aborted) return { type: 'error', code: 'cancelled' };
        terminal = await Promise.race([
            consumeRun(run, () => aborted).then((result) => { finished = true; return result; }),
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
    } else if (action === 'turn') {
        const terminal = await turn(Agent, JsonlLocalAgentStore);
        emit(terminal);
        if (terminal.type === 'error') process.exitCode = 1;
    } else {
        throw new Error('Unknown Cursor SDK action');
    }
} catch (error) {
    // Do not send error bodies because a vendor client may include credential or request data.
    emit({ type: 'error', code: error?.name === 'AuthenticationError' ? 'authentication' : 'sdk' });
    process.exitCode = 1;
}
// The SDK can keep background handles alive after a sign-in or run completes.
await new Promise((resolve) => write('', resolve));
process.exit(process.exitCode ?? 0);
