namespace LiberCode.Providers;

public sealed partial class ProviderSetup
{
    internal static (ProviderLaunch Launch, string[] Arguments) PrepareClaudeModelProbe(
        ProviderLaunch launch, Func<string, bool>? fileExists = null)
    {
        var args = new List<string>
        {
            "-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose",
            "--setting-sources", "user", "--mcp-config", """{"mcpServers":{}}"""
        };
        if (launch.Remote is not null)
        {
            // The remote host's managed configuration cannot be inferred from this desktop.
            args.Add("--strict-mcp-config");
            return (launch, args.ToArray());
        }

        var managedConfig = ClaudeManagedMcpPath();
        if (managedConfig is null || !(fileExists ?? File.Exists)(managedConfig))
            args.Add("--strict-mcp-config");
        // A health/model probe sends no user message and should not run SessionStart hooks,
        // create history or start optional cloud MCP/IDE services.
        args.AddRange(["--no-session-persistence", "--settings", """{"disableAllHooks":true}"""]);
        var environment = new Dictionary<string, string>(launch.Environment, OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
        {
            ["ENABLE_CLAUDEAI_MCP_SERVERS"] = "false",
            ["CLAUDE_CODE_AUTO_CONNECT_IDE"] = "0",
            ["CLAUDE_CODE_IDE_SKIP_AUTO_INSTALL"] = "1"
        };
        environment.Remove("FORCE_CODE_TERMINAL");
        return (launch with
        {
            Environment = environment,
            RemovedEnvironment = [.. launch.RemovedEnvironment, "FORCE_CODE_TERMINAL"]
        }, args.ToArray());
    }

    private static string? ClaudeManagedMcpPath()
    {
        if (OperatingSystem.IsMacOS()) return "/Library/Application Support/ClaudeCode/managed-mcp.json";
        if (OperatingSystem.IsLinux()) return "/etc/claude-code/managed-mcp.json";
        if (!OperatingSystem.IsWindows()) return null;
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        return programFiles.Length == 0 ? null : Path.Combine(programFiles, "ClaudeCode", "managed-mcp.json");
    }
}
