using System.IO;
using System.Text.RegularExpressions;

namespace CrdlGui.Services;

/// <summary>
/// Locates the pieces the GUI shells out to: crdl.exe, ffmpeg, and the default
/// Widevine device. Everything is resolved relative to the workspace rather than
/// hard-coded so the project can be moved.
/// </summary>
public static class CrdlLocator
{
    /// <summary>
    /// Candidate roots, nearest first. Walking up from the app directory means
    /// the GUI works whether it is run from &lt;root&gt;\GUI\bin\Debug\..., from
    /// &lt;root&gt;\GUI, or copied next to crdl.exe.
    /// </summary>
    private static IEnumerable<string> Roots()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var depth = 0; dir is not null && depth < 6; depth++, dir = dir.Parent)
            yield return dir.FullName;
    }

    public static string? FindCrdl()
    {
        foreach (var root in Roots())
        {
            var candidate = Path.Combine(root, "crdl.exe");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    public static string? FindFfmpeg() => FindFfmpeg(FindCrdl());

    /// <summary>
    /// Locates ffmpeg.exe across project-local .toolchain folders, alongside crdl.exe
    /// or the GUI binary, and finally on PATH (matching stock upstream findFFmpeg).
    /// </summary>
    public static string? FindFfmpeg(string? crdlExe)
    {
        var roots = CandidateToolchainRoots(crdlExe);

        // Prefer pinned .toolchain binaries before machine-wide installs.
        string[] toolchainRelatives =
        {
            Path.Combine(".toolchain", "ffmpeg", "bin", "ffmpeg.exe"),
            Path.Combine(".toolchain", "ffmpeg", "ffmpeg.exe"),
            Path.Combine(".toolchain", "ffmpeg.exe")
        };
        foreach (var root in roots)
        {
            foreach (var rel in toolchainRelatives)
            {
                var candidate = Path.Combine(root, rel);
                if (File.Exists(candidate)) return candidate;
            }
        }

        // Next check beside crdl.exe or workspace roots.
        foreach (var root in roots)
        {
            var candidate = Path.Combine(root, "ffmpeg.exe");
            if (File.Exists(candidate)) return candidate;
        }

        // Finally search PATH, matching Go exec.LookPath("ffmpeg").
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(pathEnv))
        {
            foreach (var rawEntry in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var dir = rawEntry.Trim('"');
                if (dir.Length == 0) continue;
                try
                {
                    var candidate = Path.Combine(dir, "ffmpeg.exe");
                    if (File.Exists(candidate)) return candidate;
                }
                catch (ArgumentException)
                {
                }
            }
        }

        return null;
    }

    private static List<string> CandidateToolchainRoots(string? crdlExe)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            try
            {
                var full = Path.GetFullPath(dir);
                if (seen.Add(full)) list.Add(full);
            }
            catch (ArgumentException)
            {
            }
        }

        if (!string.IsNullOrWhiteSpace(crdlExe))
        {
            var crdlDir = Path.GetDirectoryName(crdlExe);
            Add(crdlDir);
            if (!string.IsNullOrEmpty(crdlDir))
                Add(Path.GetDirectoryName(crdlDir));
        }

        foreach (var root in Roots()) Add(root);
        return list;
    }

    /// <summary>
    /// The first .wvd sitting beside crdl.exe (or a client_id.bin+private_key.pem
    /// sibling pair when no .wvd exists), used only to prefill the picker. The user
    /// can always choose another file.
    /// </summary>
    public static string? FindDefaultWvd()
    {
        foreach (var root in Roots())
        {
            try
            {
                var match = Directory.EnumerateFiles(root, "*.wvd").FirstOrDefault();
                if (match is not null) return match;
            }
            catch (IOException)
            {
                // Skip unreadable directories rather than failing startup.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        foreach (var root in Roots())
        {
            try
            {
                var clientId = Path.Combine(root, "client_id.bin");
                var privateKey = Path.Combine(root, "private_key.pem");
                if (File.Exists(clientId) && File.Exists(privateKey))
                    return clientId;
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        return null;
    }

    /// <summary>The directory crdl.exe must run in, because its device lookup uses the process CWD.</summary>
    public static string WorkingDirectoryFor(string crdlExe) =>
        Path.GetDirectoryName(crdlExe) ?? Environment.CurrentDirectory;
}

/// <summary>
/// Reproduces the tool's output naming so the GUI can tell which episodes are
/// already on disk. It must match sanitizeFilename in utils.go exactly.
/// </summary>
public static partial class OutputNaming
{
    [GeneratedRegex(@"[\\/:*?""<>|'’\x60“”]")]
    private static partial Regex IllegalChars();

    [GeneratedRegex(@"_+")]
    private static partial Regex UnderscoreRuns();

    public static string Sanitize(string name)
    {
        if (string.IsNullOrEmpty(name)) return "Unknown";
        var cleaned = IllegalChars().Replace(name, "_");
        cleaned = UnderscoreRuns().Replace(cleaned, "_");
        return cleaned.TrimEnd(' ', '.');
    }

    /// <summary>Builds the relative &lt;series&gt;/&lt;file&gt;.mkv path produced under CWD by upstream 1.6.0.</summary>
    public static string ExpectedRelativePath(
        string seriesTitle, int season, int episode, string title, string quality)
    {
        var series = Sanitize(seriesTitle);
        var episodeTitle = Sanitize(title);
        var fileName = $"{series} S{season:00}E{episode:00} - {episodeTitle} [{quality}].mkv";
        return Path.Combine(series, fileName);
    }

    /// <summary>Builds the expected .mkv path for an episode under a base directory.</summary>
    public static string ExpectedPath(
        string baseDirectory, string seriesTitle, int season, int episode, string title, string quality) =>
        Path.Combine(baseDirectory, ExpectedRelativePath(seriesTitle, season, episode, title, quality));

    public static bool AlreadyDownloaded(
        string baseDirectory, string seriesTitle, int season, int episode, string title, string quality)
    {
        try
        {
            return File.Exists(ExpectedPath(baseDirectory, seriesTitle, season, episode, title, quality));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }
}
