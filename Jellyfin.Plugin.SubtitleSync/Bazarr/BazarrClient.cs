using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.SubtitleSync.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.SubtitleSync.Bazarr;

/// <summary>
/// Minimal client for the Bazarr REST API.
/// </summary>
public class BazarrClient
{
    private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(10);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<BazarrClient> _logger;
    private readonly SemaphoreSlim _cacheLock = new(1, 1);

    private List<JsonElement>? _movies;
    private DateTime _moviesLoaded;
    private List<JsonElement>? _series;
    private DateTime _seriesLoaded;

    /// <summary>
    /// Initializes a new instance of the <see cref="BazarrClient"/> class.
    /// </summary>
    /// <param name="httpClientFactory">HTTP client factory.</param>
    /// <param name="logger">Logger.</param>
    public BazarrClient(IHttpClientFactory httpClientFactory, ILogger<BazarrClient> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    private static PluginConfiguration Config => Plugin.Instance?.Configuration ?? new PluginConfiguration();

    /// <summary>
    /// Finds a movie in Bazarr by IMDb id or video file name.
    /// </summary>
    /// <param name="imdbId">IMDb id (may be null).</param>
    /// <param name="videoPath">Jellyfin path of the video file.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The Bazarr media, or null.</returns>
    public async Task<BazarrMedia?> FindMovieAsync(string? imdbId, string? videoPath, CancellationToken cancellationToken)
    {
        var movies = await GetMoviesAsync(cancellationToken).ConfigureAwait(false);
        var fileName = FileName(videoPath);

        var match = movies.FirstOrDefault(m => fileName is not null && string.Equals(FileName(Str(m, "path")), fileName, StringComparison.OrdinalIgnoreCase));
        if (match.ValueKind == JsonValueKind.Undefined && !string.IsNullOrEmpty(imdbId))
        {
            match = movies.FirstOrDefault(m => string.Equals(Str(m, "imdbId"), imdbId, StringComparison.OrdinalIgnoreCase));
        }

        return match.ValueKind == JsonValueKind.Undefined ? null : ToMedia(match, "movie", "radarrId");
    }

    /// <summary>
    /// Finds an episode in Bazarr by series ids + season/episode number, or by file name.
    /// </summary>
    /// <param name="tvdbId">TVDB id of the series (may be null).</param>
    /// <param name="imdbId">IMDb id of the series (may be null).</param>
    /// <param name="seriesPath">Jellyfin folder of the series (may be null).</param>
    /// <param name="season">Season number.</param>
    /// <param name="episode">Episode number.</param>
    /// <param name="videoPath">Jellyfin path of the video file.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The Bazarr media, or null.</returns>
    public async Task<BazarrMedia?> FindEpisodeAsync(string? tvdbId, string? imdbId, string? seriesPath, int? season, int? episode, string? videoPath, CancellationToken cancellationToken)
    {
        var allSeries = await GetSeriesAsync(cancellationToken).ConfigureAwait(false);
        var folder = FileName(seriesPath);

        var series = allSeries.FirstOrDefault(s => !string.IsNullOrEmpty(tvdbId) && Num(s, "tvdbId")?.ToString(CultureInfo.InvariantCulture) == tvdbId);
        if (series.ValueKind == JsonValueKind.Undefined && !string.IsNullOrEmpty(imdbId))
        {
            series = allSeries.FirstOrDefault(s => string.Equals(Str(s, "imdbId"), imdbId, StringComparison.OrdinalIgnoreCase));
        }

        if (series.ValueKind == JsonValueKind.Undefined && folder is not null)
        {
            series = allSeries.FirstOrDefault(s => string.Equals(FileName(Str(s, "path")), folder, StringComparison.OrdinalIgnoreCase));
        }

        if (series.ValueKind == JsonValueKind.Undefined)
        {
            return null;
        }

        var seriesId = Num(series, "sonarrSeriesId");
        using var doc = await GetAsync($"/api/episodes?seriesid%5B%5D={seriesId}", cancellationToken).ConfigureAwait(false);
        var episodes = doc.RootElement.GetProperty("data").EnumerateArray().Select(e => e.Clone()).ToList();

        var fileName = FileName(videoPath);
        var match = episodes.FirstOrDefault(e => fileName is not null && string.Equals(FileName(Str(e, "path")), fileName, StringComparison.OrdinalIgnoreCase));
        if (match.ValueKind == JsonValueKind.Undefined && season.HasValue && episode.HasValue)
        {
            match = episodes.FirstOrDefault(e => Num(e, "season") == season && Num(e, "episode") == episode);
        }

        return match.ValueKind == JsonValueKind.Undefined ? null : ToMedia(match, "episode", "sonarrEpisodeId");
    }

    /// <summary>
    /// Asks Bazarr to sync one external subtitle file. Blocks until Bazarr answers.
    /// </summary>
    /// <param name="media">The movie or episode.</param>
    /// <param name="subtitle">The subtitle to sync.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task.</returns>
    public async Task SyncAsync(BazarrMedia media, BazarrSubtitle subtitle, CancellationToken cancellationToken)
    {
        var c = Config;
        var query = new Dictionary<string, string>
        {
            ["action"] = "sync",
            ["language"] = subtitle.Language,
            ["path"] = subtitle.Path,
            ["type"] = media.Type,
            ["id"] = media.Id.ToString(CultureInfo.InvariantCulture),
            ["forced"] = subtitle.Forced ? "True" : "False",
            ["hi"] = subtitle.HearingImpaired ? "True" : "False",
            ["max_offset_seconds"] = c.MaxOffsetSeconds.ToString(CultureInfo.InvariantCulture),
            ["no_fix_framerate"] = c.NoFixFramerate ? "True" : "False",
            ["gss"] = c.GoldenSectionSearch ? "True" : "False",
        };
        var qs = string.Join('&', query.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value)}"));

        using var request = CreateRequest(HttpMethod.Patch, "/api/subtitles?" + qs);
        using var client = CreateClient(TimeSpan.FromMinutes(20));
        using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            throw new HttpRequestException($"Bazarr returned {(int)response.StatusCode}: {body}");
        }
    }

    /// <summary>
    /// Lists Bazarr's background jobs.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The jobs.</returns>
    public async Task<IReadOnlyList<BazarrJob>> GetJobsAsync(CancellationToken cancellationToken)
    {
        using var doc = await GetAsync("/api/system/jobs", cancellationToken).ConfigureAwait(false);
        var jobs = new List<BazarrJob>();
        foreach (var j in doc.RootElement.GetProperty("data").EnumerateArray())
        {
            jobs.Add(new BazarrJob(
                Num(j, "job_id") ?? 0,
                Str(j, "job_name") ?? string.Empty,
                Str(j, "status") ?? string.Empty,
                Dbl(j, "progress_value"),
                Dbl(j, "progress_max")));
        }

        return jobs;
    }

    /// <summary>
    /// Gets the descriptions of Bazarr's sync history entries for one subtitle language of a movie/episode, newest first.
    /// </summary>
    /// <param name="media">The movie or episode.</param>
    /// <param name="language">ISO 639-1 code.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Descriptions like "English subtitles synchronization ended with an offset of -2.4 seconds …".</returns>
    public async Task<IReadOnlyList<string>> GetSyncHistoryAsync(BazarrMedia media, string language, CancellationToken cancellationToken)
    {
        var (path, idField) = media.Type == "movie" ? ("/api/movies/history", "radarrId") : ("/api/episodes/history", "sonarrEpisodeId");
        using var doc = await GetAsync(path + "?start=0&length=200", cancellationToken).ConfigureAwait(false);
        var result = new List<string>();
        foreach (var h in doc.RootElement.GetProperty("data").EnumerateArray())
        {
            if (Num(h, "action") == 5 && Num(h, idField) == media.Id
                && h.TryGetProperty("language", out var lang) && string.Equals(Str(lang, "code2"), language, StringComparison.OrdinalIgnoreCase))
            {
                result.Add(Str(h, "description") ?? string.Empty);
            }
        }

        return result;
    }

    /// <summary>
    /// Applies a Bazarr subtitle modification, e.g. "shift_offset(h=0,m=0,s=-2,ms=-400)". Blocks until done.
    /// </summary>
    /// <param name="media">The movie or episode.</param>
    /// <param name="subtitle">The subtitle file.</param>
    /// <param name="mod">The modification.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task.</returns>
    public async Task ApplyModAsync(BazarrMedia media, BazarrSubtitle subtitle, string mod, CancellationToken cancellationToken)
    {
        var query = new Dictionary<string, string>
        {
            ["action"] = mod,
            ["language"] = subtitle.Language,
            ["path"] = subtitle.Path,
            ["type"] = media.Type,
            ["id"] = media.Id.ToString(CultureInfo.InvariantCulture),
            ["forced"] = subtitle.Forced ? "True" : "False",
            ["hi"] = subtitle.HearingImpaired ? "True" : "False",
        };
        var qs = string.Join('&', query.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value)}"));
        using var request = CreateRequest(HttpMethod.Patch, "/api/subtitles?" + qs);
        using var client = CreateClient(TimeSpan.FromMinutes(5));
        using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            throw new HttpRequestException($"Bazarr returned {(int)response.StatusCode}: {body}");
        }
    }

    /// <summary>
    /// Checks the connection to Bazarr.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The Bazarr version.</returns>
    public async Task<string> TestAsync(CancellationToken cancellationToken)
    {
        using var doc = await GetAsync("/api/system/status", cancellationToken).ConfigureAwait(false);
        return doc.RootElement.GetProperty("data").TryGetProperty("bazarr_version", out var v) ? v.GetString() ?? "?" : "?";
    }

    /// <summary>
    /// Clears the cached movie and series lists.
    /// </summary>
    public void ClearCache()
    {
        _movies = null;
        _series = null;
    }

    private static string? FileName(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        return Path.GetFileName(path.Replace('\\', '/').TrimEnd('/').Split('/').Last());
    }

    private static string? Str(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int? Num(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v))
        {
            return null;
        }

        return v.ValueKind switch
        {
            JsonValueKind.Number => v.GetInt32(),
            JsonValueKind.String when int.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) => i,
            _ => null
        };
    }

    private static double? Dbl(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v))
        {
            return null;
        }

        return v.ValueKind switch
        {
            JsonValueKind.Number => v.GetDouble(),
            JsonValueKind.String when double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => d,
            _ => null
        };
    }

    private static BazarrMedia ToMedia(JsonElement e, string type, string idField)
    {
        var subs = new List<BazarrSubtitle>();
        if (e.TryGetProperty("subtitles", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var s in arr.EnumerateArray())
            {
                var path = Str(s, "path");
                var code = Str(s, "code2");
                if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(code))
                {
                    continue; // embedded subtitle: nothing to sync
                }

                subs.Add(new BazarrSubtitle(
                    code,
                    Str(s, "code3"),
                    path,
                    s.TryGetProperty("forced", out var f) && f.ValueKind == JsonValueKind.True,
                    s.TryGetProperty("hi", out var h) && h.ValueKind == JsonValueKind.True));
            }
        }

        return new BazarrMedia(type, Num(e, idField) ?? 0, Str(e, "title") ?? Str(e, "path") ?? "?", Str(e, "path"), subs);
    }

    private async Task<List<JsonElement>> GetMoviesAsync(CancellationToken cancellationToken)
    {
        await _cacheLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_movies is null || DateTime.UtcNow - _moviesLoaded > CacheDuration)
            {
                using var doc = await GetAsync("/api/movies?start=0&length=-1", cancellationToken).ConfigureAwait(false);
                _movies = doc.RootElement.GetProperty("data").EnumerateArray().Select(m => m.Clone()).ToList();
                _moviesLoaded = DateTime.UtcNow;
                _logger.LogDebug("Loaded {Count} movies from Bazarr", _movies.Count);
            }

            return _movies;
        }
        finally
        {
            _cacheLock.Release();
        }
    }

    private async Task<List<JsonElement>> GetSeriesAsync(CancellationToken cancellationToken)
    {
        await _cacheLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_series is null || DateTime.UtcNow - _seriesLoaded > CacheDuration)
            {
                using var doc = await GetAsync("/api/series?start=0&length=-1", cancellationToken).ConfigureAwait(false);
                _series = doc.RootElement.GetProperty("data").EnumerateArray().Select(m => m.Clone()).ToList();
                _seriesLoaded = DateTime.UtcNow;
                _logger.LogDebug("Loaded {Count} series from Bazarr", _series.Count);
            }

            return _series;
        }
        finally
        {
            _cacheLock.Release();
        }
    }

    private async Task<JsonDocument> GetAsync(string pathAndQuery, CancellationToken cancellationToken)
    {
        using var request = CreateRequest(HttpMethod.Get, pathAndQuery);
        using var client = CreateClient(TimeSpan.FromMinutes(3));
        using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string pathAndQuery)
    {
        var c = Config;
        if (string.IsNullOrWhiteSpace(c.BazarrApiKey))
        {
            throw new InvalidOperationException("Bazarr API key is not configured.");
        }

        var request = new HttpRequestMessage(method, c.BazarrUrl.TrimEnd('/') + pathAndQuery);
        request.Headers.Add("X-API-KEY", c.BazarrApiKey);
        return request;
    }

    private HttpClient CreateClient(TimeSpan timeout)
    {
        var client = _httpClientFactory.CreateClient();
        client.Timeout = timeout;
        return client;
    }
}
