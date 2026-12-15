using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace LyricsTP;

internal sealed record Track(string Title, string Artist, string Album);
internal sealed record LyricLine(double Seconds, string Text);

internal static partial class Lrc
{
    [GeneratedRegex(@"\[(?<minutes>\d+):(?<seconds>[0-5]\d(?:[.]\d+)?)\]")]
    private static partial Regex Timestamp();

    [GeneratedRegex(@"^\[offset:\s*(?<milliseconds>[+-]?\d+)\s*\]", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex Offset();

    public static LyricLine[] Parse(string source)
    {
        var lines = new List<LyricLine>();
        var offset = Offset().Match(source);
        double offsetSeconds = 0;
        if (offset.Success && int.TryParse(offset.Groups["milliseconds"].Value,
                NumberStyles.Integer, CultureInfo.InvariantCulture, out int milliseconds))
            offsetSeconds = milliseconds / 1000d;

        foreach (string rawLine in source.Split('\n'))
        {
            string line = rawLine.Trim();
            int end = 0;
            var times = new List<double>();
            foreach (Match match in Timestamp().Matches(line))
            {
                if (match.Index != end)
                    break;

                end = match.Index + match.Length;
                if (int.TryParse(match.Groups["minutes"].Value, NumberStyles.None,
                        CultureInfo.InvariantCulture, out int minutes) &&
                    double.TryParse(match.Groups["seconds"].Value, NumberStyles.AllowDecimalPoint,
                        CultureInfo.InvariantCulture, out double seconds))
                    times.Add(Math.Max(0, minutes * 60d + seconds - offsetSeconds));
            }

            foreach (double time in times)
                lines.Add(new LyricLine(time, line[end..].Trim()));
        }

        return lines.OrderBy(line => line.Seconds).ToArray();
    }

    public static int ActiveIndex(LyricLine[] lines, double seconds)
    {
        int first = 0;
        int end = lines.Length;
        while (first < end)
        {
            int middle = first + (end - first) / 2;
            if (lines[middle].Seconds <= seconds)
                first = middle + 1;
            else
                end = middle;
        }

        return first - 1;
    }
}

internal sealed class LyricsClient : IDisposable
{
    private record Result(string TrackName, string ArtistName, string AlbumName,
        double Duration, bool Instrumental, string? SyncedLyrics);

    private readonly HttpClient http = new()
    {
        BaseAddress = new Uri("https://lrclib.net/"),
        Timeout = TimeSpan.FromSeconds(12)
    };
    private readonly SemaphoreSlim requestGate = new(1);
    private DateTimeOffset nextRequest;

    public LyricsClient() => http.DefaultRequestHeaders.UserAgent.ParseAdd("LyricsTP/0.1.0");

    public async Task<(LyricLine[] Lines, bool Instrumental)> FindAsync(
        Track track, double duration, CancellationToken cancellation)
    {
        await requestGate.WaitAsync(cancellation);
        try
        {
            string query = $"track_name={Uri.EscapeDataString(track.Title)}&artist_name={Uri.EscapeDataString(track.Artist)}";
            string signature = query;
            if (track.Album.Length > 0)
                signature += $"&album_name={Uri.EscapeDataString(track.Album)}";
            if (duration is >= 1 and <= 3600)
                signature += $"&duration={duration.ToString("0.###", CultureInfo.InvariantCulture)}";

            Result? exact = await GetAsync<Result>($"api/get?{signature}", cancellation);
            if (exact?.Instrumental == true)
                return ([], true);

            var exactLines = Lrc.Parse(exact?.SyncedLyrics ?? "");
            if (exactLines.Length > 0)
                return (exactLines, false);

            Result[] alternatives = await GetAsync<Result[]>($"api/search?{query}", cancellation) ?? [];
            var match = alternatives
                .Where(result => !string.IsNullOrWhiteSpace(result.SyncedLyrics))
                .Where(result => Equal(result.TrackName, track.Title) && Equal(result.ArtistName, track.Artist))
                .Where(result => duration <= 0 || Math.Abs(result.Duration - duration) <= 2)
                .Where(result => duration > 0 || (track.Album.Length > 0 && Equal(result.AlbumName, track.Album)))
                .OrderByDescending(result => Equal(result.AlbumName, track.Album))
                .ThenBy(result => duration > 0 ? Math.Abs(result.Duration - duration) : 0)
                .FirstOrDefault();

            return (Lrc.Parse(match?.SyncedLyrics ?? ""), false);
        }
        finally
        {
            requestGate.Release();
        }
    }

    private static bool Equal(string? left, string right) =>
        string.Equals(left?.Trim(), right, StringComparison.OrdinalIgnoreCase);

    private async Task<T?> GetAsync<T>(string uri, CancellationToken cancellation) where T : class
    {
        for (int attempt = 0; ; attempt++)
        {
            var delay = nextRequest - DateTimeOffset.UtcNow;
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, cancellation);

            using var response = await http.GetAsync(uri, cancellation);
            var now = DateTimeOffset.UtcNow;
            nextRequest = now.AddMilliseconds(300);
            if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
            {
                var retry = response.Headers.RetryAfter;
                var after = retry?.Date ?? now + (retry?.Delta ?? TimeSpan.FromSeconds(2));
                if (after > nextRequest)
                    nextRequest = after.AddMilliseconds(Random.Shared.Next(300));
                if (attempt == 0 && nextRequest - now <= TimeSpan.FromSeconds(15))
                    continue;
            }

            if (response.StatusCode == HttpStatusCode.NotFound)
                return null;
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<T>(cancellation);
        }
    }

    public void Dispose() => http.Dispose();
}
