using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CrdlGui.Models;

namespace CrdlGui.Services;

/// <summary>Result of validating an <c>etp_rt</c> cookie via <c>/auth/v1/token</c> and decoding its JWT claims.</summary>
public sealed record AuthCheckResult
{
    private static readonly IReadOnlyList<string> EmptyBenefits = Array.Empty<string>();

    public bool Ok { get; init; }
    public bool Premium { get; init; }
    public bool IsBlockedByChallenge { get; init; }
    public bool IsAuthRejected { get; init; }
    public string? Country { get; init; }
    public string? ProfileType { get; init; }
    public string? AccountId { get; init; }
    public string? UserId { get; init; }
    public IReadOnlyList<string> Benefits { get; init; } = EmptyBenefits;
    public DateTimeOffset? AccessExpiresUtc { get; init; }
    public int? AccessExpiresInSeconds { get; init; }
    public int? StatusCode { get; init; }
    public string? Detail { get; init; }
    public string? Error { get; init; }

    public CheckEvent ToCheckEvent()
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(Country)) fields["country"] = Country;
        if (!string.IsNullOrEmpty(ProfileType)) fields["profile_type"] = ProfileType;
        if (!string.IsNullOrEmpty(AccountId)) fields["account_id"] = AccountId;
        if (!string.IsNullOrEmpty(UserId)) fields["user_id"] = UserId;
        if (Ok) fields["premium"] = Premium ? "true" : "false";
        if (IsBlockedByChallenge) fields["blocked_by_challenge"] = "true";
        if (Benefits.Count > 0) fields["benefits"] = string.Join(", ", Benefits);
        if (AccessExpiresUtc is { } exp) fields["access_expires"] = exp.UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        if (AccessExpiresInSeconds is { } expSec) fields["access_expires_in_s"] = expSec.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (StatusCode is { } sc) fields["status_code"] = sc.ToString(System.Globalization.CultureInfo.InvariantCulture);

        return new CheckEvent
        {
            Check = "auth",
            Ok = Ok,
            Detail = Detail,
            Error = Error,
            Fields = fields
        };
    }
}

/// <summary>Resolved CMS metadata for a series or watch URL/ID.</summary>
public sealed record ContentResolution
{
    public required string ContentType { get; init; }
    public required string ContentId { get; init; }
    public string SeriesId { get; init; } = "";
    public string SeriesTitle { get; init; } = "";
    public string SeasonId { get; init; } = "";
    public int SeasonNumber { get; init; }
    public int EpisodeNumber { get; init; }
    public string Title { get; init; } = "";
    public string Slug { get; init; } = "";
    public string Url { get; init; } = "";
}

/// <summary>Exception thrown when a Crunchyroll HTTP/API call fails (with secrets stripped).</summary>
public sealed class CrunchyrollApiException : Exception
{
    public HttpStatusCode? StatusCode { get; }
    public bool IsAuthRejected { get; }
    public bool IsBlockedByChallenge { get; }

    public CrunchyrollApiException(
        string message,
        HttpStatusCode? statusCode = null,
        bool isAuthRejected = false,
        Exception? innerException = null,
        bool isBlockedByChallenge = false)
        : base(message, innerException)
    {
        StatusCode = statusCode;
        IsBlockedByChallenge = isBlockedByChallenge;
        IsAuthRejected = isAuthRejected && !isBlockedByChallenge;
    }
}

/// <summary>
/// Pure C# Crunchyroll HTTP client covering auth checks, search, series/watch resolution,
/// season listing, and episode listing with in-memory token caching and single 401 refresh.
/// Never logs or embeds cookies or access tokens in exceptions.
/// </summary>
public sealed partial class CrunchyrollClient : IDisposable
{
    private const string TokenUrl = "https://www.crunchyroll.com/auth/v1/token";
    private const string BasicAuthValue = "bm9haWhkZXZtXzZpeWcwYThsMHE6";
    private const string UserAgent = "Mozilla/5.0 (X11; Linux x86_64; rv:147.0) Gecko/20100101 Firefox/147.0";

    [GeneratedRegex(@"Bearer\s+[A-Za-z0-9\-._~+/]+=*", RegexOptions.IgnoreCase)]
    private static partial Regex BearerTokenRegex();

    private static readonly string SharedDeviceId = Guid.NewGuid().ToString();

    private sealed record CachedToken(string AccessToken, string? AccountId);

    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly ConcurrentDictionary<string, CachedToken> _tokenCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _tokenLocks = new(StringComparer.Ordinal);

    public string DeviceId { get; }

    public CrunchyrollClient()
        : this(CreateDefaultHandler(), disposeHandler: true)
    {
    }

    public CrunchyrollClient(HttpMessageHandler handler, bool disposeHandler = false)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _httpClient = new HttpClient(handler, disposeHandler)
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
        _ownsHttpClient = true;
        DeviceId = SharedDeviceId;
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
            _httpClient.Dispose();

        foreach (var sem in _tokenLocks.Values)
            sem.Dispose();
    }

    public void ClearTokenCache() => _tokenCache.Clear();

    /// <summary>
    /// Validates an <c>etp_rt</c> cookie by exchanging it for an access token via
    /// <c>POST /auth/v1/token</c> and decoding the JWT payload claims.
    /// </summary>
    public async Task<AuthCheckResult> CheckAuthAsync(string? cookie, CancellationToken ct = default)
    {
        var normalizedCookie = NormalizeCookieOrNull(cookie);
        if (normalizedCookie is null)
        {
            return new AuthCheckResult
            {
                Ok = false,
                Error = "no cookie given",
                Detail = "pass etp_rt cookie value"
            };
        }

        if (ContainsLineBreak(normalizedCookie))
        {
            return new AuthCheckResult
            {
                Ok = false,
                Error = "cookie contains invalid control characters",
                Detail = "cookie format is invalid"
            };
        }

        try
        {
            var result = await FetchAndCacheTokenAsync(normalizedCookie, bypassCache: true, ct).ConfigureAwait(false);
            return BuildAuthSuccessResult(result.AccessToken, result.AccountId);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (CrunchyrollApiException ex)
        {
            return new AuthCheckResult
            {
                Ok = false,
                IsBlockedByChallenge = ex.IsBlockedByChallenge,
                IsAuthRejected = ex.IsAuthRejected && !ex.IsBlockedByChallenge,
                StatusCode = ex.StatusCode is { } sc ? (int)sc : null,
                Error = ex.Message,
                Detail = ex.IsBlockedByChallenge || ex.IsAuthRejected
                    ? ex.Message
                    : $"authentication failed: {ex.Message}"
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException)
        {
            var safeMsg = MaskSecrets(ex.Message, normalizedCookie);
            return new AuthCheckResult
            {
                Ok = false,
                Error = safeMsg,
                Detail = safeMsg
            };
        }
    }

    /// <summary>Searches series matching <paramref name="query"/> via Crunchyroll discover search.</summary>
    public async Task<List<SearchHit>> SearchSeriesAsync(
        string query,
        int limit,
        string cookie,
        CancellationToken ct = default)
    {
        var validCookie = RequireCookie(cookie);
        if (string.IsNullOrWhiteSpace(query))
            return new List<SearchHit>();

        if (limit <= 0)
            limit = 20;

        var endpoint =
            $"https://www.crunchyroll.com/content/v2/discover/search?q={Uri.EscapeDataString(query.Trim())}&n={limit}&type=series,top_results&ratings=true&preferred_audio_language=en-US&locale=en-US";

        var (resp, activeToken) = await SendAuthenticatedGetAsync(endpoint, validCookie, ct).ConfigureAwait(false);
        using (resp)
        {
            var body = await ReadBodyStringAsync(resp, validCookie, activeToken, ct).ConfigureAwait(false);

            if (IsChallengeResponse(resp, body))
                throw CreateChallengeException(resp.StatusCode);

            if (resp.StatusCode != HttpStatusCode.OK)
            {
                throw new CrunchyrollApiException(
                    $"search failed: HTTP {(int)resp.StatusCode}: {SummarizeErrorBody(body, validCookie, activeToken)}",
                    resp.StatusCode);
            }

            try
            {
                using var doc = JsonDocument.Parse(body);
                var hits = new List<SearchHit>(Math.Min(limit, 32));
                var seen = new HashSet<string>(StringComparer.Ordinal);

                if (!doc.RootElement.TryGetProperty("data", out var dataProp) || dataProp.ValueKind != JsonValueKind.Array)
                    return hits;

                foreach (var group in dataProp.EnumerateArray())
                {
                    if (!group.TryGetProperty("items", out var itemsProp) || itemsProp.ValueKind != JsonValueKind.Array)
                        continue;

                    foreach (var item in itemsProp.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Object) continue;
                        var type = GetString(item, "type");
                        var id = GetString(item, "id");
                        if (!string.Equals(type, "series", StringComparison.Ordinal) || string.IsNullOrEmpty(id))
                            continue;
                        if (!seen.Add(id))
                            continue;

                        var title = GetString(item, "title") ?? "";
                        var slug = GetString(item, "slug_title") ?? "";
                        var poster = ExtractPosterUrl(item);

                        hits.Add(new SearchHit
                        {
                            Id = id,
                            Title = title,
                            Slug = slug,
                            Url = BuildSeriesUrl(id, slug),
                            Poster = poster
                        });
                    }
                }

                return hits;
            }
            catch (JsonException ex)
            {
                throw new CrunchyrollApiException($"parse search response: {MaskSecrets(ex.Message, validCookie, activeToken)}");
            }
        }
    }

    /// <summary>
    /// Resolves a Crunchyroll <c>/series/&lt;id&gt;</c>, <c>/watch/&lt;id&gt;</c>, or bare content ID
    /// via <c>/content/v2/cms/objects/{id}</c>.
    /// </summary>
    public async Task<ContentResolution?> ResolveContentAsync(
        string idOrUrl,
        string cookie,
        CancellationToken ct = default)
    {
        var validCookie = RequireCookie(cookie);
        var (kind, id) = ExtractContentTarget(idOrUrl);
        if (string.IsNullOrEmpty(id))
            return null;

        var endpoint =
            $"https://www.crunchyroll.com/content/v2/cms/objects/{Uri.EscapeDataString(id)}?ratings=true&preferred_audio_language=ja-JP&locale=en-US";

        var (resp, activeToken) = await SendAuthenticatedGetAsync(endpoint, validCookie, ct).ConfigureAwait(false);
        using (resp)
        {
            if (resp.StatusCode == HttpStatusCode.NotFound)
                return null;

            var body = await ReadBodyStringAsync(resp, validCookie, activeToken, ct).ConfigureAwait(false);

            if (IsChallengeResponse(resp, body))
                throw CreateChallengeException(resp.StatusCode);

            if (resp.StatusCode != HttpStatusCode.OK)
            {
                throw new CrunchyrollApiException(
                    $"resolve content failed: HTTP {(int)resp.StatusCode}: {SummarizeErrorBody(body, validCookie, activeToken)}",
                    resp.StatusCode);
            }

            try
            {
                using var doc = JsonDocument.Parse(body);
                if (!doc.RootElement.TryGetProperty("data", out var dataProp) ||
                    dataProp.ValueKind != JsonValueKind.Array ||
                    dataProp.GetArrayLength() == 0)
                {
                    return null;
                }

                var item = dataProp[0];
                var objId = GetString(item, "id") ?? id;
                var objType = GetString(item, "type") ?? (string.IsNullOrEmpty(kind) ? "unknown" : kind);
                var title = GetString(item, "title") ?? "";
                var slug = GetString(item, "slug_title") ?? "";

                if (item.TryGetProperty("episode_metadata", out var epMeta) && epMeta.ValueKind == JsonValueKind.Object)
                {
                    var seriesId = GetString(epMeta, "series_id") ?? "";
                    var seriesTitle = GetString(epMeta, "series_title") ?? "";
                    var seasonId = GetString(epMeta, "season_id") ?? "";
                    var seasonNumber = GetInt(epMeta, "season_number");
                    var episodeNumber = GetInt(epMeta, "episode_number");

                    return new ContentResolution
                    {
                        ContentType = "episode",
                        ContentId = objId,
                        SeriesId = seriesId,
                        SeriesTitle = seriesTitle,
                        SeasonId = seasonId,
                        SeasonNumber = seasonNumber,
                        EpisodeNumber = episodeNumber,
                        Title = title,
                        Slug = slug,
                        Url = BuildWatchUrl(objId, slug)
                    };
                }

                if (string.Equals(objType, "series", StringComparison.OrdinalIgnoreCase))
                {
                    return new ContentResolution
                    {
                        ContentType = "series",
                        ContentId = objId,
                        SeriesId = objId,
                        SeriesTitle = title,
                        Title = title,
                        Slug = slug,
                        Url = BuildSeriesUrl(objId, slug)
                    };
                }

                return new ContentResolution
                {
                    ContentType = objType,
                    ContentId = objId,
                    Title = title,
                    Slug = slug,
                    Url = idOrUrl
                };
            }
            catch (JsonException ex)
            {
                throw new CrunchyrollApiException($"parse object metadata: {MaskSecrets(ex.Message, validCookie, activeToken)}");
            }
        }
    }

    /// <summary>
    /// Lists seasons for a series ID (or <c>/series/&lt;id&gt;</c> / <c>/watch/&lt;id&gt;</c> URL).
    /// Automatically resolves <c>/watch/&lt;id&gt;</c> episode IDs to their parent <c>series_id</c>.
    /// </summary>
    public async Task<List<SeasonEntry>> ListSeasonsAsync(
        string seriesIdOrUrl,
        string cookie,
        CancellationToken ct = default)
    {
        var validCookie = RequireCookie(cookie);
        var (kind, id) = ExtractContentTarget(seriesIdOrUrl);
        if (string.IsNullOrEmpty(id))
            throw new ArgumentException("Series or watch ID cannot be empty.", nameof(seriesIdOrUrl));

        var effectiveSeriesId = id;
        if (kind == "watch")
        {
            var resolved = await ResolveContentAsync(id, validCookie, ct).ConfigureAwait(false);
            if (resolved is null || string.IsNullOrEmpty(resolved.SeriesId))
            {
                throw new CrunchyrollApiException(
                    $"Could not resolve series ID for watch episode '{id}'.",
                    HttpStatusCode.NotFound);
            }
            effectiveSeriesId = resolved.SeriesId;
        }

        var (status, body, activeToken) = await FetchSeasonsRawAsync(effectiveSeriesId, validCookie, ct).ConfigureAwait(false);

        // If a bare ID came from a /watch/ URL without prefix and /series/{id}/seasons returned 404,
        // attempt resolving it as an episode object via /content/v2/cms/objects/{id}.
        if (kind != "watch" && status == HttpStatusCode.NotFound)
        {
            var resolved = await ResolveContentAsync(id, validCookie, ct).ConfigureAwait(false);
            if (resolved is not null &&
                !string.IsNullOrEmpty(resolved.SeriesId) &&
                !string.Equals(resolved.SeriesId, effectiveSeriesId, StringComparison.Ordinal))
            {
                effectiveSeriesId = resolved.SeriesId;
                (status, body, activeToken) = await FetchSeasonsRawAsync(effectiveSeriesId, validCookie, ct).ConfigureAwait(false);
            }
        }

        if (status != HttpStatusCode.OK)
        {
            throw new CrunchyrollApiException(
                $"list seasons failed: HTTP {(int)status}: {SummarizeErrorBody(body, validCookie, activeToken)}",
                status);
        }

        try
        {
            using var doc = JsonDocument.Parse(body);
            var seasons = new List<SeasonEntry>();

            if (!doc.RootElement.TryGetProperty("data", out var dataProp) || dataProp.ValueKind != JsonValueKind.Array)
                return seasons;

            foreach (var item in dataProp.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var seasonId = GetString(item, "id") ?? "";
                if (string.IsNullOrEmpty(seasonId)) continue;

                seasons.Add(new SeasonEntry
                {
                    Id = seasonId,
                    SeasonNumber = GetInt(item, "season_number"),
                    SeriesId = effectiveSeriesId
                });
            }

            return seasons;
        }
        catch (JsonException ex)
        {
            throw new CrunchyrollApiException($"parse seasons response: {MaskSecrets(ex.Message, validCookie, activeToken)}");
        }
    }

    /// <summary>Lists all episodes in a season along with per-dub GUIDs and subtitle locales.</summary>
    public async Task<List<EpisodeEntry>> ListEpisodesAsync(
        string seasonId,
        string cookie,
        CancellationToken ct = default)
    {
        var validCookie = RequireCookie(cookie);
        if (string.IsNullOrWhiteSpace(seasonId))
            throw new ArgumentException("Season ID cannot be empty.", nameof(seasonId));

        var id = seasonId.Trim();
        var endpoint =
            $"https://www.crunchyroll.com/content/v2/cms/seasons/{Uri.EscapeDataString(id)}/episodes?preferred_audio_language=ja-JP&locale=en-US";

        var (resp, activeToken) = await SendAuthenticatedGetAsync(endpoint, validCookie, ct).ConfigureAwait(false);
        using (resp)
        {
            var body = await ReadBodyStringAsync(resp, validCookie, activeToken, ct).ConfigureAwait(false);

            if (IsChallengeResponse(resp, body))
                throw CreateChallengeException(resp.StatusCode);

            if (resp.StatusCode != HttpStatusCode.OK)
            {
                throw new CrunchyrollApiException(
                    $"list episodes failed: HTTP {(int)resp.StatusCode}: {SummarizeErrorBody(body, validCookie, activeToken)}",
                    resp.StatusCode);
            }

            try
            {
                using var doc = JsonDocument.Parse(body);
                var episodes = new List<EpisodeEntry>();

                if (!doc.RootElement.TryGetProperty("data", out var dataProp) || dataProp.ValueKind != JsonValueKind.Array)
                    return episodes;

                foreach (var item in dataProp.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    var epId = GetString(item, "id") ?? "";
                    if (string.IsNullOrEmpty(epId)) continue;

                    var title = GetString(item, "title") ?? "";
                    var slug = GetString(item, "slug_title") ?? "";
                    var seriesId = GetString(item, "series_id") ?? "";
                    var seasonNum = GetInt(item, "season_number");
                    var epNum = GetInt(item, "episode_number");

                    var audio = new List<string>();
                    var audioGuid = new Dictionary<string, string>(StringComparer.Ordinal);
                    if (item.TryGetProperty("versions", out var versionsProp) && versionsProp.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var v in versionsProp.EnumerateArray())
                        {
                            if (v.ValueKind != JsonValueKind.Object) continue;
                            var locale = GetString(v, "audio_locale");
                            if (string.IsNullOrEmpty(locale)) continue;
                            var guid = GetString(v, "guid") ?? "";
                            if (!audioGuid.ContainsKey(locale))
                                audio.Add(locale);
                            audioGuid[locale] = guid;
                        }
                    }

                    var subs = new List<string>();
                    if (item.TryGetProperty("subtitle_locales", out var subsProp) && subsProp.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var s in subsProp.EnumerateArray())
                        {
                            if (s.ValueKind == JsonValueKind.String && s.GetString() is { Length: > 0 } loc)
                                subs.Add(loc);
                        }
                    }

                    episodes.Add(new EpisodeEntry
                    {
                        Id = epId,
                        Season = seasonNum,
                        Episode = epNum,
                        Title = title,
                        Slug = slug,
                        Url = BuildWatchUrl(epId, slug),
                        SeriesId = seriesId,
                        Audio = audio,
                        AudioGuid = audioGuid,
                        Subs = subs
                    });
                }

                return episodes;
            }
            catch (JsonException ex)
            {
                throw new CrunchyrollApiException($"parse episodes response: {MaskSecrets(ex.Message, validCookie, activeToken)}");
            }
        }
    }

    private async Task<(HttpStatusCode Status, string Body, string AccessToken)> FetchSeasonsRawAsync(
        string seriesId,
        string cookie,
        CancellationToken ct)
    {
        var endpoint =
            $"https://www.crunchyroll.com/content/v2/cms/series/{Uri.EscapeDataString(seriesId)}/seasons?force_locale=&preferred_audio_language=ja-JP&locale=en-US";

        var (resp, activeToken) = await SendAuthenticatedGetAsync(endpoint, cookie, ct).ConfigureAwait(false);
        using (resp)
        {
            var body = await ReadBodyStringAsync(resp, cookie, activeToken, ct).ConfigureAwait(false);
            if (IsChallengeResponse(resp, body))
                throw CreateChallengeException(resp.StatusCode);

            return (resp.StatusCode, body, activeToken);
        }
    }

    private async Task<(HttpResponseMessage Response, string AccessToken)> SendAuthenticatedGetAsync(
        string url,
        string cookie,
        CancellationToken ct)
    {
        var tokenInfo = await GetOrFetchTokenAsync(cookie, ct).ConfigureAwait(false);
        var resp = await SendSingleGetAsync(url, tokenInfo.AccessToken, cookie, ct).ConfigureAwait(false);

        if (HasCfMitigatedChallengeHeader(resp))
        {
            var status = resp.StatusCode;
            resp.Dispose();
            throw CreateChallengeException(status);
        }

        if (resp.StatusCode != HttpStatusCode.Unauthorized)
            return (resp, tokenInfo.AccessToken);

        if (IsHtmlMediaType(resp))
        {
            var body = await ReadBodyStringAsync(resp, cookie, tokenInfo.AccessToken, ct).ConfigureAwait(false);
            if (IsChallengeResponse(resp, body))
            {
                var status = resp.StatusCode;
                resp.Dispose();
                throw CreateChallengeException(status);
            }
        }

        resp.Dispose();

        // Refresh once on HTTP 401; if the refreshed token also 401s, fail cleanly.
        var refreshed = await RefreshTokenAsync(cookie, failedToken: tokenInfo.AccessToken, ct).ConfigureAwait(false);
        var retryResp = await SendSingleGetAsync(url, refreshed.AccessToken, cookie, ct).ConfigureAwait(false);
        if (HasCfMitigatedChallengeHeader(retryResp))
        {
            var status = retryResp.StatusCode;
            retryResp.Dispose();
            throw CreateChallengeException(status);
        }

        if (retryResp.StatusCode == HttpStatusCode.Unauthorized)
        {
            if (IsHtmlMediaType(retryResp))
            {
                var body = await ReadBodyStringAsync(retryResp, cookie, refreshed.AccessToken, ct).ConfigureAwait(false);
                if (IsChallengeResponse(retryResp, body))
                {
                    var status = retryResp.StatusCode;
                    retryResp.Dispose();
                    throw CreateChallengeException(status);
                }
            }

            retryResp.Dispose();
            throw new CrunchyrollApiException(
                "still unauthorized after refreshing the access token",
                HttpStatusCode.Unauthorized,
                isAuthRejected: true);
        }

        return (retryResp, refreshed.AccessToken);
    }

    private async Task<HttpResponseMessage> SendSingleGetAsync(
        string url,
        string accessToken,
        string cookie,
        CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        req.Headers.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
        req.Headers.TryAddWithoutValidation("User-Agent", UserAgent);

        try
        {
            return await _httpClient.SendAsync(req, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new CrunchyrollApiException(
                MaskSecrets(ex.Message, cookie, accessToken),
                innerException: null);
        }
    }

    private async Task<CachedToken> GetOrFetchTokenAsync(string cookie, CancellationToken ct)
    {
        var key = HashCookieKey(cookie);
        if (_tokenCache.TryGetValue(key, out var cached))
            return cached;

        return await FetchAndCacheTokenAsync(cookie, bypassCache: false, ct).ConfigureAwait(false);
    }

    private async Task<CachedToken> RefreshTokenAsync(string cookie, string failedToken, CancellationToken ct)
    {
        var key = HashCookieKey(cookie);
        var gate = _tokenLocks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_tokenCache.TryGetValue(key, out var current) &&
                !string.Equals(current.AccessToken, failedToken, StringComparison.Ordinal))
            {
                return current;
            }

            _tokenCache.TryRemove(key, out _);
            var fresh = await RequestAccessTokenCoreAsync(cookie, ct).ConfigureAwait(false);
            _tokenCache[key] = fresh;
            return fresh;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<CachedToken> FetchAndCacheTokenAsync(string cookie, bool bypassCache, CancellationToken ct)
    {
        var key = HashCookieKey(cookie);
        var gate = _tokenLocks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!bypassCache && _tokenCache.TryGetValue(key, out var existing))
                return existing;

            var fresh = await RequestAccessTokenCoreAsync(cookie, ct).ConfigureAwait(false);
            _tokenCache[key] = fresh;
            return fresh;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<CachedToken> RequestAccessTokenCoreAsync(string cookie, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, TokenUrl);
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic", BasicAuthValue);
        req.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        req.Headers.TryAddWithoutValidation("Cookie", $"device_id={DeviceId}; etp_rt={cookie}");
        req.Content = new FormUrlEncodedContent(new[]
        {
            new KeyValuePair<string, string>("device_id", DeviceId),
            new KeyValuePair<string, string>("device_type", "Firefox on Linux"),
            new KeyValuePair<string, string>("grant_type", "etp_rt_cookie")
        });

        HttpResponseMessage resp;
        try
        {
            resp = await _httpClient.SendAsync(req, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new CrunchyrollApiException($"failed to get access token: {MaskSecrets(ex.Message, cookie)}");
        }

        using (resp)
        {
            var body = await ReadBodyStringAsync(resp, cookie, accessToken: null, ct).ConfigureAwait(false);

            if (IsChallengeResponse(resp, body))
                throw CreateChallengeException(resp.StatusCode);

            if (resp.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                var summary = ExtractAuthErrorDetail(body, cookie);
                var message = string.IsNullOrEmpty(summary)
                    ? $"crunchyroll rejected the etp_rt cookie (HTTP {(int)resp.StatusCode})"
                    : $"crunchyroll rejected the etp_rt cookie (HTTP {(int)resp.StatusCode}: {summary})";

                throw new CrunchyrollApiException(message, resp.StatusCode, isAuthRejected: true);
            }

            if (resp.StatusCode != HttpStatusCode.OK)
            {
                throw new CrunchyrollApiException(
                    $"failed to get access token: HTTP {(int)resp.StatusCode}: {SummarizeErrorBody(body, cookie)}",
                    resp.StatusCode);
            }

            try
            {
                using var doc = JsonDocument.Parse(body);
                var accessToken = GetString(doc.RootElement, "access_token") ?? "";
                if (string.IsNullOrEmpty(accessToken))
                {
                    throw new CrunchyrollApiException(
                        "failed to get access token: the response had no access_token",
                        resp.StatusCode);
                }

                var accountId = GetString(doc.RootElement, "account_id");
                return new CachedToken(accessToken, accountId);
            }
            catch (JsonException ex)
            {
                throw new CrunchyrollApiException($"failed to get access token: {MaskSecrets(ex.Message, cookie)}");
            }
        }
    }

    private static AuthCheckResult BuildAuthSuccessResult(string accessToken, string? responseAccountId)
    {
        var benefits = new List<string>();
        string? country = null;
        string? profileType = null;
        string? userId = null;
        string? accountId = responseAccountId;
        DateTimeOffset? expiresUtc = null;
        int? expiresInSeconds = null;

        if (TryDecodeJwtPayload(accessToken, out var payloadJson))
        {
            using var doc = JsonDocument.Parse(payloadJson);
            var root = doc.RootElement;

            country = GetString(root, "country");
            profileType = GetString(root, "profile_type");
            userId = GetString(root, "etp_user_id");
            accountId = GetString(root, "account_id") ?? userId ?? GetString(root, "sub") ?? responseAccountId;

            if (root.TryGetProperty("benefits", out var benefitsProp) && benefitsProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var b in benefitsProp.EnumerateArray())
                {
                    if (b.ValueKind == JsonValueKind.String && b.GetString() is { Length: > 0 } val)
                        benefits.Add(val);
                }
            }

            if (root.TryGetProperty("exp", out var expProp) && expProp.TryGetInt64(out var expSec) && expSec > 0)
            {
                expiresUtc = DateTimeOffset.FromUnixTimeSeconds(expSec);
                expiresInSeconds = (int)(expiresUtc.Value - DateTimeOffset.UtcNow).TotalSeconds;
            }
        }

        var premium = benefits.Any(b => string.Equals(b, "cr_premium", StringComparison.OrdinalIgnoreCase));
        var detail = premium
            ? "cookie accepted, premium account"
            : "cookie accepted, but the token lists no premium benefits";

        return new AuthCheckResult
        {
            Ok = true,
            Premium = premium,
            Country = country,
            ProfileType = profileType,
            AccountId = accountId,
            UserId = userId,
            Benefits = benefits,
            AccessExpiresUtc = expiresUtc,
            AccessExpiresInSeconds = expiresInSeconds,
            StatusCode = (int)HttpStatusCode.OK,
            Detail = detail
        };
    }

    private static bool TryDecodeJwtPayload(string jwt, out string payloadJson)
    {
        payloadJson = "";
        var parts = jwt.Split('.');
        if (parts.Length < 2 || string.IsNullOrWhiteSpace(parts[1]))
            return false;

        var segment = parts[1].Replace('-', '+').Replace('_', '/');
        switch (segment.Length % 4)
        {
            case 2: segment += "=="; break;
            case 3: segment += "="; break;
            case 1: return false;
        }

        try
        {
            var bytes = Convert.FromBase64String(segment);
            payloadJson = Encoding.UTF8.GetString(bytes);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static string ExtractAuthErrorDetail(string body, string cookie)
    {
        if (string.IsNullOrWhiteSpace(body))
            return "";

        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                var err = GetString(doc.RootElement, "error");
                var desc = GetString(doc.RootElement, "error_description") ?? GetString(doc.RootElement, "message");

                if (!string.IsNullOrEmpty(err) && !string.IsNullOrEmpty(desc))
                    return MaskAndTruncate($"{err}: {desc}", cookie);
                if (!string.IsNullOrEmpty(err))
                    return MaskAndTruncate(err, cookie);
                if (!string.IsNullOrEmpty(desc))
                    return MaskAndTruncate(desc, cookie);
            }
        }
        catch (JsonException)
        {
        }

        return SummarizeErrorBody(body, cookie);
    }

    private static CrunchyrollApiException CreateChallengeException(HttpStatusCode statusCode) =>
        new(
            $"Direct HTTP request was blocked by Cloudflare challenge (HTTP {(int)statusCode}).",
            statusCode,
            isAuthRejected: false,
            innerException: null,
            isBlockedByChallenge: true);

    private static bool IsChallengeResponse(HttpResponseMessage resp, string? body)
    {
        if (HasCfMitigatedChallengeHeader(resp))
            return true;

        if (ContainsCloudflareChallengeMarker(body))
            return true;

        var isHtml = IsHtmlMediaType(resp);
        if (resp.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.ServiceUnavailable or (HttpStatusCode)429)
            return isHtml || LooksLikeHtmlDocument(body);

        return isHtml && LooksLikeHtmlDocument(body);
    }

    private static bool HasCfMitigatedChallengeHeader(HttpResponseMessage resp)
    {
        if (!resp.Headers.TryGetValues("cf-mitigated", out var values))
            return false;
        foreach (var value in values)
        {
            if (value.Contains("challenge", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool IsHtmlMediaType(HttpResponseMessage resp)
    {
        var mediaType = resp.Content?.Headers?.ContentType?.MediaType;
        return mediaType is not null &&
               (mediaType.Contains("html", StringComparison.OrdinalIgnoreCase) ||
                mediaType.Contains("xhtml", StringComparison.OrdinalIgnoreCase));
    }

    private static bool LooksLikeHtmlDocument(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return false;

        var trimmed = body.TrimStart();
        return trimmed.StartsWith("<!DOCTYPE html", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("<html", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains("<head>", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains("<body", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains("<title>", StringComparison.OrdinalIgnoreCase);
    }

    private static bool ContainsCloudflareChallengeMarker(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return false;

        return body.Contains("<title>Just a moment...</title>", StringComparison.OrdinalIgnoreCase) ||
               body.Contains("Attention Required! | Cloudflare", StringComparison.OrdinalIgnoreCase) ||
               body.Contains("cdn-cgi/challenge-platform", StringComparison.OrdinalIgnoreCase) ||
               body.Contains("_cf_chl_opt", StringComparison.OrdinalIgnoreCase) ||
               body.Contains("cf-browser-verification", StringComparison.OrdinalIgnoreCase) ||
               body.Contains("challenges.cloudflare.com/turnstile", StringComparison.OrdinalIgnoreCase) ||
               body.Contains("Enable JavaScript and cookies to continue", StringComparison.OrdinalIgnoreCase) ||
               body.Contains("Checking if the site connection is secure", StringComparison.OrdinalIgnoreCase);
    }

    private static string SummarizeErrorBody(string body, params string?[] secrets)
    {
        if (LooksLikeHtmlDocument(body) || ContainsCloudflareChallengeMarker(body))
            return "HTML error response omitted";
        return MaskAndTruncate(body, secrets);
    }

    private static async Task<string> ReadBodyStringAsync(
        HttpResponseMessage resp,
        string cookie,
        string? accessToken,
        CancellationToken ct)
    {
        try
        {
            return await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException)
        {
            throw new CrunchyrollApiException(MaskSecrets(ex.Message, cookie, accessToken), resp.StatusCode);
        }
    }

    private static (string Kind, string Id) ExtractContentTarget(string? idOrUrl)
    {
        if (string.IsNullOrWhiteSpace(idOrUrl))
            return ("", "");

        var cleaned = idOrUrl.Trim();
        var queryIdx = cleaned.IndexOfAny(['?', '#']);
        if (queryIdx >= 0)
            cleaned = cleaned[..queryIdx];

        var parts = cleaned.TrimEnd('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length - 1; i++)
        {
            if (string.Equals(parts[i], "watch", StringComparison.OrdinalIgnoreCase))
                return ("watch", parts[i + 1]);
            if (string.Equals(parts[i], "series", StringComparison.OrdinalIgnoreCase))
                return ("series", parts[i + 1]);
        }

        return parts.Length == 1 ? ("", parts[0]) : ("", "");
    }

    private static string BuildSeriesUrl(string id, string slug) =>
        string.IsNullOrEmpty(slug)
            ? $"https://www.crunchyroll.com/series/{id}"
            : $"https://www.crunchyroll.com/series/{id}/{slug}";

    private static string BuildWatchUrl(string id, string slug) =>
        string.IsNullOrEmpty(slug)
            ? $"https://www.crunchyroll.com/watch/{id}"
            : $"https://www.crunchyroll.com/watch/{id}/{slug}";

    private static string? ExtractPosterUrl(JsonElement item)
    {
        if (!item.TryGetProperty("images", out var images) || images.ValueKind != JsonValueKind.Object)
            return null;
        if (!images.TryGetProperty("poster_tall", out var tall) || tall.ValueKind != JsonValueKind.Array || tall.GetArrayLength() == 0)
            return null;
        var firstGroup = tall[0];
        if (firstGroup.ValueKind != JsonValueKind.Array || firstGroup.GetArrayLength() == 0)
            return null;
        return GetString(firstGroup[0], "source");
    }

    private static string? GetString(JsonElement obj, string propertyName)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(propertyName, out var prop))
            return null;
        return prop.ValueKind == JsonValueKind.String ? prop.GetString() : null;
    }

    private static int GetInt(JsonElement obj, string propertyName)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(propertyName, out var prop))
            return 0;
        if (prop.ValueKind != JsonValueKind.Number)
            return 0;
        if (prop.TryGetInt32(out var i))
            return i;
        return prop.TryGetDouble(out var d) ? (int)Math.Floor(d) : 0;
    }

    private static string RequireCookie(string? cookie)
    {
        var normalized = NormalizeCookieOrNull(cookie);
        if (normalized is null)
            throw new ArgumentException("A Crunchyroll etp_rt cookie is required.", nameof(cookie));
        if (ContainsLineBreak(normalized))
            throw new ArgumentException("Cookie contains invalid line break characters.", nameof(cookie));
        return normalized;
    }

    private static string? NormalizeCookieOrNull(string? cookie)
    {
        if (string.IsNullOrWhiteSpace(cookie)) return null;
        return cookie.Trim();
    }

    private static bool ContainsLineBreak(string value) =>
        value.IndexOfAny(['\r', '\n', '\0']) >= 0;

    private static string HashCookieKey(string cookie) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(cookie)));

    private static string MaskAndTruncate(string text, params string?[] secrets)
    {
        var masked = MaskSecrets(text, secrets).Trim();
        return masked.Length <= 300 ? masked : masked[..297] + "...";
    }

    private static string MaskSecrets(string text, params string?[] secrets)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var result = text;
        foreach (var secret in secrets)
        {
            if (!string.IsNullOrEmpty(secret))
                result = result.Replace(secret, "***", StringComparison.Ordinal);
        }
        return BearerTokenRegex().Replace(result, "Bearer ***");
    }

    private static SocketsHttpHandler CreateDefaultHandler() => new()
    {
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All
    };
}
