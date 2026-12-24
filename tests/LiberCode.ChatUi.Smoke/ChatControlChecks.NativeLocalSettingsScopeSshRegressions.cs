namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeLocalSettingsScopeSshRegressions()
    {
        // Existing synthetic in-memory settings routes only, not the broader
        // project-workspace-defaults selector or provider/network integration.
        T3NativeWorkspaceScopeRouting();
        T3NativeEnvironmentScopeLabels();
        Console.WriteLine("native local scope SSH regressions accepted: exact existing environment routing and labels");
    }
}
