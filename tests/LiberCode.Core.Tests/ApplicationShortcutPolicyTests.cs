using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ApplicationShortcutPolicyTests
{
    [Theory]
    [InlineData(false, "Ctrl+Shift+R")]
    [InlineData(true, "Meta+Shift+R")]
    public void ModIsExpandedForTheApplicationPlatformWithoutChangingOtherModifiers(bool isMac, string expected)
    {
        Assert.Equal(expected, ApplicationShortcutPolicy.ExpandProjectModifierAlias("mOd+Shift+R", isMac));
        Assert.Equal("Alt+Ctrl+R", ApplicationShortcutPolicy.ExpandProjectModifierAlias("Alt+Ctrl+R", isMac));
        Assert.Equal("Ctrl++", ApplicationShortcutPolicy.ExpandProjectModifierAlias("Ctrl++", isMac));
    }

    [Theory]
    [InlineData(false, "mod+k")]
    [InlineData(true, "mod+f")]
    [InlineData(true, "mod+shift+a")]
    [InlineData(false, "mod+z")]
    [InlineData(true, "mod+s")]
    [InlineData(true, "mod+oemcomma")]
    [InlineData(false, "mod+enter")]
    public void ProjectShortcutsNeverClaimWorkspaceOrNativeTextChords(bool isMac, string configured)
    {
        var chord = Parse(configured, isMac)!.Value;
        var fixture = Action("fixture", configured);
        Assert.True(ApplicationShortcutPolicy.IsReserved(chord, isMac, usedByApplicationPicker: false));
        Assert.Null(Resolve([fixture], chord, isMac));
    }

    [Fact]
    public void FocusAndCompositionWinWithoutDisablingTheSavedApplicationAction()
    {
        const string configured = "ctrl+shift+r";
        var chord = Parse(configured, false)!.Value;
        var fixture = Action("fixture", configured);
        Assert.Null(Resolve([fixture], chord, terminalFocused: true));
        Assert.Null(Resolve([fixture], chord, composingText: true));
        Assert.Equal(fixture, Resolve([fixture], chord));

        foreach (var key in new[] { "ImeProcessed", "DeadCharProcessed", "None" })
        {
            var systemChord = PickerShortcut.FromKey(key, PickerShortcutModifiers.Control);
            Assert.False(ApplicationShortcutPolicy.IsProjectGesture(systemChord));
            Assert.Null(Resolve([fixture], systemChord));
        }
    }

    [Fact]
    public void ApplicationPickerClaimBlocksOnlyTheSameEffectiveChordInTheSameContext()
    {
        const string configured = "ctrl+shift+r";
        var chord = Parse(configured, false)!.Value;
        var fixture = Action("fixture", configured);
        var picker = new ModelPickerShortcuts(false);
        Assert.True(picker.TrySet(ModelPickerShortcuts.Toggle, configured, out _));
        Assert.Null(Resolve([fixture], chord, pickerClaim: PickerClaim()));
        Assert.True(picker.TrySet(ModelPickerShortcuts.Toggle, "off", out _));
        Assert.Equal(fixture, Resolve([fixture], chord, pickerClaim: PickerClaim()));
        Assert.True(picker.TrySet(ModelPickerShortcuts.Jump(0), configured, out _));
        Assert.Equal(fixture, Resolve([fixture], chord, pickerClaim: PickerClaim())); // Picker closed.
        Assert.Equal(ModelPickerShortcuts.Jump(0), picker.Resolve(chord, pickerOpen: true, terminalFocus: false, composing: false));

        bool PickerClaim() => picker.Resolve(chord, pickerOpen: false, terminalFocus: false, composing: false) is not null;
    }

    [Fact]
    public void ReopeningSqliteDoesNotRewriteAmbiguousEquivalentChordsOrExecuteEitherRow()
    {
        var fixture = Directory.CreateTempSubdirectory("lc-application-shortcuts-");
        try
        {
            var db = Path.Combine(fixture.FullName, "store.db");
            var duplicate = new ProjectConfiguration
            {
                Actions = [Action("first", "Mod+Shift+R"), Action("second", "Control+Shift+r"), Action("valid", "Ctrl+Shift+U")]
            };
            var separate = new ProjectConfiguration { Actions = [Action("project", "Ctrl+Shift+R")], OverridesActions = true };
            var key = ProjectConfiguration.SettingKey("fixture");
            using (var writer = new SqliteOrchestrationEngine(db))
            {
                writer.WriteSetting(ProjectConfiguration.GlobalActionsKey, duplicate.Serialize());
                writer.WriteSetting(key, separate.Serialize());
            }

            using var reader = new SqliteOrchestrationEngine(db);
            var originalRows = reader.ReadSetting(ProjectConfiguration.GlobalActionsKey);
            var actions = ProjectConfiguration.Read(originalRows).Actions;
            var contested = Parse("Ctrl+Shift+R", false)!.Value;
            Assert.Null(Resolve(actions, contested));
            Assert.Null(Resolve(actions.Reverse(), contested));
            Assert.Equal("valid", Resolve(actions, Parse("Ctrl+Shift+U", false)!.Value)?.Id);
            Assert.Equal("project", Resolve(ProjectConfiguration.Read(reader.ReadSetting(key)).Actions, contested)?.Id);
            Assert.Equal(originalRows, reader.ReadSetting(ProjectConfiguration.GlobalActionsKey));
            Assert.Equal(new[] { "Mod+Shift+R", "Control+Shift+r", "Ctrl+Shift+U" }, actions.Select(action => action.Shortcut));
        }
        finally { fixture.Delete(recursive: true); }
    }

    private static ProjectAction Action(string id, string shortcut) => new(id, id, "unused fixture", Shortcut: shortcut);

    private static PickerShortcut? Parse(string gesture, bool isMac) =>
        PickerShortcut.TryParse(ApplicationShortcutPolicy.ExpandProjectModifierAlias(gesture, isMac), isMac, out var chord) ? chord : null;

    private static ProjectAction? Resolve(IEnumerable<ProjectAction> actions, PickerShortcut chord, bool isMac = false,
        bool pickerClaim = false, bool terminalFocused = false, bool composingText = false) =>
        ApplicationShortcutPolicy.ResolveProjectAction(actions, chord, input => Parse(input, isMac),
            isMac, pickerClaim, terminalFocused, composingText);
}
