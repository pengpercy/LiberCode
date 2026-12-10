using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeComposerFooterLayout()
    {
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("footer-fixture", "Fixture", "Footer layout", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = thread };
        var composer = new Composer { DataContext = workspace };
        var window = new Window { Width = 368, Height = 430, Content = composer };
        window.Show();
        try
        {
            Pump(180);
            var toolbar = composer.FindControl<Grid>("ComposerToolbar")!;
            var model = composer.FindControl<Button>("ModelPickerButton")!;
            var attach = toolbar.Children.OfType<Button>().Single(button => Grid.GetColumn(button) == 0);
            var screenshot = composer.FindControl<Button>("ComposerScreenshotButton")!;
            var voice = composer.FindControl<Button>("ComposerVoiceButton")!;
            var send = composer.FindControl<Button>("PrimarySendButton")!;
            var controls = new[] { attach, screenshot, model, voice, send };
            var label = model.GetVisualDescendants().OfType<TextBlock>()
                .Single(text => text.Classes.Contains("modelTriggerLabel"));

            foreach (var hostWidth in new[] { 368d, 288d, 248d })
            {
                window.Width = hostWidth;
                Pump(120);
                Require(Math.Abs(composer.Bounds.Width - hostWidth) < 2,
                    $"native headless host takes fixture size {hostWidth}; got {composer.Bounds.Width}");
                var settled = new Dictionary<int, Rect[]>();
                var reachedToolbarEdge = false;
                var labelOverrunsTrigger = false;
                for (var i = 0; i < 10; i++)
                {
                    var phase = i % 2;
                    // Isolate the same half-DIP measurement variation without
                    // changing a real model, launching a picker, or sending a turn.
                    label.Width = 140 + phase * 0.5;
                    Pump(60);
                    Require(controls.All(control => control.IsEffectivelyVisible),
                        "the fixed native footer keeps the same active controls");
                    var geometry = controls.Select(control => InToolbar(control)).ToArray();
                    var labelGeometry = InToolbar(label);
                    reachedToolbarEdge |= geometry.Any(rect =>
                        rect.X < -1 || rect.Right > toolbar.Bounds.Width + 1 || rect.Width <= 0);
                    labelOverrunsTrigger |= labelGeometry.X < geometry[2].X - 1 ||
                        labelGeometry.Right > geometry[2].Right + 1;
                    if (i < 2) settled[phase] = geometry;
                    else
                    {
                        var prior = settled[phase];
                        for (var j = 0; j < geometry.Length; j++)
                        {
                            var current = geometry[j];
                            var expected = prior[j];
                            Require(Math.Abs(current.X - expected.X) <= 0.125 &&
                                Math.Abs(current.Y - expected.Y) <= 0.125 &&
                                Math.Abs(current.Width - expected.Width) <= 0.125 &&
                                Math.Abs(current.Height - expected.Height) <= 0.125,
                                $"same width and measurement settle without phase drift ({hostWidth}, {phase}, {j})");
                        }
                    }
                }

                Console.WriteLine($"Native composer footer: host {hostWidth:0} DIP, " +
                    $"control out of bounds or zero-width: {reachedToolbarEdge}, " +
                    $"synthetic label extends beyond model button: {labelOverrunsTrigger}");
            }

            Require(engine.GetThread(thread.ThreadId)!.Turns.Count == 0 && !workspace.IsModelPickerOpen,
                "the fixture only measures controls; it neither opens a picker nor produces a turn");

            Rect InToolbar(Control control) => new(
                control.TranslatePoint(default, toolbar) ?? throw new InvalidOperationException("Unrealized footer control."),
                control.Bounds.Size);
        }
        finally { window.Close(); }
    }
}
