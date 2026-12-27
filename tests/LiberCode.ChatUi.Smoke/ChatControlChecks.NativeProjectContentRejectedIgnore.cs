using System.Buffers.Binary;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeProjectContentRejectedIgnore()
    {
        if (!OperatingSystem.IsLinux()) return;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string source = "ruleprobe\n";
        const string rootRule = "out/\n";
        const string peerRule = "!out/\nexternal-witness\n";
        var fixture = Directory.CreateTempSubdirectory("libercode-rejected-ignore-");
        try
        {
            var root = fixture.CreateSubdirectory("checkout").FullName;
            var sub = Directory.CreateDirectory(Path.Combine(root, "sub")).FullName;
            var other = Path.Combine(root, "other.ts");
            var excluded = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "out")).FullName, "dense.ts");
            var nested = Path.Combine(Directory.CreateDirectory(Path.Combine(sub, "out")).FullName, "inside.ts");
            var keep = Path.Combine(sub, "keep.ts");
            var rootIgnore = Path.Combine(root, ".ignore");
            var nestedIgnore = Path.Combine(sub, ".ignore");
            var outside = Path.Combine(fixture.FullName, "outside-rules");
            foreach (var file in new[] { other, excluded, nested, keep }) File.WriteAllText(file, source);
            File.WriteAllText(rootIgnore, rootRule);
            File.WriteAllText(outside, peerRule);
            var ordinaryLink = Path.Combine(sub, "ordinary-link.txt");
            var ordinaryHardlink = Path.Combine(sub, "ordinary-hardlink.txt");
            var ordinaryFifo = Path.Combine(sub, "ordinary-fifo.txt");

            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "fixture.db"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:rejected-ignore", root);
            var thread = store.CreateThread("rejected-ignore", "Fixture", "Rejected ignore search", Selection);
            var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var window = new MainWindow { Width = 1320, Height = 850, DataContext = vm };
            try
            {
                window.Show();
                vm.SelectInspectorTabCommand.Execute("Files");
                var inspector = window.FindControl<RightPanelTabs>("Inspector")!;
                WaitFor(() => Visible<ToggleButton>("FilesContentSearchModeButton") is not null &&
                    vm.VisibleFileTreeNodes.Any(node => node.FullPath == other),
                    "the actual owned Files tree mounts the known retained source");
                Press(Visible<ToggleButton>("FilesContentSearchModeButton")!);
                WaitFor(() => Visible<TextBox>("FilesContentSearchField") is not null, "actual Contents input mounts");
                var input = Visible<TextBox>("FilesContentSearchField")!;
                var work = typeof(MainWindowViewModel).GetField("_projectSearchWork", hidden)!;
                string[] filtered = ["other.ts", "sub/keep.ts"];
                string[] unfiltered = ["other.ts", "out/dense.ts", "sub/keep.ts", "sub/out/inside.ts"];
                Search("ruleprobe");
                Require(RowsAre(filtered) && vm.FileContentSearchStatus == "" && ExactSummary(2),
                    "ordinary securely captured root out/ rule excludes only both directories before any rejected entries");
                File.CreateSymbolicLink(ordinaryLink, outside);
                RunTool("/usr/bin/ln", "--", outside, ordinaryHardlink);
                RunTool("/usr/bin/mkfifo", "--", ordinaryFifo);
                Search("*.ts ruleprobe");
                Require(RowsAre(filtered) && vm.FileContentSearchStatus == "" && ExactSummary(2),
                    "unrelated rejected symlink, hardlink and FIFO neither disable root rules nor mark complete scan partial");
                Console.WriteLine("Rejected .ignore preflight: ordinary root rule applies to real mounted rows despite unrelated rejected entries.");

                File.CreateSymbolicLink(nestedIgnore, outside);
                Search("ruleprobe");
                if (RowsAre(filtered) && vm.FileContentSearchStatus == "" && ExactSummary(2))
                    Console.WriteLine("Rejected .ignore native old outcome: observed nested symlink is omitted and root filtering still hides both raw matches.");
                Require(RowsAre(unfiltered) && IgnoreWarning() && ExactSummary(4),
                    "Rejected .ignore native red: observed but refused nested literal .ignore must disable root filtering without falsely marking general scan incomplete.");
                ScanPair(2);
                File.Delete(nestedIgnore);

                RunTool("/usr/bin/ln", "--", outside, nestedIgnore);
                Search("*.ts ruleprobe");
                Require(RowsAre(unfiltered) && IgnoreWarning() && ExactSummary(4),
                    "known multiply-linked nested .ignore is refused without reading it and with exact nontruncated matches");
                ScanPair(2);
                File.Delete(nestedIgnore);

                RunTool("/usr/bin/mkfifo", "--", nestedIgnore);
                Search("ruleprobe");
                Require(RowsAre(unfiltered) && IgnoreWarning() && ExactSummary(4),
                    "known nested FIFO .ignore never opens for data and never silently applies the root subset");
                ScanPair(2);
                File.Delete(nestedIgnore);

                Directory.CreateDirectory(nestedIgnore);
                Search("*.ts ruleprobe");
                Require(RowsAre(unfiltered) && IgnoreWarning() && ExactSummary(4),
                    "known directory named .ignore cannot authoritatively supply rules");
                ScanPair(2);
                Directory.Delete(nestedIgnore);

                Search("ruleprobe");
                Require(RowsAre(filtered) && vm.FileContentSearchStatus == "" && ExactSummary(2),
                    "removing rejected literal name restores the root subset despite unchanged unrelated rejected entries");
                ScanPair(0);
                File.Delete(rootIgnore);
                File.CreateSymbolicLink(rootIgnore, outside);
                Search("*.ts ruleprobe");
                Require(RowsAre(unfiltered) && IgnoreWarning() && ExactSummary(4),
                    "known rejected root .ignore is not silently equivalent to absence, even when no ordinary root bytes were emitted");
                ScanPair(2, rootRejected: true);
                File.Delete(rootIgnore);
                File.WriteAllText(rootIgnore, rootRule);
                Search("ruleprobe");
                Require(RowsAre(filtered) && vm.FileContentSearchStatus == "" && ExactSummary(2) &&
                    File.ReadAllText(rootIgnore) == rootRule && File.ReadAllText(outside) == peerRule &&
                    new[] { other, excluded, nested, keep }.All(file => File.ReadAllText(file) == source) &&
                    store.GetThread(thread.ThreadId)!.Turns.Count == 0 && store.ReadComposerQueue().Count == 0,
                    "exact fresh root filter and all authorized source bytes, outside witness, conversation and queue are unchanged");
                Console.WriteLine("Rejected .ignore native accepted: exact mounted refused-rule warning, unrelated scan unaffected, legacy records/status unchanged and extended status bit only.");

                bool IgnoreWarning() => vm.FileContentSearchStatus is "无法完整应用 .ignore 规则，未应用这些规则。" or
                    "The .ignore rules could not be fully applied and were not used.";
                bool ExactSummary(int count) => vm.FileContentSearchSummary == $"结果：{count} 条 · 已显示文件：{count} 个" ||
                    vm.FileContentSearchSummary == $"Results: {count} · Files shown: {count}";
                bool RowsAre(string[] paths)
                {
                    // Check both the admitted list and actual mounted row owners.
                    var rows = vm.FileContentSearchResults;
                    return rows.Select(row => row.RelativePath).SequenceEqual(paths) &&
                        rows.All(row => row.LineNumber == 1 && row.Ranges.Count == 1 &&
                            row.Ranges[0].Start == 0 && row.Ranges[0].End == 9) &&
                        inspector.GetVisualDescendants().OfType<Button>()
                            .Where(button => button.IsEffectivelyVisible && button.Name == "FilesContentSearchResult")
                            .Select(button => button.DataContext).OfType<ProjectContentMatch>()
                            .Select(row => row.RelativePath).SequenceEqual(paths);
                }
                T? Visible<T>(string name) where T : Control => inspector.GetVisualDescendants().OfType<T>()
                    .SingleOrDefault(control => control.IsEffectivelyVisible && control.Name == name);
                void Search(string query)
                {
                    Press(input);
                    Require(input.IsFocused, "physical Contents query focus");
                    input.SelectAll();
                    window.KeyTextInput(query);
                    WaitFor(() => input.Text == query && vm.FileContentSearchQuery == query &&
                        work.GetValue(vm) is null, "the exact physical query settles");
                    // Controls can bind on the next dispatcher layout turn.
                    Pump(100);
                }
                void Press(Control control)
                {
                    control.BringIntoView();
                    WaitFor(() => control.IsEffectivelyEnabled && control.Bounds.Width > 0 && control.Bounds.Height > 0 &&
                        window.InputHitTest(Center(control, window)) is Visual hit &&
                        (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit)), "actual physical Files control");
                    var at = Center(control, window);
                    window.MouseMove(at);
                    window.MouseDown(at, MouseButton.Left);
                    window.MouseUp(at, MouseButton.Left);
                    Pump(90);
                }

                void ScanPair(uint extendedStatus, bool rootRejected = false)
                {
                    var legacy = Task.Run(() => ReadScanAsync("--scan")).GetAwaiter().GetResult();
                    var extended = Task.Run(() => ReadScanAsync("--scan-with-ignore-observation")).GetAwaiter().GetResult();
                    Require(legacy.Status == 0 && extended.Status == extendedStatus &&
                        legacy.Records.SequenceEqual(extended.Records) &&
                        (rootRejected
                            ? !legacy.Records.Any(record => record.StartsWith(".ignore:", StringComparison.Ordinal))
                            : legacy.Records.Contains(".ignore:" + Convert.ToHexString(Encoding.UTF8.GetBytes(rootRule)))) &&
                        !legacy.Records.Any(record => record.StartsWith("sub/.ignore:", StringComparison.Ordinal) ||
                            record.StartsWith("sub/ordinary-", StringComparison.Ordinal)),
                        "same real native fixture returns identical legacy/extended source records, old complete status and only precise extended flag");
                }

                async Task<(uint Status, string[] Records)> ReadScanAsync(string mode)
                {
                    var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "libercode-workspace-search"))
                    { UseShellExecute = false, RedirectStandardOutput = true };
                    start.ArgumentList.Add(mode);
                    start.ArgumentList.Add(root);
                    using var process = Process.Start(start) ?? throw new InvalidOperationException("Missing native scan helper.");
                    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    try
                    {
                        using var sourceStream = new MemoryStream();
                        var buffer = new byte[4096];
                        while (true)
                        {
                            var got = await process.StandardOutput.BaseStream.ReadAsync(buffer.AsMemory(), deadline.Token);
                            if (got == 0) break;
                            Require(sourceStream.Length + got <= 64 * 1024, "small synthetic native scan remains bounded");
                            sourceStream.Write(buffer, 0, got);
                        }
                        await process.WaitForExitAsync(deadline.Token);
                        Require(process.ExitCode == 0, "compiled helper completes exact local fixture scan");
                        var bytes = sourceStream.ToArray();
                        var records = new List<string>();
                        for (var offset = 0; offset <= bytes.Length - 8;)
                        {
                            var pathLength = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset, 4));
                            var bodyLength = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + 4, 4));
                            offset += 8;
                            if (pathLength == 0)
                            {
                                Require(offset == bytes.Length, "exact terminal status ends the native byte stream");
                                return (bodyLength, records.Order(StringComparer.Ordinal).ToArray());
                            }
                            Require(pathLength <= 4095 && bodyLength <= 65536 && pathLength + bodyLength <= bytes.Length - offset,
                                "valid bounded native record geometry");
                            var name = new UTF8Encoding(false, true).GetString(bytes, offset, (int)pathLength);
                            offset += (int)pathLength;
                            records.Add(name + ":" + Convert.ToHexString(bytes.AsSpan(offset, (int)bodyLength)));
                            offset += (int)bodyLength;
                        }
                        throw new InvalidOperationException("Missing native terminal status.");
                    }
                    finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }

            static void RunTool(string executable, params string[] arguments)
            {
                var start = new ProcessStartInfo(executable);
                foreach (var argument in arguments) start.ArgumentList.Add(argument);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var result = Task.Run(() => ProjectMachine.RunProcessAsync(start, null, timeout.Token)).GetAwaiter().GetResult();
                Require(result.ExitCode == 0, "exact Linux synthetic fixture entry created");
            }
        }
        finally { fixture.Delete(recursive: true); }
    }
}
