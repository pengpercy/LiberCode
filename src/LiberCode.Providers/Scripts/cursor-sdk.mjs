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
        const request = await input();
        if ((request.runtimeMode !== 'Auto' && request.runtimeMode !== 'FullAccess') || request.agentId?.startsWith('bc-')) {
            emit({ type: 'error', code: 'permissions' });
            process.exit(1);
        }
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
        const agent = request.agentId ? await Agent.resume(request.agentId, options) : await Agent.create(options);
        emit({ type: 'agent', id: agent.agentId });
        try {
            const message = request.images?.length ? { text: request.prompt, images: request.images } : request.prompt;
            const run = await agent.send(message, { mode: request.mode, model });
            let hasText = false;
            for await (const event of run.stream()) {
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
            if (result.status === 'finished') {
                if (!hasText && result.result) emit({ type: 'text', text: result.result });
                emit({ type: 'completed' });
            } else {
                emit({ type: 'error', code: result.status });
                process.exitCode = 1;
            }
        } finally {
            await agent[Symbol.asyncDispose]();
        }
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
