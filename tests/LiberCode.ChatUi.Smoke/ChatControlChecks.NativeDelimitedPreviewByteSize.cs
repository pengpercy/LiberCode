using System.Reflection;
using System.Text;
using Avalonia.Controls;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDelimitedPreviewByteSize()
    {
        // T3 15a3ce8 apps/web/src/lib/formatBytes.test.ts:13. Only the
        // actual read-only Files summary is under test, not CSV parsing limits.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string projectId = "native-delimited-byte-size";
        var fixture = Directory.CreateTempSubdirectory("libercode-delimited-byte-size-");
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "preview.db"));
        MainWindowViewModel? vm = null;
        Window? window = null;
        var uiText = typeof(MainWindowViewModel).Assembly.GetType("LiberCode.ViewModels.UiText", throwOnError: true)!;
        var language = uiText.GetProperty("LanguagePreference", BindingFlags.Static | BindingFlags.NonPublic)!;
        var oldLanguage = (string)language.GetValue(null)!;
        var setLanguage = uiText.GetMethod("SetLanguage")!;
        try
        {
            var root = fixture.CreateSubdirectory("repo").FullName;
            var small = Path.Combine(root, "small.csv");
            var big = Path.Combine(root, "large.csv");
            var smallBytes = WriteCsv(small, 1536, "SmallFixture");
            var bigBytes = WriteCsv(big, 1048576, "LargeFixture");
            store.WriteSetting("language", "English");
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:" + projectId, root);
            var thread = store.CreateThread(projectId, "Fixture", "Files byte sizes", Selection);
            var workspace = vm = new MainWindowViewModel(store) { ActiveThread = thread };
            setLanguage.Invoke(null, ["English"]);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            var inspector = new RightPanelTabs();
            var smallChip = Chip(small);
            var bigChip = Chip(big);
            var links = new StackPanel { Children = { smallChip, bigChip } };
            var host = new Grid { ColumnDefinitions = new("200,*"), Children = { links, inspector } };
            Grid.SetColumn(inspector, 1);
            window = new Window { Width = 950, Height = 550, Content = host, DataContext = workspace };
            window.Show();
            Pump(150);

            var smallStatus = ReadSummary(smallChip, small, "SmallFixture");
            var bigStatus = ReadSummary(bigChip, big, "LargeFixture");
            Require(smallStatus.StartsWith("2 rows · 2 columns · ", StringComparison.Ordinal) &&
                    bigStatus.EndsWith(" (partial)", StringComparison.Ordinal) &&
                    File.ReadAllBytes(small).SequenceEqual(smallBytes) && File.ReadAllBytes(big).SequenceEqual(bigBytes),
                "the mounted actual CSV summaries describe both exact input files and leave saved bytes unchanged");
            Console.WriteLine($"Native byte sizes preflight: 1536 bytes: {smallStatus}; 1048576 bytes: {bigStatus}");
            Require(smallStatus.EndsWith(" · 1.50 KB", StringComparison.Ordinal) &&
                    bigStatus.EndsWith(" · 1.00 MB (partial)", StringComparison.Ordinal),
                "Native byte size semantic gap: mounted CSV summaries must show 1.50 KB and 1.00 MB.");
            Console.WriteLine("Native byte sizes accepted: actual CSV summaries show 1.50 KB and partial 1.00 MB.");

            string ReadSummary(InlineFileChip chip, string path, string marker)
            {
                Click(window, (Button)chip.Content!);
                var summary = inspector.FindControl<TextBlock>("InspectorDelimitedStatus");
                bool Ready() => workspace.ActiveInspectorFile?.FullPath == path && summary?.IsEffectivelyVisible == true &&
                    summary.Text is { Length: > 0 } &&
                    workspace.InspectorFileLines.Any(row => row.Text.Contains(marker, StringComparison.Ordinal));
                for (var i = 0; i < 200 && !Ready(); i++) Pump(20);
                Require(Ready(), "the actual scoped CSV opened with its own rendered row and visible size summary");
                return summary!.Text!;
            }
        }
        finally
        {
            window?.Close();
            if (vm is not null)
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            setLanguage.Invoke(null, [oldLanguage]);
            fixture.Delete(recursive: true);
        }

        static InlineFileChip Chip(string path) => new() { File = new(Path.GetFileName(path), path, null, "", "DOC") };

        static byte[] WriteCsv(string path, int size, string marker)
        {
            var prefix = Encoding.ASCII.GetBytes($"name,count\n{marker},1\npadding,");
            var bytes = new byte[size];
            prefix.CopyTo(bytes, 0);
            bytes.AsSpan(prefix.Length).Fill((byte)'x');
            bytes[^1] = (byte)'\n';
            File.WriteAllBytes(path, bytes);
            return bytes;
        }
    }
}
