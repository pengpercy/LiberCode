using System.Data.Common;
using LiberCode.Core.Composer;

namespace LiberCode.ViewModels;

public sealed partial class SettingsViewModel
{
    private Func<string?>? _readVocabulary;
    private Func<string?, string, bool>? _writeVocabulary;
    private string? _voiceVocabularyVersion;

    public bool HasVoiceVocabularySettings => _readVocabulary is not null;
    public IReadOnlyList<LocalDictationWord> VoiceVocabularyRows { get; private set; } = [];
    public string VoiceVocabularyFeedback { get; private set; } = "";

    internal void BindVoiceVocabulary(Func<string?> read, Func<string?, string, bool> write)
    {
        _readVocabulary = read;
        _writeVocabulary = write;
        ReloadVoiceVocabulary();
        OnPropertyChanged(nameof(HasVoiceVocabularySettings));
    }

    internal LocalDictationWord[] CaptureVoiceVocabulary()
    {
        try { return LocalDictationVocabulary.Read(_readVocabulary?.Invoke()) ?? []; }
        catch (DbException) { return []; }
    }

    private void ReloadVoiceVocabulary()
    {
        try { _voiceVocabularyVersion = _readVocabulary?.Invoke(); }
        catch (DbException) { VocabularyFailure("无法读取语音词典。"); return; }
        VoiceVocabularyRows = LocalDictationVocabulary.Read(_voiceVocabularyVersion) ?? [];
        OnPropertyChanged(nameof(VoiceVocabularyRows));
    }

    private bool VocabularyFailure(string message)
    {
        VoiceVocabularyFeedback = UiText.T(message);
        OnPropertyChanged(nameof(VoiceVocabularyFeedback));
        return false;
    }

    internal bool AddVoiceWord(string? input, LocalDictationWord? owner = null)
    {
        if (_writeVocabulary is null || !HasVoiceVocabularySettings ||
            owner is not null && !VoiceVocabularyRows.Any(row => ReferenceEquals(row, owner))) return false;
        var literal = LocalDictationVocabulary.Literal(input);
        if (literal is null || VoiceVocabularyRows.Any(row => row.Term == literal || row.Aliases.Contains(literal, StringComparer.Ordinal)) ||
            (owner is null ? VoiceVocabularyRows.Count >= LocalDictationVocabulary.MaxTerms : owner.Aliases.Length >= LocalDictationVocabulary.MaxAliases))
            return VocabularyFailure("请输入未使用的有效词语或别名。");
        var next = owner is null ? VoiceVocabularyRows.Append(new(literal, [])).ToArray() :
            VoiceVocabularyRows.Select(row => ReferenceEquals(row, owner) ? row with { Aliases = [.. row.Aliases, literal] } : row).ToArray();
        return SaveVoiceVocabulary(next);
    }

    internal void DeleteVoiceWord(LocalDictationWord owner)
    {
        if (VoiceVocabularyRows.Any(row => ReferenceEquals(row, owner)))
            SaveVoiceVocabulary(VoiceVocabularyRows.Where(row => !ReferenceEquals(row, owner)).ToArray());
    }

    private bool SaveVoiceVocabulary(LocalDictationWord[] next)
    {
        try
        {
            var value = LocalDictationVocabulary.Write(next);
            if (_writeVocabulary?.Invoke(_voiceVocabularyVersion, value) != true)
            {
                ReloadVoiceVocabulary();
                return VocabularyFailure("语音词典已更改，请重试。");
            }
            _voiceVocabularyVersion = value;
            VoiceVocabularyRows = next;
            OnPropertyChanged(nameof(VoiceVocabularyRows));
            VoiceVocabularyFeedback = "";
            OnPropertyChanged(nameof(VoiceVocabularyFeedback));
            return true;
        }
        catch (DbException) { return VocabularyFailure("无法保存语音词典。"); }
    }
}
