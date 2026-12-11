using System.Reflection;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Views;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void ProjectWorkspaceDefaults()
    {
        T3NativeWorkspaceScopeRouting();
        T3NativeEnvironmentScopeLabels();
        T3NativeProjectMonograms();
        T3NativeFaviconBoundary();
        T3NativeDeclaredFaviconNames();
        T3NativeFaviconUsesOnlyEligibleDecodedProjectImages();
        NativeProjectUsesBoundedInlinePngDeclaration();
        var fixture = Directory.CreateTempSubdirectory("libercode-workspace-defaults-");
        try
        {
            const string projectId = "workspace-defaults-fixture";
            var project = fixture.CreateSubdirectory("project");
            File.WriteAllText(Path.Combine(project.FullName, "t3.json"), """{"defaultThreadEnvMode":"worktree"}""");
            var load = typeof(WorktreeDraftOptions).GetMethod("LoadAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;

            foreach (var (device, projectMode, expected) in new (string?, string?, bool)[]
                { (null, null, true), ("local", null, false), ("local", "worktree", true) })
            {
                using var db = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, $"case-{Guid.NewGuid():N}.db"));
                db.WriteSettings([
                    ("project.location:" + projectId, project.FullName),
                    (ProjectConfiguration.DeviceThreadWorkspaceKey, device ?? ""),
                    (ProjectConfiguration.SettingKey(projectId), new ProjectConfiguration { Workspace = projectMode }.Serialize())
                ]);
                var vm = new MainWindowViewModel(db);
                vm.OpenNewThreadCommand.Execute(null);
                vm.NewThreadProject = vm.Projects.Single(p => p.Id == projectId);
                var options = vm.NewThreadWorktreeOptions!;
                var completion = (Task)load.Invoke(options, [CancellationToken.None])!;
                for (var attempt = 0; !completion.IsCompleted && attempt < 200; ++attempt) Pump(20);
                var previousThreads = db.ListThreads().Select(thread => thread.ThreadId).ToArray();
                var panel = new WorktreeDraftPanel { DataContext = options };
                var window = new Window { Content = panel, Width = 500, Height = 300 };
                window.Show();
                try
                {
                    Pump(100);
                    var worktree = panel.GetVisualDescendants().OfType<Expander>().Single();
                    Require(completion.IsCompletedSuccessfully && options.UsesWorktree == expected &&
                        worktree.IsEffectivelyVisible == expected,
                        $"new conversation workspace picker honors device ({device}) and project ({projectMode}) over repository defaults");
                    panel.GetVisualDescendants().OfType<ComboBox>().Single().SelectedItem =
                        options.WorkspaceModes.Single(mode => mode.Value == "local");
                    Pump(60);
                    Require(!worktree.IsEffectivelyVisible && !options.UsesWorktree,
                        $"explicit local draft choice updates both the real expander and picker (visible={worktree.IsEffectivelyVisible}, selected={options.WorkspaceMode?.Value})");
                    Require(db.ListThreads().Select(thread => thread.ThreadId).SequenceEqual(previousThreads),
                        "changing the workspace draft never creates or sends a thread");
                }
                finally { window.Close(); }
                vm.CloseOverlayCommand.Execute(null);
            }
        }
        finally { fixture.Delete(recursive: true); }
        Console.WriteLine("Project workspace defaults: app chooser uses persisted project/device over local repository recommendations.");
    }

    private static void T3NativeFaviconBoundary()
    {
        const string png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGMwCLn2HwAEbAJamnjzzQAAAABJRU5ErkJggg==";
        var fixture = Directory.CreateTempSubdirectory("libercode-favicon-boundary-");
        try
        {
            var rasterRoot = fixture.CreateSubdirectory("raster");
            File.WriteAllBytes(Path.Combine(rasterRoot.FullName, "favicon.png"), Convert.FromBase64String(png));
            var remoteOnly = fixture.CreateSubdirectory("remote-declaration");
            File.WriteAllText(Path.Combine(remoteOnly.FullName, "index.html"),
                """<link rel="icon" href="https://fixture.invalid/icon.svg">""");
            var raster = new ProjectOption("raster", "Raster Fixture", "local", rasterRoot.FullName).Icon;
            using var bitmap = raster.Image;
            Require(raster.Kind == ProjectIconKind.File && raster.Value == "favicon.png" && bitmap?.PixelSize.Width == 1,
                "the authorized local PNG is decoded as the native project's favicon");
            var badge = new ProjectBadge { Appearance = raster, Width = 32, Height = 32 };
            var window = new Window { Width = 120, Height = 80, Content = badge, RequestedThemeVariant = ThemeVariant.Light };
            window.Show();
            try
            {
                Pump(65);
                window.RequestedThemeVariant = ThemeVariant.Dark;
                Pump(65);
                Require(badge.ActualThemeVariant == ThemeVariant.Dark && ReferenceEquals(bitmap, badge.Appearance?.Image),
                    "theme refresh uses the same local raster rather than rewriting it");
                badge.Appearance = new ProjectOption("remote-icon", "Remote Icon", "local", remoteOnly.FullName).Icon;
                Require(badge.Appearance is { Kind: ProjectIconKind.Monogram, Image: null },
                    "a remote-only favicon declaration stays on the native fallback");
            }
            finally { window.Close(); }
        }
        finally { fixture.Delete(recursive: true); }
    }

    private static void T3NativeDeclaredFaviconNames()
    {
        const string twoPixels = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAIAAAD91JpzAAAAEElEQVR4nGNImfoWiBggFAAzEgeZUEsydAAAAABJRU5ErkJggg==";
        const string threePixels = "iVBORw0KGgoAAAANSUhEUgAAAAMAAAADCAIAAADZSiLoAAAAEElEQVR4nGNImfoWghiwsAD7lxEX6r+ZXAAAAABJRU5ErkJggg==";
        var fixture = Directory.CreateTempSubdirectory("libercode-favicons-path-identity-");
        try
        {
            var first = MakeProject("first", "/icons/abc123.png?rev=fixture", twoPixels);
            var second = MakeProject("second", "/icons/abc123.png#fragment", threePixels);
            var firstIcon = first.Icon;
            var secondIcon = second.Icon;
            using var firstImage = firstIcon.Image;
            using var secondImage = secondIcon.Image;
            var badge = new ProjectBadge { Appearance = firstIcon, Width = 32, Height = 32 };
            var window = new Window { Width = 120, Height = 80, Content = badge };
            window.Show();
            try
            {
                Pump(30);
                Require(badge.Appearance is { Kind: ProjectIconKind.File, Value: "public/icons/abc123.png" } &&
                    firstImage?.PixelSize.Width == 2, "local favicon declaration does not treat a query as a filename");
                badge.Appearance = secondIcon;
                Pump(30);
                Require(badge.Appearance is { Kind: ProjectIconKind.File, Value: "public/icons/abc123.png" } &&
                    secondImage?.PixelSize.Width == 3 && !ReferenceEquals(firstImage, secondImage) &&
                    ReferenceEquals(first.Icon, firstIcon),
                    "local fragment is ignored and same-named images remain scoped to their own projects");
            }
            finally { window.Close(); }
        }
        finally { fixture.Delete(recursive: true); }

        ProjectOption MakeProject(string id, string declaration, string png)
        {
            var dir = fixture.CreateSubdirectory(id);
            var icons = dir.CreateSubdirectory("public").CreateSubdirectory("icons");
            File.WriteAllBytes(Path.Combine(icons.FullName, "abc123.png"), Convert.FromBase64String(png));
            File.WriteAllText(Path.Combine(dir.FullName, "index.html"), $"<link rel=\"icon\" href=\"{declaration}\">");
            return new ProjectOption(id, id, "local", dir.FullName);
        }
    }

    private static void T3NativeFaviconUsesOnlyEligibleDecodedProjectImages()
    {
        const string png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGMwCLn2HwAEbAJamnjzzQAAAABJRU5ErkJggg==";
        var fixture = Directory.CreateTempSubdirectory("libercode-local-favicon-eligibility-");
        try
        {
            var workspace = fixture.CreateSubdirectory("workspace");
            var icons = workspace.CreateSubdirectory("public").CreateSubdirectory("icons");
            var source = Path.Combine(workspace.FullName, "index.html");
            var bits = Convert.FromBase64String(png);
            File.WriteAllBytes(Path.Combine(icons.FullName, "local wrong type.txt"), bits);
            File.WriteAllBytes(Path.Combine(icons.FullName, "local valid.png"), bits);
            File.WriteAllText(source, """
                <link rel="icon" href="https://favicon.example.invalid:8443/icon.ico?private=synthetic">
                <link rel="icon" href="/icons/local%20wrong%20type.txt">
                <link rel="icon" href="/icons/local%20valid.png?private=ignored#anchor">
                """);
            var appearance = new ProjectOption("eligible-favicon", "Project", "local", workspace.FullName).Icon;
            using (appearance.Image)
                Require(appearance is { Kind: ProjectIconKind.File, Value: "public/icons/local valid.png" } &&
                    appearance.Image?.PixelSize.Width == 1,
                    "decoded local image is eligible while a remote declaration and non-image local name are not");

            File.WriteAllText(source, """
                <link rel="icon" href="https://favicon.example.invalid:8443/icon.ico?private=synthetic">
                <link rel="icon" href="/icons/local%20wrong%20type.txt">
                """);
            var excluded = new ProjectOption("excluded-favicon", "Project", "local", workspace.FullName).Icon;
            Require(excluded is { Kind: ProjectIconKind.Monogram, Image: null },
                "remote and non-image declarations cannot displace the existing local monogram fallback");
        }
        finally { fixture.Delete(recursive: true); }
    }

    private static void NativeProjectUsesBoundedInlinePngDeclaration()
    {
        const string prefix = "data:image/png;base64,";
        const string png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGMwCLn2HwAEbAJamnjzzQAAAABJRU5ErkJggg==";
        var fixture = Directory.CreateTempSubdirectory("libercode-inline-project-favicon-");
        var badge = new ProjectBadge { Width = 32, Height = 32 };
        using var binding = badge.Bind(ProjectBadge.AppearanceProperty, new Binding(nameof(ProjectOption.Icon)));
        var window = new Window { Width = 150, Height = 100, Content = badge };
        window.Show();
        try
        {
            var local = fixture.CreateSubdirectory("workspace").FullName;
            var source = Path.Combine(local, "index.html");
            SetDeclaration(prefix + png);
            var icon = badge.Appearance;
            try
            {
                Require(icon is { Kind: ProjectIconKind.Image, Value: "inline-png", Image: not null } &&
                    icon.Image.PixelSize.Width == 1 && icon.Image.PixelSize.Height == 1,
                    "the actual native project badge displays a bounded inline PNG declaration");
                Require(Directory.EnumerateFiles(local).SequenceEqual([source]),
                    "automatic inline icons do not save their raw data or extract a new file");
            }
            finally
            {
                badge.DataContext = null;
                Pump(20);
                icon?.Image?.Dispose();
            }

            var oversized = Convert.FromBase64String(png);
            Array.Resize(ref oversized, 8_192);
            foreach (var value in new[]
            {
                prefix, prefix + "%%%%", prefix + png[..8] + " " + png[8..],
                "data:image/svg+xml;base64," + png, prefix + "R0lGODlh", prefix + Convert.ToBase64String(oversized)
            })
            {
                SetDeclaration(value);
                Require(badge.Appearance is { Kind: ProjectIconKind.Monogram, Image: null },
                    "empty, malformed, non-PNG or over-budget inline data leaves the native monogram intact");
            }

            File.WriteAllBytes(Path.Combine(local, "favicon.png"), Convert.FromBase64String(png));
            SetDeclaration(prefix + png);
            var file = badge.Appearance;
            try
            {
                Require(file is { Kind: ProjectIconKind.File, Value: "favicon.png", Image: not null },
                    "the existing conventional icon remains preferred over inline discovery");
            }
            finally
            {
                badge.DataContext = null;
                Pump(20);
                file?.Image?.Dispose();
            }

            void SetDeclaration(string href)
            {
                File.WriteAllText(source, $"<link rel=\"icon\" href=\"{href}\">");
                badge.DataContext = new ProjectOption("inline-favicon", "Local fixture", "local", local);
                Pump(35);
            }
        }
        finally
        {
            window.Close();
            fixture.Delete(recursive: true);
        }
    }

    private static void T3NativeProjectMonograms()
    {
        var remote = new ProjectConfiguration { RemoteHost = "fixture.offline" };
        var badge = new ProjectBadge { Width = 32, Height = 32 };
        using var binding = badge.Bind(ProjectBadge.AppearanceProperty, new Binding(nameof(ProjectOption.Icon)));
        var window = new Window { Width = 150, Height = 100, Content = badge };
        window.Show();
        try
        {
            foreach (var (name, monogram) in new (string, string)[]
            {
                ("Paseo", "PO"), ("OpenLess", "OS"), ("Auto Monogram", "AM"), ("web2 app", "W2"), ("Café Ünïcode", "CÜ"),
                ("健康顾问", "健"), ("定时任务与编排", "定"), ("ひらがな", "ひ"), ("カタカナ", "カ"), ("건강 상담", "건"),
                ("〆切管理", "〆"), ("ー長", "ー"), ("か\u309Aな", "か\u309A"),
                ("\U00011107\U00011133\U00011125\U00011122", "\U00011107\U00011133\U00011125\U00011122"),
                ("a\U00011133\U00011108", "A\U00011133\U00011108")
            })
            {
                badge.DataContext = new ProjectOption("fixture", name, "offline", "/synthetic/project", configuration: remote);
                Pump(5);
                Require(badge.Appearance is { Kind: ProjectIconKind.Monogram } icon && icon.Value == monogram,
                    $"real project badge uses exact monogram '{monogram}' for '{name}', got '{badge.Appearance?.Value}'");
            }
            var custom = new ProjectIconAppearance(ProjectIconKind.Monogram, "QA", "purple");
            badge.DataContext = new ProjectOption("fixture", "健康顾问", "offline", "/synthetic/project", custom, remote);
            Pump(5);
            Require(ReferenceEquals(custom, badge.Appearance), "existing custom appearance and color override automatic monogram");
        }
        finally { window.Close(); }
    }
}
