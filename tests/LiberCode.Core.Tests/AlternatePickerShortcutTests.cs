using System.Text;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class AlternatePickerShortcutTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SeparateOwnersResolveToOneActionWithoutStealingTerminalOrImeInput(bool mac)
    {
        const string primary = ModelPickerShortcuts.Toggle;
        const string alternate = ModelPickerShortcuts.AlternateToggle;
        var picker = new ModelPickerShortcuts(mac);
        var first = PickerShortcut.FromKey("F7", PickerShortcutModifiers.None);
        var second = PickerShortcut.FromKey("F8", PickerShortcutModifiers.None);
        Assert.Empty(picker.Display(alternate));
        Assert.True(picker.TrySet(primary, "f7", out _));
        Assert.True(picker.TrySet(alternate, "f8", out _));
        Assert.False(picker.TrySet(primary, "F8", out var error, out var owner));
        Assert.Equal(("conflict", alternate), (error, owner));
        Assert.False(picker.TrySet(alternate, "mod+f", out error));
        Assert.Equal("reserved", error);
        foreach (var chord in new[] { first, second })
        {
            Assert.Equal(primary, picker.Resolve(chord, false, false, false));
            Assert.Equal(primary, picker.Resolve(chord, true, false, false));
            Assert.Null(picker.Resolve(chord, false, true, false));
            Assert.Null(picker.Resolve(chord, true, false, true));
        }
        Assert.True(picker.TrySet(primary, "off", out _));
        Assert.Null(picker.Resolve(first, true, false, false));
        Assert.Equal(primary, picker.Resolve(second, false, false, false));
        var issues = picker.Restore(new Dictionary<string, string> { [alternate] = "mod+shift+m" });
        Assert.Equal(new PickerShortcutIssue("conflict", primary), issues[alternate]);
        Assert.Empty(picker.Display(alternate));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LocalSlotIsNotImportableButParticipatesInConflictAndReceiptChecks(bool mac)
    {
        var fixture = Directory.CreateTempSubdirectory("lc-alternate-import-");
        const string local = "keybindings:modelPicker.toggle.alternate";
        const string primary = "keybindings:modelPicker.toggle";
        try
        {
            using var db = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "profile.db"));
            db.WriteSetting(local, "f8");
            PickerShortcutImportPreview Preview(string json) => db.PreviewPickerShortcutImport(Encoding.UTF8.GetBytes(json), mac);
            Assert.Equal(13, ModelPickerShortcuts.Defaults.Count);
            Assert.Equal(PickerShortcutImportStatus.UnknownAction,
                Preview("""[{"command":"modelPicker.toggle.alternate","key":"f9"}]""").Status);
            Assert.Equal(PickerShortcutImportStatus.UnsupportedRule,
                Preview("""[{"command":"modelPicker.toggle","key":"f9","when":"!terminalFocus"}]""").Status);
            Assert.Equal(PickerShortcutImportStatus.Conflict,
                Preview("""[{"command":"modelPicker.toggle","key":"f8"}]""").Status);
            const string file = """[{"command":"modelPicker.toggle","key":"f7"}]""";
            var first = Preview(file).Plan!;
            db.WriteSetting(local, "f7");
            Assert.Equal(PickerShortcutImportStatus.BaselineChanged, db.ApplyPickerShortcutImport(first));
            Assert.Null(db.ReadSetting(primary));
            db.WriteSetting(local, "f8");
            var second = Preview(file).Plan!;
            Assert.Equal(PickerShortcutImportStatus.Applied, db.ApplyPickerShortcutImport(second));
            Assert.Equal("f8", db.ReadSetting(local));
            db.WriteSetting(local, "mod+shift+m");
            Assert.Equal(PickerShortcutImportStatus.BaselineChanged, db.UndoPickerShortcutImport(second));
            Assert.Equal("f7", db.ReadSetting(primary));
            Assert.Equal("mod+shift+m", db.ReadSetting(local));
        }
        finally { fixture.Delete(recursive: true); }
    }
}
