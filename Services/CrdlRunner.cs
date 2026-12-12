using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CrdlGui.Models;

namespace CrdlGui.Services;

/// <summary>A single JSON event line emitted by crdl.exe.</summary>
public sealed class CrdlEvent
{
    public required string Name { get; init; }
    public required JsonElement Root { get; init; }
    public Dictionary<string, string> Raw { get; init; } = new();

    public string? Str(string key) => Raw.TryGetValue(key, out var v) ? v : null;

    public int? Int(string key) =>
        Raw.TryGetValue(key, out var v) && int.TryParse(v, out var parsed) ? parsed : null;

    public bool? Bool(string key) =>
        Raw.TryGetValue(key, out var v) && bool.TryParse(v, out var parsed) ? parsed : null;
}

/// <summary>Result of a finished crdl.exe invocation.</summary>
public sealed record CrdlResult(int ExitCode, string StdErr)
{
    public bool Ok => ExitCode == 0;
}

/// <summary>Optional overrides for running crdl.exe inside an isolated staging workspace.</summary>
public sealed record CrdlRunOptions
{
    /// <summary>Overrides the process working directory (otherwise the directory of crdl.exe).</summary>
    public string? WorkingDirectoryOverride { get; init; }

    /// <summary>
    /// Directory (or Path.PathSeparator-delimited directories) prepended to PATH so
    /// stock upstream findFFmpeg() still resolves ffmpeg when run from a staging dir.
    /// </summary>
    public string? PrependPath { get; init; }
}

/// <summary>
/// Runs crdl.exe, decoding its stdout line by line. JSON lines become typed
/// events; anything else is forwarded as plain log text with ANSI escapes
/// stripped, so a run without --json-progress still renders cleanly.
/// </summary>
public sealed class CrdlRunner
{
    private static readonly Regex Ansi = new(@"\x1b\[[0-9;?]*[A-Za-z]", RegexOptions.Compiled);

    private readonly object _processLock = new();
    private Process? _process;

    public bool IsRunning
    {
        get
        {
            lock (_processLock)
            {
                if (_process is null) return false;
                try { return !_process.HasExited; }
                catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
                {
                    return false;
                }
            }
        }
    }

    /// <summary>Raised on the thread pool for every JSON event line.</summary>
    public event Action<CrdlEvent>? EventReceived;

    /// <summary>Raised on the thread pool for every non-JSON output line (stdout and stderr).</summary>
    public event Action<string>? LogReceived;

    /// <summary>Raised on the thread pool for every non-JSON stdout line.</summary>
    public event Action<string>? StdOutLineReceived;

    /// <summary>Raised on the thread pool for every stderr line.</summary>
    public event Action<string>? StdErrLineReceived;

    /// <summary>Drops cursor-movement escape sequences so redirected output stays readable.</summary>
    public static string StripAnsi(string text) => Ansi.Replace(text, "");

    public Task<CrdlResult> RunAsync(
        string crdlExe,
        IEnumerable<string> args,
        CancellationToken cancellation) =>
        RunAsync(crdlExe, args, options: null, cancellation);

    public Task<CrdlResult> RunAsync(
        string crdlExe,
        IEnumerable<string> args,
        string? workingDirectoryOverride,
        string? prependPath,
        CancellationToken cancellation) =>
        RunAsync(
            crdlExe,
            args,
            new CrdlRunOptions
            {
                WorkingDirectoryOverride = workingDirectoryOverride,
                PrependPath = prependPath
            },
            cancellation);

    public async Task<CrdlResult> RunAsync(
        string crdlExe,
        IEnumerable<string> args,
        CrdlRunOptions? options,
        CancellationToken cancellation)
    {
        var resolvedExe = ResolveExecutablePath(crdlExe);
        var workingDir = !string.IsNullOrWhiteSpace(options?.WorkingDirectoryOverride)
            ? Path.GetFullPath(options.WorkingDirectoryOverride)
            : CrdlLocator.WorkingDirectoryFor(resolvedExe);

        var startInfo = new ProcessStartInfo
        {
            FileName = resolvedExe,
            // crdl resolves its Widevine device from the process working
            // directory unless --wvd is supported and supplied.
            WorkingDirectory = workingDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        ApplyPrependPath(startInfo, options?.PrependPath);
        foreach (var arg in args) startInfo.ArgumentList.Add(arg);

        var stderrLock = new object();
        var stderr = new StringBuilder();
        var stdoutDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stderrDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var process = new Process { StartInfo = startInfo };
        lock (_processLock) _process = process;

        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null)
            {
                stdoutDone.TrySetResult(true);
                return;
            }
            try
            {
                HandleLine(e.Data);
            }
            catch (Exception ex)
            {
                SafeNotifyLog($"[runner] Error processing stdout: {ex.Message}");
            }
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null)
            {
                stderrDone.TrySetResult(true);
                return;
            }
            try
            {
                var clean = StripAnsi(e.Data).Trim('\r').TrimEnd();
                lock (stderrLock) stderr.AppendLine(clean);
                SafeNotifyStdErr(clean);
                SafeNotifyLog(clean);
            }
            catch (Exception ex)
            {
                lock (stderrLock) stderr.AppendLine($"[runner] Error processing stderr: {ex.Message}");
            }
        };

        int exitCode;
        try
        {
            process.Start();
            try { process.StandardInput.Close(); } catch (IOException) { }
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            try
            {
                await process.WaitForExitAsync(cancellation).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                KillLocked(process);
                try { await Task.WhenAll(stdoutDone.Task, stderrDone.Task).WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false); }
                catch { }
                throw;
            }

            // WaitForExitAsync does not wait for BeginOutputReadLine/BeginErrorReadLine
            // callbacks to flush their final lines; wait briefly for both EOF markers so
            // trailing check/episode events are never dropped or racing with stderr.ToString().
            try
            {
                await Task.WhenAll(stdoutDone.Task, stderrDone.Task)
                    .WaitAsync(TimeSpan.FromSeconds(3))
                    .ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // A lingering child process may still hold the inherited pipe handle.
            }

            exitCode = process.ExitCode;
        }
        finally
        {
            lock (_processLock)
            {
                if (ReferenceEquals(_process, process))
                    _process = null;
                try { process.Dispose(); } catch { }
            }
        }

        string stderrText;
        lock (stderrLock) stderrText = stderr.ToString();
        return new CrdlResult(exitCode, stderrText);
    }

    private void HandleLine(string rawLine)
    {
        var line = StripAnsi(rawLine).Trim('\r').TrimEnd();
        if (line.Length == 0) return;

        if (!line.StartsWith('{'))
        {
            SafeNotifyStdOut(line);
            SafeNotifyLog(line);
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement.Clone();
            if (root.ValueKind != JsonValueKind.Object) return;

            var name = root.TryGetProperty("event", out var ev) && ev.ValueKind == JsonValueKind.String
                ? ev.GetString() ?? ""
                : "";

            var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in root.EnumerateObject())
            {
                fields[prop.Name] = prop.Value.ValueKind switch
                {
                    JsonValueKind.String => prop.Value.GetString() ?? "",
                    JsonValueKind.Null => "",
                    _ => prop.Value.GetRawText()
                };
            }

            SafeNotifyEvent(new CrdlEvent { Name = name, Root = root, Raw = fields });
        }
        catch (JsonException)
        {
            // A truncated or non-JSON brace line is just log output.
            SafeNotifyStdOut(line);
            SafeNotifyLog(line);
        }
    }

    private void SafeNotifyEvent(CrdlEvent ev)
    {
        var handler = EventReceived;
        if (handler is null) return;
        try
        {
            handler(ev);
        }
        catch (Exception ex)
        {
            SafeNotifyLog($"[runner] Error handling event '{ev.Name}': {ex.Message}");
        }
    }

    private void SafeNotifyLog(string line) => SafeNotifyLine(LogReceived, line);

    private void SafeNotifyStdOut(string line) => SafeNotifyLine(StdOutLineReceived, line);

    private void SafeNotifyStdErr(string line)
    {
        if (line.Length == 0) return;
        SafeNotifyLine(StdErrLineReceived, line);
    }

    private static void SafeNotifyLine(Action<string>? handler, string line)
    {
        if (handler is null) return;
        try
        {
            handler(line);
        }
        catch
        {
            // Never allow a callback exception to escape AsyncStreamReader and crash the process.
        }
    }

    private static string ResolveExecutablePath(string crdlExe)
    {
        if (string.IsNullOrWhiteSpace(crdlExe)) return crdlExe;
        if (Path.IsPathRooted(crdlExe)) return crdlExe;

        // Normalize relative paths before switching WorkingDirectory to a staging folder,
        // while keeping bare command names (e.g. "dotnet") intact for PATH lookup.
        if (crdlExe.IndexOfAny(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }) >= 0
            || File.Exists(crdlExe))
        {
            return Path.GetFullPath(crdlExe);
        }
        return crdlExe;
    }

    private static void ApplyPrependPath(ProcessStartInfo startInfo, string? prependPath)
    {
        if (string.IsNullOrWhiteSpace(prependPath)) return;

        var incoming = prependPath
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.Trim('"'))
            .Where(p => p.Length > 0)
            .ToList();
        if (incoming.Count == 0) return;

        var pathKey = startInfo.Environment.Keys
            .FirstOrDefault(k => string.Equals(k, "PATH", StringComparison.OrdinalIgnoreCase))
            ?? "PATH";
        startInfo.Environment.TryGetValue(pathKey, out var existingPath);

        var combined = new List<string>(incoming.Count + 8);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in incoming)
        {
            if (seen.Add(entry)) combined.Add(entry);
        }
        if (!string.IsNullOrWhiteSpace(existingPath))
        {
            foreach (var entry in existingPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (seen.Add(entry)) combined.Add(entry);
            }
        }

        startInfo.Environment[pathKey] = string.Join(Path.PathSeparator, combined);
    }

    /// <summary>
    /// Kills the process tree without blocking the caller. crdl spawns ffmpeg,
    /// so killing the whole tree avoids leaving the encoder holding temp files.
    /// </summary>
    public void Cancel()
    {
        lock (_processLock)
        {
            if (_process is { } p) Kill(p);
        }
    }

    private void KillLocked(Process process)
    {
        lock (_processLock)
        {
            if (ReferenceEquals(_process, process))
                Kill(process);
        }
    }

    private static void Kill(Process process)
    {
        int? pid = null;
        try
        {
            if (process.HasExited) return;
            pid = process.Id;
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
        {
            // Process already exited or was disposed.
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or AggregateException)
        {
            if (pid is { } id)
            {
                _ = Task.Run(() => RunTaskKillFallback(id));
            }
        }
    }

    private static void RunTaskKillFallback(int pid)
    {
        try
        {
            using var killer = Process.Start(new ProcessStartInfo
            {
                FileName = "taskkill",
                Arguments = $"/PID {pid} /T /F",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            killer?.WaitForExit(5000);
        }
        catch
        {
            // Already gone or unavailable.
        }
    }
}
