using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Threading;
using LiberCode.Contracts;
using LiberCode.Core.Automation;
using LiberCode.Core.Diagnostics;
using LiberCode.Core.Lifecycle;
using LiberCode.Core.Orchestration;
using LiberCode.Helpers;

namespace LiberCode.ViewModels;

public sealed class ScheduledWebhookEnrollment(ScheduledWebhookEndpoint endpoint, Uri url, string secret)
{
    public ScheduledWebhookEndpoint Endpoint { get; } = endpoint;
    public Uri Url { get; } = url;
    // Visible precisely once in the enrollment dialog. Unlike a record, the
    // default object string cannot accidentally format this key into a log.
    public string Secret { get; } = secret;
}

public sealed partial class MainWindowViewModel
{
    internal const int DefaultScheduledWebhookPort = 18463;
    private readonly SemaphoreSlim _webhookLifecycle = new(1, 1);
    // No unbounded queue, or parallel provider execution, from untrusted requests.
    private readonly SemaphoreSlim _webhookDispatch = new(1, 1);
    private ScheduledWebhookSession? _scheduledWebhookSession;

    public bool IsWebhookListening => Volatile.Read(ref _scheduledWebhookSession)?.Listener is not null;

    internal async Task<bool> StartWebhookListeningAsync()
    {
        if (!CanManageScheduledWebhooks() || _scheduleForegroundLease is null) return false;
        await _webhookLifecycle.WaitAsync();
        try
        {
            if (!CanManageScheduledWebhooks() || PersistentEngine is not { } engine) return false;
            if (IsWebhookListening) return true;
            var resources = await Task.Run(() => OpenScheduledWebhooks(engine.DatabasePath), _hostLifetime.Token);
            if (!CanManageScheduledWebhooks() || _scheduleForegroundLease is null) return false;
            var schedule = await GetScheduleStoreAsync();
            if (!CanManageScheduledWebhooks() || _scheduleForegroundLease is null) return false;
            var session = new ScheduledWebhookSession(resources.Endpoints, resources.Secrets, schedule, _hostLifetime.Token);
            try
            {
                session.Listener = ScheduledWebhookListener.Start(DefaultScheduledWebhookPort,
                    (request, token) => ReceiveScheduledWebhookAsync(session, request, token));
                Volatile.Write(ref _scheduledWebhookSession, session);
                OnPropertyChanged(nameof(IsWebhookListening));
                return true;
            }
            catch
            {
                Interlocked.CompareExchange(ref _scheduledWebhookSession, null, session);
                await session.StopAsync();
                throw;
            }
        }
        finally { _webhookLifecycle.Release(); }
    }

    internal async Task StopWebhookListeningAsync()
    {
        await _webhookLifecycle.WaitAsync();
        try
        {
            var current = Interlocked.Exchange(ref _scheduledWebhookSession, null);
            if (current is null) return;
            OnPropertyChanged(nameof(IsWebhookListening));
            await current.StopAsync();
        }
        finally { _webhookLifecycle.Release(); }
    }

    // The desktop close path cannot wait on its own dispatcher. Revoke the
    // volatile session immediately; stopping the socket and current run is separate.
    private void StopScheduledWebhooksForShutdown()
    {
        if (Interlocked.Exchange(ref _scheduledWebhookSession, null) is { } session)
            _ = StopTransportWithoutThrowAsync(session);
    }

    private static async Task StopTransportWithoutThrowAsync(ScheduledWebhookSession session)
    {
        try { await session.StopAsync(); }
        catch (Exception) { AppDiagnostics.Event("scheduled.webhook_stop_failed"); }
    }

    internal async Task<ScheduledWebhookEnrollment?> EnrollOrRotateScheduledWebhookAsync(ScheduledTaskRecord reviewed,
        string? currentEndpointId = null, string? filterPath = null, string? filterValue = null)
    {
        if (!CanManageScheduledWebhooks() || PersistentEngine is not { } engine ||
            !ScheduledWebhookFilter.IsValid(filterPath, filterValue) || !IsScheduledWebhookEligible(reviewed)) return null;
        var store = await GetScheduleStoreAsync();
        var resources = await Task.Run(() => OpenScheduledWebhooks(engine.DatabasePath), _hostLifetime.Token);
        if (!CanManageScheduledWebhooks() ||
            store.CaptureLocalDefinitionEdit(reviewed.TaskId) is not { } baseline ||
            !ScheduledTaskService.MatchesDefinition(baseline.Definition, reviewed) ||
            !IsScheduledWebhookRouteReady(baseline.Definition)) return null;
        var endpointId = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        var endpoint = new ScheduledWebhookEndpoint(endpointId, reviewed.TaskId, baseline.DefinitionVersion, filterPath, filterValue);
        return await Task.Run<ScheduledWebhookEnrollment?>(() =>
        {
            if (_hostLifetime.IsCancellationRequested || !store.IsCurrentLocalDefinition(baseline)) return null;
            if (currentEndpointId is not null && resources.Endpoints.Find(currentEndpointId)?.TaskId != reviewed.TaskId) return null;
            var secret = resources.Secrets.Create(endpointId);
            var committed = false;
            try
            {
                if (!store.IsCurrentLocalDefinition(baseline)) return null;
                committed = currentEndpointId is null ? resources.Endpoints.Create(endpoint) :
                    resources.Endpoints.Rotate(currentEndpointId, endpoint);
                if (!committed) return null;
                if (currentEndpointId is not null) DeleteWebhookSecret(resources.Secrets, currentEndpointId);
                return new ScheduledWebhookEnrollment(endpoint, ScheduledWebhookUri(endpointId), secret);
            }
            finally
            {
                if (!committed) DeleteWebhookSecret(resources.Secrets, endpointId);
            }
        }, _hostLifetime.Token);
    }

    internal async Task<bool> RevokeScheduledWebhookAsync(string endpointId)
    {
        if (!CanManageScheduledWebhooks() || PersistentEngine is not { } engine) return false;
        return await Task.Run(() =>
        {
            var resources = OpenScheduledWebhooks(engine.DatabasePath);
            if (!resources.Endpoints.Disable(endpointId)) return false;
            DeleteWebhookSecret(resources.Secrets, endpointId);
            return true;
        }, _hostLifetime.Token);
    }

    internal Task<IReadOnlyList<ScheduledWebhookEndpoint>> ReadScheduledWebhookEndpointsAsync(string taskId) =>
        !CanManageScheduledWebhooks() || PersistentEngine is not { } engine ||
            !File.Exists(WebhookMetadataPath(engine.DatabasePath))
            ? Task.FromResult<IReadOnlyList<ScheduledWebhookEndpoint>>([])
            : Task.Run<IReadOnlyList<ScheduledWebhookEndpoint>>(() =>
                OpenScheduledWebhooks(engine.DatabasePath).Endpoints.List().Where(row => row.TaskId == taskId).ToArray(),
                _hostLifetime.Token);

    internal Task<IReadOnlyList<ScheduledWebhookDelivery>> ReadScheduledWebhookDeliveriesAsync(string endpointId) =>
        !CanManageScheduledWebhooks() || PersistentEngine is not { } engine ||
            !File.Exists(WebhookMetadataPath(engine.DatabasePath))
            ? Task.FromResult<IReadOnlyList<ScheduledWebhookDelivery>>([])
            : Task.Run(() => OpenScheduledWebhooks(engine.DatabasePath).Endpoints.ListDeliveries(endpointId),
                _hostLifetime.Token);

    private bool CanManageScheduledWebhooks() => !IsScheduledWorker && PersistentEngine is not null &&
        !_hostLifetime.IsCancellationRequested && Volatile.Read(ref _closingOrchestration) == 0;

    private static string WebhookMetadataPath(string databasePath) => databasePath + ".scheduled-webhooks.db";

    private static (ScheduledWebhookStore Endpoints, ScheduledWebhookSecrets Secrets) OpenScheduledWebhooks(string databasePath) =>
        (new ScheduledWebhookStore(WebhookMetadataPath(databasePath)), new ScheduledWebhookSecrets(databasePath));

    private static Uri ScheduledWebhookUri(string endpointId) =>
        ScheduledWebhookListener.GetEndpointUri(DefaultScheduledWebhookPort, endpointId);

    private static void DeleteWebhookSecret(ScheduledWebhookSecrets secrets, string endpointId)
    {
        try { secrets.Delete(endpointId); }
        // Registry is authoritative. A retired endpoint cannot authenticate
        // even if removing its inaccessible old secret file fails.
        catch (Exception) { AppDiagnostics.Event("scheduled.webhook_secret_cleanup_failed"); }
    }

    internal static bool IsScheduledWebhookEligible(ScheduledTaskRecord task) =>
        task.Enabled && string.IsNullOrEmpty(task.EnvironmentHost) &&
        (task.WorkspaceMode is null or "project") && task.WorkspaceBaseBranch is null && task.WorkspaceCheckout is null &&
        task.DestinationThreadId is null && task.ProviderDriver == nameof(ProviderDriverKind.Codex) &&
        !string.IsNullOrWhiteSpace(task.ProjectId) && !string.IsNullOrWhiteSpace(task.ProviderId) &&
        !string.IsNullOrWhiteSpace(task.ModelId);

    private bool IsScheduledWebhookRouteReady(ScheduledTaskRecord task)
    {
        var project = Projects.FirstOrDefault(p => p.Id == task.ProjectId && !p.IsArchived && IsScheduledProjectPath(p));
        return IsScheduledWebhookEligible(task) && project is not null &&
            string.IsNullOrEmpty(project.Configuration.RemoteHost) && Directory.Exists(project.Location) &&
            ResolveScheduledRoute(task, project) is { } resolved && resolved.Route.Provider is { } provider &&
            string.IsNullOrWhiteSpace(provider.Configuration?.LaunchArguments) &&
            ComposerSubmissionValidator.ValidateProviderTurn(task.Prompt, null).CanDispatch &&
            !string.IsNullOrWhiteSpace(task.Prompt);
    }

    internal static int ValidateScheduledWebhookPayload(ScheduledWebhookHttpRequest request, ScheduledWebhookEndpoint endpoint,
        string? secret, DateTimeOffset now)
    {
        if (request.Body.Length is 0 or > ScheduledWebhookListener.MaximumBodyBytes) return 400;
        if (secret is null || request.EndpointId != endpoint.EndpointId ||
            !ScheduledWebhookAuthentication.VerifyForEndpoint(secret, endpoint.EndpointId, request.Timestamp, request.DeliveryId,
                request.Signature, request.Body, now))
            return 401;
        try
        {
            using var body = JsonDocument.Parse(request.Body, new JsonDocumentOptions { MaxDepth = 32 });
            if (body.RootElement.ValueKind != JsonValueKind.Object) return 400;
            return ScheduledWebhookFilter.Matches(endpoint, body.RootElement) ? 202 : 204;
        }
        catch (JsonException) { return 400; }
    }

    private Task<int> ReceiveScheduledWebhookAsync(ScheduledWebhookSession session, ScheduledWebhookHttpRequest request,
        CancellationToken requestToken)
    {
        if (requestToken.IsCancellationRequested || !OwnsWebhookSession(session)) return Task.FromResult(503);
        try
        {
            if (session.Endpoints.Find(request.EndpointId) is not { } endpoint) return Task.FromResult(401);
            var status = ValidateScheduledWebhookPayload(request, endpoint, session.Secrets.Read(request.EndpointId), DateTimeOffset.UtcNow);
            if (status != 202) return Task.FromResult(status);
            if (!_webhookDispatch.Wait(0)) return Task.FromResult(429);

            var queued = false;
            try
            {
                if (requestToken.IsCancellationRequested || !OwnsWebhookSession(session)) return Task.FromResult(503);
                var baseline = session.Schedules.CaptureLocalDefinitionEdit(endpoint.TaskId);
                if (baseline is null || baseline.DefinitionVersion != endpoint.DefinitionVersion ||
                    !IsScheduledWebhookEligible(baseline.Definition)) return Task.FromResult(409);
                if (requestToken.IsCancellationRequested || !OwnsWebhookSession(session)) return Task.FromResult(503);
                if (!session.Endpoints.TryAccept(endpoint.EndpointId, request.DeliveryId, DateTimeOffset.UtcNow))
                    return Task.FromResult(409);
                // After acceptance, capture only the endpoint and delivery
                // identifiers. Do not capture this request or its body in the
                // dispatcher closure, pass it to the provider, or persist it.
                var deliveryId = request.DeliveryId;
                session.Retain();
                try
                {
                    Dispatcher.UIThread.Post(() => _ = RunAcceptedWebhookAsync(session, endpoint, deliveryId),
                        DispatcherPriority.Background);
                    queued = true;
                    return Task.FromResult(202);
                }
                finally
                {
                    if (!queued)
                    {
                        session.Release();
                        session.Endpoints.Finish(endpoint.EndpointId, deliveryId, "blocked");
                    }
                }
            }
            finally
            {
                if (!queued) _webhookDispatch.Release();
            }
        }
        catch (Exception)
        {
            // Redact exception content: boundary failures may refer to
            // untrusted inputs, signatures or local private paths.
            AppDiagnostics.Event("scheduled.webhook_rejected");
            return Task.FromResult(503);
        }
    }

    private bool OwnsWebhookSession(ScheduledWebhookSession session) =>
        ReferenceEquals(Volatile.Read(ref _scheduledWebhookSession), session) &&
        !session.Token.IsCancellationRequested && CanManageScheduledWebhooks();

    private async Task RunAcceptedWebhookAsync(ScheduledWebhookSession session, ScheduledWebhookEndpoint endpoint,
        string deliveryId)
    {
        var outcome = "blocked";
        try
        {
            bool StillEnrolled() => OwnsWebhookSession(session) && _scheduleForegroundLease is not null &&
                session.Endpoints.Find(endpoint.EndpointId) == endpoint;
            if (!StillEnrolled() || session.Schedules.CaptureLocalDefinitionEdit(endpoint.TaskId) is not { } baseline ||
                baseline.DefinitionVersion != endpoint.DefinitionVersion || !IsScheduledWebhookRouteReady(baseline.Definition)) return;
            await RunLocalScheduledTaskAsync(endpoint.TaskId, null, webhook: new ScheduledWebhookRun(
                endpoint.DefinitionVersion, session.Token, StillEnrolled, status => outcome = status));
        }
        catch (Exception)
        {
            AppDiagnostics.Event("scheduled.webhook_dispatch_failed");
        }
        finally
        {
            try { session.Endpoints.Finish(endpoint.EndpointId, deliveryId, outcome); }
            catch (Exception) { AppDiagnostics.Event("scheduled.webhook_record_failed"); }
            finally
            {
                session.Release();
                _webhookDispatch.Release();
            }
        }
    }

    private sealed record ScheduledWebhookRun(string DefinitionVersion, CancellationToken Token, Func<bool> StillEnrolled,
        Action<string> Finished);

    private sealed class ScheduledWebhookSession
    {
        private readonly CancellationTokenSource _lifetime;
        private int _stopped;
        private int _references = 1; // one listener owner plus each accepted dispatch
        internal ScheduledWebhookSession(ScheduledWebhookStore endpoints, ScheduledWebhookSecrets secrets,
            ScheduledTaskService schedules, CancellationToken host)
        {
            Endpoints = endpoints;
            Secrets = secrets;
            Schedules = schedules;
            _lifetime = CancellationTokenSource.CreateLinkedTokenSource(host);
            Token = _lifetime.Token;
        }

        internal ScheduledWebhookStore Endpoints { get; }
        internal ScheduledWebhookSecrets Secrets { get; }
        internal ScheduledTaskService Schedules { get; }
        internal ScheduledWebhookListener? Listener { get; set; }
        internal CancellationToken Token { get; }
        internal void Retain() => Interlocked.Increment(ref _references);
        internal void Release()
        {
            if (Interlocked.Decrement(ref _references) == 0) _lifetime.Dispose();
        }

        internal async ValueTask StopAsync()
        {
            if (Interlocked.Exchange(ref _stopped, 1) != 0) return;
            try
            {
                BackgroundCancellation.Request(_lifetime);
                if (Listener is { } listener) await listener.DisposeAsync();
            }
            finally { Release(); }
        }
    }
}
