using System.IO;

namespace CrdlGui.Services;

/// <summary>
/// Manages an isolated temporary working directory (%TEMP%\crdlgui-stage-&lt;guid&gt;)
/// for stock upstream crdl.exe runs that lack --wvd and/or --output-dir.
/// Stages only the selected Widevine device so drm.go's os.ReadDir(".") cannot
/// pick an unintended .wvd next to crdl.exe, and relocates completed .mkv outputs
/// into the user's target OutputDirectory before cleaning up.
/// </summary>
public sealed class UpstreamStagingWorkspace : IDisposable
{
    public const string StagingDirPrefix = "crdlgui-stage-";

    private bool _disposed;

    public string StagingDirectory { get; }
    public string TargetOutputDirectory { get; }
    public string? StagedDevicePath { get; }

    private UpstreamStagingWorkspace(string stagingDirectory, string targetOutputDirectory, string? stagedDevicePath)
    {
        StagingDirectory = stagingDirectory;
        TargetOutputDirectory = targetOutputDirectory;
        StagedDevicePath = stagedDevicePath;
    }

    /// <summary>
    /// Creates a new staging workspace under %TEMP% and stages the requested
    /// Widevine device (if <paramref name="stageDevice"/> is true).
    /// </summary>
    public static UpstreamStagingWorkspace Create(
        string targetOutputDirectory,
        string? selectedWvdPath = null,
        string? fallbackDeviceSearchDir = null,
        bool stageDevice = true)
    {
        if (string.IsNullOrWhiteSpace(targetOutputDirectory))
            throw new ArgumentException("Target output directory is required.", nameof(targetOutputDirectory));

        var fullTarget = Path.GetFullPath(targetOutputDirectory);
        var stagingDir = Path.Combine(Path.GetTempPath(), $"{StagingDirPrefix}{Guid.NewGuid():N}");
        Directory.CreateDirectory(stagingDir);

        try
        {
            string? stagedDevice = null;
            if (stageDevice)
            {
                stagedDevice = StageDevice(stagingDir, selectedWvdPath, fallbackDeviceSearchDir);
            }
            return new UpstreamStagingWorkspace(stagingDir, fullTarget, stagedDevice);
        }
        catch
        {
            TryDeleteDirectory(stagingDir);
            throw;
        }
    }

    /// <summary>
    /// Relocates a single produced .mkv file from <see cref="StagingDirectory"/> into
    /// <see cref="TargetOutputDirectory"/>, preserving its relative &lt;series&gt;/&lt;file&gt;.mkv path.
    /// </summary>
    public string RelocateFile(string pathInStaging)
    {
        if (string.IsNullOrWhiteSpace(pathInStaging))
            throw new ArgumentException("Source path cannot be empty.", nameof(pathInStaging));

        var fullStaging = EnsureTrailingSeparator(Path.GetFullPath(StagingDirectory));
        var candidateSource = Path.IsPathRooted(pathInStaging)
            ? Path.GetFullPath(pathInStaging)
            : Path.GetFullPath(Path.Combine(StagingDirectory, pathInStaging));

        if (!candidateSource.StartsWith(fullStaging, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Refusing to relocate file outside staging directory: {pathInStaging}");

        if (!File.Exists(candidateSource))
            throw new FileNotFoundException("Staged output file does not exist.", candidateSource);

        var relative = Path.GetRelativePath(StagingDirectory, candidateSource);
        var fullTargetRoot = EnsureTrailingSeparator(Path.GetFullPath(TargetOutputDirectory));
        var destination = Path.GetFullPath(Path.Combine(TargetOutputDirectory, relative));

        if (!destination.StartsWith(fullTargetRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Resolved destination escapes target output directory: {destination}");

        var destParent = Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(destParent))
            Directory.CreateDirectory(destParent);

        MoveWithRetry(candidateSource, destination);
        CleanupEmptyParents(Path.GetDirectoryName(candidateSource), StagingDirectory);
        return destination;
    }

    /// <summary>
    /// Sweeps any non-empty .mkv files currently inside <see cref="StagingDirectory"/>
    /// into <see cref="TargetOutputDirectory"/>.
    /// </summary>
    public IReadOnlyList<string> RelocateAllMkvFiles()
    {
        if (!Directory.Exists(StagingDirectory))
            return Array.Empty<string>();

        var moved = new List<string>();
        foreach (var file in Directory.EnumerateFiles(StagingDirectory, "*.mkv", SearchOption.AllDirectories))
        {
            var info = new FileInfo(file);
            if (!info.Exists || info.Length <= 0) continue;
            moved.Add(RelocateFile(file));
        }
        return moved;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        TryDeleteDirectory(StagingDirectory);
    }

    private static string? StageDevice(string stagingDir, string? selectedWvdPath, string? fallbackSearchDir)
    {
        if (!string.IsNullOrWhiteSpace(selectedWvdPath))
        {
            var fullSelected = Path.GetFullPath(selectedWvdPath);
            if (!File.Exists(fullSelected))
                throw new FileNotFoundException("Selected Widevine device file was not found.", fullSelected);

            return CopyDeviceIntoStaging(stagingDir, fullSelected);
        }

        if (string.IsNullOrWhiteSpace(fallbackSearchDir) || !Directory.Exists(fallbackSearchDir))
            return null;

        // Mirror upstream drm.go: first .wvd wins, otherwise client_id.bin + private_key.pem.
        try
        {
            var firstWvd = Directory.EnumerateFiles(fallbackSearchDir, "*.wvd")
                .FirstOrDefault();
            if (firstWvd is not null)
                return CopyDeviceIntoStaging(stagingDir, firstWvd);

            var clientId = Path.Combine(fallbackSearchDir, "client_id.bin");
            var privateKey = Path.Combine(fallbackSearchDir, "private_key.pem");
            if (File.Exists(clientId) && File.Exists(privateKey))
                return CopyDeviceIntoStaging(stagingDir, clientId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return null;
    }

    private static string CopyDeviceIntoStaging(string stagingDir, string sourceFile)
    {
        var baseName = Path.GetFileName(sourceFile);
        if (baseName.EndsWith(".wvd", StringComparison.OrdinalIgnoreCase))
        {
            // Stock upstream drm.go uses case-sensitive strings.HasSuffix(name, ".wvd").
            var normalizedName = Path.GetFileNameWithoutExtension(baseName) + ".wvd";
            var destWvd = Path.Combine(stagingDir, normalizedName);
            File.Copy(sourceFile, destWvd, overwrite: true);
            return destWvd;
        }

        if (baseName.Equals("client_id.bin", StringComparison.OrdinalIgnoreCase) ||
            baseName.Equals("private_key.pem", StringComparison.OrdinalIgnoreCase))
        {
            var sourceDir = Path.GetDirectoryName(sourceFile)!;
            var clientIdSrc = Path.Combine(sourceDir, "client_id.bin");
            var privateKeySrc = Path.Combine(sourceDir, "private_key.pem");

            if (!File.Exists(clientIdSrc))
                throw new FileNotFoundException("Sibling client_id.bin was not found next to private_key.pem.", clientIdSrc);
            if (!File.Exists(privateKeySrc))
                throw new FileNotFoundException("Sibling private_key.pem was not found next to client_id.bin.", privateKeySrc);

            var clientIdDst = Path.Combine(stagingDir, "client_id.bin");
            var privateKeyDst = Path.Combine(stagingDir, "private_key.pem");
            File.Copy(clientIdSrc, clientIdDst, overwrite: true);
            File.Copy(privateKeySrc, privateKeyDst, overwrite: true);
            return clientIdDst;
        }

        throw new ArgumentException($"Unsupported Widevine device file '{baseName}'. Expected .wvd, client_id.bin, or private_key.pem.", nameof(sourceFile));
    }

    private static void MoveWithRetry(string source, string destination)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                File.Move(source, destination, overwrite: true);
                return;
            }
            catch (IOException) when (attempt < 2)
            {
                Thread.Sleep(150 * (attempt + 1));
            }
        }
    }

    private static void CleanupEmptyParents(string? dir, string stopAtRoot)
    {
        var fullStop = Path.GetFullPath(stopAtRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        while (!string.IsNullOrEmpty(dir))
        {
            var fullDir = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(fullDir, fullStop, StringComparison.OrdinalIgnoreCase))
                break;

            try
            {
                if (Directory.Exists(fullDir) && !Directory.EnumerateFileSystemEntries(fullDir).Any())
                    Directory.Delete(fullDir);
                else
                    break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                break;
            }

            dir = Path.GetDirectoryName(fullDir);
        }
    }

    private static string EnsureTrailingSeparator(string path) =>
        path.EndsWith(Path.DirectorySeparatorChar) || path.EndsWith(Path.AltDirectorySeparatorChar)
            ? path
            : path + Path.DirectorySeparatorChar;

    private static void TryDeleteDirectory(string path)
    {
        if (!Directory.Exists(path)) return;
        try
        {
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                try
                {
                    var attrs = File.GetAttributes(file);
                    if ((attrs & FileAttributes.ReadOnly) != 0)
                        File.SetAttributes(file, attrs & ~FileAttributes.ReadOnly);
                }
                catch
                {
                }
            }
            Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>Outcome of executing a capability-aware download batch via <see cref="UpstreamDownloadAdapter"/>.</summary>
public sealed class UpstreamDownloadResult
{
    public required CrdlResult ProcessResult { get; init; }
    public int CompletedEpisodes { get; init; }
    public int FailedEpisodes { get; init; }
    public int SucceededEpisodes => Math.Max(0, CompletedEpisodes - FailedEpisodes);
    public IReadOnlyList<string> RelocatedFiles { get; init; } = Array.Empty<string>();
    public bool UsedFallbackParser { get; init; }
    public bool UsedStagingWorkspace { get; init; }
    public string? FatalError { get; init; }
    public bool Ok => ProcessResult.Ok && FailedEpisodes == 0;
}

/// <summary>
/// Unified download execution adapter supporting PR #86 (--json-progress, --wvd, --output-dir),
/// stock upstream master (--output-dir only), and stock upstream 1.6.0 (no --json-progress,
/// no --wvd, no --output-dir) transparently.
/// </summary>
public static class UpstreamDownloadAdapter
{
    public static async Task<UpstreamDownloadResult> RunAsync(
        string crdlExe,
        DownloadRequest request,
        string urlsFilePath,
        DownloadCommandOptions options,
        IReadOnlyList<UpstreamExpectedEpisode>? expectedEpisodes = null,
        Action<CrdlEvent>? onEvent = null,
        Action<string>? onLog = null,
        CrdlRunner? runner = null,
        string? ffmpegExePath = null,
        CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(crdlExe);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(urlsFilePath);
        ArgumentNullException.ThrowIfNull(options);

        var needsDeviceStaging = !options.SupportsWvdFlag && !string.IsNullOrWhiteSpace(request.WvdPath);
        var needsOutputStaging = !options.SupportsOutputDirFlag;
        var needsStaging = needsDeviceStaging || needsOutputStaging;

        // If running inside a temp staging WorkingDirectory, ensure relative OutputDirectory
        // resolves against the caller's intended directory rather than the temp staging folder.
        var effectiveOutputDir = !string.IsNullOrWhiteSpace(request.OutputDirectory)
            ? Path.GetFullPath(request.OutputDirectory)
            : request.OutputDirectory;
        var effectiveRequest = needsStaging && !string.Equals(effectiveOutputDir, request.OutputDirectory, StringComparison.Ordinal)
            ? new DownloadRequest
            {
                Cookie = request.Cookie,
                WvdPath = request.WvdPath,
                OutputDirectory = effectiveOutputDir,
                VideoQuality = request.VideoQuality,
                AudioQuality = request.AudioQuality,
                DownloadDelay = request.DownloadDelay,
                AudioLocales = request.AudioLocales,
                SubtitleLocales = request.SubtitleLocales,
                CaptionLocales = request.CaptionLocales
            }
            : request;

        var args = CrdlCommands.Download(effectiveRequest, urlsFilePath, options);

        UpstreamStagingWorkspace? workspace = null;
        if (needsStaging)
        {
            workspace = UpstreamStagingWorkspace.Create(
                targetOutputDirectory: effectiveOutputDir,
                selectedWvdPath: effectiveRequest.WvdPath,
                fallbackDeviceSearchDir: CrdlLocator.WorkingDirectoryFor(crdlExe),
                stageDevice: !options.SupportsWvdFlag);
        }

        var activeRunner = runner ?? new CrdlRunner();
        var relocatedFiles = new List<string>();
        var relocatedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var relocateLock = new object();

        var resolvedFfmpeg = !string.IsNullOrWhiteSpace(ffmpegExePath)
            ? ffmpegExePath
            : CrdlLocator.FindFfmpeg(crdlExe);
        var prependPath = !string.IsNullOrWhiteSpace(resolvedFfmpeg)
            ? Path.GetDirectoryName(resolvedFfmpeg)
            : null;

        var runOptions = new CrdlRunOptions
        {
            WorkingDirectoryOverride = workspace?.StagingDirectory,
            PrependPath = prependPath
        };

        string? RelocateAndTrack(string pathInStaging)
        {
            if (workspace is null) return pathInStaging;
            var moved = workspace.RelocateFile(pathInStaging);
            lock (relocateLock)
            {
                if (relocatedSet.Add(moved))
                    relocatedFiles.Add(moved);
            }
            return moved;
        }

        void SweepRemainingMkv()
        {
            if (workspace is null) return;
            foreach (var moved in workspace.RelocateAllMkvFiles())
            {
                lock (relocateLock)
                {
                    if (relocatedSet.Add(moved))
                        relocatedFiles.Add(moved);
                }
            }
        }

        if (options.SupportsJsonProgress)
        {
            var failedEpisodes = 0;
            var completedEpisodes = 0;

            void HandleJsonEvent(CrdlEvent ev)
            {
                if (ev.Name == "episode_done")
                {
                    Interlocked.Increment(ref completedEpisodes);
                    if (ev.Bool("ok") != true)
                        Interlocked.Increment(ref failedEpisodes);
                    else if (needsOutputStaging)
                        SweepRemainingMkv();
                }
                onEvent?.Invoke(ev);
            }

            void HandleJsonLog(string line) => onLog?.Invoke(line);

            activeRunner.EventReceived += HandleJsonEvent;
            activeRunner.LogReceived += HandleJsonLog;
            try
            {
                var rawResult = await activeRunner.RunAsync(crdlExe, args, runOptions, cancellation).ConfigureAwait(false);
                if (needsOutputStaging)
                    SweepRemainingMkv();

                return new UpstreamDownloadResult
                {
                    ProcessResult = rawResult,
                    CompletedEpisodes = completedEpisodes,
                    FailedEpisodes = failedEpisodes,
                    RelocatedFiles = relocatedFiles.ToArray(),
                    UsedFallbackParser = false,
                    UsedStagingWorkspace = needsStaging
                };
            }
            finally
            {
                activeRunner.EventReceived -= HandleJsonEvent;
                activeRunner.LogReceived -= HandleJsonLog;
                workspace?.Dispose();
            }
        }
        else
        {
            var verifyRoot = needsOutputStaging || options.SupportsOutputDirFlag
                ? effectiveOutputDir
                : CrdlLocator.WorkingDirectoryFor(crdlExe);

            var parser = new UpstreamOutputParser(
                expectedEpisodes,
                verifyRoot,
                relocateOutputFile: needsOutputStaging ? RelocateAndTrack : null);

            void HandleStdOut(string line)
            {
                var parsed = parser.FeedStdoutLine(line);
                if (parsed.CleanLogLine is not null)
                    onLog?.Invoke(parsed.CleanLogLine);
                foreach (var ev in parsed.Events)
                    onEvent?.Invoke(ev);
            }

            void HandleStdErr(string line)
            {
                parser.FeedStderrLine(line);
                onLog?.Invoke(line);
            }

            activeRunner.StdOutLineReceived += HandleStdOut;
            activeRunner.StdErrLineReceived += HandleStdErr;
            try
            {
                CrdlResult rawResult;
                try
                {
                    rawResult = await activeRunner.RunAsync(crdlExe, args, runOptions, cancellation).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    parser.Complete(-1, wasCancelled: true);
                    throw;
                }

                var trailing = parser.Complete(rawResult.ExitCode, wasCancelled: false);
                foreach (var ev in trailing)
                    onEvent?.Invoke(ev);

                if (needsOutputStaging)
                    SweepRemainingMkv();

                var effectiveResult = rawResult.ExitCode == 0 && (parser.FailedEpisodes > 0 || parser.HasErrors)
                    ? new CrdlResult(1, rawResult.StdErr)
                    : rawResult;

                return new UpstreamDownloadResult
                {
                    ProcessResult = effectiveResult,
                    CompletedEpisodes = parser.CompletedEpisodes,
                    FailedEpisodes = parser.FailedEpisodes,
                    RelocatedFiles = relocatedFiles.ToArray(),
                    UsedFallbackParser = true,
                    UsedStagingWorkspace = needsStaging,
                    FatalError = parser.FatalError
                };
            }
            finally
            {
                activeRunner.StdOutLineReceived -= HandleStdOut;
                activeRunner.StdErrLineReceived -= HandleStdErr;
                workspace?.Dispose();
            }
        }
    }
}
