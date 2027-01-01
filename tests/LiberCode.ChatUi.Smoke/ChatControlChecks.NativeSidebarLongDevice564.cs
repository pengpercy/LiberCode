using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen Sidebar.browser.test.tsx:564 (wide environment on bottom line).
    // Native layout-specific geometry, not the browser configurable row matrix.
    // Display literals only: no environment/device connection, lookup, provider
    // detection or execution. All thread records are isolated static fixtures.
    internal static void NativeSidebarLongDevice564()
    {
        const string longProject = "a-project-name-long-enough-to-crowd-any-line-it-is-placed-on";
        const string longTitle = "A thread title long enough that it can never fit on one sidebar line at all";
        const string longDevice = "Studio Mac mini in the back office";
        const string shortDevice = "This Mac";
        var drivers = new[] { ProviderDriverKind.Codex, ProviderDriverKind.Claude, ProviderDriverKind.OpenCode };
        var seed = new InMemoryOrchestrationEngine();
        var target = seed.CreateThread("layout-564-long", longProject, longTitle, Selection) with
        { DeviceLabel = longDevice, ParticipatingDrivers = drivers };
        var shortControl = seed.CreateThread("layout-564-short", "web", "Thread plain", Selection) with
        { DeviceLabel = shortDevice, ParticipatingDrivers = drivers };
        var noLogos = seed.CreateThread("layout-564-long", longProject, "Thread linked", Selection) with
        { DeviceLabel = longDevice, ParticipatingDrivers = [] };
        var engine = new InMemoryOrchestrationEngine([target, shortControl, noLogos]);
        var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = target };
        vm.Settings.StopProviderBackgroundRefresh();
        var sidebar = new WorkspaceSidebar { DataContext = vm };
        var window = new Window { Width = 440, Height = 760, Content = sidebar };
        try
        {
            window.Show();
            WaitFor(() => Ready(target, drivers.Length) && Ready(shortControl, drivers.Length) && Ready(noLogos, 0),
                "native sidebar fixtures mount their exact visible underlying card controls");
            var targetRow = Row(target)!;
            var originalHeight = targetRow.Bounds.Height;
            Require(originalHeight > 0 && SourcesIntact(), "native normal card height and exact recorded source preflight");
            var wide = Measure(target);
            Require(!wide.Collapsed && Separated(wide) && wide.Label.Text == longDevice &&
                wide.Logos.Select(logo => logo.Driver).SequenceEqual(drivers.Select(driver => (ProviderDriverKind?)driver)),
                "wide native cards have room for full frozen device label and every existing logo");

            // Match the frozen w-64 available viewport; no programmatic layout
            // overrides to the real native row/control sizes or text metrics.
            window.Width = 256;
            WaitFor(() => sidebar.Bounds.Width <= 256.5 && Row(target) is { Bounds.Width: > 0 } row &&
                row.Bounds.Width < wide.RowWidth - 50 && Ready(target, drivers.Length) &&
                Ready(shortControl, drivers.Length) && Ready(noLogos, 0),
                "the real native sidebar and every original label/logo settle at the narrower width");
            var shortAtNarrow = Measure(shortControl);
            var onlyLabel = Measure(noLogos);
            var narrow = Measure(target);
            Require(shortAtNarrow.Label.Text == shortDevice && !shortAtNarrow.Collapsed &&
                Separated(shortAtNarrow) && onlyLabel.Logos.Length == 0 &&
                onlyLabel.Label.Text == longDevice && onlyLabel.Ink.Width > 0 &&
                narrow.Label.Text == longDevice && narrow.Label.TextLayout.TextLines.Count == 1 &&
                narrow.Logos.Select(logo => logo.Driver).SequenceEqual(drivers.Select(driver => (ProviderDriverKind?)driver)) &&
                narrow.RowHeight == originalHeight && shortAtNarrow.RowHeight == originalHeight &&
                onlyLabel.RowHeight == originalHeight && SourcesIntact(),
                "exact short/no-logo controls, full underlying frozen label, single line, visible logos and original card height");
            Console.WriteLine($"Native sidebar device 564 preflight: frozen label={narrow.Label.Text}; width={narrow.RowWidth:F1}; label={narrow.LabelBox}; rendered={narrow.Ink}; collapsed={narrow.Collapsed}; original visible logo rects={string.Join("|", narrow.LogoBoxes)}; short and no-logo controls, source and height retained.");

            if (InkOverlapsLogo(narrow) && !narrow.Collapsed)
                Console.WriteLine("Native sidebar device 564 old outcome: actual uncollapsed frozen device text occupies existing provider-logo paint space.");

            Require(narrow.Collapsed && Separated(narrow) && AllocatedBeforeLogos(narrow) &&
                narrow.Ink.Width <= narrow.LabelBox.Width + 1.5 && narrow.Label.TextTrimming == TextTrimming.CharacterEllipsis,
                "Native sidebar device 564 regression: crowded frozen device label must ellipsize before each visible provider logo");
            Require(Math.Abs(narrow.LabelBox.Left - wide.LabelBox.Left) <= .5 &&
                Math.Abs(onlyLabel.LabelBox.Left - narrow.LabelBox.Left) <= .5 &&
                onlyLabel.LabelBox.Width > narrow.LabelBox.Width &&
                Math.Abs(shortAtNarrow.LabelBox.Width - narrow.LabelBox.Width) <= .5,
                "original label origin and absent-logo available width remain distinct from the reserved logo strip");
            Require(narrow.Ink.Left >= 0 && narrow.Ink.Right <= narrow.RowWidth + .5 &&
                narrow.LogoBoxes.All(box => box.Left >= 0 && box.Right <= narrow.RowWidth + .5) &&
                narrow.LogoBoxes.Zip(narrow.LogoBoxes.Skip(1), (a, b) => a.Right + 1 <= b.Left).All(x => x) &&
                onlyLabel.Ink.Right <= onlyLabel.RowWidth + .5,
                "actual text and logo geometry stay within original row and do not overlap each other");

            window.Width = 440;
            WaitFor(() => sidebar.Bounds.Width >= 439 && Row(target) is { Bounds.Width: > 350 },
                "same mounted native row is remeasured after width restoration");
            var restored = Measure(target);
            Require(ReferenceEquals(targetRow, Row(target)) && !restored.Collapsed && Separated(restored) &&
                restored.Label.Text == longDevice && restored.RowHeight == originalHeight &&
                restored.Logos.Select(logo => logo.Driver).SequenceEqual(drivers.Select(driver => (ProviderDriverKind?)driver)) &&
                SourcesIntact(), "widening restores the exact original full label with unchanged native row ownership and source");
            Console.WriteLine("Native sidebar device 564 accepted: measured crowded long device ellipsis before all original logos, normal short/no-logo controls, restored wide layout and unchanged static source/row height.");
        }
        finally { window.Close(); vm.CloseOrchestration(); }

        Button? Row(ThreadRecord thread) => sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
            button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
            button.DataContext is ThreadRow row && row.Thread.ThreadId == thread.ThreadId);

        bool Ready(ThreadRecord source, int logoCount) => Row(source) is { Bounds.Width: > 0, Bounds.Height: > 0 } row &&
            row.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible &&
                text.Classes.Contains("threadTitle") && text.Text == source.Title && text.Bounds.Width > 0) &&
            row.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible &&
                text.Text == source.DeviceLabel && text.Bounds.Width > 0 && text.Bounds.Height > 0 &&
                text.TextLayout.TextLines.Count == 1 && text.TextLayout.Width > 0) &&
            row.GetVisualDescendants().OfType<ProviderLogo>().Count(logo => logo.IsEffectivelyVisible &&
                logo.Bounds.Width > 0 && logo.Bounds.Height > 0 && logo.Source is not null) == logoCount;

        bool SourcesIntact() => vm.ActiveThread?.ThreadId == target.ThreadId &&
            new[] { target, shortControl, noLogos }.All(source =>
                engine.GetThread(source.ThreadId) is { } saved && saved.Title == source.Title &&
                saved.ProjectName == source.ProjectName && saved.DeviceLabel == source.DeviceLabel &&
                saved.ParticipatingDrivers.SequenceEqual(source.ParticipatingDrivers) && saved.Turns.Count == 0 &&
                Row(source)?.DataContext is ThreadRow model && model.Thread.ThreadId == source.ThreadId &&
                model.Thread.DeviceLabel == source.DeviceLabel &&
                model.Thread.ParticipatingDrivers.SequenceEqual(source.ParticipatingDrivers));

        (TextBlock Label, ProviderLogo[] Logos, Rect LabelBox, Rect Ink, Rect[] LogoBoxes,
            double RowWidth, double RowHeight, bool Collapsed) Measure(ThreadRecord source)
        {
            var row = Row(source)!;
            var label = row.GetVisualDescendants().OfType<TextBlock>().Single(text => text.IsEffectivelyVisible &&
                text.Text == source.DeviceLabel && text.Bounds.Width > 0);
            var logos = row.GetVisualDescendants().OfType<ProviderLogo>().Where(logo => logo.IsEffectivelyVisible &&
                logo.Bounds.Width > 0 && logo.Bounds.Height > 0 && logo.Source is not null)
                .OrderBy(logo => Box(logo).Left).ToArray();
            var bounds = Box(label);
            // TextLayout is the actual Avalonia rendered line (including its
            // collapsed ellipsis where applicable), not a guessed character width.
            var line = label.TextLayout.TextLines.Single();
            var ink = new Rect(bounds.X + label.Padding.Left, bounds.Y + label.Padding.Top,
                line.Width, line.Height);
            var logoBoxes = logos.Select(Box).ToArray();
            Console.WriteLine($"Native sidebar device 564 geometry: device={source.DeviceLabel}, row={row.Bounds}, label={bounds}, lineWidth={line.Width}, lineHeight={line.Height}, padding={label.Padding}, ink={ink}, logos={string.Join("|", logoBoxes)}, logoDrivers={string.Join(",", logos.Select(logo => logo.Driver))}, collapsed={line.HasCollapsed}.");
            Require(label.GetVisualParent() is Grid metadata &&
                metadata.Children.OfType<ItemsControl>().SingleOrDefault() is { } logoHost &&
                logos.All(logoHost.IsVisualAncestorOf),
                "exact actual bottom metadata row owns the device label and original model logo controls");
            Require(logos.Zip(logoBoxes).All(pair =>
            {
                var size = pair.First.Source!.Size;
                if (pair.First.Width != 15 || pair.First.Height != 15 || pair.First.Stretch != Stretch.Uniform ||
                    size.Width <= 0 || size.Height <= 0) return false;
                var scale = Math.Min(15 / size.Width, 15 / size.Height);
                return Math.Abs(pair.Second.Width - size.Width * scale) <= .5 &&
                    Math.Abs(pair.Second.Height - size.Height * scale) <= .5;
            }) && ink.Width > 0 && logoBoxes.All(box => box.Top < ink.Bottom && box.Bottom > ink.Top),
                "actual provider bitmap aspect fit and native text line share bottom-line vertical geometry");
            return (label, logos, bounds, ink, logoBoxes, row.Bounds.Width, row.Bounds.Height, line.HasCollapsed);

            Rect Box(Control control) => control.TranslatePoint(default, row) is { } point
                ? new Rect(point.X, point.Y, control.Bounds.Width, control.Bounds.Height)
                : throw new InvalidOperationException("native metadata control is detached from its exact row");
        }

        static bool Separated((TextBlock Label, ProviderLogo[] Logos, Rect LabelBox, Rect Ink, Rect[] LogoBoxes,
            double RowWidth, double RowHeight, bool Collapsed) m) =>
            m.LogoBoxes.All(box => m.Ink.Right <= box.Left + .5);
        static bool InkOverlapsLogo((TextBlock Label, ProviderLogo[] Logos, Rect LabelBox, Rect Ink, Rect[] LogoBoxes,
            double RowWidth, double RowHeight, bool Collapsed) m) =>
            m.LogoBoxes.Any(box => m.Ink.Right > box.Left + 1 && m.Ink.Left < box.Right - 1);
        static bool AllocatedBeforeLogos((TextBlock Label, ProviderLogo[] Logos, Rect LabelBox, Rect Ink, Rect[] LogoBoxes,
            double RowWidth, double RowHeight, bool Collapsed) m) =>
            m.LogoBoxes.All(box => m.LabelBox.Right <= box.Left + .5);
    }
}
