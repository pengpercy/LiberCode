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
