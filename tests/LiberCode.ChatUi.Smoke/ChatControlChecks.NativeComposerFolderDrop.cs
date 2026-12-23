using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen folderDrop.test.ts:98 local full-access / approval branches only.
    internal static void NativeComposerFolderDrop()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-composer-folder-drop-fixture";
        const string prefix = "prefix ", selected = "[replace]", suffix = "suffix";
        const string initial = prefix + selected + suffix;
        const string otherBody = "Independent approval draft";
        var fixture = Directory.CreateTempSubdirectory("libercode-native-composer-folder-drop-");
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "draft.db"));
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            var root = fixture.CreateSubdirectory("repo");
            var folder = root.CreateSubdirectory("Selected folder (notes)");
            var child = folder.CreateSubdirectory("nested");
            var sentinel = Path.Combine(child.FullName, "sentinel.txt");
            var sentinelBytes = "ordinary folder contents not attached"u8.ToArray();
            File.WriteAllBytes(sentinel, sentinelBytes);
            var ordinary = Path.Combine(root.FullName, "ordinary.txt");
            var ordinaryBytes = "ordinary explicitly selected file"u8.ToArray();
            File.WriteAllBytes(ordinary, ordinaryBytes);
            var selection = new ModelSelection("fixture-folder-local-codex", ProviderDriverKind.Codex, "fixture-model", "");
            var provider = new ProviderInstanceInfo(selection.InstanceId, selection.Driver, "Inert local folder fixture", "", true, true,
                [new(selection.ModelId, "Fixture model", selection.Driver, [], "")], null);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("project.location:" + project, root.FullName);
            store.WriteSetting("providers.configured", JsonSerializer.Serialize(new List<ProviderInstanceInfo> { provider },
                LiberCodeJsonContext.Default.ListProviderInstanceInfo));
            var owner = store.CreateThread(project, "Fixture", "Full access", selection, RuntimeMode.FullAccess);
            var other = store.CreateThread(project, "Fixture", "Approval", selection, RuntimeMode.ApprovalRequired);
            store.WriteComposerDraft(owner.ThreadId, initial);
            store.WriteComposerDraft(other.ThreadId, otherBody);
            Require(Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
                Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1", "fixture has background updates disabled");
            var vm = workspace = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            typeof(SettingsViewModel).GetMethod("SyncProviders", hidden)!.Invoke(vm.Settings, [new SettingsProvider[] { new(provider) }]);
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { provider });
            var driver = new NoFollowUpLaunchDriver(selection.Driver);
            var router = (ProviderRouter)typeof(MainWindowViewModel).GetField("_providerRouter", hidden)!.GetValue(vm)!;
            var drivers = (Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter)
                .GetField("_drivers", hidden)!.GetValue(router)!;
            drivers[selection.Driver] = driver;
            vm.ActiveThread = null;
            vm.ActiveThread = vm.Threads.Single(t => t.ThreadId == other.ThreadId);
            var composer = new Composer { DataContext = vm };
            window = new Window { Width = 980, Height = 720, Content = composer };
            window.Show(); window.Activate(); Pump(180);
            var editor = composer.FindControl<TextBox>("MessageInput")!;
            var card = composer.FindControl<Border>("InputCard")!;
            Require(!vm.IsFullAccessMode && vm.ActiveThread?.ThreadId == other.ThreadId && editor.Text == otherBody &&
                editor.Focus() && card.IsEffectivelyVisible, "actual approval composer and exact draft own the selected editor");
            Select(0, 4);
            var deniedSelection = (editor.CaretIndex, editor.SelectionStart, editor.SelectionEnd);
            DropFolder();
            Require(editor.Text == otherBody && vm.ComposerText == otherBody && vm.Attachments.Count == 0 &&
                deniedSelection == (editor.CaretIndex, editor.SelectionStart, editor.SelectionEnd) &&
                store.ReadFullComposerDraftState(other.ThreadId)?.Body == otherBody,
                "approval-only owner does not insert the folder, alter its selection or add an attachment");
            vm.SelectThreadCommand.Execute(vm.Threads.Single(t => t.ThreadId == owner.ThreadId));
            WaitFor(() => vm.ActiveThread?.ThreadId == owner.ThreadId && editor.Text == initial && vm.IsFullAccessMode,
                "actual ordinary local Full Access composer restores its exact draft");
            Require(vm.SelectedProvider?.InstanceId == selection.InstanceId && vm.SelectedProvider.Configuration is null &&
                vm.Projects.Any(p => p.Id == project && !p.IsRemote && !p.IsArchived && p.Location == root.FullName) && editor.Focus(),
                "the actual selected provider is the ordinary local Codex fixture and project matches the folder");
            var realFile = window.StorageProvider.TryGetFileFromPathAsync(new Uri(ordinary)).GetAwaiter().GetResult()
                ?? throw new InvalidOperationException("could not capture ordinary selected file");
            Require(realFile.TryGetLocalPath() == ordinary, "ordinary native storage file is the exact explicit selection");
            DispatchTransfer(realFile);
            WaitFor(() => vm.Attachments.Count == 1, "ordinary file transfer still creates its original native attachment");
            var before = vm.Attachments.Single();
            Require(before.Name == "ordinary.txt" && editor.Text == initial && vm.ComposerText == initial && editor.IsFocused,
                "ordinary file attachment positive control leaves selected draft body unchanged");
            Select(prefix.Length, prefix.Length + selected.Length);
            var beforeSelection = (editor.CaretIndex, editor.SelectionStart, editor.SelectionEnd);
            DropFolder();
            var unchanged = editor.Text == initial && vm.ComposerText == initial &&
                beforeSelection == (editor.CaretIndex, editor.SelectionStart, editor.SelectionEnd);
            Require(vm.Attachments.Count == 1 && ReferenceEquals(vm.Attachments.Single(), before) && Immutable(),
                "folder transfer never attaches nested file bytes, changes original ordinary attachment, peer draft or send state");
            Console.WriteLine("native composer folder preflight: real authorized local storage folder, approval refusal and ordinary storage-file attachment positive control, exact selection and no provider");
            if (unchanged) Console.WriteLine("native composer folder old outcome: routed ordinary local storage folder silently leaves the selected draft unchanged");
            var destination = Uri.EscapeDataString(folder.FullName).Replace("%2F", "/", StringComparison.Ordinal).Replace("%3A", ":", StringComparison.Ordinal);
            var insertion = $"[{folder.Name}]({destination}) ";
            var expected = prefix + insertion + suffix;
            Require(editor.Text == expected && vm.ComposerText == expected,
                "native composer folder red: an explicit ordinary local directory drop must replace the owned selection with its exact escaped path");
            Require(editor.CaretIndex == prefix.Length + insertion.Length && editor.SelectionStart == editor.CaretIndex &&
                editor.SelectionEnd == editor.CaretIndex && editor.IsFocused, "the folder edit places the physical editor caret before its unchanged suffix");
            var modifier = Avalonia.Input.RawInputModifiers.Control;
            window.KeyPress(Key.Z, modifier, PhysicalKey.Z, null); window.KeyRelease(Key.Z, modifier, PhysicalKey.Z, null); Pump(100);
            Require(editor.Text == initial && vm.ComposerText == initial && vm.Attachments.Count == 1 &&
                ReferenceEquals(vm.Attachments.Single(), before) && Immutable(), "one native undo restores the original draft and leaves the ordinary attachment intact");
            Console.WriteLine("native composer folder accepted: exact local path at owned selection, one native undo, ordinary attachment and approval denial preserved, no provider");

            bool Immutable() => File.ReadAllBytes(sentinel).SequenceEqual(sentinelBytes) &&
                File.ReadAllBytes(ordinary).SequenceEqual(ordinaryBytes) && store.ReadFullComposerDraftState(other.ThreadId)?.Body == otherBody &&
                store.ReadComposerQueue().Count == 0 && store.ListThreads().All(t => t.Turns.Count == 0) && driver.Calls == 0;

            void Select(int start, int end)
            {
                editor.CaretIndex = end; editor.SelectionStart = start; editor.SelectionEnd = end;
                Require(editor.SelectionStart == start && editor.SelectionEnd == end && editor.IsFocused, "the actual native editor owns the selection");
            }

            void DropFolder()
            {
                var item = window.StorageProvider.TryGetFolderFromPathAsync(new Uri(folder.FullName)).GetAwaiter().GetResult()
                    ?? throw new InvalidOperationException("could not capture real native folder");
                Require(item.TryGetLocalPath() == folder.FullName && item.Path.IsFile && item is IStorageFolder,
                    "the actual native transfer advertises the exact folder, not a file or text substitute");
                DispatchTransfer(item);
            }

            void DispatchTransfer(IStorageItem item)
            {
                var transfer = new DataTransfer(); transfer.Add(DataTransferItem.CreateFile(item));
                var over = Dispatch(DragDrop.DragOverEvent); var drop = Dispatch(DragDrop.DropEvent);
                Require(over.Handled && over.DragEffects == DragDropEffects.Copy && drop.Handled,
                    "the real storage transfer reaches the mounted input card drag routes");
                WaitFor(() => !vm.IsAttachmentImporting, "native storage drop import has settled"); Pump(100);
                DragEventArgs Dispatch(RoutedEvent<DragEventArgs> routed)
                {
                    var factory = typeof(DragEventArgs).GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                        .Single(c => c.GetParameters().Any(p => p.ParameterType == typeof(IDataTransfer)));
                    var parameters = factory.GetParameters().Select<ParameterInfo, object>(p => p.ParameterType switch
                    {
                        var t when t.IsInstanceOfType(routed) => routed,
                        var t when t.IsInstanceOfType(transfer) => transfer,
                        var t when t == typeof(Point) => new Point(100, 50),
                        var t when t == typeof(KeyModifiers) => KeyModifiers.None,
                        var t when t == typeof(DragDropEffects) => DragDropEffects.Copy,
                        var t when t.IsInstanceOfType(card) => card,
                        _ => throw new InvalidOperationException("Unexpected Avalonia drag event signature.")
                    }).ToArray();
                    var delivery = (DragEventArgs)factory.Invoke(parameters); delivery.DragEffects = DragDropEffects.Copy;
                    card.RaiseEvent(delivery); return delivery;
                }
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, []);
            fixture.Delete(recursive: true);
        }
    }
}
