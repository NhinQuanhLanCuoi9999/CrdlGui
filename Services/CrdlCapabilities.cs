using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace CrdlGui.Services;

/// <summary>Classification of a probed crdl.exe executable based on its supported CLI flags.</summary>
public enum CrdlBinaryFlavor
{
    Missing,
    Unsupported,
    Upstream160,
    UpstreamMaster,
    FullCli
}

/// <summary>
/// Probes a crdl.exe binary via <c>crdl.exe -h</c> to detect which CLI flags are supported
/// (stock 1.6.0, stock master, or PR #86 pr/cli-support fork) and caches results by
/// normalized path, timestamp, and file length.
/// </summary>
public sealed partial record CrdlCapabilities
{
    private static readonly TimeSpan DefaultProbeTimeout = TimeSpan.FromSeconds(4);
    private static readonly IReadOnlySet<string> EmptyFlagSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    private readonly record struct CacheKey(string NormalizedPath, DateTime LastWriteTimeUtc, long FileLength);

    private static readonly ConcurrentDictionary<CacheKey, CrdlCapabilities> Cache = new();

    [GeneratedRegex(@"^\s*--?([A-Za-z0-9][A-Za-z0-9_-]*)(?=$|[\s=,:])")]
    private static partial Regex LineStartFlagRegex();

    [GeneratedRegex(@"^\s*(?:--?[A-Za-z0-9][A-Za-z0-9_-]*(?:=[^\s,]*)?(?:\s*,\s*|\s+|$))+$")]
    private static partial Regex PureFlagListLineRegex();

    [GeneratedRegex(@"(?<!\S)--?([A-Za-z0-9][A-Za-z0-9_-]*)(?=$|[\s=,:])")]
    private static partial Regex InlineFlagTokenRegex();

    [GeneratedRegex(@"^\s*--?[A-Za-z0-9][A-Za-z0-9_-]*(?:\s*,\s*--?([A-Za-z0-9][A-Za-z0-9_-]*))+")]
    private static partial Regex MultiAliasPrefixRegex();

    public string? ExecutablePath { get; init; }
    public bool Exists { get; init; }
    public int? ExitCode { get; init; }
    public string? ProbeError { get; init; }
    public string RawHelpText { get; init; } = "";
    public IReadOnlySet<string> DetectedFlags { get; init; } = EmptyFlagSet;

    public bool HasCheck { get; init; }
    public bool HasCheckLicense { get; init; }
    public bool HasCheckAuth { get; init; }
    public bool HasSearch { get; init; }
    public bool HasList { get; init; }
    public bool HasWvd { get; init; }
    public bool HasJsonProgress { get; init; }
    public bool HasHeadless { get; init; }
    public bool HasOutputDir { get; init; }
    public bool HasFile { get; init; }
    public bool HasUrl { get; init; }
    public bool HasSeason { get; init; }
    public bool HasDownloadDelay { get; init; }

    public bool HasEtpRt { get; init; }
    public bool HasSearchLimit { get; init; }
    public bool HasAudioLang { get; init; }
    public bool HasSubsLang { get; init; }
    public bool HasCcLang { get; init; }
    public bool HasVideoQuality { get; init; }
    public bool HasAudioQuality { get; init; }
    public bool HasDebugManifest { get; init; }

    /// <summary>True when the binary supports downloading episodes via <c>--file</c> and <c>--url</c>.</summary>
    public bool CanDownload => ProbeError is null && Exists && HasFile && HasUrl;

    /// <summary>True when the binary supports the full PR #86 CLI surface.</summary>
    public bool SupportsFullCli =>
        CanDownload &&
        HasCheck &&
        HasCheckLicense &&
        HasCheckAuth &&
        HasSearch &&
        HasList &&
        HasWvd &&
        HasJsonProgress &&
        HasOutputDir;

    /// <summary>True when the binary supports stock upstream download flags (1.6.0, master, or fork).</summary>
    public bool IsUpstreamCompatible => CanDownload;

    /// <summary>True when downloads are supported, but require upstream compatibility handling.</summary>
    public bool RequiresUpstreamCompat => CanDownload && !SupportsFullCli;

    /// <summary>True when probing completed without errors and recognized CLI flags.</summary>
    public bool ProbeSucceeded => ProbeError is null && DetectedFlags.Count > 0;

    public CrdlBinaryFlavor Flavor { get; init; }

    public string Summary => Flavor switch
    {
        CrdlBinaryFlavor.FullCli => "PR #86 CLI (full)",
        CrdlBinaryFlavor.UpstreamMaster => "Upstream master (compat)",
        CrdlBinaryFlavor.Upstream160 => "Upstream 1.6.0 (compat)",
        CrdlBinaryFlavor.Missing => "crdl.exe missing",
        _ => ProbeError ?? "Unsupported executable"
    };

    public bool HasFlag(string flagName)
    {
        if (string.IsNullOrWhiteSpace(flagName)) return false;
        var normalized = flagName.Trim().TrimStart('-');
        return normalized.Length > 0 && DetectedFlags.Contains(normalized);
    }

    public static void ClearCache() => Cache.Clear();

    public static CrdlCapabilities Missing(string? executablePath = null) => new()
    {
        ExecutablePath = executablePath,
        Exists = false,
        ProbeError = string.IsNullOrWhiteSpace(executablePath)
            ? "No crdl.exe path configured."
            : $"File not found: {executablePath}",
        Flavor = CrdlBinaryFlavor.Missing
    };

    public static CrdlCapabilities Probe(string? crdlExePath, TimeSpan? timeout = null)
    {
        if (!TryPrepareProbe(crdlExePath, out var fullPath, out var cacheKey, out var missingOrCached))
            return missingOrCached!;

        var effectiveTimeout = NormalizeTimeout(timeout);
        try
        {
            using var process = CreateHelpProcess(fullPath);
            var stdout = new StringBuilder();
            var stderr = new StringBuilder();
            var stdoutLock = new object();
            var stderrLock = new object();
            using var stdoutDone = new ManualResetEventSlim(false);
            using var stderrDone = new ManualResetEventSlim(false);

            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data is null) { stdoutDone.Set(); return; }
                lock (stdoutLock) stdout.AppendLine(e.Data);
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is null) { stderrDone.Set(); return; }
                lock (stderrLock) stderr.AppendLine(e.Data);
            };

            process.Start();
            try { process.StandardInput.Close(); } catch (IOException) { }
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            if (!process.WaitForExit((int)effectiveTimeout.TotalMilliseconds))
            {
                TryKillTree(process);
                return TimeoutResult(fullPath, effectiveTimeout);
            }

            stdoutDone.Wait(500);
            stderrDone.Wait(500);

            string combined;
            lock (stdoutLock)
            lock (stderrLock)
            {
                combined = CombineStreams(stdout.ToString(), stderr.ToString());
            }

            var caps = ParseHelpOutput(combined, process.ExitCode, fullPath);
            Cache[cacheKey] = caps;
            return caps;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            return new CrdlCapabilities
            {
                ExecutablePath = fullPath,
                Exists = File.Exists(fullPath),
                ProbeError = $"Failed to run crdl.exe -h: {ex.Message}",
                Flavor = File.Exists(fullPath) ? CrdlBinaryFlavor.Unsupported : CrdlBinaryFlavor.Missing
            };
        }
    }

    public static async Task<CrdlCapabilities> ProbeAsync(
        string? crdlExePath,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryPrepareProbe(crdlExePath, out var fullPath, out var cacheKey, out var missingOrCached))
            return missingOrCached!;

        var effectiveTimeout = NormalizeTimeout(timeout);
        try
        {
            using var process = CreateHelpProcess(fullPath);
            var stdout = new StringBuilder();
            var stderr = new StringBuilder();
            var stdoutLock = new object();
            var stderrLock = new object();
            var stdoutDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var stderrDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data is null) { stdoutDone.TrySetResult(true); return; }
                lock (stdoutLock) stdout.AppendLine(e.Data);
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is null) { stderrDone.TrySetResult(true); return; }
                lock (stderrLock) stderr.AppendLine(e.Data);
            };

            process.Start();
            try { process.StandardInput.Close(); } catch (IOException) { }
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(effectiveTimeout);

            try
            {
                await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                TryKillTree(process);
                throw;
            }
            catch (OperationCanceledException)
            {
                TryKillTree(process);
                return TimeoutResult(fullPath, effectiveTimeout);
            }

            try
            {
                await Task.WhenAll(stdoutDone.Task, stderrDone.Task)
                    .WaitAsync(TimeSpan.FromMilliseconds(500), cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
            }

            string combined;
            lock (stdoutLock)
            lock (stderrLock)
            {
                combined = CombineStreams(stdout.ToString(), stderr.ToString());
            }

            var caps = ParseHelpOutput(combined, process.ExitCode, fullPath);
            Cache[cacheKey] = caps;
            return caps;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            return new CrdlCapabilities
            {
                ExecutablePath = fullPath,
                Exists = File.Exists(fullPath),
                ProbeError = $"Failed to run crdl.exe -h: {ex.Message}",
                Flavor = File.Exists(fullPath) ? CrdlBinaryFlavor.Unsupported : CrdlBinaryFlavor.Missing
            };
        }
    }

    /// <summary>
    /// Parses <c>crdl.exe -h</c> help text into strongly typed flag capabilities.
    /// Safe to call directly in unit tests without spawning a child process.
    /// </summary>
    public static CrdlCapabilities ParseHelpOutput(
        string? helpText,
        int exitCode = 0,
        string? executablePath = null,
        string? probeError = null)
    {
        var raw = helpText ?? "";
        var clean = CrdlRunner.StripAnsi(raw);
        var flags = ExtractFlags(clean);

        var hasCheck = flags.Contains("check");
        var hasCheckLicense = flags.Contains("check-license");
        var hasCheckAuth = flags.Contains("check-auth");
        var hasSearch = flags.Contains("search");
        var hasList = flags.Contains("list");
        var hasWvd = flags.Contains("wvd");
        var hasJsonProgress = flags.Contains("json-progress");
        var hasHeadless = flags.Contains("headless");
        var hasOutputDir = flags.Contains("output-dir");
        var hasFile = flags.Contains("file");
        var hasUrl = flags.Contains("url");
        var hasSeason = flags.Contains("season");
        var hasDownloadDelay = flags.Contains("download-delay");

        var error = probeError;
        if (error is null && flags.Count == 0)
        {
            error = exitCode is 0 or 2
                ? "No crdl.exe CLI flags detected in help output."
                : $"crdl.exe -h exited with code {exitCode} without CLI flags.";
        }

        var canDownload = error is null && hasFile && hasUrl;
        var supportsFullCli = canDownload &&
            hasCheck &&
            hasCheckLicense &&
            hasCheckAuth &&
            hasSearch &&
            hasList &&
            hasWvd &&
            hasJsonProgress &&
            hasOutputDir;

        var flavor = !canDownload
            ? CrdlBinaryFlavor.Unsupported
            : supportsFullCli
                ? CrdlBinaryFlavor.FullCli
                : hasOutputDir
                    ? CrdlBinaryFlavor.UpstreamMaster
                    : CrdlBinaryFlavor.Upstream160;

        return new CrdlCapabilities
        {
            ExecutablePath = executablePath,
            Exists = true,
            ExitCode = exitCode,
            ProbeError = error,
            RawHelpText = clean,
            DetectedFlags = flags,
            HasCheck = hasCheck,
            HasCheckLicense = hasCheckLicense,
            HasCheckAuth = hasCheckAuth,
            HasSearch = hasSearch,
            HasList = hasList,
            HasWvd = hasWvd,
            HasJsonProgress = hasJsonProgress,
            HasHeadless = hasHeadless,
            HasOutputDir = hasOutputDir,
            HasFile = hasFile,
            HasUrl = hasUrl,
            HasSeason = hasSeason,
            HasDownloadDelay = hasDownloadDelay,
            HasEtpRt = flags.Contains("etp-rt"),
            HasSearchLimit = flags.Contains("search-limit"),
            HasAudioLang = flags.Contains("audio-lang"),
            HasSubsLang = flags.Contains("subs-lang"),
            HasCcLang = flags.Contains("cc-lang"),
            HasVideoQuality = flags.Contains("video-quality"),
            HasAudioQuality = flags.Contains("audio-quality"),
            HasDebugManifest = flags.Contains("debug-manifest"),
            Flavor = flavor
        };
    }

    private static HashSet<string> ExtractFlags(string helpText)
    {
        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(helpText))
            return flags;

        var lines = helpText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;

            if (PureFlagListLineRegex().IsMatch(line))
            {
                foreach (Match m in InlineFlagTokenRegex().Matches(line))
                    flags.Add(m.Groups[1].Value);
                continue;
            }

            var startMatch = LineStartFlagRegex().Match(line);
            if (!startMatch.Success) continue;

            flags.Add(startMatch.Groups[1].Value);

            var aliasMatch = MultiAliasPrefixRegex().Match(line);
            if (aliasMatch.Success)
            {
                foreach (Capture c in aliasMatch.Groups[1].Captures)
                    flags.Add(c.Value);
            }
        }

        // Only fall back to inline scanning when no flag-definition lines were seen and
        // the output is not an error message quoting an unknown flag name.
        if (flags.Count == 0 && !LooksLikeFlagError(helpText))
        {
            foreach (Match m in InlineFlagTokenRegex().Matches(helpText))
                flags.Add(m.Groups[1].Value);
        }

        return flags;
    }

    private static bool LooksLikeFlagError(string text) =>
        text.Contains("flag provided but not defined", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("unknown flag", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("unrecognized option", StringComparison.OrdinalIgnoreCase);

    private static bool TryPrepareProbe(
        string? crdlExePath,
        out string fullPath,
        out CacheKey cacheKey,
        out CrdlCapabilities? immediateResult)
    {
        fullPath = "";
        cacheKey = default;
        immediateResult = null;

        if (string.IsNullOrWhiteSpace(crdlExePath))
        {
            immediateResult = Missing(crdlExePath);
            return false;
        }

        try
        {
            fullPath = Path.GetFullPath(crdlExePath.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            immediateResult = new CrdlCapabilities
            {
                ExecutablePath = crdlExePath,
                Exists = false,
                ProbeError = ex.Message,
                Flavor = CrdlBinaryFlavor.Missing
            };
            return false;
        }

        var info = new FileInfo(fullPath);
        if (!info.Exists)
        {
            immediateResult = Missing(fullPath);
            return false;
        }

        var normalizedKeyPath = OperatingSystem.IsWindows()
            ? fullPath.ToUpperInvariant()
            : fullPath;

        cacheKey = new CacheKey(normalizedKeyPath, info.LastWriteTimeUtc, info.Length);
        if (Cache.TryGetValue(cacheKey, out var cached))
        {
            immediateResult = cached;
            return false;
        }

        return true;
    }

    private static TimeSpan NormalizeTimeout(TimeSpan? timeout) =>
        timeout is { } t && t > TimeSpan.Zero ? t : DefaultProbeTimeout;

    private static Process CreateHelpProcess(string fullPath)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fullPath,
            WorkingDirectory = Path.GetDirectoryName(fullPath) ?? Environment.CurrentDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        startInfo.ArgumentList.Add("-h");
        return new Process { StartInfo = startInfo };
    }

    private static string CombineStreams(string stdout, string stderr)
    {
        if (string.IsNullOrWhiteSpace(stdout)) return stderr;
        if (string.IsNullOrWhiteSpace(stderr)) return stdout;
        return stdout.TrimEnd() + "\n" + stderr;
    }

    private static CrdlCapabilities TimeoutResult(string fullPath, TimeSpan timeout) => new()
    {
        ExecutablePath = fullPath,
        Exists = true,
        ProbeError = $"Timed out after {timeout.TotalSeconds:0.#}s while running crdl.exe -h.",
        Flavor = CrdlBinaryFlavor.Unsupported
    };

    private static void TryKillTree(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch
        {
        }
    }
}
