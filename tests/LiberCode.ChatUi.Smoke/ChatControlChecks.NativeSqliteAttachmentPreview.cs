using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeSqliteAttachmentPreview()
    {
        var temp = Directory.CreateTempSubdirectory("libercode-native-sqlite-attachment-");
        try
        {
            var dbFile = Path.Combine(temp.FullName, "fixture.db");
            var raw = Path.Combine(temp.FullName, "source.sqlite");
            using (var sqlite = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = raw, Pooling = false }.ToString()))
            {
                sqlite.Open();
                using var setup = sqlite.CreateCommand();
                setup.CommandText = """
                    CREATE TABLE sqliteData (
                        price INTEGER, quantity INTEGER,
                        total INTEGER GENERATED ALWAYS AS (price*quantity) STORED,
                        doubled INTEGER GENERATED ALWAYS AS (price*2) VIRTUAL);
                    INSERT INTO sqliteData(price,quantity) VALUES (7,3);
                    CREATE TABLE zzInventory(stock INTEGER);
                    INSERT INTO zzInventory VALUES (42);
                    CREATE VIEW hidden_view AS SELECT stock FROM zzInventory;
                    """;
                setup.ExecuteNonQuery();
            }

            var bytes = File.ReadAllBytes(raw);
            var root = temp.CreateSubdirectory("attachments");
            var owned = root.CreateSubdirectory(Convert.ToHexString(SHA256.HashData(bytes)));
            var path = Path.Combine(owned.FullName, "orders.sqlite");
            File.WriteAllBytes(path, bytes);
            using var db = new SqliteOrchestrationEngine(dbFile);
            var thread = db.CreateThread("sqlite-fixture", "Fixture", "Preview actual attachments", Selection);
            db.AppendTurn(thread.ThreadId, "Please see the attachment", "Attached.", Selection,
                attachments: [new MessageAttachment("orders.sqlite", "application/x-sqlite", path)]);
            var stored = db.GetThread(thread.ThreadId)!;
            var vm = new MainWindowViewModel(db, staticPreview: true) { ActiveThread = stored };
            vm.ActiveTurns[0] = new ChatTurnViewModel(stored.Turns.Single(), root.FullName);
            var timeline = new MessagesTimeline { DataContext = vm };
            var owner = new Window { Content = timeline, Width = 920, Height = 690 };
            try
            {
                owner.Show();
                Pump(230);
                var chip = timeline.GetVisualDescendants().OfType<Button>().Single(item =>
                    item.IsEffectivelyVisible && item.Classes.Contains("sentAttachment") &&
                    item.DataContext is SentAttachmentViewModel { Name: "orders.sqlite" });
                Require(chip.Classes.Contains("sqliteAttachmentPreview"),
                    "the actual sent SQLite attachment offers an owned native preview");
                Click(owner, chip, settleMs: 0);
                Await(() => owner.OwnedWindows.Any(window => window.IsVisible && window.Name == "SqliteAttachmentPreview"),
                    "opening the actual message attachment mounts the native SQLite preview");
                var preview = owner.OwnedWindows.Single(window => window.IsVisible && window.Name == "SqliteAttachmentPreview");
                var picker = preview.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "SqliteTablePicker");
                var popup = (Flyout)picker.Flyout!;
                var list = (StackPanel)((ScrollViewer)popup.Content!).Content!;
                var grid = preview.GetVisualDescendants().OfType<Grid>().Single(item => item.Name == "SqlitePreviewGrid");
                Require(VisibleCells("sqliteHeader").SequenceEqual(["price", "quantity", "total", "doubled"]) &&
                    VisibleCells("sqliteValue").SequenceEqual(["7", "3", "21", "14"]),
                    "the real attached database displays source, stored generated and virtual generated columns with exact values");

                Require(picker.Focus(), "the native table selector can receive keyboard focus");
                Press(preview, Key.Enter, PhysicalKey.Enter);
                Await(() => popup.IsOpen && list.Children.OfType<Button>().First().IsFocused, "Enter opens actual Table options with initial focus");
                var options = list.Children.OfType<Button>().ToArray();
                Require(options.Length == 2 && options[1].IsEffectivelyVisible && Equals(options[1].Content, "zzInventory (1 row)"),
                    "the native options show the second real table and its bounded count, not the view");
                Press(PopupHost(), Key.Down, PhysicalKey.ArrowDown);
                Require(options[1].IsFocused, "Down focuses the second actual table option");
                Press(PopupHost(), Key.Enter, PhysicalKey.Enter);
                Await(() => !popup.IsOpen && picker.IsFocused && VisibleCells("sqliteValue").SequenceEqual(["42"]),
                    "Enter selects the new table and restores focus to its picker");
                Require(VisibleCells("sqliteHeader").SequenceEqual(["stock"]), "the updated preview has only inventory columns");
                Press(preview, Key.Enter, PhysicalKey.Enter);
                Await(() => popup.IsOpen && options[1].IsFocused, "the focused picker can reopen the selected table menu");
                Press(PopupHost(), Key.Escape, PhysicalKey.Escape);
                Await(() => !popup.IsOpen && picker.IsFocused, "Escape closes only the popup and restores picker focus");
                Require(preview.IsVisible && VisibleCells("sqliteValue").SequenceEqual(["42"]) &&
                    File.ReadAllBytes(path).SequenceEqual(bytes) && Directory.EnumerateFileSystemEntries(owned.FullName).SequenceEqual([path]),
                    "preview never edits the original bytes, creates sidecars there, or dismisses the attachment window");

                var other = db.CreateThread("sqlite-fixture", "Fixture", "Other thread", Selection);
                vm.ActiveThread = other;
                Await(() => !preview.IsVisible && !owner.OwnedWindows.Any(window =>
                    window.IsVisible && window.Name == "SqliteAttachmentPreview"),
                    "switching the active conversation closes the previous owner's database preview");

                string[] VisibleCells(string @class) => grid.Children.OfType<TextBlock>()
                    .Where(child => child.IsEffectivelyVisible && child.Classes.Contains(@class)).Select(child => child.Text ?? "").ToArray();
                TopLevel PopupHost() => TopLevel.GetTopLevel((Control)popup.Content!) ?? preview;
            }
            finally
            {
                foreach (var child in owner.OwnedWindows.ToArray()) child.Close();
                owner.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.NonPublic)!.Invoke(vm, null);
            }
        }
        finally { temp.Delete(recursive: true); }

        static void Press(TopLevel root, Key key, PhysicalKey code)
        {
            root.KeyPress(key, RawInputModifiers.None, code, null);
            root.KeyRelease(key, RawInputModifiers.None, code, null);
            Pump(105);
        }
        static void Await(Func<bool> condition, string message)
        {
            for (var i = 0; i < 220 && !condition(); i++) Pump(20);
            Require(condition(), message);
        }
    }
}
