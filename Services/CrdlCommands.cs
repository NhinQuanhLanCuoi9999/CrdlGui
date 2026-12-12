using System.IO;

namespace CrdlGui.Services;

/// <summary>Builds the argument list for each crdl.exe operation.</summary>
public static class CrdlCommands
{
    /// <summary>Validate the cookie without downloading anything.</summary>
    public static List<string> CheckAuth(string cookie) => new()
    {
        "--check-auth",
        "--etp-rt", cookie,
        "--json-progress"
    };

    /// <summary>Inspect a device offline. Costs no network requests.</summary>
    public static List<string> CheckDevice(string wvdPath) => new()
    {
        "--check",
        "--wvd", wvdPath,
        "--json-progress"
    };

    /// <summary>
    /// Inspect a device and run a real licence round trip. This contacts a public
    /// Widevine endpoint once per call, so the UI must not invoke it automatically.
    /// </summary>
    public static List<string> CheckDeviceLicense(string wvdPath) => new()
    {
        "--check",
        "--check-license",
        "--wvd", wvdPath,
        "--json-progress"
    };

    public static List<string> Search(string query, int limit, string cookie) => new()
    {
        "--search", query,
        "--search-limit", limit.ToString(),
        "--etp-rt", cookie,
        "--json-progress"
    };

    public static List<string> ListSeasons(string seriesId, string cookie) => new()
    {
        "--list", $"series/{seriesId}",
        "--etp-rt", cookie,
        "--json-progress"
    };

    public static List<string> ListEpisodes(string seasonId, string cookie) => new()
    {
        "--list", $"season/{seasonId}",
        "--etp-rt", cookie,
        "--json-progress"
    };

    /// <summary>
    /// Builds a download invocation with full PR #86 CLI flags. Episodes are always
    /// passed through --file, which keeps a multi-episode run sequential with one
    /// token and one backoff schedule, instead of firing several parallel runs.
    /// </summary>
    public static List<string> Download(DownloadRequest request, string urlsFilePath) =>
        Download(request, urlsFilePath, DownloadCommandOptions.Full);

    /// <summary>
    /// Builds a capability-aware download invocation. Flags unsupported by stock
    /// upstream builds (--json-progress, --wvd, --output-dir) are omitted so Go's
    /// flag.ExitOnError does not abort startup.
    /// </summary>
    public static List<string> Download(
        DownloadRequest request,
        string urlsFilePath,
        DownloadCommandOptions options)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(options);

        var args = new List<string>
        {
            "--file", urlsFilePath,
            "--etp-rt", request.Cookie,
            "--video-quality", request.VideoQuality,
            "--audio-quality", request.AudioQuality
        };

        if (options.SupportsOutputDirFlag)
        {
            args.Add("--output-dir");
            args.Add(request.OutputDirectory);
        }

        if (options.SupportsJsonProgress)
        {
            args.Add("--json-progress");
        }

        if (options.SupportsWvdFlag && !string.IsNullOrWhiteSpace(request.WvdPath))
        {
            args.Add("--wvd");
            args.Add(request.WvdPath);
        }

        if (request.AudioLocales.Count > 0)
        {
            args.Add("--audio-lang");
            args.Add(string.Join(",", request.AudioLocales));
        }

        if (request.SubtitleLocales.Count > 0)
        {
            args.Add("--subs-lang");
            args.Add(string.Join(",", request.SubtitleLocales));
        }

        if (request.CaptionLocales.Count > 0)
        {
            args.Add("--cc-lang");
            args.Add(string.Join(",", request.CaptionLocales));
        }

        if (request.DownloadDelay > TimeSpan.Zero)
        {
            args.Add("--download-delay");
            args.Add(FormatDelay(request.DownloadDelay));
        }

        return args;
    }

    /// <summary>Formats CLI arguments for logs while redacting the etp_rt cookie value.</summary>
    public static string FormatArgsForLog(IReadOnlyList<string> args)
    {
        var masked = new List<string>(args.Count);
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            masked.Add(arg.Contains(' ') ? $"\"{arg}\"" : arg);
            if ((arg is "--etp-rt" or "-etp-rt") && i + 1 < args.Count)
            {
                masked.Add("***");
                i++;
            }
        }
        return string.Join(' ', masked);
    }

    /// <summary>
    /// Go's flag.Duration accepts "90s", "3m", "1h30m". Rounding to whole seconds
    /// avoids emitting fractional values the parser would reject.
    /// </summary>
    public static string FormatDelay(TimeSpan delay)
    {
        var seconds = (int)Math.Round(delay.TotalSeconds);
        if (seconds <= 0) return "0s";
        if (seconds % 3600 == 0) return $"{seconds / 3600}h";
        if (seconds % 60 == 0) return $"{seconds / 60}m";
        return $"{seconds}s";
    }

    /// <summary>Writes the selected episode URLs to a temp file for --file.</summary>
    public static string WriteUrlList(IEnumerable<string> urls)
    {
        var path = Path.Combine(Path.GetTempPath(), $"crdlgui-{Guid.NewGuid():N}.txt");
        File.WriteAllLines(path, urls);
        return path;
    }
}

/// <summary>
/// Capability flags controlling which optional CLI flags are emitted when
/// building a download command. Defaults match the PR #86 fork; disable
/// unsupported flags when targeting stock upstream crdl.exe builds.
/// </summary>
public sealed record DownloadCommandOptions
{
    public DownloadCommandOptions() { }

    public DownloadCommandOptions(bool supportsJsonProgress, bool supportsWvdFlag, bool supportsOutputDirFlag)
    {
        SupportsJsonProgress = supportsJsonProgress;
        SupportsWvdFlag = supportsWvdFlag;
        SupportsOutputDirFlag = supportsOutputDirFlag;
    }

    public bool SupportsJsonProgress { get; init; } = true;
    public bool SupportsWvdFlag { get; init; } = true;
    public bool SupportsOutputDirFlag { get; init; } = true;

    /// <summary>Full PR #86 fork CLI support (--json-progress, --wvd, --output-dir).</summary>
    public static DownloadCommandOptions Full { get; } = new();

    /// <summary>Stock CuteTenshii/crunchyroll-downloader master (has --output-dir; lacks --json-progress and --wvd).</summary>
    public static DownloadCommandOptions UpstreamMaster { get; } = new(false, false, true);

    /// <summary>Stock CuteTenshii/crunchyroll-downloader 1.6.0 (lacks --json-progress, --wvd, and --output-dir).</summary>
    public static DownloadCommandOptions UpstreamLegacy { get; } = new(false, false, false);
}

/// <summary>Everything a download invocation needs.</summary>
public sealed class DownloadRequest
{
    public required string Cookie { get; init; }
    public string? WvdPath { get; init; }
    public required string OutputDirectory { get; init; }
    public string VideoQuality { get; init; } = "1080p";
    public string AudioQuality { get; init; } = "192k";
    public TimeSpan DownloadDelay { get; init; }
    public List<string> AudioLocales { get; init; } = new();
    public List<string> SubtitleLocales { get; init; } = new();
    public List<string> CaptionLocales { get; init; } = new();
}
