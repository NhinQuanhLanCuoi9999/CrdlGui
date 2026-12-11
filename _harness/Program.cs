using System.Threading;
using CrdlGui.Models;
using CrdlGui.Services;

namespace CrdlGuiHarness;

/// <summary>
/// Console harness exercising the GUI's service layer, so the crdl.exe plumbing
/// can be verified without clicking through the window.
/// </summary>
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        var crdl = CrdlLocator.FindCrdl();
        Console.WriteLine($"crdl.exe   : {crdl ?? "NOT FOUND"}");
        Console.WriteLine($"ffmpeg     : {CrdlLocator.FindFfmpeg() ?? "NOT FOUND"}");
        Console.WriteLine($"default wvd: {CrdlLocator.FindDefaultWvd() ?? "none"}");
        Console.WriteLine();

        if (crdl is null) return 1;

        var cookie = Environment.GetEnvironmentVariable("CR_COOKIE") ?? "";
        var command = args.Length > 0 ? args[0] : "naming";

        return command switch
        {
            "naming" => RunNaming(),
            "device" => await RunDevice(crdl, args.Length > 1 ? args[1] : CrdlLocator.FindDefaultWvd()),
            "search" => cookie.Length == 0 ? MissingCookie() : await RunSearch(crdl, cookie, args.Length > 1 ? args[1] : "one piece"),
            "list" => cookie.Length == 0 ? MissingCookie() : await RunList(crdl, cookie, args.Length > 1 ? args[1] : "series/GRMG8ZQZR"),
            "auth" => cookie.Length == 0 ? MissingCookie() : await RunAuth(crdl, cookie),
            _ => Usage()
        };
    }

    private static int Usage()
    {
        Console.WriteLine("usage: CrdlHarness [naming|device [wvd]|auth|search [q]|list [spec]]");
        Console.WriteLine("  auth/search/list need CR_COOKIE in the environment");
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
             @"D:\anime\86 EIGHTY-SIX\86 EIGHTY-SIX S01E01 - Undertaker [720p].mkv")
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

    private static async Task<int> RunDevice(string crdl, string? wvd)
    {
        if (string.IsNullOrEmpty(wvd) || !File.Exists(wvd))
        {
            Console.WriteLine("no .wvd given or file missing");
            return 1;
        }

        var runner = new CrdlRunner();
        var checks = new List<CrdlEvent>();
        runner.EventReceived += ev =>
        {
            if (ev.Name == "check") checks.Add(ev);
        };
        runner.LogReceived += line => Console.WriteLine("  log: " + line);

        var result = await runner.RunAsync(crdl, CrdlCommands.CheckDevice(wvd), CancellationToken.None);
        Console.WriteLine($"exit={result.ExitCode}  checks={checks.Count}");
        foreach (var c in checks)
            Console.WriteLine($"  {c.Str("check"),-12} ok={c.Bool("ok"),-5} {c.Str("detail") ?? c.Str("error")}");
        return result.Ok ? 0 : 1;
    }

    private static async Task<int> RunAuth(string crdl, string cookie)
    {
        var runner = new CrdlRunner();
        var checks = new List<CrdlEvent>();
        runner.EventReceived += ev =>
        {
            if (ev.Name == "check") checks.Add(ev);
        };
        runner.LogReceived += line => Console.WriteLine("  log: " + line);

        var result = await runner.RunAsync(crdl, CrdlCommands.CheckAuth(cookie), CancellationToken.None);
        Console.WriteLine($"exit={result.ExitCode}  checks={checks.Count}");
        foreach (var c in checks)
        {
            Console.WriteLine($"  {c.Str("check")} ok={c.Bool("ok")} premium={c.Bool("premium")} {c.Str("detail") ?? c.Str("error")}");
        }
        return result.Ok ? 0 : 1;
    }

    private static async Task<int> RunSearch(string crdl, string cookie, string query)
    {
        var runner = new CrdlRunner();
        var events = new List<CrdlEvent>();
        runner.EventReceived += ev =>
        {
            if (ev.Name == "search_result") events.Add(ev);
        };
        runner.LogReceived += line => Console.WriteLine("  log: " + line);

        var result = await runner.RunAsync(crdl, CrdlCommands.Search(query, 5, cookie), CancellationToken.None);
        var real = events.Where(e => !string.IsNullOrEmpty(e.Str("id"))).ToList();
        Console.WriteLine($"exit={result.ExitCode}  hits={real.Count}");
        foreach (var e in real)
            Console.WriteLine($"  {e.Str("id"),-12} {e.Str("title")}\n               {e.Str("url")}");
        return result.Ok && real.Count > 0 ? 0 : 1;
    }

    private static async Task<int> RunList(string crdl, string cookie, string spec)
    {
        var runner = new CrdlRunner();
        var seasons = new List<CrdlEvent>();
        var episodes = new List<CrdlEvent>();
        runner.EventReceived += ev =>
        {
            if (ev.Name == "season") seasons.Add(ev);
            else if (ev.Name == "episode") episodes.Add(ev);
        };
        runner.LogReceived += line => Console.WriteLine("  log: " + line);

        var isSeason = spec.StartsWith("season/", StringComparison.OrdinalIgnoreCase);
        var id = isSeason
            ? spec["season/".Length..]
            : spec.StartsWith("series/", StringComparison.OrdinalIgnoreCase) ? spec["series/".Length..] : spec;

        var args = isSeason
            ? CrdlCommands.ListEpisodes(id, cookie)
            : CrdlCommands.ListSeasons(id, cookie);

        var result = await runner.RunAsync(crdl, args, CancellationToken.None);
        Console.WriteLine($"exit={result.ExitCode}  seasons={seasons.Count}  episodes={episodes.Count}");

        foreach (var s in seasons.Take(6))
            Console.WriteLine($"  season {s.Int("season_number"),3}  id={s.Str("id")}");
        foreach (var e in episodes.Take(6))
        {
            Console.WriteLine($"  {e.Str("id"),-12} S{e.Int("season"):00}E{e.Int("episode"):00}  {e.Str("title")}");
            Console.WriteLine($"               {e.Str("url")}");
            if (e.Raw.TryGetValue("audio", out var audio))
                Console.WriteLine($"               dub: {audio}");
            if (e.Raw.TryGetValue("subs", out var subs))
                Console.WriteLine($"               sub: {subs[..Math.Min(subs.Length, 120)]}");
        }

        return result.Ok && seasons.Count + episodes.Count > 0 ? 0 : 1;
    }
}
