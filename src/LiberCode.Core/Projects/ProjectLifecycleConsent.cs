using System.Security.Cryptography;
using System.Text;

namespace LiberCode.Core.Projects;

public static class ProjectLifecycleConsent
{
    public static bool HasTrigger(ProjectAction action) => action.RunOnWorktreeCreate || action.RunOnSettle;

    public static bool IsApproved(ProjectConfiguration configuration, ProjectAction action, string projectId, string root) =>
        configuration.RemoteHost is null && HasTrigger(action) && configuration.OverridesActions &&
        ProjectActionRoute.IsStillConfigured(action, configuration.Actions) &&
        configuration.ActionApprovals is { } approvals && approvals.TryGetValue(action.Id, out var stamp) &&
        string.Equals(stamp, Fingerprint(action, projectId, root), StringComparison.Ordinal);

    public static string Fingerprint(ProjectAction action, string projectId, string root)
    {
        var fields = new string?[] { "libercode.lifecycle.v1", projectId, root, action.Id, action.Command,
            action.RunOnWorktreeCreate ? "1" : "0", action.RunOnSettle ? "1" : "0",
            action.StopOnSettle ? "1" : "0", action.Async ? "1" : "0",
            action.AutoOpenPreview ? "1" : "0", action.PreviewUrl };
        var payload = new StringBuilder();
        foreach (var field in fields)
            if (field is null) payload.Append("-:");
            else payload.Append(field.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(':').Append(field);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload.ToString())));
    }
}
