using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Threading;
using Windows.Media.Control;

namespace LyricsTP;

internal sealed class SpotifyPlayback(Dispatcher dispatcher) : IDisposable
{
    public event Action<Track?, double>? TrackChanged;
    public event Action? Unavailable;

    private GlobalSystemMediaTransportControlsSessionManager? manager;
    private GlobalSystemMediaTransportControlsSession? session;
    private Track? track;
    private int metadataRequest;
    private bool disposed;

    private DateTimeOffset timelineUpdated;
    private TimeSpan timelinePosition;
    private double anchorPosition;
    private long anchorTime;
    private double rate;
    private double duration;
    private bool hasTimeline;

    public async Task StartAsync()
    {
        try
        {
            var sessionManager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            if (disposed)
                return;

            manager = sessionManager;
            manager.SessionsChanged += SessionsChanged;
            SelectSession();
        }
        catch (Exception exception) when (exception is COMException or UnauthorizedAccessException)
        {
            Unavailable?.Invoke();
        }
    }

    public double? GetPosition()
    {
        if (session is null || track is null)
            return null;

        try
        {
            var timeline = session.GetTimelineProperties();
            var playback = session.GetPlaybackInfo();
            if (timeline is null || timeline.LastUpdatedTime.Year < 2000 || playback is null)
                return null;

            long now = Stopwatch.GetTimestamp();
            double newRate = playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing
                ? playback.PlaybackRate.GetValueOrDefault(1)
                : 0;

            if (!hasTimeline || timelineUpdated != timeline.LastUpdatedTime || timelinePosition != timeline.Position)
            {
                double age = Math.Max(0, (DateTimeOffset.UtcNow - timeline.LastUpdatedTime).TotalSeconds);
                anchorPosition = (timeline.Position - timeline.StartTime).TotalSeconds + age * newRate;
                anchorTime = now;
                timelineUpdated = timeline.LastUpdatedTime;
                timelinePosition = timeline.Position;
                duration = (timeline.EndTime - timeline.StartTime).TotalSeconds;
                hasTimeline = true;
            }
            else if (rate != newRate)
            {
                anchorPosition += Stopwatch.GetElapsedTime(anchorTime, now).TotalSeconds * rate;
                anchorTime = now;
            }

            rate = newRate;
            double position = anchorPosition + Stopwatch.GetElapsedTime(anchorTime, now).TotalSeconds * rate;
            return Math.Clamp(position, 0, duration > 0 ? duration : double.MaxValue);
        }
        catch (COMException)
        {
            return null;
        }
    }

    private void SessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args) =>
        dispatcher.InvokeAsync(SelectSession);

    private void SelectSession()
    {
        if (disposed || manager is null)
            return;

        try
        {
            var next = manager.GetSessions().FirstOrDefault(candidate =>
                candidate.SourceAppUserModelId.Contains("spotify", StringComparison.OrdinalIgnoreCase));

            if (Equals(session, next))
                return;

            if (session is not null)
                session.MediaPropertiesChanged -= MediaChanged;
            session = next;
            track = null;
            hasTimeline = false;
            metadataRequest++;
            TrackChanged?.Invoke(null, 0);

            if (next is not null)
            {
                next.MediaPropertiesChanged += MediaChanged;
                _ = ReadTrackAsync(next);
            }
        }
        catch (COMException)
        {
            Unavailable?.Invoke();
        }
    }

    private void MediaChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args) =>
        dispatcher.InvokeAsync(() =>
        {
            if (session is not null)
                _ = ReadTrackAsync(session);
        });

    private async Task ReadTrackAsync(GlobalSystemMediaTransportControlsSession current)
    {
        if (disposed || !Equals(session, current))
            return;

        int request = ++metadataRequest;
        try
        {
            var media = await current.TryGetMediaPropertiesAsync();
            if (disposed || request != metadataRequest)
                return;

            Track? next = string.IsNullOrWhiteSpace(media?.Title) || string.IsNullOrWhiteSpace(media.Artist)
                ? null
                : new Track(media.Title.Trim(), media.Artist.Trim(), media.AlbumTitle?.Trim() ?? "");
            if (next == track)
                return;

            track = next;
            hasTimeline = false;
            TrackChanged?.Invoke(next, next is null ? 0 : GetDuration(current));
        }
        catch (COMException)
        {
            if (!disposed && request == metadataRequest)
                Unavailable?.Invoke();
        }
    }

    private static double GetDuration(GlobalSystemMediaTransportControlsSession current)
    {
        try
        {
            var timeline = current.GetTimelineProperties();
            return timeline is null ? 0 : (timeline.EndTime - timeline.StartTime).TotalSeconds;
        }
        catch (COMException)
        {
            return 0;
        }
    }

    public void Dispose()
    {
        disposed = true;
        if (manager is not null)
            manager.SessionsChanged -= SessionsChanged;
        if (session is not null)
            session.MediaPropertiesChanged -= MediaChanged;
    }
}
