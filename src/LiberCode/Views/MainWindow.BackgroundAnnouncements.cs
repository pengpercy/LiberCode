using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class MainWindow
{
    private static readonly TimeSpan BackgroundAnnouncementQuietTime = TimeSpan.FromMilliseconds(250);
    private const int BackgroundAnnouncementQueueLimit = 8;
    private TimeProvider _backgroundAnnouncementClock = TimeProvider.System;
    private readonly Queue<string> _pendingBackgroundAnnouncements = new();
    private MainWindowViewModel? _backgroundAnnouncementOwner;
    private ITimer? _backgroundAnnouncementTimer;
    private long _backgroundAnnouncementRevision;
    private long _lastBackgroundAnnouncementActivity;
    private (string Thread, string Run, long Visit, bool Finished)? _foregroundThreadActivity;

    private void ClearForegroundThreadActivity()
    {
        _foregroundThreadActivity = null;
        ForegroundThreadActivityRegion.Clear();
    }

    private void AnnounceForegroundThreadActivity(MainWindowViewModel owner, string thread, string run, bool? completed)
    {
        // A notification represents an exact turn seen start in this visible visit,
        // not a thread snapshot or a transport's message text.
        var mayAnnounce = OwnsBackgroundAnnouncements(owner) && !owner.IsImportedPreview &&
            !owner.IsStaticPreview && !owner.IsProjectDraftOpen && owner.IsAssistantProgressHostOpen &&
            owner.Settings.AnnounceAssistantProgress && owner.ActiveThread?.ThreadId == thread;
        if (completed is null)
        {
            if (!mayAnnounce) return;
            var current = (Thread: thread, Run: run, Visit: owner.ComposerDraftVisit, Finished: false);
            if (_foregroundThreadActivity is { } seen && seen.Thread == thread && seen.Run == run) return;
            _foregroundThreadActivity = current;
            ForegroundThreadActivityRegion.Announce(UiText.T("运行中"));
            return;
        }
        if (_foregroundThreadActivity is not { Finished: false } started || started.Thread != thread || started.Run != run) return;
        if (completed == true && mayAnnounce && started.Visit == owner.ComposerDraftVisit)
        {
            // Retain ownership while the accessible name is exposed, so navigation
            // can clear it without emitting another announcement.
            _foregroundThreadActivity = (started.Thread, started.Run, started.Visit, true);
            ForegroundThreadActivityRegion.Announce(UiText.T("已完成"));
        }
        else ClearForegroundThreadActivity();
    }

    private bool OwnsBackgroundAnnouncements(MainWindowViewModel owner) =>
        ReferenceEquals(_workspace, owner) && IsActive && IsVisible && WindowState != WindowState.Minimized &&
        !owner.IsOverlayOpen && !owner.IsSettingsOpen;

    private void AnnounceBackgroundThread(MainWindowViewModel owner, string message, bool waitForFocus)
    {
        if (!OwnsBackgroundAnnouncements(owner)) return;
        if (!waitForFocus)
        {
            BackgroundThreadAnnouncementRegion.Announce(message);
            return;
        }

        if (!ReferenceEquals(_backgroundAnnouncementOwner, owner))
        {
            CancelPendingBackgroundAnnouncements();
            _backgroundAnnouncementOwner = owner;
        }
        if (_pendingBackgroundAnnouncements.Count == BackgroundAnnouncementQueueLimit)
            _pendingBackgroundAnnouncements.Dequeue();
        _pendingBackgroundAnnouncements.Enqueue(message);
        DelayBackgroundAnnouncements(owner);
    }

    private void DelayBackgroundAnnouncementsForFocus(object? sender, FocusChangedEventArgs args)
    {
        if (_backgroundAnnouncementOwner is { } owner && _pendingBackgroundAnnouncements.Count > 0 &&
            args.Source is Visual source && ReferenceEquals(TopLevel.GetTopLevel(source), this) &&
            OwnsBackgroundAnnouncements(owner))
            DelayBackgroundAnnouncements(owner);
    }

    private void DelayBackgroundAnnouncements(MainWindowViewModel owner)
    {
        _lastBackgroundAnnouncementActivity = _backgroundAnnouncementClock.GetTimestamp();
        ScheduleBackgroundAnnouncements(owner, BackgroundAnnouncementQuietTime);
    }

    private void ScheduleBackgroundAnnouncements(MainWindowViewModel owner, TimeSpan remaining)
    {
        var revision = ++_backgroundAnnouncementRevision;
        _backgroundAnnouncementTimer?.Dispose();
        _backgroundAnnouncementTimer = _backgroundAnnouncementClock.CreateTimer(_ =>
            Dispatcher.UIThread.Post(() => FlushBackgroundAnnouncements(owner, revision), DispatcherPriority.Background),
            null, remaining, Timeout.InfiniteTimeSpan);
    }

    private void FlushBackgroundAnnouncements(MainWindowViewModel owner, long revision)
    {
        if (revision != _backgroundAnnouncementRevision || !ReferenceEquals(_backgroundAnnouncementOwner, owner)) return;
        if (!OwnsBackgroundAnnouncements(owner))
        {
            CancelPendingBackgroundAnnouncements();
            return;
        }

        var elapsed = _backgroundAnnouncementClock.GetElapsedTime(_lastBackgroundAnnouncementActivity);
        if (elapsed < BackgroundAnnouncementQuietTime)
        {
            ScheduleBackgroundAnnouncements(owner, BackgroundAnnouncementQuietTime - elapsed);
            return;
        }
        var combined = string.Join(". ", _pendingBackgroundAnnouncements);
        CancelPendingBackgroundAnnouncements();
        if (combined.Length > 0) BackgroundThreadAnnouncementRegion.Announce(combined);
    }

    private void CancelPendingBackgroundAnnouncements()
    {
        ++_backgroundAnnouncementRevision;
        _pendingBackgroundAnnouncements.Clear();
        _backgroundAnnouncementOwner = null;
        _backgroundAnnouncementTimer?.Dispose();
        _backgroundAnnouncementTimer = null;
    }
}
