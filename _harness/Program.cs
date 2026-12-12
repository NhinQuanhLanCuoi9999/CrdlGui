using CrdlGui.Services;

namespace CrdlGuiHarness;

/// <summary>
/// Console harness exercising the GUI's hybrid service layer (native C# HTTP/WVD
/// services, crdl.exe capability probing, and upstream compatibility mode)
/// without launching the WPF window.
/// </summary>
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        var crdl = CrdlLocator.FindCrdl();
        var caps = crdl is null ? CrdlCapabilities.Missing() : CrdlCapabilities.Probe(crdl);
        Console.WriteLine($"crdl.exe   : {crdl ?? "NOT FOUND"} ({caps.Summary})");
        Console.WriteLine($"ffmpeg     : {CrdlLocator.FindFfmpeg(crdl) ?? "NOT FOUND"}");
        Console.WriteLine($"default wvd: {CrdlLocator.FindDefaultWvd() ?? "none"}");
        Console.WriteLine();

        var cookie = Environment.GetEnvironmentVariable("CR_COOKIE") ?? "";
        var command = args.Length > 0 ? args[0].ToLowerInvariant() : "naming";

        return command switch
        {
            "naming" => RunNaming(),
            "caps" => RunCapabilities(args.Length > 1 ? args[1] : crdl),
            "compat" => RunCompatChecks(),
            "wvd" or "device" => await RunDevice(crdl, caps, args.Skip(1).ToArray()),
            "auth" => cookie.Length == 0 ? MissingCookie() : await RunAuth(cookie),
            "search" => cookie.Length == 0 ? MissingCookie() : await RunSearch(cookie, args.Length > 1 ? args[1] : "one piece"),
            "list" => cookie.Length == 0 ? MissingCookie() : await RunList(cookie, args.Length > 1 ? args[1] : "series/GRMG8ZQZR"),
            "resolve" => cookie.Length == 0 ? MissingCookie() : await RunResolve(cookie, args.Length > 1 ? args[1] : "https://www.crunchyroll.com/series/GRMG8ZQZR/one-piece"),
            _ => Usage()
        };
    }

    private static int Usage()
    {
        Console.WriteLine("usage: CrdlHarness [naming|caps [crdlPath]|compat|wvd [path] [--license]|auth|search [q]|list [spec]|resolve [url]]");
        Console.WriteLine("  auth/search/list/resolve use native C# CrunchyrollClient and require CR_COOKIE");
        Console.WriteLine("  wvd (or device) uses native C# WvdInspector; pass --license to also invoke crdl.exe --check-license if supported");
        return 1;
    }

    private static int MissingCookie()
    {
        Console.WriteLine("CR_COOKIE is not set");
        return 1;
    }

    /// <summary>Verifies the disk-naming rules match the tool's own convention.</summary>
    private static int RunNaming()
    {
        var cases = new (string Path, string Expected)[]
        {
            (OutputNaming.ExpectedPath(@"D:\anime", "86 EIGHTY-SIX", 1, 1, "Undertaker", "1080p"),
             @"D:\anime\86 EIGHTY-SIX\86 EIGHTY-SIX S01E01 - Undertaker [1080p].mkv"),
            (OutputNaming.ExpectedPath(@"D:\anime", "86 EIGHTY-SIX", 1, 1, "Undertaker", "720p"),
             @"D:\anime\86 EIGHTY-SIX\86 EIGHTY-SIX S01E01 - Undertaker [720p].mkv"),
            (OutputNaming.ExpectedRelativePath("86 EIGHTY-SIX", 1, 1, "Undertaker", "1080p"),
             @"86 EIGHTY-SIX\86 EIGHTY-SIX S01E01 - Undertaker [1080p].mkv")
        };

        var failures = 0;
        foreach (var (actual, expected) in cases)
        {
            var ok = string.Equals(actual, expected, StringComparison.Ordinal);
            Console.WriteLine($"{(ok ? "OK  " : "FAIL")} {actual}");
            if (!ok)
            {
                Console.WriteLine($"     want {expected}");
                failures++;
            }
        }

        var sanitized = OutputNaming.Sanitize("Re:Zero / Starting's Life");
        var expectedSanitized = "Re_Zero _ Starting_s Life";
        var sanitizeOk = sanitized == expectedSanitized;
        Console.WriteLine($"{(sanitizeOk ? "OK  " : "FAIL")} sanitize -> {sanitized}");
        if (!sanitizeOk)
        {
            Console.WriteLine($"     want {expectedSanitized}");
            failures++;
        }

        return failures == 0 ? 0 : 1;
    }

    /// <summary>Verifies CrdlCapabilities parsing across synthetic 1.6.0/master/fork samples and any live crdl.exe.</summary>
    private static int RunCapabilities(string? crdlPath)
    {
        var failures = 0;

        const string sample160 = """
            Usage of crdl.exe:
              -audio-lang string
              -audio-quality string
              -cc-lang string
              -download-delay duration
              -etp-rt string
              -file string
              -season int
              -subs-lang string
              -url string
              -video-quality string
            """;

        const string sampleMaster = sample160 + "\n  -output-dir string\n";
        const string sampleFork = sampleMaster + """
              -check
              -check-auth
              -check-license
              -headless
              -json-progress
              -list string
              -search string
              -search-limit int
              -wvd string
            """;

        var c160 = CrdlCapabilities.ParseHelpOutput(sample160, exitCode: 2);
        var cMaster = CrdlCapabilities.ParseHelpOutput(sampleMaster, exitCode: 2);
        var cFork = CrdlCapabilities.ParseHelpOutput(sampleFork, exitCode: 2);

        void Check(string label, bool cond)
        {
            Console.WriteLine($"{(cond ? "OK  " : "FAIL")} {label}");
            if (!cond) failures++;
        }

        Check("sample 1.6.0 -> Upstream160", c160.Flavor == CrdlBinaryFlavor.Upstream160 && c160.CanDownload && !c160.HasOutputDir && !c160.HasCheckLicense);
        Check("sample master -> UpstreamMaster", cMaster.Flavor == CrdlBinaryFlavor.UpstreamMaster && cMaster.CanDownload && cMaster.HasOutputDir && !cMaster.HasWvd);
        Check("sample fork -> FullCli", cFork.Flavor == CrdlBinaryFlavor.FullCli && cFork.SupportsFullCli && cFork.HasCheck && cFork.HasCheckLicense);

        var checkOnly = CrdlCapabilities.ParseHelpOutput("  -check\n  -file string\n  -url string\n", exitCode: 2);
        Check("word-boundary: -check does not match -check-license", checkOnly.HasCheck && !checkOnly.HasCheckLicense);

        if (!string.IsNullOrEmpty(crdlPath))
        {
            var live = CrdlCapabilities.Probe(crdlPath);
            Console.WriteLine($"live probe : flavor={live.Flavor} summary={live.Summary} flags={live.DetectedFlags.Count}");
            if (live.ProbeError is not null)
            {
                Console.WriteLine($"probe error: {live.ProbeError}");
                failures++;
            }
        }

        return failures == 0 ? 0 : 1;
    }

    /// <summary>Verifies CrdlCommands capability-aware flags, redaction, and UpstreamOutputParser event translation.</summary>
    private static int RunCompatChecks()
    {
        var failures = 0;

        void Check(string label, bool cond)
        {
            Console.WriteLine($"{(cond ? "OK  " : "FAIL")} {label}");
            if (!cond) failures++;
        }

        var req = new DownloadRequest
        {
            Cookie = "secret-etp-rt-value-123456",
            WvdPath = @"C:\widevine\device.wvd",
            OutputDirectory = @"D:\Anime",
            VideoQuality = "1080p",
            AudioQuality = "192k",
            DownloadDelay = TimeSpan.FromMinutes(2),
            AudioLocales = new List<string> { "ja-JP" },
            SubtitleLocales = new List<string> { "en-US" }
        };

        var fullArgs = CrdlCommands.Download(req, "urls.txt", DownloadCommandOptions.Full);
        var masterArgs = CrdlCommands.Download(req, "urls.txt", DownloadCommandOptions.UpstreamMaster);
        var legacyArgs = CrdlCommands.Download(req, "urls.txt", DownloadCommandOptions.UpstreamLegacy);

        Check("Full includes --json-progress, --wvd, --output-dir",
            fullArgs.Contains("--json-progress") && fullArgs.Contains("--wvd") && fullArgs.Contains("--output-dir"));
        Check("UpstreamMaster keeps --output-dir and omits --json-progress & --wvd",
            masterArgs.Contains("--output-dir") && !masterArgs.Contains("--json-progress") && !masterArgs.Contains("--wvd"));
        Check("UpstreamLegacy omits --json-progress, --wvd, and --output-dir",
            !legacyArgs.Contains("--output-dir") && !legacyArgs.Contains("--json-progress") && !legacyArgs.Contains("--wvd"));

        var logLine = CrdlCommands.FormatArgsForLog(legacyArgs);
        Check("FormatArgsForLog redacts secret cookie",
            !logLine.Contains(req.Cookie, StringComparison.Ordinal) && logLine.Contains("--etp-rt ***"));

        var expected = new[]
        {
            new UpstreamExpectedEpisode { Url = "https://www.crunchyroll.com/watch/G111/ep1", Id = "G111", Season = 1, Episode = 1, Title = "Ep 1" },
            new UpstreamExpectedEpisode { Url = "https://www.crunchyroll.com/watch/G222/ep2", Id = "G222", Season = 1, Episode = 2, Title = "Ep 2" }
        };
        var parser = new UpstreamOutputParser(expected, fileExistsChecker: _ => true);
        var emitted = new List<CrdlEvent>();

        void Feed(string line)
        {
            var r = parser.FeedStdoutLine(line);
            emitted.AddRange(r.Events);
        }

        Feed("=== [1/2] https://www.crunchyroll.com/watch/G111/ep1 ===");
        Feed("Downloading: Ep 1 (S01E01) from Show");
        Feed("Downloading video: [=====>   ] 50% (10/20 segments)");
        Feed("Downloading video: [=========] 100% (20/20 segments)");
        Feed("Download finished! Output file: Show\\Show S01E01 - Ep 1 [1080p].mkv");
        Feed("=== [2/2] https://www.crunchyroll.com/watch/G222/ep2 ===");
        Feed("Downloading: Ep 2 (S01E02) from Show");
        Feed("Error: playback error (the current subscription does not have access to this content)");
        Feed("Recovered from error: playback error");
        emitted.AddRange(parser.Complete(exitCode: 0));

        var doneEvents = emitted.Where(e => e.Name == "episode_done").ToList();
        Check("UpstreamOutputParser emits 2 episode_done events (1 ok, 1 failed even with exit 0)",
            doneEvents.Count == 2 &&
            doneEvents[0].Bool("ok") == true &&
            doneEvents[1].Bool("ok") == false &&
            (doneEvents[1].Str("error")?.Contains("does not have access", StringComparison.OrdinalIgnoreCase) ?? false));

        var directSeriesParser = new UpstreamOutputParser(
            new[] { new UpstreamExpectedEpisode { Url = "https://www.crunchyroll.com/series/GSERIES1/show", Id = "GSERIES1", Season = 0, Episode = 0 } },
            fileExistsChecker: _ => true);
        var seriesEvents = new List<CrdlEvent>();
        foreach (var line in new[]
        {
            "=== [1/1] https://www.crunchyroll.com/series/GSERIES1/show ===",
            "Downloading season 1 of Show (1 episodes)",
            "Downloading: Ep 1 (S01E01) from Show",
            "Download finished! Output file: Show\\Show S01E01 - Ep 1 [1080p].mkv"
        })
        {
            seriesEvents.AddRange(directSeriesParser.FeedStdoutLine(line).Events);
        }
        seriesEvents.AddRange(directSeriesParser.Complete(exitCode: 0));
        var seriesDone = seriesEvents.Where(e => e.Name == "episode_done").ToList();
        Check("Direct /series/ URL completes cleanly with url field preserved",
            seriesDone.Count == 1 &&
            seriesDone[0].Bool("ok") == true &&
            seriesDone[0].Str("url") == "https://www.crunchyroll.com/series/GSERIES1/show");

        return failures == 0 ? 0 : 1;
    }

    private static async Task<int> RunDevice(string? crdl, CrdlCapabilities caps, string[] extraArgs)
    {
        var withLicense = extraArgs.Any(a => a.Equals("--license", StringComparison.OrdinalIgnoreCase));
        var wvd = extraArgs.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal))
            ?? CrdlLocator.FindDefaultWvd();

        if (string.IsNullOrEmpty(wvd) || !File.Exists(wvd))
        {
            Console.WriteLine("no .wvd given or file missing");
            return 1;
        }

        var inspection = WvdInspector.InspectFile(wvd);
        Console.WriteLine($"[WvdInspector] ok={inspection.Ok} type={inspection.DeviceType} level={inspection.SecurityLevel} rsa={inspection.RsaKeyBits}b");
        if (!string.IsNullOrEmpty(inspection.Detail))
            Console.WriteLine($"  detail : {inspection.Detail}");
        if (!string.IsNullOrEmpty(inspection.Warning))
            Console.WriteLine($"  warning: {inspection.Warning}");
        if (!string.IsNullOrEmpty(inspection.Error))
            Console.WriteLine($"  error  : {inspection.Error}");

        if (!inspection.Ok) return 1;
        if (!withLicense) return 0;

        if (crdl is null || !caps.HasCheckLicense)
        {
            Console.WriteLine($"Live --check-license is not supported by current crdl.exe ({caps.Summary}).");
            return 1;
        }

        var runner = new CrdlRunner();
        var checks = new List<CrdlEvent>();
        runner.EventReceived += ev =>
        {
            if (ev.Name == "check") checks.Add(ev);
        };
        runner.LogReceived += line => Console.WriteLine("  log: " + line);

        var result = await runner.RunAsync(crdl, CrdlCommands.CheckDeviceLicense(wvd), CancellationToken.None);
        Console.WriteLine($"exit={result.ExitCode}  checks={checks.Count}");
        foreach (var c in checks)
            Console.WriteLine($"  {c.Str("check"),-12} ok={c.Bool("ok"),-5} {c.Str("detail") ?? c.Str("error")}");
        return result.Ok ? 0 : 1;
    }

    private static async Task<int> RunAuth(string cookie)
    {
        using var client = new CrunchyrollClient();
        var res = await client.CheckAuthAsync(cookie);
        Console.WriteLine($"[CrunchyrollClient.CheckAuth] ok={res.Ok} premium={res.Premium} blocked={res.IsBlockedByChallenge} rejected={res.IsAuthRejected} country={res.Country ?? "?"}");
        if (res.Benefits.Count > 0)
            Console.WriteLine($"  benefits: {string.Join(", ", res.Benefits)}");
        if (!string.IsNullOrEmpty(res.Detail))
            Console.WriteLine($"  detail  : {res.Detail}");
        if (!string.IsNullOrEmpty(res.Error))
            Console.WriteLine($"  error   : {res.Error}");
        return res.Ok ? 0 : 1;
    }

    private static async Task<int> RunSearch(string cookie, string query)
    {
        using var client = new CrunchyrollClient();
        try
        {
            var hits = await client.SearchSeriesAsync(query, 5, cookie);
            Console.WriteLine($"[CrunchyrollClient.Search] hits={hits.Count}");
            foreach (var h in hits)
                Console.WriteLine($"  {h.Id,-12} {h.Title}\n               {h.Url}");
            return hits.Count > 0 ? 0 : 1;
        }
        catch (CrunchyrollApiException ex)
        {
            Console.WriteLine($"[CrunchyrollClient.Search] error blocked={ex.IsBlockedByChallenge} msg={ex.Message}");
            return 1;
        }
    }

    private static async Task<int> RunList(string cookie, string spec)
    {
        using var client = new CrunchyrollClient();
        try
        {
            if (spec.StartsWith("season/", StringComparison.OrdinalIgnoreCase))
            {
                var seasonId = spec["season/".Length..];
                var episodes = await client.ListEpisodesAsync(seasonId, cookie);
                Console.WriteLine($"[CrunchyrollClient.ListEpisodes] episodes={episodes.Count}");
                foreach (var e in episodes.Take(6))
                {
                    Console.WriteLine($"  {e.Id,-12} {e.Code}  {e.Title}");
                    Console.WriteLine($"               {e.Url}");
                    if (e.Audio.Count > 0) Console.WriteLine($"               dub: {string.Join(", ", e.Audio)}");
                    if (e.Subs.Count > 0) Console.WriteLine($"               sub: {string.Join(", ", e.Subs.Take(10))}");
                }
                return episodes.Count > 0 ? 0 : 1;
            }

            var seasons = await client.ListSeasonsAsync(spec, cookie);
            Console.WriteLine($"[CrunchyrollClient.ListSeasons] seasons={seasons.Count}");
            foreach (var s in seasons.Take(6))
                Console.WriteLine($"  season {s.SeasonNumber,3}  id={s.Id}  series={s.SeriesId}");
            return seasons.Count > 0 ? 0 : 1;
        }
        catch (CrunchyrollApiException ex)
        {
            Console.WriteLine($"[CrunchyrollClient.List] error blocked={ex.IsBlockedByChallenge} msg={ex.Message}");
            return 1;
        }
    }

    private static async Task<int> RunResolve(string cookie, string urlOrId)
    {
        using var client = new CrunchyrollClient();
        try
        {
            var resolved = await client.ResolveContentAsync(urlOrId, cookie);
            if (resolved is null)
            {
                Console.WriteLine("Content not found.");
                return 1;
            }

            Console.WriteLine($"[CrunchyrollClient.ResolveContent] type={resolved.ContentType} id={resolved.ContentId}");
            Console.WriteLine($"  series: {resolved.SeriesId} ({resolved.SeriesTitle})");
            if (!string.IsNullOrEmpty(resolved.SeasonId))
                Console.WriteLine($"  season: {resolved.SeasonId} (S{resolved.SeasonNumber:00}E{resolved.EpisodeNumber:00})");
            Console.WriteLine($"  title : {resolved.Title}");
            Console.WriteLine($"  url   : {resolved.Url}");
            return 0;
        }
        catch (CrunchyrollApiException ex)
        {
            Console.WriteLine($"[CrunchyrollClient.ResolveContent] error blocked={ex.IsBlockedByChallenge} msg={ex.Message}");
            return 1;
        }
    }
}
