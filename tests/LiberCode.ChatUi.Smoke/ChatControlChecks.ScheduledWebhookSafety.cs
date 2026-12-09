using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using LiberCode.Core.Automation;
using LiberCode.Helpers;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Actual HTTP parser, production auth/filter and persistent replay store;
    // the only accepted work is a local synthetic receipt, not a provider run.
    internal static Task ScheduledWebhookSafety() => Task.Run(async () =>
    {
        var directory = Directory.CreateTempSubdirectory("libercode-scheduled-hook-");
        try
        {
            var database = Path.Combine(directory.FullName, "webhooks.sqlite");
            var store = new ScheduledWebhookStore(database);
            var endpointId = Guid.NewGuid().ToString("N");
            var endpoint = new ScheduledWebhookEndpoint(endpointId, "synthetic-task", Guid.NewGuid().ToString("N"),
                "event.kind", "\"ready\"");
            var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            const string bodyCanary = "private-payload-canary-not-for-history";
            const string deliveryId = "delivery-id-not-for-storage";
            var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
            var body = Encoding.UTF8.GetBytes("{\"event\":{\"kind\":\"ready\"},\"message\":\"" +
                bodyCanary + " 雪\"}");
            var validateMethod = typeof(MainWindowViewModel).GetMethod("ValidateScheduledWebhookPayload",
                BindingFlags.Static | BindingFlags.NonPublic) ??
                throw new InvalidOperationException("Missing production scheduled webhook payload validation.");
            var validate = validateMethod.CreateDelegate<Func<ScheduledWebhookHttpRequest, ScheduledWebhookEndpoint,
                string?, DateTimeOffset, int>>();

            var handlerCalls = 0;
            var syntheticRuns = 0;
            await using var listener = ScheduledWebhookListener.Start(0, (request, _) =>
            {
                Interlocked.Increment(ref handlerCalls);
                // Reopen the real ledger so repeated deliveries never rely on an in-memory set.
                var ledger = new ScheduledWebhookStore(database);
                var enrollment = ledger.Find(request.EndpointId);
                if (enrollment is null) return Task.FromResult(401);
                var status = validate(request, enrollment, secret, now);
                if (status != 202) return Task.FromResult(status);
                if (!ledger.TryAccept(request.EndpointId, request.DeliveryId, now)) return Task.FromResult(409);
                Interlocked.Increment(ref syntheticRuns);
                if (!ledger.Finish(request.EndpointId, request.DeliveryId, "completed"))
                    throw new InvalidOperationException("The sole accepted synthetic receipt must finish.");
                return Task.FromResult(202);
            });
            var uri = listener.GetEndpointUri(endpointId);
            Require(store.List().Count == 0 && (await Post(deliveryId, body)).Status == 401 &&
                store.ListDeliveries(endpointId).Count == 0 && syntheticRuns == 0,
                "unconfigured webhook state is inert even when an explicit test listener receives a valid signature");
            Require(store.Create(endpoint), "only explicit fixture enrollment activates the synthetic endpoint");

            var priorCalls = handlerCalls;
            var invalidMethod = await SendScheduledWebhookFixtureAsync(uri, "GET", null);
            var tooLarge = await SendScheduledWebhookFixtureAsync(uri, "POST", null,
                declaredLength: ScheduledWebhookListener.MaximumBodyBytes + 1);
            var invalidJson = await Post("invalid-json", Encoding.UTF8.GetBytes("{"));
            Require(invalidMethod.Status == 405 && tooLarge.Status == 413 && invalidJson.Status == 400 &&
                handlerCalls == priorCalls, "method, oversized and malformed requests fail before routing");

            var invalidAuthority = await SendScheduledWebhookFixtureAsync(uri, "POST", body, host: "sender.invalid");
            var forwarded = await SendScheduledWebhookFixtureAsync(uri, "POST", body,
                extraHeader: "Forwarded: for=192.0.2.1;proto=https");
            var proxy = await SendScheduledWebhookFixtureAsync(uri, "POST", body,
                extraHeader: "X-Forwarded-Host: sender.invalid");
            var target = await SendScheduledWebhookFixtureAsync(uri, "POST", body,
                requestTarget: "https://sender.invalid" + uri.AbsolutePath);
            Require(invalidAuthority.Status == 400 && forwarded.Status == 400 && proxy.Status == 400 &&
                target.Status == 404 && handlerCalls == priorCalls,
                "public authority, forwarded headers and absolute targets never reach local task routing");

            var otherEndpoint = endpoint with { EndpointId = Guid.NewGuid().ToString("N"), TaskId = "other-task" };
            Require(store.Create(otherEndpoint), "second synthetic enrollment exists");
            var otherUri = listener.GetEndpointUri(otherEndpoint.EndpointId);
            Require((await Post("wrong-signed-route", body, endpointBound: true, targetUri: otherUri)).Status == 401 &&
                store.ListDeliveries(otherEndpoint.EndpointId).Count == 0,
                "endpoint-bound API refuses cross-route replay even with same synthetic secret");
            var badHmac = await Post("bad-hmac", body, signingPayload: [0x7b, 0x7d]);
            var stale = await Post("stale", body, at: now.AddSeconds(-301));
            var authenticatedArray = await Post("array", "[]"u8.ToArray());
            var filtered = await Post("non-match", """{"event":{"kind":"ignored"}}"""u8.ToArray());
            Require(badHmac.Status == 401 && stale.Status == 401 && authenticatedArray.Status == 400 &&
                filtered.Status == 204 && syntheticRuns == 0 && store.ListDeliveries(endpointId).Count == 0,
                "wrong HMAC, stale timestamp, non-object or filtered body never creates a receipt or runs work");

            var simultaneous = await Task.WhenAll(Post(deliveryId, body), Post(deliveryId, body, endpointBound: true));
            Require(simultaneous.Select(result => result.Status).Order().SequenceEqual([202, 409]) &&
                syntheticRuns == 1 && simultaneous.All(result =>
                    result.Remaining.Contains("Content-Length: 0", StringComparison.Ordinal) &&
                    !result.Remaining.Contains(bodyCanary, StringComparison.Ordinal)),
                "the exact same authenticated delivery can create one synthetic run and echoes no payload");
            var reopened = new ScheduledWebhookStore(database);
            Require(reopened.ListDeliveries(endpointId).Single() is { Status: "completed" } receipt &&
                receipt.ReceivedAt == now && (await Post(deliveryId, body)).Status == 409 && syntheticRuns == 1,
                "completed metadata persists and duplicate delivery still cannot replay after reopening");
            Require(reopened.Disable(endpointId) && (await Post("after-disable", body)).Status == 401 &&
                syntheticRuns == 1, "disabled enrollment cannot receive further jobs");
            var stored = Encoding.UTF8.GetString(File.ReadAllBytes(database));
            Require(!stored.Contains(bodyCanary, StringComparison.Ordinal) &&
                !stored.Contains(secret, StringComparison.Ordinal) && !stored.Contains(deliveryId, StringComparison.Ordinal),
                "the reopened history database never contains payload, HMAC secret, or raw receipt identity");

            Task<WebhookFixtureResponse> Post(string delivery, byte[] payload, DateTimeOffset? at = null,
                byte[]? signingPayload = null, bool endpointBound = false, Uri? targetUri = null)
            {
                var timestamp = (at ?? now).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
                var message = timestamp + "." + delivery + ".";
                if (endpointBound) message = "libercode.scheduled-webhook.v2." + endpointId + "." + message;
                var prefix = Encoding.ASCII.GetBytes(message);
                var signedBytes = prefix.Concat(signingPayload ?? payload).ToArray();
                var signature = (endpointBound ? "v2-sha256=" : "sha256=") +
                    Convert.ToHexString(HMACSHA256.HashData(Encoding.ASCII.GetBytes(secret), signedBytes));
                return SendScheduledWebhookFixtureAsync(targetUri ?? uri, "POST", payload, timestamp, delivery, signature);
            }
        }
        finally { directory.Delete(recursive: true); }
    });

    private static async Task<WebhookFixtureResponse> SendScheduledWebhookFixtureAsync(Uri endpoint, string method,
        byte[]? payload, string? timestamp = null, string? delivery = null, string? signature = null,
        int? declaredLength = null, string? host = null, string? extraHeader = null, string? requestTarget = null)
    {
        if (endpoint.Scheme != "http" || endpoint.Host != "127.0.0.1" || endpoint.Port is <= 0 or > 65535)
            throw new InvalidOperationException("Webhook fixture only permits an ephemeral IPv4 loopback listener.");

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var client = new TcpClient(AddressFamily.InterNetwork);
        await client.ConnectAsync(IPAddress.Loopback, endpoint.Port, deadline.Token);
        await using var stream = client.GetStream();
        var header = new StringBuilder()
            .Append(method).Append(' ').Append(requestTarget ?? endpoint.PathAndQuery).Append(" HTTP/1.1\r\nHost: ")
            .Append(host ?? endpoint.Authority).Append("\r\nConnection: close\r\n");
        if (extraHeader is not null) header.Append(extraHeader).Append("\r\n");
        if (payload is not null || declaredLength is not null)
        {
            header.Append("Content-Type: application/json\r\nContent-Length: ")
                .Append((declaredLength ?? payload!.Length).ToString(CultureInfo.InvariantCulture)).Append("\r\n");
        }
        if (timestamp is not null) header.Append("X-LiberCode-Timestamp: ").Append(timestamp).Append("\r\n");
        if (delivery is not null) header.Append("X-LiberCode-Delivery: ").Append(delivery).Append("\r\n");
        if (signature is not null) header.Append("X-LiberCode-Signature: ").Append(signature).Append("\r\n");
        header.Append("\r\n");
        await stream.WriteAsync(Encoding.ASCII.GetBytes(header.ToString()), deadline.Token);
        if (payload is not null) await stream.WriteAsync(payload, deadline.Token);
        using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
        var statusLine = await reader.ReadLineAsync(deadline.Token);
        var parts = statusLine?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];
        if (parts.Length < 2 || parts[0] != "HTTP/1.1" || !int.TryParse(parts[1], out var status))
            throw new InvalidOperationException("Malformed local webhook response: " + statusLine);
        var allRemaining = await reader.ReadToEndAsync(deadline.Token);
        return new(status, allRemaining);
    }

    private sealed record WebhookFixtureResponse(int Status, string Remaining);
}
