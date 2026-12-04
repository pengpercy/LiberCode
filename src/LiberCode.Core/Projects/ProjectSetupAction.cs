namespace LiberCode.Core.Projects;

public static class ProjectSetupAction
{
    public static async Task RunAsync(ProjectMachine machine, string directory, ProjectAction action, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        (int ExitCode, string Output) result;
        try { result = await machine.RunScriptAsync(directory, action.Command, null, ct).ConfigureAwait(false); }
        catch (Exception error) when (ct.IsCancellationRequested &&
            error is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // A late transport failure belongs to the canceled action, not to
            // the next workspace or action the user may have opened.
            ct.ThrowIfCancellationRequested();
            throw;
        }

        // A noncooperative runner can report success/failure after shutdown.
        // Neither its output nor its post-success preview should be published.
        ct.ThrowIfCancellationRequested();
        if (result.ExitCode != 0)
            throw new IOException($"{action.Name} ({result.ExitCode})\n{result.Output}");
    }
}
