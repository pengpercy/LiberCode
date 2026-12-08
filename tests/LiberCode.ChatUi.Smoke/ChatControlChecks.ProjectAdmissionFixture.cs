using System.Diagnostics;
using System.Reflection;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static string? AddLocalProjectFixture(MainWindowViewModel workspace, string folder)
    {
        var add = typeof(MainWindowViewModel).GetMethod("AddLocalProjectAsync",
            BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("The project admission method was not found.");
        var operation = (Task<string?>)add.Invoke(workspace, [folder, (Func<bool>)(static () => true)])!;
        var deadline = Stopwatch.StartNew();
        while (!operation.IsCompleted && deadline.Elapsed < TimeSpan.FromSeconds(6)) Pump(10);
        Require(operation.IsCompleted, "the disposable project admission completes");
        return operation.GetAwaiter().GetResult();
    }
}
