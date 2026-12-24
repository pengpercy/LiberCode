using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void PaletteThreadMetadata()
    {
        var root = Directory.CreateTempSubdirectory("libercode-palette-branch-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "fixture.sqlite"));
            var target = store.CreateThread("fixture", "t3code", "Trim model lists", Selection);
            var other = store.CreateThread("fixture", "t3code", "Compare other models", Selection);
            store.WriteThreadUiStates([
                new(target.ThreadId, new(false, false, false, null, false, null, "refs/heads/t3/trim-mcp-models", null)),
                new(other.ThreadId, new(false, false, false, null, false, null, "other/unrelated", null))
            ]);
            var workspace = new MainWindowViewModel(store) { ActiveThread = target };
            var type = typeof(MainWindow).Assembly.GetType("LiberCode.Views.WorkspaceCommandPalette", throwOnError: true)!;
            var ctor = type.GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic,
                binder: null, types: [typeof(MainWindowViewModel), typeof(Action), typeof(Action)], modifiers: null)!;
            var palette = (Window)ctor.Invoke([workspace, null, null]);
            palette.Show();
            try
            {
                Pump(100);
                var input = palette.GetVisualDescendants().OfType<TextBox>().Single(item => item.Name == "PaletteSearchBox");
                var results = palette.GetVisualDescendants().OfType<ListBox>().Single(item => item.Name == "PaletteResults");
                Require(HasTarget("lists mcp"),
                    "The thread palette matches title and branch terms for the same conversation.");
                Require(HasTarget("mcp t3code"), "branch and project words can qualify the same result");
                Require(HasTarget("models trim"), "the full branch remains independently searchable");
                Require(!HasTarget("mcp unrelated") && !HasTarget("mcp refs") && !HasTarget("\"lists mcp\""),
                    "another branch, hidden Git prefix, or quoted cross-field phrase cannot create a hit");

                bool HasTarget(string query)
                {
                    input.Text = query;
                    Pump(40);
                    return results.Items.Cast<object>().Any(row =>
                        row.GetType().GetProperty("Label")!.GetValue(row) as string == target.Title);
                }
            }
            finally
            {
                palette.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                    BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, null);
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
