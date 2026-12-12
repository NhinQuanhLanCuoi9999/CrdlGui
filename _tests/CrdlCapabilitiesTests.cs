using System.IO;
using CrdlGui.Services;
using Xunit;

namespace CrdlGui.Tests;

public sealed class CrdlCapabilitiesTests
{
    private const string Help160 = """
        Usage of crdl.exe:
          -audio-lang string
            	Audio language (default "ja-JP")
          -audio-quality string
            	Audio quality (default "192k")
          -etp-rt string
            	The "etp_rt" cookie value of your account
          -file string
            	Path to a text file with one URL per line
          -season int
            	Season number. Not used if an episode link is entered
          -subs-lang string
            	Subtitle language (default "en-US")
          -url string
            	URL of the episode/season to download
          -video-quality string
            	Video quality (default "1080p")
        """;

    private const string HelpMaster = """
        Usage of crdl.exe:
          -audio-lang string
            	Audio language(s), comma-separated (default "ja-JP")
          -audio-quality string
            	Audio quality (default "192k")
          -cc-lang string
            	Closed caption language(s)
          -debug-manifest
            	Log raw episode playback JSON and manifest XML
          -download-delay duration
            	Minimum delay between episode downloads
          -etp-rt string
            	The "etp_rt" cookie value of your account
          -file string
            	Path to a text file with one URL per line
          -output-dir string
            	Target base path for downloading (default ".")
          -season int
            	Season number. Not used if an episode link is entered
          -subs-lang string
            	Subtitle language(s) (default "en-US")
          -url string
            	URL of the episode/season to download
          -video-quality string
            	Video quality (default "1080p")
        """;

    private const string HelpPr86 = """
        Usage of D:\h\crdl.exe:
          -audio-lang string
            	Audio language(s)
          -audio-quality string
            	Audio quality (default "192k")
          -cc-lang string
            	Closed caption language(s)
          -check
            	Inspect the Widevine device named by -wvd and exit
          -check-auth
            	Validate the -etp-rt cookie by exchanging it for an access token, then exit
          -check-license
            	With -check, also run a real license round trip
          -debug-manifest
            	Log raw episode playback JSON and manifest XML
          -download-delay duration
            	Minimum delay between episode downloads
          -etp-rt string
            	The "etp_rt" cookie value of your account
          -file string
            	Path to a text file with one URL per line
          -headless
            	Replace the live progress bars with one plain line per track
          -json-progress
            	Emit one JSON object per line for progress events
          -list string
            	List contents of series/<id> or season/<id>
          -output-dir string
            	Target base path for downloading (default ".")
          -search string
            	Search series by title and print matches
          -search-limit int
            	Maximum search results to request (default 20)
          -season int
            	Season number
          -subs-lang string
            	Subtitle language(s)
          -url string
            	URL of the episode/season to download
          -video-quality string
            	Video quality (default "1080p")
          -wvd string
            	Path to the Widevine device file
        """;

    [Fact]
    public void ParseHelpOutput_160_DetectsUpstream160Compat()
    {
        var caps = CrdlCapabilities.ParseHelpOutput(Help160, exitCode: 2, executablePath: @"C:\tools\crdl.exe");

        Assert.True(caps.ProbeSucceeded);
        Assert.Equal(CrdlBinaryFlavor.Upstream160, caps.Flavor);
        Assert.True(caps.CanDownload);
        Assert.True(caps.IsUpstreamCompatible);
        Assert.True(caps.RequiresUpstreamCompat);
        Assert.False(caps.SupportsFullCli);

        Assert.True(caps.HasFile);
        Assert.True(caps.HasUrl);
        Assert.True(caps.HasSeason);
        Assert.True(caps.HasEtpRt);
        Assert.True(caps.HasAudioLang);
        Assert.True(caps.HasSubsLang);
        Assert.True(caps.HasVideoQuality);
        Assert.True(caps.HasAudioQuality);

        Assert.False(caps.HasOutputDir);
        Assert.False(caps.HasWvd);
        Assert.False(caps.HasJsonProgress);
        Assert.False(caps.HasHeadless);
        Assert.False(caps.HasCheck);
        Assert.False(caps.HasCheckLicense);
        Assert.False(caps.HasCheckAuth);
        Assert.False(caps.HasSearch);
        Assert.False(caps.HasList);
        Assert.False(caps.HasDownloadDelay);
        Assert.False(caps.HasCcLang);
    }

    [Fact]
    public void ParseHelpOutput_Master_DetectsUpstreamMasterCompat()
    {
        var caps = CrdlCapabilities.ParseHelpOutput(HelpMaster, exitCode: 2, executablePath: @"C:\tools\crdl.exe");

        Assert.True(caps.ProbeSucceeded);
        Assert.Equal(CrdlBinaryFlavor.UpstreamMaster, caps.Flavor);
        Assert.True(caps.CanDownload);
        Assert.True(caps.IsUpstreamCompatible);
        Assert.True(caps.RequiresUpstreamCompat);
        Assert.False(caps.SupportsFullCli);

        Assert.True(caps.HasOutputDir);
        Assert.True(caps.HasDownloadDelay);
        Assert.True(caps.HasCcLang);
        Assert.True(caps.HasDebugManifest);

        Assert.False(caps.HasWvd);
        Assert.False(caps.HasJsonProgress);
        Assert.False(caps.HasCheck);
        Assert.False(caps.HasCheckLicense);
        Assert.False(caps.HasCheckAuth);
        Assert.False(caps.HasSearch);
        Assert.False(caps.HasList);
    }

    [Fact]
    public void ParseHelpOutput_PrCliSupport_DetectsFullCli()
    {
        var caps = CrdlCapabilities.ParseHelpOutput(HelpPr86, exitCode: 2, executablePath: @"D:\h\crdl.exe");

        Assert.True(caps.ProbeSucceeded);
        Assert.Equal(CrdlBinaryFlavor.FullCli, caps.Flavor);
        Assert.True(caps.CanDownload);
        Assert.True(caps.SupportsFullCli);
        Assert.True(caps.IsUpstreamCompatible);
        Assert.False(caps.RequiresUpstreamCompat);

        Assert.True(caps.HasCheck);
        Assert.True(caps.HasCheckLicense);
        Assert.True(caps.HasCheckAuth);
        Assert.True(caps.HasSearch);
        Assert.True(caps.HasSearchLimit);
        Assert.True(caps.HasList);
        Assert.True(caps.HasWvd);
        Assert.True(caps.HasJsonProgress);
        Assert.True(caps.HasHeadless);
        Assert.True(caps.HasOutputDir);
        Assert.True(caps.HasFile);
        Assert.True(caps.HasUrl);
        Assert.True(caps.HasSeason);
        Assert.True(caps.HasDownloadDelay);
    }

    [Fact]
    public void ParseHelpOutput_WordBoundary_CheckDoesNotMatchCheckLicenseOrCheckAuth()
    {
        const string help = """
            Usage of custom.exe:
              -check-auth
                	Auth check
              -check-license
                	License check
              -file string
                	URL file
              -url-extra string
                	Should not match -url
            """;

        var caps = CrdlCapabilities.ParseHelpOutput(help, exitCode: 2);

        Assert.False(caps.HasCheck);
        Assert.True(caps.HasCheckLicense);
        Assert.True(caps.HasCheckAuth);
        Assert.True(caps.HasFile);
        Assert.False(caps.HasUrl);
        Assert.True(caps.HasFlag("check-license"));
        Assert.True(caps.HasFlag("--check-auth"));
        Assert.False(caps.HasFlag("check"));
        Assert.False(caps.CanDownload);
        Assert.Equal(CrdlBinaryFlavor.Unsupported, caps.Flavor);
    }

    [Fact]
    public void ParseHelpOutput_DoubleDashAndAnsiStripped_ParsesFlagsCorrectly()
    {
        const string ansiHelp = "\x1b[32m  --file string\x1b[0m\n  --url string\n  --output-dir string\n";
        var caps = CrdlCapabilities.ParseHelpOutput(ansiHelp, exitCode: 0);

        Assert.True(caps.ProbeSucceeded);
        Assert.True(caps.HasFile);
        Assert.True(caps.HasUrl);
        Assert.True(caps.HasOutputDir);
        Assert.Equal(CrdlBinaryFlavor.UpstreamMaster, caps.Flavor);
    }

    [Fact]
    public void ParseHelpOutput_EmptyOrUnknownFlagError_ReturnsUnsupportedWithProbeError()
    {
        var emptyCaps = CrdlCapabilities.ParseHelpOutput("", exitCode: 1);
        Assert.False(emptyCaps.ProbeSucceeded);
        Assert.False(emptyCaps.CanDownload);
        Assert.Equal(CrdlBinaryFlavor.Unsupported, emptyCaps.Flavor);
        Assert.NotNull(emptyCaps.ProbeError);

        var errCaps = CrdlCapabilities.ParseHelpOutput("flag provided but not defined: -check-auth", exitCode: 2);
        Assert.False(errCaps.ProbeSucceeded);
        Assert.False(errCaps.HasCheckAuth);
        Assert.False(errCaps.HasCheck);
        Assert.Equal(CrdlBinaryFlavor.Unsupported, errCaps.Flavor);
        Assert.NotNull(errCaps.ProbeError);
    }

    [Fact]
    public void ParseHelpOutput_UnknownFlagErrorFollowedByUsage_IgnoresErroredFlag()
    {
        const string stderrWithUsage = """
            flag provided but not defined: -json-progress
            Usage of crdl.exe:
              -file string
                	URL list
              -url string
                	URL
            """;

        var caps = CrdlCapabilities.ParseHelpOutput(stderrWithUsage, exitCode: 2);

        Assert.True(caps.ProbeSucceeded);
        Assert.False(caps.HasJsonProgress);
        Assert.True(caps.HasFile);
        Assert.True(caps.HasUrl);
        Assert.Equal(CrdlBinaryFlavor.Upstream160, caps.Flavor);
    }

    [Fact]
    public async Task ProbeAndProbeAsync_MissingBinary_ReturnsMissingFlavor()
    {
        CrdlCapabilities.ClearCache();
        var missingPath = Path.Combine(Path.GetTempPath(), $"missing-crdl-{Guid.NewGuid():N}.exe");

        var syncMissing = CrdlCapabilities.Probe(missingPath);
        var asyncMissing = await CrdlCapabilities.ProbeAsync(missingPath);
        var nullMissing = CrdlCapabilities.Probe(null);

        foreach (var caps in new[] { syncMissing, asyncMissing, nullMissing })
        {
            Assert.False(caps.Exists);
            Assert.False(caps.CanDownload);
            Assert.False(caps.ProbeSucceeded);
            Assert.Equal(CrdlBinaryFlavor.Missing, caps.Flavor);
            Assert.NotNull(caps.ProbeError);
        }
    }

    [Fact]
    public async Task Probe_NonExecutableTextFile_ReturnsUnsupportedWithError()
    {
        CrdlCapabilities.ClearCache();
        var dir = Directory.CreateTempSubdirectory("crdlcaps-badbin-");
        try
        {
            var fakeExe = Path.Combine(dir.FullName, "crdl.exe");
            File.WriteAllText(fakeExe, "not a real PE executable");

            var caps = await CrdlCapabilities.ProbeAsync(fakeExe);

            Assert.True(caps.Exists);
            Assert.False(caps.CanDownload);
            Assert.False(caps.ProbeSucceeded);
            Assert.Equal(CrdlBinaryFlavor.Unsupported, caps.Flavor);
            Assert.NotNull(caps.ProbeError);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Probe_CachesByPathTimestampAndSize_AndInvalidatesOnChange()
    {
        CrdlCapabilities.ClearCache();
        var dir = Directory.CreateTempSubdirectory("crdlcaps-cmd-");
        try
        {
            var script = Path.Combine(dir.FullName, "mock-crdl.cmd");
            File.WriteAllText(script, """
                @echo off
                echo Usage of mock-crdl: 1>&2
                echo   -file string 1>&2
                echo   -url string 1>&2
                exit /b 2
                """);

            var first = CrdlCapabilities.Probe(script);
            Assert.Equal(CrdlBinaryFlavor.Upstream160, first.Flavor);
            Assert.True(first.CanDownload);
            Assert.False(first.HasOutputDir);

            // Second probe with identical path/timestamp/size hits cache.
            var cached = await CrdlCapabilities.ProbeAsync(script);
            Assert.Same(first, cached);

            // Modify script length and timestamp -> cache miss and re-probe detects UpstreamMaster.
            await Task.Delay(50);
            File.WriteAllText(script, """
                @echo off
                echo Usage of mock-crdl: 1>&2
                echo   -file string 1>&2
                echo   -url string 1>&2
                echo   -output-dir string 1>&2
                exit /b 2
                """);

            var refreshed = CrdlCapabilities.Probe(script);
            Assert.NotSame(first, refreshed);
            Assert.Equal(CrdlBinaryFlavor.UpstreamMaster, refreshed.Flavor);
            Assert.True(refreshed.HasOutputDir);
        }
        finally
        {
            CrdlCapabilities.ClearCache();
            dir.Delete(recursive: true);
        }
    }
}
