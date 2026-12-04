using System.Text;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class PickerShortcutProfileImportTests : IDisposable
{
    private const string One = "keybindings:modelPicker.jump.1";
    private const string Two = "keybindings:modelPicker.jump.2";
    private const string Three = "keybindings:modelPicker.jump.3";
    private const string Toggle = "keybindings:modelPicker.toggle";
    private const string Swap =
        """
        [{"command":"modelPicker.jump.1","key":"mod+2"},{"command":"modelPicker.jump.2","key":"mod+1"}]
        """;
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("libercode-keys-import-");
    private string Database => Path.Combine(_directory.FullName, "fixture.db");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreviewCanSwapBindingsWithoutWritingAndUndoPreservesRawRows(bool isMac)
    {
        using var first = new SqliteOrchestrationEngine(Database);
        using var second = new SqliteOrchestrationEngine(Database);
        first.WriteSetting(One, "");
        first.WriteSetting(Three, "off");
        first.WriteSetting("keybindings:other.action", "ctrl+g");
        first.WriteSetting("project.setting", "untouched");

        var preview = Read(first, Swap, isMac);
        Assert.Equal(PickerShortcutImportStatus.Ready, preview.Status);
        var plan = Assert.IsType<PickerShortcutImportPlan>(preview.Plan);
        Assert.Collection(plan.Changes,
            one => Assert.Equal(new("modelPicker.jump.1", "", "mod+2"), one),
            two => Assert.Equal(new("modelPicker.jump.2", null, "mod+1"), two));
        Assert.Equal("", second.ReadSetting(One));
        Assert.Null(second.ReadSetting(Two));
        Assert.Equal(PickerShortcutImportStatus.InvalidReceipt, second.UndoPickerShortcutImport(plan));

        Assert.Equal(PickerShortcutImportStatus.Applied, first.ApplyPickerShortcutImport(plan));
        Assert.Equal("mod+2", second.ReadSetting(One));
        Assert.Equal("mod+1", second.ReadSetting(Two));
        var shortcuts = new ModelPickerShortcuts(isMac);
        Assert.Empty(shortcuts.Restore(new Dictionary<string, string>
        {
            ["modelPicker.jump.1"] = second.ReadSetting(One)!,
            ["modelPicker.jump.2"] = second.ReadSetting(Two)!,
            ["modelPicker.jump.3"] = second.ReadSetting(Three)!
        }));
        Assert.True(PickerShortcut.TryParse("mod+2", isMac, out var chord));
        Assert.Equal("modelPicker.jump.1", shortcuts.Resolve(chord!.Value, pickerOpen: true, terminalFocus: false, composing: false));
        Assert.Equal("off", second.ReadSetting(Three));
        Assert.Equal("ctrl+g", second.ReadSetting("keybindings:other.action"));
        Assert.Equal("untouched", second.ReadSetting("project.setting"));

        Assert.Equal(PickerShortcutImportStatus.Undone, second.UndoPickerShortcutImport(plan));
        Assert.Equal("", first.ReadSetting(One));
        Assert.Null(first.ReadSetting(Two));
        Assert.Equal("off", first.ReadSetting(Three));
        Assert.Equal(PickerShortcutImportStatus.InvalidReceipt, first.ApplyPickerShortcutImport(plan));
        Assert.Equal(PickerShortcutImportStatus.InvalidReceipt, first.UndoPickerShortcutImport(plan));
    }

    [Theory]
    [InlineData("""{}""", PickerShortcutImportStatus.InvalidJson)]
    [InlineData("""[{"command":""", PickerShortcutImportStatus.InvalidJson)]
    [InlineData("""[{"command":"script.setup.run","key":"mod+shift+j"}]""", PickerShortcutImportStatus.UnknownAction)]
    [InlineData("""[{"command":"modelPicker.jump.9","key":"mod+shift+j","when":"composerFocus"}]""",
        PickerShortcutImportStatus.UnsupportedRule)]
    [InlineData("""[{"command":"modelPicker.jump.1","key":true}]""", PickerShortcutImportStatus.UnsupportedRule)]
    [InlineData("""[{"command":"modelPicker.jump.1","key":"off","key":"mod+1"}]""", PickerShortcutImportStatus.UnsupportedRule)]
    [InlineData("""[{"command":"modelPicker.jump.1","key":"off"},{"command":"modelPicker.jump.1","key":"mod+1"}]""",
        PickerShortcutImportStatus.DuplicateAction)]
    [InlineData("""[{"command":"modelPicker.jump.1","key":"off"},{"command":"modelPicker.jump.2","key":"bad+key"}]""",
        PickerShortcutImportStatus.InvalidBinding)]
    [InlineData("""[{"command":"modelPicker.jump.1","key":"mod+z"}]""", PickerShortcutImportStatus.ReservedBinding)]
    [InlineData("""[{"command":"modelPicker.jump.1","key":"mod+2"}]""", PickerShortcutImportStatus.Conflict)]
    [InlineData("""[{"command":"modelPicker.jump.1","key":" "}]""", PickerShortcutImportStatus.InvalidBinding)]
    [InlineData("""[]""", PickerShortcutImportStatus.NoChanges)]
    public void RejectedOrEmptyProfilesNeverChangeExistingRows(string json, PickerShortcutImportStatus expected)
    {
        using var store = new SqliteOrchestrationEngine(Database);
        store.WriteSetting(Three, "off");
        store.WriteSetting(Toggle, "f8");
        var result = Read(store, json);
        Assert.Equal(expected, result.Status);
        Assert.Null(result.Plan);
        Assert.Null(store.ReadSetting(One));
        Assert.Null(store.ReadSetting(Two));
        Assert.Equal("off", store.ReadSetting(Three));
        Assert.Equal("f8", store.ReadSetting(Toggle));
    }

    [Fact]
    public async Task BoundedReaderStopsAfterTheFirstExcessByteAndLeavesStreamWithCaller()
    {
        using var store = new SqliteOrchestrationEngine(Database);
        using var stream = new MemoryStream(new byte[PickerShortcutProfileImport.MaxBytes * 3]);
        var result = await store.PreviewPickerShortcutImportAsync(stream, isMac: false);
        Assert.Equal(PickerShortcutImportStatus.TooLarge, result.Status);
        Assert.Null(result.Plan);
        Assert.Equal(PickerShortcutProfileImport.MaxBytes + 1L, stream.Position);
        Assert.True(stream.CanRead);
        byte[] badUtf8 = [(byte)'[', (byte)'"', 0xff, (byte)'"', (byte)']'];
        Assert.Equal(PickerShortcutImportStatus.InvalidJson, store.PreviewPickerShortcutImport(badUtf8, false).Status);
        Assert.Null(store.ReadSetting(One));
    }

    [Fact]
    public void ConflictWithUnmentionedCustomKeyReportsTheExistingCommand()
    {
        using var store = new SqliteOrchestrationEngine(Database);
        store.WriteSetting(Three, "f8");
        var conflict = Read(store, """[{"command":"modelPicker.jump.2","key":"F8"}]""");
        Assert.Equal(PickerShortcutImportStatus.Conflict, conflict.Status);
        Assert.NotNull(conflict.Command);
        Assert.NotNull(conflict.ConflictingCommand);
        Assert.Equal("f8", store.ReadSetting(Three));
        Assert.Null(store.ReadSetting(Two));
    }

    [Fact]
    public void ApplyOrUndoWithChangedBaselineWillNotClobberAnotherWindow()
    {
        using var editor = new SqliteOrchestrationEngine(Database);
        using var parallel = new SqliteOrchestrationEngine(Database);
        var stale = Assert.IsType<PickerShortcutImportPlan>(Read(editor, Swap).Plan);
        parallel.WriteSetting(Three, "off"); // Even an untouched picker row is part of the validated baseline.
        Assert.Equal(PickerShortcutImportStatus.BaselineChanged, editor.ApplyPickerShortcutImport(stale));
        Assert.Null(parallel.ReadSetting(One));
        Assert.Equal("off", parallel.ReadSetting(Three));
        Assert.Equal(PickerShortcutImportStatus.InvalidReceipt, editor.ApplyPickerShortcutImport(stale));

        var confirmed = Assert.IsType<PickerShortcutImportPlan>(Read(editor, Swap).Plan);
        Assert.Equal(PickerShortcutImportStatus.Applied, editor.ApplyPickerShortcutImport(confirmed));
        parallel.WriteSetting(One, "f7");
        Assert.Equal(PickerShortcutImportStatus.BaselineChanged, editor.UndoPickerShortcutImport(confirmed));
        Assert.Equal("f7", parallel.ReadSetting(One));
        Assert.Equal("mod+1", parallel.ReadSetting(Two));
        Assert.Equal("off", parallel.ReadSetting(Three));
    }

    [Fact]
    public void ReceiptIsBoundToItsDatabaseAndCanRepairThenUndoLegacyInvalidText()
    {
        using var first = new SqliteOrchestrationEngine(Database);
        using var foreign = new SqliteOrchestrationEngine(Path.Combine(_directory.FullName, "other.db"));
        first.WriteSetting(One, " legacy-invalid ");
        var plan = Assert.IsType<PickerShortcutImportPlan>(
            Read(first, "\uFEFF" + """[{"command":"modelPicker.jump.1","key":"off"}]""").Plan);
        Assert.Equal(PickerShortcutImportStatus.InvalidReceipt, foreign.ApplyPickerShortcutImport(plan));
        Assert.Null(foreign.ReadSetting(One));
        Assert.Equal(PickerShortcutImportStatus.Applied, first.ApplyPickerShortcutImport(plan));
        Assert.Equal("off", first.ReadSetting(One));
        Assert.Equal(PickerShortcutImportStatus.InvalidReceipt, foreign.UndoPickerShortcutImport(plan));
        Assert.Equal(PickerShortcutImportStatus.Undone, first.UndoPickerShortcutImport(plan));
        Assert.Equal(" legacy-invalid ", first.ReadSetting(One));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailureWritingSecondKeyRollsBackTheEntireTransaction(bool undo)
    {
        using var store = new SqliteOrchestrationEngine(Database);
        var plan = Assert.IsType<PickerShortcutImportPlan>(Read(store, Swap).Plan);
        if (undo) Assert.Equal(PickerShortcutImportStatus.Applied, store.ApplyPickerShortcutImport(plan));
        using (var connection = new SqliteConnection($"Data Source={Database}"))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = $$"""
                CREATE TRIGGER block_second BEFORE {{(undo ? "DELETE" : "INSERT")}} ON app_settings
                WHEN {{(undo ? "OLD" : "NEW")}}.key = '{{Two}}'
                BEGIN SELECT RAISE(ABORT, 'synthetic storage fault'); END;
                """;
            cmd.ExecuteNonQuery();
        }

        var status = undo ? store.UndoPickerShortcutImport(plan) : store.ApplyPickerShortcutImport(plan);
        Assert.Equal(PickerShortcutImportStatus.StorageUnavailable, status);
        Assert.Equal(undo ? "mod+2" : null, store.ReadSetting(One));
        Assert.Equal(undo ? "mod+1" : null, store.ReadSetting(Two));
    }

    private static PickerShortcutImportPreview Read(SqliteOrchestrationEngine store, string json, bool isMac = false) =>
        store.PreviewPickerShortcutImport(Encoding.UTF8.GetBytes(json), isMac);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        _directory.Delete(recursive: true);
    }
}
