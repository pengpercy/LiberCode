using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private static bool HasExactRestartNoticeCredential(ProviderInstanceInfo provider, ProviderLaunch launch, string credentials)
    {
        // The scope hash contains the application's stored key. An ambient
        // login/alternate endpoint is not durable proof of the same account.
        if (provider.Driver != ProviderDriverKind.Claude || launch.Remote is not null || launch.Arguments.Count != 0 ||
            provider.Configuration is not { ServerUrl.Length: 0, CloudProject.Length: 0, CloudRegion.Length: 0 } ||
            credentials.Length == 0 || launch.Environment.GetValueOrDefault("ANTHROPIC_API_KEY") != credentials)
            return false;
        string[] alternate =
        [
            "ANTHROPIC_AUTH_TOKEN", "ANTHROPIC_BASE_URL", "CLAUDE_CODE_OAUTH_TOKEN", "CLAUDE_CODE_USE_BEDROCK",
            "CLAUDE_CODE_USE_VERTEX", "CLAUDE_CODE_USE_FOUNDRY", "AWS_ACCESS_KEY_ID", "AWS_PROFILE",
            "AWS_WEB_IDENTITY_TOKEN_FILE", "GOOGLE_APPLICATION_CREDENTIALS"
        ];
        return alternate.All(key => string.IsNullOrEmpty(launch.Environment.GetValueOrDefault(key)) &&
            string.IsNullOrEmpty(Environment.GetEnvironmentVariable(key)));
    }

    private DelegatedTaskRecord[] RestartInterruptedNativeTasks(ThreadRecord thread, ModelSelection selection, string scope, string session)
    {
        var delivered = thread.Turns.SelectMany(turn => turn.Execution?.DeliveredTaskIds ?? []).ToHashSet(StringComparer.Ordinal);
        return _delegations.ListByParent(thread.ThreadId).Where(task =>
                task.IsNative && task.InterruptedByHostExit && task.State == DelegatedTaskState.Interrupted &&
                task.Selection.Driver == selection.Driver && task.Selection.InstanceId == selection.InstanceId &&
                task.RestartNoticeNativeScope == scope && task.RestartNoticeNativeSession == session &&
                !task.WakeDelivered && !delivered.Contains(task.TaskId))
            .OrderBy(task => task.CreatedAt).ThenBy(task => task.TaskId, StringComparer.Ordinal).Take(6).ToArray();
    }

    private static string RestartTaskLabel(string title)
    {
        var clean = string.Join(' ', title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return clean.Length <= 180 ? clean : clean[..180] + "…";
    }
}
