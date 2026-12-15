using System.Data.Common;
using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Appearance;

namespace LiberCode.ViewModels;

public sealed partial class SettingsViewModel
{
    private const string TypographyEnabledKey = "appearance.type-enabled";
    private const string TypographyBaseKey = "appearance.type-base";
    private const string TypographyCodeKey = "appearance.type-code";
    private const string TypographyTerminalKey = "appearance.type-terminal";
    private const string TypographyWrapKey = "appearance.type-wrap";
    private Action<string, string>? _saveTypography;
    private bool _typographyEnabled;
    private TypographyPreferences _typography = new();
    private string _typographyError = "";

    public bool TypographyEnabled
    {
        get => _typographyEnabled;
        set
        {
            if (value == _typographyEnabled) return;
            try { _saveTypography?.Invoke(TypographyEnabledKey, value ? "1" : "0"); }
            catch (DbException)
            {
                TypographyError = UiText.T("未能保存字号设置。请重试。");
                OnPropertyChanged(nameof(TypographyEnabled));
                return;
            }

            _typographyEnabled = value;
            TypographyError = "";
            OnPropertyChanged(nameof(TypographyEnabled));
        }
    }

    public ResolvedTypography Typography => _typography.Resolve();

    public string TypographyError
    {
        get => _typographyError;
        private set => SetProperty(ref _typographyError, value);
    }

    public decimal? TypographyBase
    {
        get => (decimal)Typography.BaseFontSize;
        set
        {
            if (value is not { } size) return;
            var next = _typography with { BaseFontSize = (double)size };
            next = next with { BaseFontSize = next.Resolve().BaseFontSize };
            SaveTypography(TypographyBaseKey, next.BaseFontSize, next);
        }
    }

    public decimal? TypographyCode
    {
        get => (decimal?)_typography.CodeFontSize;
        set
        {
            var next = _typography with { CodeFontSize = (double?)value };
            if (value.HasValue) next = next with { CodeFontSize = next.Resolve().CodeFontSize };
            SaveTypography(TypographyCodeKey, next.CodeFontSize, next);
        }
    }

    public decimal? TypographyTerminal
    {
        get => (decimal?)_typography.TerminalFontSize;
        set
        {
            var next = _typography with { TerminalFontSize = (double?)value };
            if (value.HasValue) next = next with { TerminalFontSize = next.Resolve().TerminalFontSize };
            SaveTypography(TypographyTerminalKey, next.TerminalFontSize, next);
        }
    }

    public bool TypographyWrap
    {
        get => _typography.CodeWordBreak;
        set => SaveTypography(TypographyWrapKey, value ? 1 : 0, _typography with { CodeWordBreak = value });
    }

    [RelayCommand]
    private void ResetTypographyCode() => TypographyCode = null;

    [RelayCommand]
    private void ResetTypographyTerminal() => TypographyTerminal = null;

    internal void BindTypography(Func<string, string?> read, Action<string, string> write)
    {
        _saveTypography = write;
        _typographyEnabled = read(TypographyEnabledKey) == "1";
        static double? Parse(string? value) =>
            double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var size) &&
            double.IsFinite(size) ? size : null;

        var stored = new TypographyPreferences(
            Parse(read(TypographyBaseKey)) ?? 16,
            Parse(read(TypographyCodeKey)),
            Parse(read(TypographyTerminalKey)),
            read(TypographyWrapKey) == "1");
        var resolved = stored.Resolve();
        _typography = new(resolved.BaseFontSize,
            resolved.IsCodeFontSizeCustom ? resolved.CodeFontSize : null,
            resolved.IsTerminalFontSizeCustom ? resolved.TerminalFontSize : null,
            resolved.CodeWordBreak);
        OnPropertyChanged(nameof(TypographyEnabled));
        NotifyTypography();
    }

    private void SaveTypography(string key, double? value, TypographyPreferences next)
    {
        if (next == _typography) return;
        try { _saveTypography?.Invoke(key, value?.ToString(CultureInfo.InvariantCulture) ?? ""); }
        catch (DbException)
        {
            TypographyError = UiText.T("未能保存字号设置。请重试。");
            NotifyTypography();
            return;
        }

        _typography = next;
        TypographyError = "";
        NotifyTypography();
    }

    private void NotifyTypography()
    {
        OnPropertyChanged(nameof(Typography));
        OnPropertyChanged(nameof(TypographyBase));
        OnPropertyChanged(nameof(TypographyCode));
        OnPropertyChanged(nameof(TypographyTerminal));
        OnPropertyChanged(nameof(TypographyWrap));
    }
}
