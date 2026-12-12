using System.IO;

namespace CrdlGui.Services;

/// <summary>
/// Removes the temp files crdl.exe leaves behind when a run is interrupted.
/// The tool only cleans up on the success path, so a cancelled or failed episode
/// otherwise leaks decoded video and audio into %TEMP% indefinitely.
/// </summary>
public static class TempCleaner
{
    private static readonly string[] FilePatterns =
    {
        "crdl-video-*",
        "crdl-audio-*",
        "crdl-subs-*",
        "crdl-body-*",
        "crdlgui-*.txt"
    };

    private const string StagingDirectoryPattern = "crdlgui-stage-*";

    /// <summary>Returns how many temp files and staging directories were deleted.</summary>
    public static int Clean(TimeSpan? olderThan = null)
    {
        var removed = 0;
        var cutoff = olderThan is { } age ? DateTime.UtcNow - age : (DateTime?)null;
        var temp = Path.GetTempPath();

        foreach (var pattern in FilePatterns)
        {
            IEnumerable<string> matches;
            try
            {
                matches = Directory.EnumerateFiles(temp, pattern);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var file in matches)
            {
                try
                {
                    if (cutoff is { } limit && File.GetLastWriteTimeUtc(file) > limit) continue;
                    File.Delete(file);
                    removed++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // A file may still be held open by a dying encoder; leaving it
                    // is better than failing the cleanup as a whole.
                }
            }
        }

        IEnumerable<string> stagingDirs;
        try
        {
            stagingDirs = Directory.EnumerateDirectories(temp, StagingDirectoryPattern);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return removed;
        }

        foreach (var dir in stagingDirs)
        {
            try
            {
                if (cutoff is { } limit && GetLatestWriteTimeUtc(dir) > limit) continue;
                Directory.Delete(dir, recursive: true);
                removed++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Staging folder may still be in use by a live or dying process.
            }
        }

        return removed;
    }

    private static DateTime GetLatestWriteTimeUtc(string directory)
    {
        var latest = Directory.GetLastWriteTimeUtc(directory);
        try
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory, "*", SearchOption.AllDirectories))
            {
                var ts = Directory.GetLastWriteTimeUtc(entry);
                if (ts > latest) latest = ts;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return latest;
    }
}
