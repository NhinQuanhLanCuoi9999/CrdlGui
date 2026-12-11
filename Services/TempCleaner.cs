using System.IO;

namespace CrdlGui.Services;

/// <summary>
/// Removes the temp files crdl.exe leaves behind when a run is interrupted.
/// The tool only cleans up on the success path, so a cancelled or failed episode
/// otherwise leaks decoded video and audio into %TEMP% indefinitely.
/// </summary>
public static class TempCleaner
{
    private static readonly string[] Patterns =
    {
        "crdl-video-*",
        "crdl-audio-*",
        "crdl-subs-*",
        "crdl-body-*",
        "crdlgui-*.txt"
    };

    /// <summary>Returns how many files were deleted.</summary>
    public static int Clean(TimeSpan? olderThan = null)
    {
        var removed = 0;
        var cutoff = olderThan is { } age ? DateTime.UtcNow - age : (DateTime?)null;
        var temp = Path.GetTempPath();

        foreach (var pattern in Patterns)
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

        return removed;
    }
}
