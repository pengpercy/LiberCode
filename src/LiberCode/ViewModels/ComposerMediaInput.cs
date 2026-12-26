using System.Data.Common;
using Avalonia.Threading;
using System.Security.Cryptography;
using LiberCode.Core.Persistence;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Composer;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal sealed class VoiceHold
    {
        internal bool Ready;
        internal bool Released;
    }

    private sealed class ComposerMediaSession(string context, long visit, CancellationToken host, bool voice) : IDisposable
    {
        internal string Context { get; } = context;
        internal long Visit { get; } = visit;
        internal CancellationTokenSource Stop { get; } = CancellationTokenSource.CreateLinkedTokenSource(host);
        internal CancellationTokenSource Finish { get; } = new();
        internal bool Voice { get; } = voice;
        internal VoiceHold? Hold { get; init; }
        public void Dispose() { Finish.Dispose(); Stop.Dispose(); }
    }

    private ComposerMediaCapture _mediaCapture = ComposerMediaCapture.CreateLocal();
    private ComposerMediaSession? _composerMedia;
    private bool _transcribingVoice;
    internal sealed record ComposerVoiceAnchor(string Context, long Visit, long TextRevision, int Position);

    private ComposerVoiceAnchor? _offeredVoiceAnchor;
    private long _composerVoiceTextRevision;
    private sealed record VoiceSavedDraft(SqliteOrchestrationEngine Store, string Id, ComposerDraftWriteGuard? Thread,
        string? ProjectRevision = null, ComposerQueueAttachment[]? ProjectFiles = null);
    private (ComposerVoiceAnchor Anchor, RetainedComposerAudio Audio, string Language, VoiceSavedDraft? Saved, LocalDictationWord[] Vocabulary)? _pendingVoiceRetry;

    internal ComposerVoiceAnchor? OfferComposerVoiceCaret(int position)
    {
        if (IsComposerMediaActive || ComposerContextId is not { Length: > 0 } context ||
            (uint)position > (uint)ComposerText.Length) return null;
        return _offeredVoiceAnchor = new(context, _composerDraftVisit, _composerVoiceTextRevision, position);
    }

    internal void ReleaseComposerVoiceCaret(ComposerVoiceAnchor? offered)
    {
        if (ReferenceEquals(_offeredVoiceAnchor, offered)) _offeredVoiceAnchor = null;
    }

    private bool OwnsVoiceAnchor(ComposerVoiceAnchor anchor) =>
        anchor.Context == ComposerContextId && anchor.Visit == _composerDraftVisit &&
        anchor.TextRevision == _composerVoiceTextRevision;

    private bool TryCaptureVoiceSavedDraft(ComposerVoiceAnchor anchor, out VoiceSavedDraft? saved)
    {
        saved = null;
        if (PersistentEngine is not { } store) return true;
        // Capture the baseline now, not when an asynchronous transcript lands.
        // Save only the existing local edits pending for this exact visit.
        FlushComposerTextDraft();
        if (!OwnsVoiceAnchor(anchor)) return false;
        try
        {
            if (ActiveThread is { } thread)
            {
                var current = store.ReadComposerDraftWriteGuard(thread.ThreadId);
                if ((current.Body ?? "") != ComposerText) return false;
                saved = new(store, thread.ThreadId, current);
                return true;
            }
            if (DraftProject is not { IsArchived: false } project) return false;
            var currentProject = store.ReadProjectComposerDraft(project.Id);
            var revision = _projectComposerDraftRevisions.GetValueOrDefault(project.Id);
            if (currentProject?.Revision != revision || (currentProject?.Body ?? "") != ComposerText ||
                currentProject?.Attachments.Any(file => file.Hash.Length != 64) == true) return false;
            saved = new(store, project.Id, null, revision, currentProject?.Attachments.ToArray() ?? []);
            return true;
        }
        catch (DbException) { return false; }
    }

    private bool CommitVoiceTranscript(ComposerVoiceAnchor anchor, VoiceSavedDraft? saved, string text)
    {
        if (!OwnsVoiceAnchor(anchor)) return false;
        if (saved is null)
        {
            ComposerText = text;
            return true;
        }
        if (!ReferenceEquals(saved.Store, PersistentEngine) || _pendingComposerTextDraft is not null) return false;
        try
        {
            if (saved.Thread is { } exact)
            {
                if (ActiveThread?.ThreadId != saved.Id ||
                    !saved.Store.TryReplaceComposerDraftBody(saved.Id, exact, text)) return false;
                _composerTextDraftRetries.Remove(saved.Id);
            }
            else
            {
                if (ActiveThread is not null || DraftProject is not { IsArchived: false } project ||
                    project.Id != saved.Id || _projectComposerDraftRevisions.GetValueOrDefault(project.Id) != saved.ProjectRevision)
                    return false;
                var revision = saved.Store.WriteProjectComposerDraft(project.Id, text, saved.ProjectRevision, saved.ProjectFiles);
                if (revision is null) return false;
                RememberProjectComposerRevision(project.Id, revision);
            }
        }
        catch (DbException) { return false; }
        // This published transcript is an edit, not a draft restoration. Do
        // not let a delayed sidebar park navigate away after this edit lands.
        _pendingSidebarPark = null;
        SetComposerDraftFields(text, ReplyDraft, persist: false);
        if (saved.Thread is null) RefreshSidebarProjectDraftRows();
        return true;
    }

    private void ReportChangedVoiceDraft() =>
        AttachmentFeedback = UiText.T("草稿在听写期间已更改，转录未插入。请重新录音。");

    private bool HasOwnedVoiceRetry => _pendingVoiceRetry is { } pending &&
        pending.Anchor.Context == ComposerContextId && pending.Anchor.Visit == _composerDraftVisit;

    private void ClearVoiceRetry()
    {
        if (_pendingVoiceRetry is not { } pending) return;
        _pendingVoiceRetry = null;
        pending.Audio.Dispose();
        NotifyComposerMedia();
    }

    private void InvalidateComposerVoice()
    {
        _offeredVoiceAnchor = null;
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
        { Hold: { Ready: false } } => UiText.T("正在启动本机录音…"),
        { Hold: not null } => UiText.T("正在录音…松开快捷键转写"),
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

    private ComposerMediaSession? BeginComposerMedia(bool voice, bool retrying = false) =>
        BeginComposerMediaSession(voice, retrying, hold: null);

    private ComposerMediaSession? BeginComposerMediaSession(bool voice, bool retrying, VoiceHold? hold)
    {
        if (_composerMedia is not null || _hostLifetime.IsCancellationRequested ||
            ComposerContextId is not { Length: > 0 } context || IsStaticPreview || IsScheduledWorker) return null;
        var active = new ComposerMediaSession(context, _composerDraftVisit, _hostLifetime.Token, voice) { Hold = hold };
        _composerMedia = active;
        _transcribingVoice = retrying;
        IsRecordingVoice = voice && !retrying && hold is null;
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

    internal bool OwnsVoiceHold(VoiceHold hold) =>
        _composerMedia is { } active && ReferenceEquals(active.Hold, hold) && OwnsMediaDraft(active);

    internal bool CanStartVoiceHold => Settings.HoldLocalDictation && _mediaCapture.VoiceAvailable &&
        _composerMedia is null && !HasOwnedVoiceRetry && !IsAttachmentImporting && !_hostLifetime.IsCancellationRequested &&
        ComposerContextId is { Length: > 0 } && !IsStaticPreview && !IsScheduledWorker;

    internal Task StartVoiceHoldAsync(VoiceHold hold, int caret)
    {
        if (!CanStartVoiceHold || (uint)caret > (uint)ComposerText.Length) return Task.CompletedTask;
        return RecordVoiceAsync(hold, new(ComposerContextId!, _composerDraftVisit, _composerVoiceTextRevision, caret));
    }

    internal void ReleaseVoiceHold(VoiceHold hold)
    {
        if (!OwnsVoiceHold(hold) || hold.Released || _composerMedia is not { } active) return;
        hold.Released = true;
        if (hold.Ready) FinishVoiceCapture(active);
    }

    internal void CancelVoiceHold(VoiceHold hold)
    {
        if (OwnsVoiceHold(hold)) CancelComposerMedia();
    }

    private void FinishVoiceCapture(ComposerMediaSession active)
    {
        if (_transcribingVoice || !OwnsMediaDraft(active)) return;
        _transcribingVoice = true;
        IsRecordingVoice = false;
        active.Finish.Cancel();
        NotifyComposerMedia();
    }

    private async Task MarkVoiceHoldReadyAsync(ComposerMediaSession active, VoiceHold hold, CancellationToken startup)
    {
        var observed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                if (startup.IsCancellationRequested || !OwnsVoiceHold(hold)) return;
                hold.Ready = true;
                if (hold.Released) FinishVoiceCapture(active);
                else
                {
                    IsRecordingVoice = true;
                    NotifyComposerMedia();
                }
            }
            finally { observed.TrySetResult(); }
        });
        await observed.Task.WaitAsync(startup).ConfigureAwait(false);
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task ToggleVoiceAsync()
    {
        if (_composerMedia is { } current)
        {
            if (current.Voice && current.Hold is null) FinishVoiceCapture(current);
            return Task.CompletedTask;
        }
        var offered = _offeredVoiceAnchor;
        _offeredVoiceAnchor = null;
        return RecordVoiceAsync(hold: null, offered);
    }

    private async Task RecordVoiceAsync(VoiceHold? hold, ComposerVoiceAnchor? offered)
    {
        if (!_mediaCapture.VoiceAvailable)
        {
            AttachmentFeedback = UiText.T(VoiceUnavailableMessage);
            return;
        }
        if (_pendingVoiceRetry is not null && !HasOwnedVoiceRetry) ClearVoiceRetry();
        var retry = _pendingVoiceRetry;
        if (ComposerContextId is not { Length: > 0 } context) return;
        var anchor = retry?.Anchor ?? offered ??
            new ComposerVoiceAnchor(context, _composerDraftVisit, _composerVoiceTextRevision, ComposerText.Length);
        if (!OwnsVoiceAnchor(anchor))
        {
            ClearVoiceRetry();
            ReportChangedVoiceDraft();
            return;
        }
        var saved = retry?.Saved;
        if (retry is null && !TryCaptureVoiceSavedDraft(anchor, out saved))
        {
            ReportChangedVoiceDraft();
            return;
        }
        var language = retry?.Language ?? Settings.ReadComposerPreferences().VoiceLanguage;
        if (IsAttachmentImporting) return;
        var session = hold is null
            ? BeginComposerMedia(voice: true, retrying: retry is not null)
            : BeginComposerMediaSession(voice: true, retrying: retry is not null, hold: hold);
        if (session is not { } active) return;
        var vocabulary = retry?.Vocabulary ?? Settings.CaptureVoiceVocabulary();
        var pending = retry?.Audio;
        _pendingVoiceRetry = null;
        ComposerVoiceResult? result = null;
        try
        {
            var media = _mediaCapture;
            // Read only after the existing explicit capture gesture. An
            // explicit device must still resolve, never silently redirect
            // recording to the default. Retained PCM retry does not reopen it.
            var preference = pending is null ? Settings.ReadLinuxMicrophonePreference() : null;
            result = await Task.Run(async () =>
            {
                if (pending is not null) return await media.RetryTranscriptionAsync(pending, active.Stop.Token);
                var desired = preference?.Device?.Id;
                if (preference is { CanUseSystemDefault: false })
                {
                    if (desired is not { } selected || !OperatingSystem.IsLinux())
                        return new ComposerVoiceResult(ComposerMediaStatus.Unavailable);

                    LinuxMicrophoneInventory inventory;
                    try { inventory = await LinuxDictationMicrophoneReader.ReadAsync(active.Stop.Token); }
                    catch (OperationCanceledException) when (active.Stop.IsCancellationRequested)
                    { return new ComposerVoiceResult(ComposerMediaStatus.Canceled); }
                    if (inventory.Status != LinuxMicrophoneInventoryStatus.Complete ||
                        !inventory.Devices.Any(device => device.Id == selected))
                        return new ComposerVoiceResult(ComposerMediaStatus.Unavailable);
                }
                return await media.RecordAndTranscribeAsync(language, active.Finish.Token, active.Stop.Token,
                    hold is null ? null : token => MarkVoiceHoldReadyAsync(active, hold, token), desired);
            });
            if (!OwnsMediaDraft(active)) return;
            if (!OwnsVoiceAnchor(anchor))
            {
                ReportChangedVoiceDraft();
                return;
            }
            if (result is { Status: ComposerMediaStatus.Ready, Text: { Length: > 0 } transcript })
            {
                if (!ComposerTranscriptSpacing.TryInsert(ComposerText, anchor.Position,
                        LocalDictationVocabulary.Apply(transcript, vocabulary), language, out var text) ||
                    !CommitVoiceTranscript(anchor, saved, text))
                    ReportChangedVoiceDraft();
                return;
            }
            if (result.Retry is { } sameCapture)
            {
                _pendingVoiceRetry = (anchor, sameCapture, language, saved, vocabulary);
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

    internal bool CanStartComposerCaptureShortcut => OperatingSystem.IsLinux() &&
        _mediaCapture.ScreenshotAvailable && _composerMedia is null && !IsAttachmentImporting &&
        Attachments.Count < ComposerAttachment.MaxCount && !_hostLifetime.IsCancellationRequested &&
        ComposerContextId is { Length: > 0 } && !IsStaticPreview && !IsScheduledWorker;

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

    internal bool TryCancelOwnedVoiceRecordingFromShortcut()
    {
        if (!OperatingSystem.IsLinux() || IsOrchestrationClosing || !IsRecordingVoice ||
            _composerMedia is not { Voice: true } active || !OwnsMediaDraft(active))
            return false;
        CancelComposerMedia();
        return true;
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
