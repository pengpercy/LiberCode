using System.Security.Cryptography;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Composer;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed class ComposerMediaSession(string context, long visit, CancellationToken host, bool voice) : IDisposable
    {
        internal string Context { get; } = context;
        internal long Visit { get; } = visit;
        internal CancellationTokenSource Stop { get; } = CancellationTokenSource.CreateLinkedTokenSource(host);
        internal CancellationTokenSource Finish { get; } = new();
        internal bool Voice { get; } = voice;
        public void Dispose() { Finish.Dispose(); Stop.Dispose(); }
    }

    private ComposerMediaCapture _mediaCapture = ComposerMediaCapture.CreateLocal();
    private ComposerMediaSession? _composerMedia;
    private bool _transcribingVoice;
    private (string Context, long Visit, RetainedComposerAudio Audio)? _pendingVoiceRetry;

    private bool HasOwnedVoiceRetry => _pendingVoiceRetry is { } pending &&
        pending.Context == ComposerContextId && pending.Visit == _composerDraftVisit;

    private void ClearVoiceRetry()
    {
        if (_pendingVoiceRetry is not { } pending) return;
        _pendingVoiceRetry = null;
        pending.Audio.Dispose();
        NotifyComposerMedia();
    }

    private void InvalidateComposerVoice()
    {
        ClearVoiceRetry();
        if (_composerMedia is not { Voice: true } active || active.Stop.IsCancellationRequested) return;
        active.Stop.Cancel();
        IsRecordingVoice = false;
        NotifyComposerMedia();
    }

    public bool IsComposerMediaActive => _composerMedia is not null;
    public bool IsComposerMediaStatusVisible => IsComposerMediaActive || HasOwnedVoiceRetry;
    public bool CanCancelComposerMedia => _composerMedia is { Stop.IsCancellationRequested: false } || HasOwnedVoiceRetry;
    public string ComposerMediaState => _composerMedia switch
    {
        { Voice: true } when _transcribingVoice => UiText.T("正在本机转写…"),
        { Voice: true } => UiText.T("正在录音…再点一次转写"),
        not null => UiText.T("选择要截取的区域…"),
        _ when HasOwnedVoiceRetry => UiText.T("转写失败，可重试这段录音或丢弃。"),
        _ => ""
    };
    public string ComposerVoiceToolTip => IsRecordingVoice
        ? UiText.T("停止录音并在本机转写")
        : UiText.T(HasOwnedVoiceRetry ? "重试本机转写" :
            _mediaCapture.VoiceAvailable ? "开始录音（仅在本机处理）" : VoiceUnavailableMessage);
    private static string VoiceUnavailableMessage => OperatingSystem.IsLinux()
        ? "本机语音输入需要 arecord、whisper-cli 和 LIBERCODE_LOCAL_WHISPER_MODEL 指定的本机模型。"
        : "此平台暂不支持本机语音输入。";
    public string ComposerScreenshotToolTip => UiText.T(_mediaCapture.ScreenshotAvailable
        ? "截取屏幕区域" : "当前桌面没有可用的区域截图工具。");

    internal void ConfigureComposerMedia(ComposerMediaCapture media)
    {
        if (_composerMedia is not null) throw new InvalidOperationException("A composer media operation is already active.");
        ClearVoiceRetry();
        _mediaCapture = media;
        NotifyComposerMedia();
    }

    private ComposerMediaSession? BeginComposerMedia(bool voice, bool retrying = false)
    {
        if (_composerMedia is not null || _hostLifetime.IsCancellationRequested ||
            ComposerContextId is not { Length: > 0 } context || IsStaticPreview || IsScheduledWorker) return null;
        var active = new ComposerMediaSession(context, _composerDraftVisit, _hostLifetime.Token, voice);
        _composerMedia = active;
        _transcribingVoice = retrying;
        IsRecordingVoice = voice && !retrying;
        AttachmentFeedback = "";
        NotifyComposerMedia();
        return active;
    }

    private bool OwnsMediaDraft(ComposerMediaSession active) => ReferenceEquals(_composerMedia, active) &&
        !active.Stop.IsCancellationRequested && !_hostLifetime.IsCancellationRequested &&
        ComposerContextId == active.Context && _composerDraftVisit == active.Visit;

    private void FinishComposerMedia(ComposerMediaSession active)
    {
        if (!ReferenceEquals(_composerMedia, active)) return;
        _composerMedia = null;
        _transcribingVoice = false;
        IsRecordingVoice = false;
        active.Dispose();
        NotifyComposerMedia();
    }

    private void NotifyComposerMedia()
    {
        OnPropertyChanged(nameof(IsComposerMediaActive));
        OnPropertyChanged(nameof(IsComposerMediaStatusVisible));
        OnPropertyChanged(nameof(CanCancelComposerMedia));
        OnPropertyChanged(nameof(ComposerMediaState));
        OnPropertyChanged(nameof(ComposerVoiceToolTip));
        OnPropertyChanged(nameof(ComposerScreenshotToolTip));
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ToggleVoiceAsync()
    {
        if (_composerMedia is { } current)
        {
            if (current.Voice && !_transcribingVoice && OwnsMediaDraft(current))
            {
                _transcribingVoice = true;
                IsRecordingVoice = false;
                NotifyComposerMedia();
                current.Finish.Cancel();
            }
            return;
        }
        if (!_mediaCapture.VoiceAvailable)
        {
            AttachmentFeedback = UiText.T(VoiceUnavailableMessage);
            return;
        }
        if (_pendingVoiceRetry is not null && !HasOwnedVoiceRetry) ClearVoiceRetry();
        var retrying = HasOwnedVoiceRetry;
        var language = Settings.ReadComposerPreferences().VoiceLanguage;
        if (IsAttachmentImporting || BeginComposerMedia(voice: true, retrying) is not { } active) return;
        var pending = _pendingVoiceRetry?.Audio;
        _pendingVoiceRetry = null;
        ComposerVoiceResult? result = null;
        try
        {
            var media = _mediaCapture;
            result = await Task.Run(() => pending is not null
                ? media.RetryTranscriptionAsync(pending, active.Stop.Token)
                : media.RecordAndTranscribeAsync(language, active.Finish.Token, active.Stop.Token));
            if (!OwnsMediaDraft(active)) return;
            if (result is { Status: ComposerMediaStatus.Ready, Text: { Length: > 0 } transcript })
            {
                ComposerText = ComposerTranscriptSpacing.Append(ComposerText, transcript);
                return;
            }
            if (result.Retry is { } sameCapture)
            {
                _pendingVoiceRetry = (active.Context, active.Visit, sameCapture);
                result = result with { Retry = null };
            }
            ReportMediaStatus(result.Status, voice: true);
        }
        finally
        {
            pending?.Dispose();
            result?.Retry?.Dispose();
            FinishComposerMedia(active);
        }
    }

    [RelayCommand]
    private async Task CaptureComposerScreenshotAsync()
    {
        if (!_mediaCapture.ScreenshotAvailable)
        {
            AttachmentFeedback = UiText.T("当前桌面没有可用的区域截图工具。");
            return;
        }
        if (IsAttachmentImporting || Attachments.Count >= ComposerAttachment.MaxCount ||
            BeginComposerMedia(voice: false) is not { } active) return;
        if (BeginComposerImport() is not { } import)
        {
            FinishComposerMedia(active);
            return;
        }
        byte[]? bytes = null;
        try
        {
            using var stopImport = active.Stop.Token.Register(import.Stop.Cancel);
            var media = _mediaCapture;
            var result = await Task.Run(() => media.CaptureScreenshotAsync(active.Stop.Token));
            bytes = result.Bytes;
            if (!OwnsMediaDraft(active)) return;
            if (result.Status != ComposerMediaStatus.Ready || bytes is null)
            {
                ReportMediaStatus(result.Status, voice: false);
                return;
            }
            try
            {
                using var buffer = new MemoryStream(bytes, writable: false);
                await PrepareComposerAttachmentAsync(import, UiText.T("屏幕截图.png"), buffer);
            }
            catch (OperationCanceledException) when (import.Token.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                if (OwnsMediaDraft(active)) ReportMediaStatus(ComposerMediaStatus.Failed, voice: false);
            }
        }
        finally
        {
            EndComposerImport(import);
            if (bytes is not null) CryptographicOperations.ZeroMemory(bytes);
            FinishComposerMedia(active);
        }
    }

    [RelayCommand]
    private void CancelComposerMedia()
    {
        if (_composerMedia is null && HasOwnedVoiceRetry)
        {
            ClearVoiceRetry();
            AttachmentFeedback = UiText.T("已取消");
            return;
        }
        if (!CanCancelComposerMedia || _composerMedia is not { } active) return;
        if (OwnsMediaDraft(active)) AttachmentFeedback = UiText.T("已取消");
        active.Stop.Cancel();
        IsRecordingVoice = false;
        NotifyComposerMedia();
    }

    private void ReportMediaStatus(ComposerMediaStatus status, bool voice) => AttachmentFeedback = UiText.T(status switch
    {
        ComposerMediaStatus.PermissionDenied => voice ? "麦克风权限未授权。" : "屏幕截图权限未授权。",
        ComposerMediaStatus.Silent => "没有检测到可转写的声音。",
        ComposerMediaStatus.Canceled => "已取消",
        _ => voice ? "本机录音或转写失败。" : "未能截取所选区域。"
    });
}
