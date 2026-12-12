using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CrdlGui.Services;

/// <summary>
/// Metadata for an episode or direct URL queued into an upstream crdl.exe --file run,
/// used to correlate [i/N] URL headers back to rows and expected output paths.
/// </summary>
public sealed record UpstreamExpectedEpisode
{
    public required string Url { get; init; }
    public string Id { get; init; } = "";
    public int Season { get; init; }
    public int Episode { get; init; }
    public string Title { get; init; } = "";
    public string SeriesTitle { get; init; } = "";
    public string? ExpectedOutputPath { get; init; }
}

/// <summary>Result of feeding a single stdout line to <see cref="UpstreamOutputParser"/>.</summary>
public sealed record UpstreamLineParseResult(
    IReadOnlyList<CrdlEvent> Events,
    bool IsProgressBarFrame,
    string? CleanLogLine = null);

/// <summary>
/// Translates plain-text stdout/stderr from stock upstream CuteTenshii/crunchyroll-downloader
/// (both 1.6.0 and master, which lack --json-progress and exit 0 even on per-episode errors)
/// into synthetic <see cref="CrdlEvent"/> instances compatible with MainViewModel, while
/// tracking per-episode errors, direct /watch/ or /series/ URL runs, and disk outputs.
/// </summary>
public sealed partial class UpstreamOutputParser
{
    private sealed class SubEpisodeState
    {
        public string Label { get; set; } = "";
        public bool SawDownloadFinished { get; set; }
        public bool AlreadyOnDisk { get; set; }
        public string? ReportedOutputPath { get; set; }
        public string? LastErrorLine { get; set; }
        public string? LastRecoveredError { get; set; }
        public string? ExplicitFailure { get; set; }
        public bool InRateLimitRetry { get; set; }
        public bool Finalized { get; set; }
        public HashSet<string> ActiveTracks { get; } = new(StringComparer.Ordinal);
        public HashSet<string> CompletedTracks { get; } = new(StringComparer.Ordinal);
    }

    private sealed class EpisodeAttemptState
    {
        public int Index { get; set; }
        public string Url { get; set; } = "";
        public string Id { get; set; } = "";
        public bool IsSeries { get; set; }
        public int Season { get; set; }
        public int Episode { get; set; }
        public string Title { get; set; } = "";
        public string SeriesTitle { get; set; } = "";
        public string? ExpectedOutputPath { get; set; }
        public bool EpisodeStartEmitted { get; set; }
        public bool EpisodeDoneEmitted { get; set; }
        public bool SawDownloadFinished { get; set; }
        public bool AlreadyOnDisk { get; set; }
        public string? ReportedOutputPath { get; set; }
        public string? LastErrorLine { get; set; }
        public string? LastRecoveredError { get; set; }
        public string? ExplicitFailure { get; set; }
        public bool InRateLimitRetry { get; set; }
        public HashSet<string> ActiveTracks { get; } = new(StringComparer.Ordinal);
        public HashSet<string> CompletedTracks { get; } = new(StringComparer.Ordinal);

        // Series-level aggregation when a /series/<id> URL is queued directly.
        public SubEpisodeState? CurrentSubEpisode { get; set; }
        public int SeriesEpisodesSucceeded { get; set; }
        public int SeriesEpisodesSkipped { get; set; }
        public int SeriesEpisodesFailed { get; set; }
        public string? SeriesFirstError { get; set; }
        public string? LastVerifiedOutputPath { get; set; }
    }

    [GeneratedRegex(@"^Found\s+(?<count>\d+)\s+URLs\s+to\s+download$", RegexOptions.CultureInvariant)]
    private static partial Regex FoundUrlsRegex();

    [GeneratedRegex(@"^Downloading season\s+(?<season>-?\d+)\s+of\s+(?<series>.+?)\s+\((?<count>\d+)\s+episodes\)$", RegexOptions.CultureInvariant)]
    private static partial Regex DownloadingSeasonRegex();

    [GeneratedRegex(@"^===\s+\[(?<index>\d+)/(?<total>\d+)\]\s+(?<url>\S+)\s+===$", RegexOptions.CultureInvariant)]
    private static partial Regex UrlHeaderRegex();

    [GeneratedRegex(@"^Downloading:\s+(?<title>.+)\s+\(S(?<season>-?\d+)E(?<episode>-?\d+)\)(?:\s+from\s+(?<series>.*))?$", RegexOptions.CultureInvariant)]
    private static partial Regex DownloadingEpisodeRegex();

    [GeneratedRegex(@"^(?<title>Downloading [^:]+?)\s*:\s+\[[^\]]*\]\s+(?<pct>\d+)%(?:\s+\((?<cur>\d+)/(?<tot>\d+)\s*(?<unit>[^)]*)\))?", RegexOptions.CultureInvariant)]
    private static partial Regex ProgressBarRegex();

    [GeneratedRegex(@"^Episode\s+(?<episode>-?\d+)\s+is already downloaded,\s*skipping\.\.\.$", RegexOptions.CultureInvariant)]
    private static partial Regex AlreadyDownloadedRegex();

    [GeneratedRegex(@"^!\s*None of the requested audio locales are available for episode\s+(?<episode>-?\d+),\s*aborting this episode\.?", RegexOptions.CultureInvariant)]
    private static partial Regex NoAudioLocalesRegex();

    [GeneratedRegex(@"^Invalid URL \(must be /watch/ or /series/\):\s*(?<url>.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex InvalidUrlRegex();

    [GeneratedRegex(@"^This anime has no season\s+(?<season>-?\d+)!", RegexOptions.CultureInvariant)]
    private static partial Regex NoSuchSeasonRegex();

    [GeneratedRegex(@"^Error:\s+(?<msg>.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex ErrorLineRegex();

    [GeneratedRegex(@"^Recovered from error:\s+(?<msg>.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex RecoveredErrorRegex();

    [GeneratedRegex(@"^Retrying this episode in\s+(?<dur>\S+)(?:\s+\[[^\]]+\])?\.\.\.$", RegexOptions.CultureInvariant)]
    private static partial Regex RetryingRegex();

    [GeneratedRegex(@"^Download finished!\s+Output file:\s*(?<path>.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex DownloadFinishedRegex();

    [GeneratedRegex(@"(?<val>\d+(?:\.\d+)?)(?<unit>ms|us|µs|ns|h|m|s)", RegexOptions.CultureInvariant)]
    private static partial Regex GoDurationTokenRegex();

    private readonly object _sync = new();
    private readonly Dictionary<string, UpstreamExpectedEpisode> _byUrl = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, UpstreamExpectedEpisode> _byContentId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<string, bool>? _fileExistsChecker;
    private readonly Func<string, string?>? _relocateOutputFile;
    private readonly string? _baseDirectoryForRelativePaths;
    private readonly List<string> _episodeErrors = new();

    private EpisodeAttemptState? _current;
    private bool _seasonStarted;
    private bool _completed;
    private string? _fatalError;
    private int _completedEpisodes;
    private int _failedEpisodes;

    /// <summary>
    /// Creates a parser. When <paramref name="fileExistsChecker"/> is null, the parser
    /// operates on text output alone without requiring real files on disk (useful for
    /// unit tests). Production runs should pass a disk checker or use the directory constructor.
    /// </summary>
    public UpstreamOutputParser(
        IEnumerable<UpstreamExpectedEpisode>? expectedEpisodes = null,
        Func<string, bool>? fileExistsChecker = null,
        Func<string, string?>? relocateOutputFile = null,
        string? baseDirectoryForRelativePaths = null)
    {
        _fileExistsChecker = fileExistsChecker;
        _relocateOutputFile = relocateOutputFile;
        _baseDirectoryForRelativePaths = baseDirectoryForRelativePaths;

        if (expectedEpisodes is not null)
        {
            foreach (var item in expectedEpisodes)
            {
                if (string.IsNullOrWhiteSpace(item.Url)) continue;
                var normalized = item.Url.Trim();
                _byUrl[normalized] = item;

                var cid = !string.IsNullOrWhiteSpace(item.Id) ? item.Id : ExtractContentId(normalized);
                if (!string.IsNullOrEmpty(cid) && !_byContentId.ContainsKey(cid))
                    _byContentId[cid] = item;
            }
        }
    }

    /// <summary>
    /// Creates a parser that verifies output .mkv files exist and are non-empty on disk
    /// under <paramref name="outputDirectory"/> (resolving relative paths against it).
    /// </summary>
    public UpstreamOutputParser(
        IEnumerable<UpstreamExpectedEpisode>? expectedEpisodes,
        string outputDirectory,
        Func<string, string?>? relocateOutputFile = null)
        : this(
            expectedEpisodes,
            fileExistsChecker: path => DefaultFileExistsAndNonEmpty(path, outputDirectory),
            relocateOutputFile: relocateOutputFile,
            baseDirectoryForRelativePaths: outputDirectory)
    {
    }

    public int CompletedEpisodes { get { lock (_sync) return _completedEpisodes; } }
    public int FailedEpisodes { get { lock (_sync) return _failedEpisodes; } }
    public int SucceededEpisodes { get { lock (_sync) return _completedEpisodes - _failedEpisodes; } }
    public bool HasErrors { get { lock (_sync) return _failedEpisodes > 0 || _fatalError is not null; } }
    public string? FatalError { get { lock (_sync) return _fatalError; } }
    public IReadOnlyList<string> EpisodeErrors { get { lock (_sync) return _episodeErrors.ToArray(); } }

    /// <summary>Returns true when a line is a terminal ANSI progress bar redraw frame.</summary>
    public static bool IsProgressBarLine(string rawLine)
    {
        var line = CrdlRunner.StripAnsi(rawLine).Trim('\r').TrimEnd();
        return ProgressBarRegex().IsMatch(line);
    }

    /// <summary>Parses a Go time.Duration string (e.g. "1m0s", "2m30s", "45s") into whole seconds.</summary>
    public static int ParseGoDurationSeconds(string duration)
    {
        if (string.IsNullOrWhiteSpace(duration)) return 0;

        var matches = GoDurationTokenRegex().Matches(duration.Trim());
        if (matches.Count == 0) return 0;

        double totalSeconds = 0;
        foreach (Match m in matches)
        {
            if (!double.TryParse(m.Groups["val"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var val))
                continue;
            totalSeconds += m.Groups["unit"].Value switch
            {
                "h" => val * 3600.0,
                "m" => val * 60.0,
                "s" => val,
                "ms" => val / 1000.0,
                "us" or "µs" => val / 1_000_000.0,
                "ns" => val / 1_000_000_000.0,
                _ => 0
            };
        }
        return totalSeconds <= 0 ? 0 : (int)Math.Round(totalSeconds);
    }

    public void FeedStderrLine(string rawLine)
    {
        var line = CrdlRunner.StripAnsi(rawLine).Trim('\r').TrimEnd();
        if (line.Length == 0) return;

        // Ignore upstream Go print() chatter that appears on normal/error paths.
        if (line.Equals("Cleaning up...", StringComparison.Ordinal) ||
            line.Equals("Access token expired. Refetching one...", StringComparison.Ordinal) ||
            line.Equals("No season number specified, downloading all seasons...", StringComparison.Ordinal))
        {
            return;
        }

        lock (_sync)
        {
            if (line.StartsWith("panic:", StringComparison.Ordinal))
            {
                var msg = line["panic:".Length..].Trim();
                _fatalError ??= msg.Length > 0 ? msg : line;
                if (_current is not null && !_current.EpisodeDoneEmitted)
                    _current.ExplicitFailure ??= _fatalError;
                return;
            }

            if (line.StartsWith("flag provided but not defined:", StringComparison.Ordinal) ||
                line.StartsWith("unknown flag:", StringComparison.Ordinal))
            {
                _fatalError = line;
            }
        }
    }

    public UpstreamLineParseResult FeedStdoutLine(string rawLine)
    {
        var line = CrdlRunner.StripAnsi(rawLine).Trim('\r').TrimEnd();
        if (line.Length == 0)
            return new UpstreamLineParseResult(Array.Empty<CrdlEvent>(), IsProgressBarFrame: false);

        var events = new List<CrdlEvent>();

        lock (_sync)
        {
            // 1. Progress bar frames from progress.go (checked first because they fire frequently).
            var barMatch = ProgressBarRegex().Match(line);
            if (barMatch.Success)
            {
                var rawTrackTitle = barMatch.Groups["title"].Value.Trim();
                var pct = int.TryParse(barMatch.Groups["pct"].Value, out var p) ? p : 0;
                var cur = int.TryParse(barMatch.Groups["cur"].Value, out var c) ? c : (int?)null;
                var tot = int.TryParse(barMatch.Groups["tot"].Value, out var t) ? t : (int?)null;

                var state = EnsureCurrentAttempt();
                EmitEpisodeStartIfReady(state, events);

                string? milestoneLog = null;
                if (state.IsSeries)
                {
                    var sub = EnsureCurrentSubEpisode(state);
                    var displayTitle = FormatSeriesTrackTitle(sub.Label, rawTrackTitle);
                    if (sub.ActiveTracks.Add(displayTitle))
                    {
                        events.Add(MakeEvent("track_start", new()
                        {
                            ["title"] = displayTitle,
                            ["total"] = tot ?? 0
                        }));
                        milestoneLog = $"{displayTitle}: started";
                    }
                    if (pct >= 100 && sub.CompletedTracks.Add(displayTitle))
                    {
                        events.Add(MakeEvent("track_done", new()
                        {
                            ["title"] = displayTitle,
                            ["current"] = cur ?? tot ?? 0,
                            ["total"] = tot ?? 0
                        }));
                        milestoneLog = $"{displayTitle}: finished";
                    }
                }
                else
                {
                    if (state.ActiveTracks.Add(rawTrackTitle))
                    {
                        events.Add(MakeEvent("track_start", new()
                        {
                            ["title"] = rawTrackTitle,
                            ["total"] = tot ?? 0
                        }));
                        milestoneLog = $"{rawTrackTitle}: started";
                    }
                    if (pct >= 100 && state.CompletedTracks.Add(rawTrackTitle))
                    {
                        events.Add(MakeEvent("track_done", new()
                        {
                            ["title"] = rawTrackTitle,
                            ["current"] = cur ?? tot ?? 0,
                            ["total"] = tot ?? 0
                        }));
                        milestoneLog = $"{rawTrackTitle}: finished";
                    }
                }

                return new UpstreamLineParseResult(events, IsProgressBarFrame: true, CleanLogLine: milestoneLog);
            }

            // 2. "Found N URLs to download"
            var foundMatch = FoundUrlsRegex().Match(line);
            if (foundMatch.Success)
            {
                if (!_seasonStarted && int.TryParse(foundMatch.Groups["count"].Value, out var count))
                {
                    _seasonStarted = true;
                    events.Add(MakeEvent("season_start", new() { ["episodes"] = count }));
                }
                return new UpstreamLineParseResult(events, IsProgressBarFrame: false, CleanLogLine: line);
            }

            // 3. "Downloading season S of Series (N episodes)"
            var seasonMatch = DownloadingSeasonRegex().Match(line);
            if (seasonMatch.Success)
            {
                var seasonNum = int.TryParse(seasonMatch.Groups["season"].Value, out var sn) ? sn : 0;
                var count = int.TryParse(seasonMatch.Groups["count"].Value, out var cn) ? cn : 0;
                var seriesName = seasonMatch.Groups["series"].Value.Trim();

                if (_current is { IsSeries: true } && string.IsNullOrEmpty(_current.SeriesTitle))
                    _current.SeriesTitle = seriesName;

                // Emit season_start both on standalone runs and when a /series/ URL announces a season.
                if (!_seasonStarted || _current is { IsSeries: true })
                {
                    _seasonStarted = true;
                    events.Add(MakeEvent("season_start", new()
                    {
                        ["season"] = seasonNum,
                        ["series"] = seriesName,
                        ["episodes"] = count
                    }));
                }
                return new UpstreamLineParseResult(events, IsProgressBarFrame: false, CleanLogLine: line);
            }

            // 4. "=== [i/N] url ==="
            var headerMatch = UrlHeaderRegex().Match(line);
            if (headerMatch.Success)
            {
                var index = int.TryParse(headerMatch.Groups["index"].Value, out var idx) ? idx : 0;
                var total = int.TryParse(headerMatch.Groups["total"].Value, out var tot) ? tot : 0;
                var url = headerMatch.Groups["url"].Value.Trim();

                if (!_seasonStarted && total > 0)
                {
                    _seasonStarted = true;
                    events.Add(MakeEvent("season_start", new() { ["episodes"] = total }));
                }

                // Finalize any prior item (watch or series) that wasn't closed yet.
                if (_current is not null && !_current.EpisodeDoneEmitted)
                {
                    FinalizeCurrentAttemptLocked(events, processExitCode: null);
                }

                _current = CreateAttemptForUrl(index, url);
                if (_current.IsSeries || _current.Episode > 0 || !string.IsNullOrEmpty(_current.Id))
                {
                    EmitEpisodeStartIfReady(_current, events);
                }
                return new UpstreamLineParseResult(events, IsProgressBarFrame: false, CleanLogLine: line);
            }

            // 5. "Downloading: Title (S01E02) from Series"
            var epMatch = DownloadingEpisodeRegex().Match(line);
            if (epMatch.Success)
            {
                var state = EnsureCurrentAttempt();
                var title = epMatch.Groups["title"].Value.Trim();
                var season = int.TryParse(epMatch.Groups["season"].Value, out var sn) ? sn : 0;
                var episode = int.TryParse(epMatch.Groups["episode"].Value, out var en) ? en : 0;
                var sTitle = epMatch.Groups["series"].Success ? epMatch.Groups["series"].Value.Trim() : "";

                if (state.IsSeries)
                {
                    var label = $"S{season:00}E{episode:00}";
                    if (state.CurrentSubEpisode is { Finalized: false } prevSub)
                    {
                        if (string.Equals(prevSub.Label, label, StringComparison.Ordinal) && prevSub.InRateLimitRetry)
                        {
                            // Retry of the exact same sub-episode after rate limit.
                            prevSub.InRateLimitRetry = false;
                            prevSub.LastErrorLine = null;
                            prevSub.LastRecoveredError = null;
                            prevSub.ActiveTracks.Clear();
                            prevSub.CompletedTracks.Clear();
                        }
                        else
                        {
                            FinalizeSubEpisode(state, prevSub);
                            state.CurrentSubEpisode = new SubEpisodeState { Label = label };
                        }
                    }
                    else
                    {
                        state.CurrentSubEpisode = new SubEpisodeState { Label = label };
                    }
                    if (string.IsNullOrEmpty(state.SeriesTitle) && sTitle.Length > 0)
                        state.SeriesTitle = sTitle;
                }
                else
                {
                    state.Title = title;
                    state.Season = season;
                    state.Episode = episode;
                    if (sTitle.Length > 0) state.SeriesTitle = sTitle;

                    // Clear any previous rate-limit state now that a retry attempt has started.
                    state.InRateLimitRetry = false;
                    state.LastErrorLine = null;
                    state.LastRecoveredError = null;
                    state.ActiveTracks.Clear();
                    state.CompletedTracks.Clear();
                }

                EmitEpisodeStartIfReady(state, events);
                return new UpstreamLineParseResult(events, IsProgressBarFrame: false, CleanLogLine: line);
            }

            // 6. "Episode N is already downloaded, skipping..."
            var skipMatch = AlreadyDownloadedRegex().Match(line);
            if (skipMatch.Success)
            {
                var state = EnsureCurrentAttempt();
                if (state.IsSeries)
                {
                    if (state.CurrentSubEpisode is { Finalized: false } prevSub)
                        FinalizeSubEpisode(state, prevSub);

                    var skipped = new SubEpisodeState
                    {
                        Label = int.TryParse(skipMatch.Groups["episode"].Value, out var en) ? $"E{en:00}" : "",
                        AlreadyOnDisk = true,
                        Finalized = true
                    };
                    state.CurrentSubEpisode = skipped;
                    state.SeriesEpisodesSkipped++;
                }
                else
                {
                    if (state.Episode == 0 && int.TryParse(skipMatch.Groups["episode"].Value, out var en))
                        state.Episode = en;
                    state.AlreadyOnDisk = true;
                    EmitEpisodeStartIfReady(state, events);
                    FinalizeCurrentAttemptLocked(events, processExitCode: null);
                }
                return new UpstreamLineParseResult(events, IsProgressBarFrame: false, CleanLogLine: line);
            }

            // 7. "! None of the requested audio locales are available for episode N, aborting this episode."
            var noAudioMatch = NoAudioLocalesRegex().Match(line);
            if (noAudioMatch.Success)
            {
                var state = EnsureCurrentAttempt();
                var err = line.TrimStart('!', ' ');
                if (state.IsSeries)
                {
                    var sub = EnsureCurrentSubEpisode(state);
                    sub.ExplicitFailure = err;
                    FinalizeSubEpisode(state, sub);
                }
                else
                {
                    if (state.Episode == 0 && int.TryParse(noAudioMatch.Groups["episode"].Value, out var en))
                        state.Episode = en;
                    state.ExplicitFailure = err;
                    EmitEpisodeStartIfReady(state, events);
                    FinalizeCurrentAttemptLocked(events, processExitCode: null);
                }
                return new UpstreamLineParseResult(events, IsProgressBarFrame: false, CleanLogLine: line);
            }

            // 8. "Invalid URL (must be /watch/ or /series/): <url>" / "This anime has no season N!"
            if (InvalidUrlRegex().IsMatch(line) || NoSuchSeasonRegex().IsMatch(line))
            {
                var state = EnsureCurrentAttempt();
                state.ExplicitFailure = line;
                EmitEpisodeStartIfReady(state, events);
                FinalizeCurrentAttemptLocked(events, processExitCode: null);
                return new UpstreamLineParseResult(events, IsProgressBarFrame: false, CleanLogLine: line);
            }

            // 9. "Error: <error> (<reason>)"
            var errMatch = ErrorLineRegex().Match(line);
            if (errMatch.Success)
            {
                var state = EnsureCurrentAttempt();
                var msg = errMatch.Groups["msg"].Value.Trim();
                if (state.IsSeries)
                    EnsureCurrentSubEpisode(state).LastErrorLine = msg;
                else
                    state.LastErrorLine = msg;
                return new UpstreamLineParseResult(events, IsProgressBarFrame: false, CleanLogLine: line);
            }

            // 10. Crunchyroll rate limit notice
            if (line.StartsWith("Crunchyroll is rate-limiting this account", StringComparison.OrdinalIgnoreCase))
            {
                var state = EnsureCurrentAttempt();
                if (state.IsSeries)
                    EnsureCurrentSubEpisode(state).InRateLimitRetry = true;
                else
                    state.InRateLimitRetry = true;
                return new UpstreamLineParseResult(events, IsProgressBarFrame: false, CleanLogLine: line);
            }

            // 11. "Recovered from error: <msg>"
            var recMatch = RecoveredErrorRegex().Match(line);
            if (recMatch.Success)
            {
                var state = EnsureCurrentAttempt();
                var msg = recMatch.Groups["msg"].Value.Trim();
                var isRateLimited = msg.Contains("rate limited by Crunchyroll", StringComparison.OrdinalIgnoreCase);

                if (state.IsSeries)
                {
                    var sub = EnsureCurrentSubEpisode(state);
                    if (isRateLimited)
                    {
                        sub.InRateLimitRetry = true;
                    }
                    else
                    {
                        sub.InRateLimitRetry = false;
                        sub.LastRecoveredError = msg;

                        // Abort the whole /series/ immediately on entitlement refusal so MainViewModel can cancel.
                        var combinedErr = ResolveSubEpisodeError(sub);
                        if (combinedErr is not null &&
                            combinedErr.Contains("does not have access", StringComparison.OrdinalIgnoreCase))
                        {
                            FinalizeSubEpisode(state, sub);
                            FinalizeCurrentAttemptLocked(events, processExitCode: null);
                        }
                    }
                }
                else
                {
                    if (isRateLimited)
                    {
                        state.InRateLimitRetry = true;
                    }
                    else
                    {
                        state.InRateLimitRetry = false;
                        state.LastRecoveredError = msg;
                    }
                }
                return new UpstreamLineParseResult(events, IsProgressBarFrame: false, CleanLogLine: line);
            }

            // 12. "Retrying this episode in <dur> [<time>]..."
            var retryMatch = RetryingRegex().Match(line);
            if (retryMatch.Success)
            {
                var state = EnsureCurrentAttempt();
                EmitEpisodeStartIfReady(state, events);
                var seconds = ParseGoDurationSeconds(retryMatch.Groups["dur"].Value);

                if (state.IsSeries)
                {
                    var sub = EnsureCurrentSubEpisode(state);
                    sub.InRateLimitRetry = true;
                    sub.LastErrorLine = null;
                    sub.LastRecoveredError = null;
                }
                else
                {
                    state.InRateLimitRetry = true;
                    state.LastErrorLine = null;
                    state.LastRecoveredError = null;
                }

                events.Add(MakeEvent("rate_limited", new()
                {
                    ["id"] = state.Id,
                    ["episode"] = EffectiveEpisodeNumber(state),
                    ["retry_in_s"] = seconds
                }));
                return new UpstreamLineParseResult(events, IsProgressBarFrame: false, CleanLogLine: line);
            }

            // 13. "Download finished! Output file: <path>"
            var finishedMatch = DownloadFinishedRegex().Match(line);
            if (finishedMatch.Success)
            {
                var state = EnsureCurrentAttempt();
                EmitEpisodeStartIfReady(state, events);
                var reportedPath = finishedMatch.Groups["path"].Value.Trim();

                if (state.IsSeries)
                {
                    var sub = EnsureCurrentSubEpisode(state);
                    foreach (var track in sub.ActiveTracks)
                    {
                        if (sub.CompletedTracks.Add(track))
                            events.Add(MakeEvent("track_done", new() { ["title"] = track }));
                    }
                    sub.SawDownloadFinished = true;
                    sub.InRateLimitRetry = false;
                    sub.ReportedOutputPath = reportedPath;
                    FinalizeSubEpisode(state, sub);
                }
                else
                {
                    foreach (var track in state.ActiveTracks)
                    {
                        if (state.CompletedTracks.Add(track))
                            events.Add(MakeEvent("track_done", new() { ["title"] = track }));
                    }
                    state.SawDownloadFinished = true;
                    state.InRateLimitRetry = false;
                    state.ReportedOutputPath = reportedPath;
                    FinalizeCurrentAttemptLocked(events, processExitCode: null);
                }
                return new UpstreamLineParseResult(events, IsProgressBarFrame: false, CleanLogLine: line);
            }

            // 14. Startup fatal errors before any episode begins
            if (line.StartsWith("Couldn't log in:", StringComparison.Ordinal) ||
                line.StartsWith("FFmpeg wasn't found", StringComparison.Ordinal) ||
                line.StartsWith("Failed to open URLs file:", StringComparison.Ordinal) ||
                line.StartsWith("You must specify the \"-etp-rt\" option", StringComparison.Ordinal))
            {
                _fatalError ??= line;
            }
        }

        return new UpstreamLineParseResult(events, IsProgressBarFrame: false, CleanLogLine: line);
    }

    /// <summary>
    /// Finalizes any open episode or series URL when crdl.exe exits, ensuring partial
    /// failures or crashes still emit episode_done(ok:false) even when stock upstream exited 0.
    /// </summary>
    public IReadOnlyList<CrdlEvent> Complete(int exitCode, bool wasCancelled = false)
    {
        var events = new List<CrdlEvent>();
        lock (_sync)
        {
            if (_completed) return events;
            _completed = true;

            if (wasCancelled)
                return events;

            if (_current is not null && !_current.EpisodeDoneEmitted)
            {
                FinalizeCurrentAttemptLocked(events, exitCode);
            }
            else if (exitCode != 0 && _fatalError is null && _failedEpisodes == 0)
            {
                _fatalError = $"crdl.exe exited with code {exitCode}";
            }
        }
        return events;
    }

    private EpisodeAttemptState CreateAttemptForUrl(int index, string url)
    {
        if (!_byUrl.TryGetValue(url, out var expected))
        {
            var cid = ExtractContentId(url);
            if (!string.IsNullOrEmpty(cid))
                _byContentId.TryGetValue(cid, out expected);
        }

        var isSeries = IsSeriesUrl(url);
        if (expected is not null)
        {
            return new EpisodeAttemptState
            {
                Index = index,
                Url = url,
                Id = !string.IsNullOrEmpty(expected.Id) ? expected.Id : ExtractContentId(url),
                IsSeries = isSeries,
                Season = expected.Season,
                Episode = expected.Episode,
                Title = expected.Title,
                SeriesTitle = expected.SeriesTitle,
                ExpectedOutputPath = expected.ExpectedOutputPath
            };
        }

        return new EpisodeAttemptState
        {
            Index = index,
            Url = url,
            Id = ExtractContentId(url),
            IsSeries = isSeries
        };
    }

    private EpisodeAttemptState EnsureCurrentAttempt()
    {
        if (_current is null || _current.EpisodeDoneEmitted)
        {
            _current = new EpisodeAttemptState { Index = _completedEpisodes + 1 };
        }
        return _current;
    }

    private static SubEpisodeState EnsureCurrentSubEpisode(EpisodeAttemptState seriesState)
    {
        if (seriesState.CurrentSubEpisode is null || seriesState.CurrentSubEpisode.Finalized)
            seriesState.CurrentSubEpisode = new SubEpisodeState();
        return seriesState.CurrentSubEpisode;
    }

    private static string FormatSeriesTrackTitle(string subLabel, string rawTrackTitle)
    {
        if (string.IsNullOrEmpty(subLabel)) return rawTrackTitle;
        var clean = rawTrackTitle.StartsWith("Downloading ", StringComparison.Ordinal)
            ? rawTrackTitle["Downloading ".Length..]
            : rawTrackTitle;
        return $"{subLabel} · {clean}";
    }

    private static int EffectiveEpisodeNumber(EpisodeAttemptState state) =>
        state.Episode > 0 ? state.Episode : state.Index;

    private static void EmitEpisodeStartIfReady(EpisodeAttemptState state, List<CrdlEvent> events)
    {
        if (state.EpisodeStartEmitted) return;
        state.EpisodeStartEmitted = true;
        events.Add(MakeEvent("episode_start", new()
        {
            ["id"] = state.Id,
            ["episode"] = EffectiveEpisodeNumber(state),
            ["season"] = state.Season,
            ["title"] = state.Title,
            ["index"] = state.Index,
            ["url"] = state.Url
        }));
    }

    private void FinalizeSubEpisode(EpisodeAttemptState seriesState, SubEpisodeState sub)
    {
        if (sub.Finalized) return;
        sub.Finalized = true;

        var error = ResolveSubEpisodeError(sub);
        if (error is not null)
        {
            seriesState.SeriesEpisodesFailed++;
            seriesState.SeriesFirstError ??= error;
            return;
        }

        if (sub.AlreadyOnDisk)
        {
            seriesState.SeriesEpisodesSkipped++;
            return;
        }

        if (sub.SawDownloadFinished)
        {
            var candidatePath = sub.ReportedOutputPath;
            string? moveErr = null;
            if (_relocateOutputFile is not null && !string.IsNullOrWhiteSpace(sub.ReportedOutputPath))
            {
                try
                {
                    candidatePath = _relocateOutputFile(sub.ReportedOutputPath) ?? candidatePath;
                }
                catch (Exception ex)
                {
                    moveErr = $"Failed to relocate output file: {ex.Message}";
                }
            }

            if (moveErr is not null)
            {
                seriesState.SeriesEpisodesFailed++;
                seriesState.SeriesFirstError ??= moveErr;
                return;
            }

            if (_fileExistsChecker is not null &&
                (string.IsNullOrWhiteSpace(candidatePath) || !CheckFileExists(candidatePath)))
            {
                seriesState.SeriesEpisodesFailed++;
                seriesState.SeriesFirstError ??= "Output file missing on disk after download finished";
                return;
            }

            seriesState.SeriesEpisodesSucceeded++;
            seriesState.LastVerifiedOutputPath = candidatePath;
            return;
        }

        // Sub-episode started (e.g. Downloading: ...) without Download finished! or AlreadyOnDisk.
        seriesState.SeriesEpisodesFailed++;
        seriesState.SeriesFirstError ??= "Episode did not finish downloading";
    }

    private static string? ResolveSubEpisodeError(SubEpisodeState sub)
    {
        if (!string.IsNullOrWhiteSpace(sub.ExplicitFailure))
            return sub.ExplicitFailure;

        if (!string.IsNullOrWhiteSpace(sub.LastErrorLine) && !string.IsNullOrWhiteSpace(sub.LastRecoveredError))
        {
            if (sub.LastErrorLine.Contains("does not have access", StringComparison.OrdinalIgnoreCase) ||
                !sub.LastRecoveredError.Contains(sub.LastErrorLine, StringComparison.OrdinalIgnoreCase))
            {
                return sub.LastErrorLine;
            }
            return sub.LastRecoveredError;
        }

        if (!string.IsNullOrWhiteSpace(sub.LastErrorLine))
            return sub.LastErrorLine;
        if (!string.IsNullOrWhiteSpace(sub.LastRecoveredError))
            return sub.LastRecoveredError;
        if (sub.InRateLimitRetry && !sub.SawDownloadFinished)
            return "Rate limited (interrupted before retry completed)";
        return null;
    }

    private void FinalizeCurrentAttemptLocked(List<CrdlEvent> events, int? processExitCode)
    {
        var state = _current;
        if (state is null || state.EpisodeDoneEmitted) return;

        EmitEpisodeStartIfReady(state, events);

        if (state.IsSeries)
        {
            FinalizeSeriesAttemptLocked(state, events, processExitCode);
            return;
        }

        var error = ResolveEpisodeError(state, processExitCode);
        string? verifiedOutputPath = null;
        bool ok;

        if (error is not null)
        {
            ok = false;
        }
        else if (state.AlreadyOnDisk)
        {
            ok = true;
            verifiedOutputPath = state.ExpectedOutputPath;
        }
        else if (state.SawDownloadFinished)
        {
            var candidatePath = state.ReportedOutputPath;
            if (_relocateOutputFile is not null && !string.IsNullOrWhiteSpace(state.ReportedOutputPath))
            {
                try
                {
                    candidatePath = _relocateOutputFile(state.ReportedOutputPath) ?? candidatePath;
                }
                catch (Exception ex)
                {
                    error = $"Failed to relocate output file: {ex.Message}";
                }
            }

            if (error is not null)
            {
                ok = false;
            }
            else if (_fileExistsChecker is not null)
            {
                if (!string.IsNullOrWhiteSpace(candidatePath) && CheckFileExists(candidatePath))
                {
                    ok = true;
                    verifiedOutputPath = candidatePath;
                }
                else if (!string.IsNullOrWhiteSpace(state.ExpectedOutputPath) && CheckFileExists(state.ExpectedOutputPath))
                {
                    ok = true;
                    verifiedOutputPath = state.ExpectedOutputPath;
                }
                else
                {
                    ok = false;
                    error = "Output file missing on disk after download finished";
                }
            }
            else
            {
                ok = true;
                verifiedOutputPath = candidatePath;
            }
        }
        else
        {
            ok = false;
            error = processExitCode is { } code and not 0
                ? $"crdl.exe exited with code {code}"
                : "Episode did not finish downloading";
        }

        CommitAttemptDone(state, events, ok, error, verifiedOutputPath);
    }

    private void FinalizeSeriesAttemptLocked(EpisodeAttemptState state, List<CrdlEvent> events, int? processExitCode)
    {
        if (state.CurrentSubEpisode is { Finalized: false } openSub)
            FinalizeSubEpisode(state, openSub);

        string? error = null;
        bool ok;

        if (!string.IsNullOrWhiteSpace(state.ExplicitFailure))
        {
            ok = false;
            error = state.ExplicitFailure;
        }
        else if (state.SeriesEpisodesFailed > 0)
        {
            ok = false;
            var total = state.SeriesEpisodesSucceeded + state.SeriesEpisodesSkipped + state.SeriesEpisodesFailed;
            error = state.SeriesFirstError ?? $"{state.SeriesEpisodesFailed}/{total} episodes failed";
        }
        else if (_fatalError is not null)
        {
            ok = false;
            error = _fatalError;
        }
        else if (processExitCode is { } code and not 0)
        {
            ok = false;
            error = $"crdl.exe exited with code {code}";
        }
        else if (state.SeriesEpisodesSucceeded + state.SeriesEpisodesSkipped > 0)
        {
            ok = true;
        }
        else
        {
            ok = false;
            error = "No episodes completed for series";
        }

        CommitAttemptDone(state, events, ok, error, ok ? state.LastVerifiedOutputPath : null);
    }

    private void CommitAttemptDone(
        EpisodeAttemptState state,
        List<CrdlEvent> events,
        bool ok,
        string? error,
        string? verifiedOutputPath)
    {
        state.EpisodeDoneEmitted = true;
        _completedEpisodes++;
        if (!ok)
        {
            _failedEpisodes++;
            if (!string.IsNullOrWhiteSpace(error))
                _episodeErrors.Add(error);
        }

        var fields = new Dictionary<string, object?>
        {
            ["id"] = state.Id,
            ["url"] = state.Url,
            ["episode"] = EffectiveEpisodeNumber(state),
            ["season"] = state.Season,
            ["ok"] = ok
        };
        if (!ok) fields["error"] = error ?? "error";
        if (ok && !string.IsNullOrWhiteSpace(verifiedOutputPath)) fields["output"] = verifiedOutputPath;

        events.Add(MakeEvent("episode_done", fields));
    }

    private string? ResolveEpisodeError(EpisodeAttemptState state, int? processExitCode)
    {
        if (!string.IsNullOrWhiteSpace(state.ExplicitFailure))
            return state.ExplicitFailure;

        if (!string.IsNullOrWhiteSpace(state.LastErrorLine) && !string.IsNullOrWhiteSpace(state.LastRecoveredError))
        {
            // Upstream's Error: line includes episode.Reason (e.g. "does not have access"),
            // which Recovered from error: omits. Keep the richer message when they differ.
            if (state.LastErrorLine.Contains("does not have access", StringComparison.OrdinalIgnoreCase) ||
                !state.LastRecoveredError.Contains(state.LastErrorLine, StringComparison.OrdinalIgnoreCase))
            {
                return state.LastErrorLine;
            }
            return state.LastRecoveredError;
        }

        if (!string.IsNullOrWhiteSpace(state.LastErrorLine))
            return state.LastErrorLine;
        if (!string.IsNullOrWhiteSpace(state.LastRecoveredError))
            return state.LastRecoveredError;
        if (state.InRateLimitRetry && !state.SawDownloadFinished)
            return "Rate limited (interrupted before retry completed)";
        if (!state.SawDownloadFinished && !state.AlreadyOnDisk && _fatalError is not null)
            return _fatalError;
        if (!state.SawDownloadFinished && !state.AlreadyOnDisk && processExitCode is { } code and not 0)
            return $"crdl.exe exited with code {code}";

        return null;
    }

    private bool CheckFileExists(string path)
    {
        if (_fileExistsChecker is null) return true;
        var resolved = !Path.IsPathRooted(path) && !string.IsNullOrWhiteSpace(_baseDirectoryForRelativePaths)
            ? Path.Combine(_baseDirectoryForRelativePaths, path)
            : path;
        return _fileExistsChecker(resolved);
    }

    private static bool DefaultFileExistsAndNonEmpty(string path, string baseDirectory)
    {
        try
        {
            var resolved = !Path.IsPathRooted(path) && !string.IsNullOrWhiteSpace(baseDirectory)
                ? Path.Combine(baseDirectory, path)
                : path;
            var info = new FileInfo(resolved);
            return info.Exists && info.Length > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private static bool IsSeriesUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        var clean = url.Split('?', '#')[0].TrimEnd('/');
        var parts = clean.Split('/');
        for (var i = 0; i < parts.Length - 1; i++)
        {
            if (parts[i].Equals("series", StringComparison.OrdinalIgnoreCase) && parts[i + 1].Length > 0)
                return true;
        }
        return false;
    }

    private static string ExtractContentId(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "";
        var clean = url.Split('?', '#')[0].TrimEnd('/');
        var parts = clean.Split('/');
        for (var i = 0; i < parts.Length - 1; i++)
        {
            if ((parts[i].Equals("watch", StringComparison.OrdinalIgnoreCase) ||
                 parts[i].Equals("series", StringComparison.OrdinalIgnoreCase)) &&
                parts[i + 1].Length > 0)
            {
                return parts[i + 1];
            }
        }
        return "";
    }

    private static CrdlEvent MakeEvent(string name, Dictionary<string, object?> fields)
    {
        var payload = new Dictionary<string, object?>(fields.Count + 1, StringComparer.OrdinalIgnoreCase)
        {
            ["event"] = name
        };
        foreach (var (k, v) in fields) payload[k] = v;

        var root = JsonSerializer.SerializeToElement(payload);
        var raw = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var prop in root.EnumerateObject())
        {
            raw[prop.Name] = prop.Value.ValueKind switch
            {
                JsonValueKind.String => prop.Value.GetString() ?? "",
                JsonValueKind.Null => "",
                _ => prop.Value.GetRawText()
            };
        }

        return new CrdlEvent { Name = name, Root = root, Raw = raw };
    }
}
