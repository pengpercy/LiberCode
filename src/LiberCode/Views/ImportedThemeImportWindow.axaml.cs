using System.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LiberCode.Helpers;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class ImportedThemeImportWindow : Window
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Func<bool> _ownsSettings = () => false;
    private readonly SettingsViewModel? _settings;
    private readonly Func<FilePickerOpenOptions, Task<IReadOnlyList<IStorageFile>>>? _select;
    private bool _reading;
    private string? _browsedFileName;
    private string? _browsedJson;

    private void ClearBrowseProvenance() => (_browsedFileName, _browsedJson) = (null, null);

    public ImportedThemeImportWindow()
    {
        InitializeComponent();
        // Observe the actual text property, not just the final value: an
        // edit followed by Undo/Paste of the same text retires file provenance.
        ThemeJsonText.PropertyChanged += (_, changed) =>
        {
            if (changed.Property == TextBox.TextProperty) ClearBrowseProvenance();
        };
        Closed += (_, _) =>
        {
            ClearBrowseProvenance();
            _lifetime.Cancel();
            _lifetime.Dispose();
        };
    }

    internal ImportedThemeImportWindow(SettingsViewModel settings, Func<bool> ownsSettings,
        Func<FilePickerOpenOptions, Task<IReadOnlyList<IStorageFile>>>? select) : this()
    {
        _settings = settings;
        _ownsSettings = ownsSettings;
        _select = select;
    }

    private bool IsCurrent => IsVisible && _ownsSettings();

    private async void BrowseJson(object? sender, RoutedEventArgs args)
    {
        if (!IsCurrent || _reading || (_select is null && !StorageProvider.CanOpen)) return;
        var token = _lifetime.Token;
        ClearBrowseProvenance();
        _reading = true;
        BrowseThemeJson.IsEnabled = AddImportedTheme.IsEnabled = ThemeJsonText.IsEnabled = false;
        try
        {
            var options = new FilePickerOpenOptions
            {
                Title = UiText.T("打开主题文件"),
                AllowMultiple = false,
                FileTypeFilter = [new("JSON / JSONC") { Patterns = ["*.json", "*.jsonc"] }]
            };
            var files = await (_select is { } select ? select(options) : StorageProvider.OpenFilePickerAsync(options));
            using var file = files.FirstOrDefault();
            if (file is null || token.IsCancellationRequested || !IsCurrent) return;
            var path = file.TryGetLocalPath();
            if (path is null || !Path.IsPathFullyQualified(path) ||
                path.StartsWith("//", StringComparison.Ordinal) || path.StartsWith(@"\", StringComparison.Ordinal))
                throw new IOException("Only ordinary local theme files are supported.");
            var info = new FileInfo(path);
            if ((info.Attributes & (FileAttributes.Device | FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 ||
                info.Length is <= 0 or > ImportedEditorTheme.MaximumBytes)
                throw new IOException("Invalid theme file.");
            // The picker supplies the local item. This preflight rejects
            // special Unix nodes before opening a content stream.
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
            budget.CancelAfter(TimeSpan.FromSeconds(4));
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            {
                var stat = new System.Diagnostics.ProcessStartInfo("/usr/bin/stat");
                stat.Environment["LC_ALL"] = "C";
                foreach (var argument in OperatingSystem.IsMacOS() ? new[] { "-f", "%HT", path } : ["-c", "%F", "--", path])
                    stat.ArgumentList.Add(argument);
                var kind = await LiberCode.Core.Projects.ProjectMachine.RunProcessAsync(stat, null, budget.Token);
                if (kind.ExitCode != 0 || kind.StdOut.TrimEnd('\r', '\n') is not ("regular file" or "Regular File"))
                    throw new IOException("Expected an ordinary local theme file.");
            }
            budget.Token.ThrowIfCancellationRequested();
            if (!IsCurrent) return;
            await using var stream = await file.OpenReadAsync();
            var bytes = new byte[ImportedEditorTheme.MaximumBytes + 1];
            var n = 0;
            while (n < bytes.Length)
            {
                var read = await stream.ReadAsync(bytes.AsMemory(n), budget.Token);
                if (read == 0) break;
                n += read;
            }
            if (n is 0 or > ImportedEditorTheme.MaximumBytes) throw new IOException("Invalid theme size.");
            var start = bytes.AsSpan(0, n).StartsWith(new byte[] { 0xef, 0xbb, 0xbf }) ? 3 : 0;
            var text = StrictUtf8.GetString(bytes, start, n - start);
            if (token.IsCancellationRequested || !IsCurrent) return;
            ThemeJsonText.Text = text;
            if (string.Equals(ThemeJsonText.Text, text, StringComparison.Ordinal))
            {
                // The selected local file has already passed the existing
                // ordinary-file read checks. Keep only its basename in this
                // modal; never persist the source path.
                _browsedFileName = Path.GetFileName(path);
                _browsedJson = text;
            }
            ThemeImportStatus.Text = "";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (OperationCanceledException)
        {
            if (IsCurrent) ThemeImportStatus.Text = UiText.T("无法读取主题文件。");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            if (IsCurrent) ThemeImportStatus.Text = UiText.T("无法读取主题文件。");
        }
        finally
        {
            _reading = false;
            if (IsCurrent) BrowseThemeJson.IsEnabled = AddImportedTheme.IsEnabled = ThemeJsonText.IsEnabled = true;
        }
    }

    private void AddTheme(object? sender, RoutedEventArgs args)
    {
        if (_reading || !IsCurrent || _settings is null) return;
        var raw = ThemeJsonText.Text ?? "";
        try
        {
            if (raw.Length > ImportedEditorTheme.MaximumBytes ||
                StrictUtf8.GetByteCount(raw) > ImportedEditorTheme.MaximumBytes ||
                !ImportedEditorTheme.TryReadWithKind(StrictUtf8.GetBytes(raw), out var theme, out var vsCode))
            {
                ThemeImportStatus.Text = UiText.T("主题无效或包含不支持的字段。");
                return;
            }
            var added = vsCode && _browsedFileName is { } sourceName &&
                string.Equals(_browsedJson, raw, StringComparison.Ordinal)
                ? _settings.TryAddImportedEditorThemeFromFile(theme, sourceName)
                : _settings.TryAddImportedEditorTheme(theme);
            if (!added)
            {
                ThemeImportStatus.Text = UiText.T("无法保存主题，名称可能重复。");
                return;
            }
            Close();
        }
        catch (EncoderFallbackException)
        {
            ThemeImportStatus.Text = UiText.T("主题无效或包含不支持的字段。");
        }
    }

    private void CancelImport(object? sender, RoutedEventArgs args) => Close();
}
