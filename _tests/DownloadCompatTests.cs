using System.IO;
using CrdlGui.Services;
using Xunit;

namespace CrdlGui.Tests;

public sealed class DownloadCompatTests
{
    private static DownloadRequest MakeRequest(string outputDir, string? wvdPath = null) => new()
    {
        Cookie = "secret-cookie-12345",
        WvdPath = wvdPath,
        OutputDirectory = outputDir,
        VideoQuality = "1080p",
        AudioQuality = "192k",
        DownloadDelay = TimeSpan.FromMinutes(2),
        AudioLocales = new List<string> { "ja-JP" },
        SubtitleLocales = new List<string> { "en-US" }
    };

    [Fact]
    public void CrdlCommands_Download_RespectsCapabilityOptionsMatrix()
    {
        var req = MakeRequest(@"D:\out", @"D:\devices\my.wvd");

        var fullArgs = CrdlCommands.Download(req, @"C:\temp\urls.txt", DownloadCommandOptions.Full);
        Assert.Contains("--json-progress", fullArgs);
        Assert.Contains("--wvd", fullArgs);
        Assert.Contains(@"D:\devices\my.wvd", fullArgs);
        Assert.Contains("--output-dir", fullArgs);
        Assert.Contains(@"D:\out", fullArgs);

        var masterArgs = CrdlCommands.Download(req, @"C:\temp\urls.txt", DownloadCommandOptions.UpstreamMaster);
        Assert.DoesNotContain("--json-progress", masterArgs);
        Assert.DoesNotContain("--wvd", masterArgs);
        Assert.DoesNotContain(@"D:\devices\my.wvd", masterArgs);
        Assert.Contains("--output-dir", masterArgs);

        var legacyArgs = CrdlCommands.Download(req, @"C:\temp\urls.txt", DownloadCommandOptions.UpstreamLegacy);
        Assert.DoesNotContain("--json-progress", legacyArgs);
        Assert.DoesNotContain("--wvd", legacyArgs);
        Assert.DoesNotContain("--output-dir", legacyArgs);
        Assert.Contains("--file", legacyArgs);
        Assert.Contains("--download-delay", legacyArgs);
        Assert.Contains("2m", legacyArgs);

        var formatted = CrdlCommands.FormatArgsForLog(fullArgs);
        Assert.DoesNotContain("secret-cookie-12345", formatted);
        Assert.Contains("--etp-rt ***", formatted);
    }

    [Fact]
    public void UpstreamStagingWorkspace_StagesOnlySelectedWvdAndNormalizesExtension()
    {
        var root = Directory.CreateTempSubdirectory("crdl-stage-test-");
        try
        {
            var crdlDir = Path.Combine(root.FullName, "bin");
            var devicesDir = Path.Combine(root.FullName, "devices");
            var outDir = Path.Combine(root.FullName, "out");
            Directory.CreateDirectory(crdlDir);
            Directory.CreateDirectory(devicesDir);

            File.WriteAllText(Path.Combine(crdlDir, "decoy.wvd"), "wrong");
            var chosen = Path.Combine(devicesDir, "MyDevice.WVD");
            File.WriteAllText(chosen, "chosen-wvd");

            using var ws = UpstreamStagingWorkspace.Create(outDir, chosen, crdlDir, stageDevice: true);

            Assert.True(Directory.Exists(ws.StagingDirectory));
            Assert.NotNull(ws.StagedDevicePath);
            Assert.EndsWith(".wvd", ws.StagedDevicePath, StringComparison.Ordinal); // lowercase for Go strings.HasSuffix
            Assert.Equal("chosen-wvd", File.ReadAllText(ws.StagedDevicePath!));

            var stagedFiles = Directory.GetFiles(ws.StagingDirectory);
            Assert.Single(stagedFiles);
            Assert.DoesNotContain(stagedFiles, f => Path.GetFileName(f).Equals("decoy.wvd", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void UpstreamStagingWorkspace_StagesKeyPairSiblingsAndRelocatesMkvSafely()
    {
        var root = Directory.CreateTempSubdirectory("crdl-relocate-test-");
        try
        {
            var devDir = Path.Combine(root.FullName, "dev");
            var outDir = Path.Combine(root.FullName, "out");
            Directory.CreateDirectory(devDir);
            File.WriteAllText(Path.Combine(devDir, "client_id.bin"), "cid");
            File.WriteAllText(Path.Combine(devDir, "private_key.pem"), "pkey");

            string stagingDir;
            using (var ws = UpstreamStagingWorkspace.Create(outDir, Path.Combine(devDir, "private_key.pem"), stageDevice: true))
            {
                stagingDir = ws.StagingDirectory;
                Assert.True(File.Exists(Path.Combine(stagingDir, "client_id.bin")));
                Assert.True(File.Exists(Path.Combine(stagingDir, "private_key.pem")));

                var relMkv = OutputNaming.ExpectedRelativePath("86 EIGHTY-SIX", 1, 1, "Undertaker", "1080p");
                var stagedMkv = Path.Combine(stagingDir, relMkv);
                Directory.CreateDirectory(Path.GetDirectoryName(stagedMkv)!);
                File.WriteAllBytes(stagedMkv, new byte[] { 1, 2, 3, 4 });

                var moved = ws.RelocateFile(relMkv);
                var expectedDest = Path.Combine(outDir, relMkv);
                Assert.Equal(Path.GetFullPath(expectedDest), Path.GetFullPath(moved));
                Assert.True(File.Exists(moved));
                Assert.False(File.Exists(stagedMkv));

                // Path traversal outside staging directory must be refused.
                var outsideFile = Path.Combine(root.FullName, "outside.mkv");
                File.WriteAllText(outsideFile, "nope");
                Assert.Throws<InvalidOperationException>(() => ws.RelocateFile(outsideFile));
                Assert.Throws<InvalidOperationException>(() => ws.RelocateFile(@"..\outside.mkv"));
            }

            Assert.False(Directory.Exists(stagingDir));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void UpstreamOutputParser_ParsesHeadersProgressRateLimitAndPartialFailureOnExitZero()
    {
        var expected = new[]
        {
            new UpstreamExpectedEpisode
            {
                Url = "https://www.crunchyroll.com/watch/GEP01/one",
                Id = "GEP01",
                Season = 1,
                Episode = 1,
                Title = "Ep One",
                SeriesTitle = "My Anime",
                ExpectedOutputPath = @"My Anime\My Anime S01E01 - Ep One [1080p].mkv"
            },
            new UpstreamExpectedEpisode
            {
                Url = "https://www.crunchyroll.com/watch/GEP02/two",
                Id = "GEP02",
                Season = 1,
                Episode = 2,
                Title = "Ep Two",
                SeriesTitle = "My Anime",
                ExpectedOutputPath = @"My Anime\My Anime S01E02 - Ep Two [1080p].mkv"
            }
        };

        var existingFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"My Anime\My Anime S01E01 - Ep One [1080p].mkv"
        };

        var parser = new UpstreamOutputParser(
            expected,
            fileExistsChecker: p => existingFiles.Contains(p));

        var emitted = new List<CrdlEvent>();
        void Feed(string line)
        {
            var r = parser.FeedStdoutLine(line);
            emitted.AddRange(r.Events);
        }

        Feed("Found 2 URLs to download");
        Feed("=== [1/2] https://www.crunchyroll.com/watch/GEP01/one ===");
        Feed("Downloading: Ep One (S01E01) from My Anime");
        Feed("\x1b[2K\rDownloading video        : [====>                                   ]  10% (10/100 segments) 2.5 Mbps");
        Feed("Error: 429 (Too many requests)");
        Feed("Crunchyroll is rate-limiting this account. Wait a while before retrying, or use a different account.");
        Feed("Recovered from error: playback error: 429: rate limited by Crunchyroll");
        Feed("Retrying this episode in 1m30s [10:05AM]...");
        Feed("Downloading: Ep One (S01E01) from My Anime");
        Feed("\x1b[2K\rDownloading video        : [=======================================>] 100% (100/100 segments) 4.0 Mbps");
        Feed(@"Download finished! Output file: My Anime\My Anime S01E01 - Ep One [1080p].mkv");

        Feed("=== [2/2] https://www.crunchyroll.com/watch/GEP02/two ===");
        Feed("Downloading: Ep Two (S01E02) from My Anime");
        Feed("Error: the current subscription does not have access to this content");
        Feed("Recovered from error: playback error: the current subscription does not have access to this content");

        // Upstream 1.6.0 exits 0 even though episode 2 failed!
        emitted.AddRange(parser.Complete(exitCode: 0, wasCancelled: false));

        Assert.Equal(2, parser.CompletedEpisodes);
        Assert.Equal(1, parser.SucceededEpisodes);
        Assert.Equal(1, parser.FailedEpisodes);
        Assert.True(parser.HasErrors);

        Assert.Contains(emitted, e => e.Name == "season_start" && e.Int("episodes") == 2);
        Assert.Contains(emitted, e => e.Name == "rate_limited" && e.Int("retry_in_s") == 90);

        var doneEvents = emitted.Where(e => e.Name == "episode_done").ToList();
        Assert.Equal(2, doneEvents.Count);
        Assert.Equal(1, doneEvents[0].Int("episode"));
        Assert.True(doneEvents[0].Bool("ok"));
        Assert.Equal(2, doneEvents[1].Int("episode"));
        Assert.False(doneEvents[1].Bool("ok"));
        Assert.Contains("does not have access", doneEvents[1].Str("error"));
    }

    [Fact]
    public void UpstreamOutputParser_MissingDiskOutputAfterDownloadFinished_MarksEpisodeFailed()
    {
        var parser = new UpstreamOutputParser(
            new[]
            {
                new UpstreamExpectedEpisode
                {
                    Url = "https://www.crunchyroll.com/watch/GEP01/one",
                    Id = "GEP01",
                    Season = 1,
                    Episode = 1,
                    Title = "Ep One",
                    SeriesTitle = "Series",
                    ExpectedOutputPath = @"C:\nonexistent\Series S01E01 - Ep One [1080p].mkv"
                }
            },
            fileExistsChecker: _ => false);

        var events = new List<CrdlEvent>();
        events.AddRange(parser.FeedStdoutLine("=== [1/1] https://www.crunchyroll.com/watch/GEP01/one ===").Events);
        events.AddRange(parser.FeedStdoutLine("Downloading: Ep One (S01E01) from Series").Events);
        events.AddRange(parser.FeedStdoutLine(@"Download finished! Output file: Series\Series S01E01 - Ep One [1080p].mkv").Events);
        events.AddRange(parser.Complete(0).ToList());

        Assert.Equal(1, parser.FailedEpisodes);
        var done = Assert.Single(events, e => e.Name == "episode_done");
        Assert.False(done.Bool("ok"));
        Assert.Contains("missing on disk", done.Str("error"), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task UpstreamDownloadAdapter_EndToEndMockLegacy160_StagesIsolatesRelocatesAndDetectsPartialFailure()
    {
        var root = Directory.CreateTempSubdirectory("crdl-e2e-legacy-");
        try
        {
            var binDir = Path.Combine(root.FullName, "bin");
            var ffmpegDir = Path.Combine(binDir, ".toolchain", "ffmpeg", "bin");
            var wvdDir = Path.Combine(root.FullName, "wvd");
            var outDir = Path.Combine(root.FullName, "out");
            Directory.CreateDirectory(binDir);
            Directory.CreateDirectory(ffmpegDir);
            Directory.CreateDirectory(wvdDir);
            Directory.CreateDirectory(outDir);

            // Decoy WVD beside mock crdl.exe; user explicitly selects good.wvd elsewhere.
            File.WriteAllText(Path.Combine(binDir, "decoy.wvd"), "decoy");
            var goodWvd = Path.Combine(wvdDir, "good.WVD");
            File.WriteAllText(goodWvd, "good");

            var fakeFfmpeg = Path.Combine(ffmpegDir, "ffmpeg.exe");
            File.WriteAllText(fakeFfmpeg, "stub");

            // Mock 1.6.0 script:
            // - Rejects --json-progress, --wvd, --output-dir
            // - Verifies only good.wvd is in CWD (no decoy.wvd)
            // - Verifies ffmpeg.exe is reachable on PATH
            // - Produces Ep1 MKV under CWD and prints Download finished!, fails Ep2 with subscription error, exits 0!
            var mockExe = Path.Combine(binDir, "mock-crdl.cmd");
            File.WriteAllText(mockExe, """
                @echo off
                for %%A in (%*) do (
                  if "%%~A"=="--json-progress" (echo flag provided but not defined: -json-progress 1>&2 & exit /b 2)
                  if "%%~A"=="--wvd" (echo flag provided but not defined: -wvd 1>&2 & exit /b 2)
                  if "%%~A"=="--output-dir" (echo flag provided but not defined: -output-dir 1>&2 & exit /b 2)
                )
                if exist decoy.wvd (echo decoy wvd leaked into staging 1>&2 & exit /b 3)
                if not exist good.wvd (echo good.wvd missing in staging 1>&2 & exit /b 4)
                where ffmpeg.exe >nul 2>nul
                if errorlevel 1 (echo ffmpeg not on PATH 1>&2 & exit /b 5)
                echo Found 2 URLs to download
                echo === [1/2] https://www.crunchyroll.com/watch/GEP01/one ===
                echo Downloading: Ep One (S01E01) from Test Show
                mkdir "Test Show" 2>nul
                echo fake-mkv-bytes> "Test Show\Test Show S01E01 - Ep One [1080p].mkv"
                echo Download finished! Output file: Test Show\Test Show S01E01 - Ep One [1080p].mkv
                echo === [2/2] https://www.crunchyroll.com/watch/GEP02/two ===
                echo Downloading: Ep Two (S01E02) from Test Show
                echo Error: the current subscription does not have access to this content
                echo Recovered from error: playback error: the current subscription does not have access to this content
                exit /b 0
                """);

            var urlsFile = Path.Combine(root.FullName, "urls.txt");
            File.WriteAllLines(urlsFile, new[]
            {
                "https://www.crunchyroll.com/watch/GEP01/one",
                "https://www.crunchyroll.com/watch/GEP02/two"
            });

            var expected = new[]
            {
                new UpstreamExpectedEpisode
                {
                    Url = "https://www.crunchyroll.com/watch/GEP01/one",
                    Id = "GEP01",
                    Season = 1,
                    Episode = 1,
                    Title = "Ep One",
                    SeriesTitle = "Test Show",
                    ExpectedOutputPath = OutputNaming.ExpectedPath(outDir, "Test Show", 1, 1, "Ep One", "1080p")
                },
                new UpstreamExpectedEpisode
                {
                    Url = "https://www.crunchyroll.com/watch/GEP02/two",
                    Id = "GEP02",
                    Season = 1,
                    Episode = 2,
                    Title = "Ep Two",
                    SeriesTitle = "Test Show",
                    ExpectedOutputPath = OutputNaming.ExpectedPath(outDir, "Test Show", 1, 2, "Ep Two", "1080p")
                }
            };

            var events = new List<CrdlEvent>();
            var logs = new List<string>();
            var req = MakeRequest(outDir, goodWvd);

            var result = await UpstreamDownloadAdapter.RunAsync(
                mockExe,
                req,
                urlsFile,
                DownloadCommandOptions.UpstreamLegacy,
                expected,
                onEvent: ev => { lock (events) events.Add(ev); },
                onLog: line => { lock (logs) logs.Add(line); },
                ffmpegExePath: fakeFfmpeg);

            Assert.True(result.UsedFallbackParser);
            Assert.True(result.UsedStagingWorkspace);
            Assert.False(result.Ok);
            Assert.Equal(1, result.ProcessResult.ExitCode); // partial failure promoted from 0 -> 1
            Assert.Equal(2, result.CompletedEpisodes);
            Assert.Equal(1, result.SucceededEpisodes);
            Assert.Equal(1, result.FailedEpisodes);
            Assert.Single(result.RelocatedFiles);
            Assert.True(File.Exists(expected[0].ExpectedOutputPath!));
            Assert.False(File.Exists(expected[1].ExpectedOutputPath!));

            Assert.DoesNotContain(logs, l => l.Contains("secret-cookie-12345"));
            Assert.Contains(events, e => e.Name == "episode_done" && e.Int("episode") == 1 && e.Bool("ok") == true);
            Assert.Contains(events, e => e.Name == "episode_done" && e.Int("episode") == 2 && e.Bool("ok") == false);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task UpstreamDownloadAdapter_CancellationAfterEp1_PreservesCompletedMkvAndCleansStaging()
    {
        var root = Directory.CreateTempSubdirectory("crdl-e2e-cancel-");
        try
        {
            var binDir = Path.Combine(root.FullName, "bin");
            var outDir = Path.Combine(root.FullName, "out");
            var wvdPath = Path.Combine(root.FullName, "dev.wvd");
            Directory.CreateDirectory(binDir);
            Directory.CreateDirectory(outDir);
            File.WriteAllText(wvdPath, "wvd");

            var ep1Rel = OutputNaming.ExpectedRelativePath("Test Show", 1, 1, "Ep One", "1080p");
            var ep1Out = Path.Combine(outDir, ep1Rel);

            var mockExe = Path.Combine(binDir, "mock-crdl-cancel.cmd");
            File.WriteAllText(mockExe, """
                @echo off
                echo === [1/2] https://www.crunchyroll.com/watch/GEP01/one ===
                echo Downloading: Ep One (S01E01) from Test Show
                mkdir "Test Show" 2>nul
                echo ep1-bytes> "Test Show\Test Show S01E01 - Ep One [1080p].mkv"
                echo Download finished! Output file: Test Show\Test Show S01E01 - Ep One [1080p].mkv
                echo === [2/2] https://www.crunchyroll.com/watch/GEP02/two ===
                echo Downloading: Ep Two (S01E02) from Test Show
                echo partial-ep2> "Test Show\Test Show S01E02 - Ep Two [1080p].mkv"
                ping -n 15 127.0.0.1 >nul
                """);

            var urlsFile = Path.Combine(root.FullName, "urls.txt");
            File.WriteAllLines(urlsFile, new[]
            {
                "https://www.crunchyroll.com/watch/GEP01/one",
                "https://www.crunchyroll.com/watch/GEP02/two"
            });

            using var cts = new CancellationTokenSource();
            var runner = new CrdlRunner();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            {
                await UpstreamDownloadAdapter.RunAsync(
                    mockExe,
                    MakeRequest(outDir, wvdPath),
                    urlsFile,
                    DownloadCommandOptions.UpstreamLegacy,
                    onEvent: ev =>
                    {
                        if (ev.Name == "episode_done" && ev.Int("episode") == 1)
                            cts.CancelAfter(150);
                    },
                    runner: runner,
                    cancellation: cts.Token);
            });

            Assert.True(File.Exists(ep1Out));
            Assert.False(File.Exists(OutputNaming.ExpectedPath(outDir, "Test Show", 1, 2, "Ep Two", "1080p")));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task UpstreamDownloadAdapter_UpstreamMaster_UsesOutputDirAndStagesWvd()
    {
        var root = Directory.CreateTempSubdirectory("crdl-e2e-master-");
        try
        {
            var binDir = Path.Combine(root.FullName, "bin");
            var outDir = Path.Combine(root.FullName, "out");
            var wvdPath = Path.Combine(root.FullName, "custom.wvd");
            Directory.CreateDirectory(binDir);
            Directory.CreateDirectory(outDir);
            File.WriteAllText(wvdPath, "master-wvd");

            var mockExe = Path.Combine(binDir, "mock-crdl-master.cmd");
            File.WriteAllText(mockExe, """
                @echo off
                setlocal enabledelayedexpansion
                set "GOT_OUT="
                set "NEXT_IS_OUT=0"
                for %%A in (%*) do (
                  if "!NEXT_IS_OUT!"=="1" (
                    set "GOT_OUT=%%~A"
                    set "NEXT_IS_OUT=0"
                  ) else if "%%~A"=="--output-dir" (
                    set "NEXT_IS_OUT=1"
                  ) else if "%%~A"=="--json-progress" (
                    echo unexpected --json-progress 1>&2 & exit /b 2
                  ) else if "%%~A"=="--wvd" (
                    echo unexpected --wvd 1>&2 & exit /b 2
                  )
                )
                endlocal & set "GOT_OUT=%GOT_OUT%"
                if "%GOT_OUT%"=="" (echo missing --output-dir 1>&2 & exit /b 2)
                if not exist custom.wvd (echo custom.wvd not staged 1>&2 & exit /b 4)
                echo === [1/1] https://www.crunchyroll.com/watch/GEP01/one ===
                echo Downloading: Ep One (S01E01) from Master Show
                mkdir "%GOT_OUT%\Master Show" 2>nul
                echo master-mkv> "%GOT_OUT%\Master Show\Master Show S01E01 - Ep One [1080p].mkv"
                echo Download finished! Output file: %GOT_OUT%\Master Show\Master Show S01E01 - Ep One [1080p].mkv
                exit /b 0
                """);

            var urlsFile = Path.Combine(root.FullName, "urls.txt");
            File.WriteAllLines(urlsFile, new[] { "https://www.crunchyroll.com/watch/GEP01/one" });

            var expectedPath = OutputNaming.ExpectedPath(outDir, "Master Show", 1, 1, "Ep One", "1080p");
            var res = await UpstreamDownloadAdapter.RunAsync(
                mockExe,
                MakeRequest(outDir, wvdPath),
                urlsFile,
                DownloadCommandOptions.UpstreamMaster,
                new[]
                {
                    new UpstreamExpectedEpisode
                    {
                        Url = "https://www.crunchyroll.com/watch/GEP01/one",
                        Id = "GEP01",
                        Season = 1,
                        Episode = 1,
                        Title = "Ep One",
                        SeriesTitle = "Master Show",
                        ExpectedOutputPath = expectedPath
                    }
                });

            Assert.True(res.Ok);
            Assert.True(res.UsedFallbackParser);
            Assert.True(res.UsedStagingWorkspace);
            Assert.Equal(1, res.SucceededEpisodes);
            Assert.True(File.Exists(expectedPath));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void OutputNaming_MatchesUpstreamGoSanitizationAndPaths()
    {
        Assert.Equal("Unknown", OutputNaming.Sanitize(""));
        Assert.Equal("Re_Zero _ Starting_s Life", OutputNaming.Sanitize("Re:Zero / Starting's Life"));
        Assert.Equal("Show", OutputNaming.Sanitize("Show...  "));
        Assert.Equal(
            @"86 EIGHTY-SIX\86 EIGHTY-SIX S01E01 - Undertaker [1080p].mkv",
            OutputNaming.ExpectedRelativePath("86 EIGHTY-SIX", 1, 1, "Undertaker", "1080p"));
        Assert.Equal(
            @"D:\anime\86 EIGHTY-SIX\86 EIGHTY-SIX S01E01 - Undertaker [720p].mkv",
            OutputNaming.ExpectedPath(@"D:\anime", "86 EIGHTY-SIX", 1, 1, "Undertaker", "720p"));
    }

    [Fact]
    public void UpstreamOutputParser_DirectWatchUrlUnknownMetadata_SucceedsWhenDiskMkvExistsAndFailsWhenMissing()
    {
        var url = "https://www.crunchyroll.com/watch/GDIRECT1";
        var expected = new[]
        {
            new UpstreamExpectedEpisode
            {
                Url = url,
                Id = "GDIRECT1",
                Season = 0,
                Episode = 0,
                Title = url,
                SeriesTitle = "",
                ExpectedOutputPath = null
            }
        };

        // Case 1: Reported file exists on disk -> succeeds with url preserved
        var okParser = new UpstreamOutputParser(expected, fileExistsChecker: p => p.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase));
        var okEvents = new List<CrdlEvent>();
        foreach (var line in new[]
        {
            $"=== [1/1] {url} ===",
            "Downloading: Direct Watch Ep (S01E04) from Some Show",
            @"Download finished! Output file: Some Show\Some Show S01E04 - Direct Watch Ep [1080p].mkv"
        })
        {
            okEvents.AddRange(okParser.FeedStdoutLine(line).Events);
        }
        okEvents.AddRange(okParser.Complete(0));

        Assert.Equal(1, okParser.SucceededEpisodes);
        Assert.Equal(0, okParser.FailedEpisodes);
        var doneOk = Assert.Single(okEvents, e => e.Name == "episode_done");
        Assert.True(doneOk.Bool("ok"));
        Assert.Equal(url, doneOk.Str("url"));
        Assert.Equal("GDIRECT1", doneOk.Str("id"));

        // Case 2: Reported file missing on disk -> fails
        var failParser = new UpstreamOutputParser(expected, fileExistsChecker: _ => false);
        var failEvents = new List<CrdlEvent>();
        foreach (var line in new[]
        {
            $"=== [1/1] {url} ===",
            "Downloading: Direct Watch Ep (S01E04) from Some Show",
            @"Download finished! Output file: Some Show\Some Show S01E04 - Direct Watch Ep [1080p].mkv"
        })
        {
            failEvents.AddRange(failParser.FeedStdoutLine(line).Events);
        }
        failEvents.AddRange(failParser.Complete(0));

        Assert.Equal(1, failParser.FailedEpisodes);
        var doneFail = Assert.Single(failEvents, e => e.Name == "episode_done");
        Assert.False(doneFail.Bool("ok"));
    }

    [Fact]
    public async Task UpstreamDownloadAdapter_DirectSeriesUrl160_RelocatesAllSeasonMkvsAndDetectsPartialFailure()
    {
        var root = Directory.CreateTempSubdirectory("crdl-e2e-direct-series-");
        try
        {
            var binDir = Path.Combine(root.FullName, "bin");
            var outDirOk = Path.Combine(root.FullName, "out-ok");
            var outDirPartial = Path.Combine(root.FullName, "out-partial");
            var wvdPath = Path.Combine(root.FullName, "dev.wvd");
            Directory.CreateDirectory(binDir);
            Directory.CreateDirectory(outDirOk);
            Directory.CreateDirectory(outDirPartial);
            File.WriteAllText(wvdPath, "wvd");

            var seriesUrl = "https://www.crunchyroll.com/series/GSER99/test-show";
            var urlsFile = Path.Combine(root.FullName, "urls.txt");
            File.WriteAllLines(urlsFile, new[] { seriesUrl });
            var expected = new[]
            {
                new UpstreamExpectedEpisode
                {
                    Url = seriesUrl,
                    Id = "GSER99",
                    Season = 0,
                    Episode = 0,
                    Title = seriesUrl,
                    SeriesTitle = "",
                    ExpectedOutputPath = null
                }
            };

            // 1) Multi-season success in 1.6.0 mode (no --output-dir)
            var mockOk = Path.Combine(binDir, "mock-series-ok.cmd");
            File.WriteAllText(mockOk, """
                @echo off
                echo Found 1 URLs to download
                echo === [1/1] https://www.crunchyroll.com/series/GSER99/test-show ===
                echo Downloading season 1 of Test Show (1 episodes)
                echo Downloading: Ep One (S01E01) from Test Show
                mkdir "Test Show" 2>nul
                echo ep1> "Test Show\Test Show S01E01 - Ep One [1080p].mkv"
                echo Download finished! Output file: Test Show\Test Show S01E01 - Ep One [1080p].mkv
                echo Downloading season 2 of Test Show (1 episodes)
                echo Downloading: Ep Two (S02E01) from Test Show
                echo ep2> "Test Show\Test Show S02E01 - Ep Two [1080p].mkv"
                echo Download finished! Output file: Test Show\Test Show S02E01 - Ep Two [1080p].mkv
                exit /b 0
                """);

            var okEvents = new List<CrdlEvent>();
            var okResult = await UpstreamDownloadAdapter.RunAsync(
                mockOk,
                MakeRequest(outDirOk, wvdPath),
                urlsFile,
                DownloadCommandOptions.UpstreamLegacy,
                expected,
                onEvent: ev => { lock (okEvents) okEvents.Add(ev); });

            Assert.True(okResult.Ok);
            Assert.Equal(1, okResult.SucceededEpisodes);
            Assert.Equal(0, okResult.FailedEpisodes);
            Assert.Equal(2, okResult.RelocatedFiles.Count);
            Assert.True(File.Exists(OutputNaming.ExpectedPath(outDirOk, "Test Show", 1, 1, "Ep One", "1080p")));
            Assert.True(File.Exists(OutputNaming.ExpectedPath(outDirOk, "Test Show", 2, 1, "Ep Two", "1080p")));
            var okDone = Assert.Single(okEvents, e => e.Name == "episode_done");
            Assert.True(okDone.Bool("ok"));
            Assert.Equal(seriesUrl, okDone.Str("url"));

            // 2) Partial failure inside /series/ URL while upstream exits 0: Ep1 survives relocation, whole series item fails
            var mockPartial = Path.Combine(binDir, "mock-series-partial.cmd");
            File.WriteAllText(mockPartial, """
                @echo off
                echo === [1/1] https://www.crunchyroll.com/series/GSER99/test-show ===
                echo Downloading season 1 of Test Show (2 episodes)
                echo Downloading: Ep One (S01E01) from Test Show
                mkdir "Test Show" 2>nul
                echo ep1> "Test Show\Test Show S01E01 - Ep One [1080p].mkv"
                echo Download finished! Output file: Test Show\Test Show S01E01 - Ep One [1080p].mkv
                echo Downloading: Ep Two (S01E02) from Test Show
                echo Error: the current subscription does not have access to this content
                echo Recovered from error: playback error: the current subscription does not have access to this content
                exit /b 0
                """);

            var partialEvents = new List<CrdlEvent>();
            var partialResult = await UpstreamDownloadAdapter.RunAsync(
                mockPartial,
                MakeRequest(outDirPartial, wvdPath),
                urlsFile,
                DownloadCommandOptions.UpstreamLegacy,
                expected,
                onEvent: ev => { lock (partialEvents) partialEvents.Add(ev); });

            Assert.False(partialResult.Ok);
            Assert.Equal(1, partialResult.ProcessResult.ExitCode);
            Assert.Equal(1, partialResult.FailedEpisodes);
            Assert.Single(partialResult.RelocatedFiles);
            Assert.True(File.Exists(OutputNaming.ExpectedPath(outDirPartial, "Test Show", 1, 1, "Ep One", "1080p")));
            var partialDone = Assert.Single(partialEvents, e => e.Name == "episode_done");
            Assert.False(partialDone.Bool("ok"));
            Assert.Contains("does not have access", partialDone.Str("error"));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void TempCleaner_CleansStaleStagingDirectories()
    {
        var staleDir = Path.Combine(Path.GetTempPath(), $"{UpstreamStagingWorkspace.StagingDirPrefix}{Guid.NewGuid():N}");
        Directory.CreateDirectory(staleDir);
        var inner = Path.Combine(staleDir, "leftover.tmp");
        File.WriteAllText(inner, "x");
        var oldUtc = DateTime.UtcNow.AddHours(-2);
        File.SetLastWriteTimeUtc(inner, oldUtc);
        Directory.SetLastWriteTimeUtc(staleDir, oldUtc);

        try
        {
            var removed = TempCleaner.Clean(TimeSpan.FromMinutes(30));
            Assert.True(removed >= 1);
            Assert.False(Directory.Exists(staleDir));
        }
        finally
        {
            if (Directory.Exists(staleDir))
                Directory.Delete(staleDir, recursive: true);
        }
    }
}
