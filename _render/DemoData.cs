using System.Reflection;
using System.Windows.Controls;
using CrdlGui;
using CrdlGui.Models;
using CrdlGui.Services;
using CrdlGui.ViewModels;

namespace CrdlRender;

/// <summary>
/// Fills the view model with sanitized, localized representative content so the
/// populated layout can be reviewed offscreen or published as documentation screenshots.
/// Never reads or renders any local machine credentials, paths, or hardware IDs.
/// </summary>
internal static class DemoData
{
    public static void Populate(MainViewModel vm, MainWindow? window = null, bool premium = true, bool upstreamCompat = false)
    {
        var loc = Loc.Instance;
        var country = loc.IsVietnamese ? "VN" : "US";

        var demoCaps = upstreamCompat
            ? new CrdlCapabilities
            {
                ExecutablePath = @"C:\tools\crdl.exe",
                Exists = true,
                ExitCode = 2,
                HasFile = true,
                HasUrl = true,
                HasSeason = true,
                HasDownloadDelay = true,
                HasEtpRt = true,
                HasAudioLang = true,
                HasSubsLang = true,
                HasCcLang = true,
                HasVideoQuality = true,
                HasAudioQuality = true,
                Flavor = CrdlBinaryFlavor.Upstream160
            }
            : new CrdlCapabilities
            {
                ExecutablePath = @"C:\tools\crdl.exe",
                Exists = true,
                ExitCode = 2,
                HasCheck = true,
                HasCheckLicense = true,
                HasCheckAuth = true,
                HasSearch = true,
                HasList = true,
                HasWvd = true,
                HasJsonProgress = true,
                HasHeadless = true,
                HasOutputDir = true,
                HasFile = true,
                HasUrl = true,
                HasSeason = true,
                HasDownloadDelay = true,
                HasEtpRt = true,
                HasSearchLimit = true,
                HasAudioLang = true,
                HasSubsLang = true,
                HasCcLang = true,
                HasVideoQuality = true,
                HasAudioQuality = true,
                Flavor = CrdlBinaryFlavor.FullCli
            };
        InvokeMethod(vm, "ApplyCapabilities", demoCaps, @"C:\tools\crdl.exe", @"C:\tools\ffmpeg.exe");

        // Use an obviously synthetic placeholder (rendered only as password dots)
        // so the Download button and cookie length indicator reflect a signed-in run.
        const string syntheticCookie = "example-etp-rt-demo-placeholder-0000";
        vm.CookieInput = syntheticCookie;
        if (window?.FindName("CookieBox") is PasswordBox cookieBox)
            cookieBox.Password = syntheticCookie;

        vm.CookieCheckState = CheckState.Done;
        vm.CookieOk = true;
        vm.CookiePremium = premium;
        vm.CookieStatus = loc.Format(
            premium ? "Cookie.StatusValidPremium" : "Cookie.StatusValidNoPremium",
            country);
        vm.CookieHint = loc[premium ? "Setup.CookieHintPremium" : "Setup.CookieHintNoPremium"];

        vm.DeviceCheckState = CheckState.Done;
        vm.DeviceOk = true;
        vm.DeviceStatus = "✓ ANDROID · L3";
        vm.DeviceDetail = "sysid 4464 · cert 2024-06-01 · Generic Android CDM";

        vm.StatusLine = loc.Format("Status.DownloadingEpDetail", "S01E03", "video 62%");
        vm.ProgressPercent = 37.5;

        var hits = new[]
        {
            new SearchHit { Id = "GYZJ43JMR", Title = "That Time I Got Reincarnated as a Slime", Slug = "that-time-i-got-reincarnated-as-a-slime", Url = "https://www.crunchyroll.com/series/GYZJ43JMR/that-time-i-got-reincarnated-as-a-slime" },
            new SearchHit { Id = "GG5H5XQX4", Title = "Frieren: Beyond Journey's End", Slug = "frieren-beyond-journeys-end", Url = "https://www.crunchyroll.com/series/GG5H5XQX4/frieren-beyond-journeys-end" },
            new SearchHit { Id = "GR751KNZY", Title = "Attack on Titan", Slug = "attack-on-titan", Url = "https://www.crunchyroll.com/series/GR751KNZY/attack-on-titan" },
            new SearchHit { Id = "GRMG8ZQZR", Title = "One Piece", Slug = "one-piece", Url = "https://www.crunchyroll.com/series/GRMG8ZQZR/one-piece" }
        };
        foreach (var hit in hits) vm.SearchResults.Add(hit);
        vm.SelectedSearchHit = hits[0];

        vm.Seasons.Add(new SeasonEntry { Id = "GYDKV0K36", SeasonNumber = 1, SeriesId = "GYZJ43JMR" });
        vm.Seasons.Add(new SeasonEntry { Id = "G609CXQQ3", SeasonNumber = 2, SeriesId = "GYZJ43JMR" });
        vm.Seasons.Add(new SeasonEntry { Id = "GRZXCMZ37", SeasonNumber = 3, SeriesId = "GYZJ43JMR" });
        vm.Seasons.Add(new SeasonEntry { Id = "GS00371777JAJP", SeasonNumber = 4, SeriesId = "GYZJ43JMR" });
        // Set the backing field, not the property: the property setter kicks off a
        // real episode load, which would clear everything seeded below.
        SetField(vm, "_selectedSeason", vm.Seasons[0]);

        var rows = new (string Title, EpisodeState State, string Detail, string? Error, bool Selected, bool OnDisk)[]
        {
            ("The Storm Dragon, Veldora", EpisodeState.Done, "video ✓ · audio ✓", null, true, true),
            ("Meeting the Goblins", EpisodeState.Done, "video ✓ · audio ✓", null, true, true),
            ("Battle at the Goblin Village", EpisodeState.Running, "video 62%", null, true, false),
            ("In the Kingdom of the Dwarves", EpisodeState.Pending, loc["Episodes.OnDisk"], null, false, true),
            ("Hero King, Gazel Dwargo", EpisodeState.Failed, "", loc["Err.NoSubscription"], true, false),
            ("Shizu", EpisodeState.Pending, "", null, false, false),
            ("Conqueror of Flames", EpisodeState.Pending, "", null, false, false)
        };
        for (var i = 0; i < rows.Length; i++)
        {
            var (title, state, detail, error, selected, onDisk) = rows[i];
            var row = new EpisodeRow
            {
                Season = 1,
                Episode = i + 1,
                Title = title,
                Url = $"https://www.crunchyroll.com/watch/G{i:D9}/x",
                Detail = detail,
                IsSelected = selected,
                IsOnDisk = onDisk
            };
            if (error is not null)
            {
                row.ErrorKey = "Err.NoSubscription";
                row.Error = error;
            }
            row.State = state;
            vm.EpisodeRows.Add(row);
        }

        // Seed Season 1 and Season 2 in the per-season cache so the demo screenshot
        // illustrates multi-season queue memory (Season 1 [4/7] -> Season 2 [3/3]).
        SeedSeasonCache(vm, vm.Seasons[0].Id, vm.EpisodeRows.ToList());
        SeedSeasonCache(vm, vm.Seasons[1].Id, new List<EpisodeRow>
        {
            new() { Season = 2, Episode = 1, Title = "Rimuru's Busy Life", Url = "https://www.crunchyroll.com/watch/G200000001/x", IsSelected = true },
            new() { Season = 2, Episode = 2, Title = "Trade with the Animal Kingdom", Url = "https://www.crunchyroll.com/watch/G200000002/x", IsSelected = true },
            new() { Season = 2, Episode = 3, Title = "Paradise, Once More", Url = "https://www.crunchyroll.com/watch/G200000003/x", IsSelected = true }
        });
        InvokeMethod(vm, "SyncSelectionState");

        vm.AudioLocales.Reset(new[] { "ja-JP", "ru-RU", "de-DE", "fr-FR", "pt-BR", "es-419", "en-US", "es-ES", "it-IT", "ar-SA", "ta-IN", "te-IN", "hi-IN", "th-TH", "vi-VN", "id-ID", "zh-TW", "zh-CN" }, new[] { "ja-JP" });
        vm.SubtitleLocales.Reset(new[] { "ar-SA", "de-DE", "en-US", "es-419", "es-ES", "fr-FR", "it-IT", "pt-BR", "ru-RU", "pl-PL", "id-ID", "ms-MY", "th-TH", "vi-VN", "zh-CN", "zh-HK" }, new[] { "en-US" });
        vm.CaptionLocales.Reset(new[] { "en-US", "es-419", "pt-BR", "fr-FR" });

        foreach (var item in vm.AudioLocales.Items) item.Selected = item.Code is "ja-JP" or "en-US";
        foreach (var item in vm.SubtitleLocales.Items) item.Selected = item.Code is "en-US" or "vi-VN";
        foreach (var item in vm.CaptionLocales.Items) item.Selected = item.Code == "en-US";
        InvokeMethod(vm, "RaiseLocaleTabHeaders");

        var logLines = new List<string>();
        if (upstreamCompat)
        {
            logLines.Add($"[19:42:01] » {loc["Cmd.TestCookie"]}: POST /auth/v1/token (native)");
            logLines.Add($"[19:42:02] [auth] ok=true premium={(premium ? "true" : "false")} country={country}");
            logLines.Add($"[19:42:03] » {loc["Cmd.TestDevice"]}: device.wvd (offline)");
            logLines.Add("[19:42:03] [wvd] ok=true ANDROID L3 · sysid 4464 · cert 2024-06-01 · Generic Android CDM");
            logLines.Add($"[19:42:05] » {loc.Format("Cmd.SearchQuery", "slime")}: GET /content/v2/discover/search (native)");
            logLines.Add($"[19:42:06] {loc.Format("Log.SearchHits", 4)}");
            logLines.Add($"[19:42:40] {loc.Format("Log.CompatDownloadMode", demoCaps.Summary)}");
            logLines.Add($"[19:42:40] » {loc["Cmd.Download"]}: crdl.exe --file crdlgui-8f2a.txt --etp-rt *** --video-quality 1080p --audio-quality 192k --audio-lang ja-JP,en-US --subs-lang en-US,vi-VN --cc-lang en-US --download-delay 3m");
            logLines.Add("[19:42:41] === [1/4] https://www.crunchyroll.com/watch/GRQW9GW7R/the-storm-dragon-veldora ===");
            logLines.Add("[19:42:41] Downloading: The Storm Dragon, Veldora (S01E01) from That Time I Got Reincarnated as a Slime");
            logLines.Add("[19:42:43] Downloading video: started");
            logLines.Add("[19:42:43] Downloading 日本語 audio: started");
            logLines.Add("[19:42:52] Downloading video: finished");
            logLines.Add("[19:42:53] Downloading 日本語 audio: finished");
            logLines.Add("[19:42:53] Download finished! Output file: That Time I Got Reincarnated as a Slime S01E01 - The Storm Dragon, Veldora [1080p].mkv");
            logLines.Add("[19:43:20] === [3/4] https://www.crunchyroll.com/watch/G000000002/x ===");
            logLines.Add("[19:43:20] Downloading: Battle at the Goblin Village (S01E03) from That Time I Got Reincarnated as a Slime");
            logLines.Add("[19:43:21] Downloading video: started");
            logLines.Add("[19:43:40] Error: playback error (the current subscription does not have access to this content)");
        }
        else
        {
            logLines.Add($"[19:42:01] » {loc["Cmd.TestCookie"]}: crdl.exe --check-auth --etp-rt *** --json-progress");
            logLines.Add($"[19:42:02] {{\"event\":\"check\",\"check\":\"auth\",\"ok\":true,\"premium\":{(premium ? "true" : "false")},\"country\":\"{country}\"}}");
            logLines.Add($"[19:42:03] » {loc["Cmd.TestDevice"]}: device.wvd (offline)");
            logLines.Add("[19:42:03] [wvd] ok=true ANDROID L3 · sysid 4464 · cert 2024-06-01 · Generic Android CDM");
            logLines.Add($"[19:42:05] » {loc.Format("Cmd.SearchQuery", "slime")}: crdl.exe --search slime --search-limit 25 --etp-rt *** --json-progress");
            logLines.Add("[19:42:06] {\"event\":\"search_result\",\"id\":\"GYZJ43JMR\",\"title\":\"That Time I Got Reincarnated as a Slime\"}");
            logLines.Add($"[19:42:14] » {loc["Cmd.LoadSeasons"]}: crdl.exe --list series/GYZJ43JMR --etp-rt *** --json-progress");
            logLines.Add("[19:42:15] {\"event\":\"season\",\"id\":\"GYDKV0K36\",\"season_number\":1}");
            logLines.Add($"[19:42:22] » {loc.Format("Cmd.LoadEpisodesSeason", "Season 1")}: crdl.exe --list season/GYDKV0K36 --etp-rt *** --json-progress");
            logLines.Add("[19:42:24] {\"event\":\"episode\",\"id\":\"GRQW9GW7R\",\"season\":1,\"episode\":1,\"title\":\"The Storm Dragon, Veldora\"}");
            logLines.Add($"[19:42:40] » {loc["Cmd.Download"]}: crdl.exe --file crdlgui-8f2a.txt --etp-rt *** --video-quality 1080p --audio-quality 192k --output-dir C:\\Videos\\Crunchyroll --json-progress --wvd C:\\widevine\\device.wvd");
            logLines.Add("[19:42:41] {\"event\":\"season_start\",\"series\":\"That Time I Got Reincarnated as a Slime\",\"season\":1,\"episodes\":7}");
            logLines.Add("[19:42:41] Downloading: The Storm Dragon, Veldora (S01E01) from That Time I Got Reincarnated as a Slime");
            logLines.Add("[19:42:43] Downloading video: started");
            logLines.Add("[19:42:43] Downloading 日本語 audio: started");
            logLines.Add("[19:42:52] Downloading video: finished");
            logLines.Add("[19:42:53] Downloading 日本語 audio: finished");
            logLines.Add("[19:42:53] {\"event\":\"episode_done\",\"episode\":1,\"ok\":true}");
            logLines.Add("[19:43:20] Downloading: Battle at the Goblin Village (S01E03)");
            logLines.Add("[19:43:20] Downloading video: started");
            logLines.Add("[19:43:31] Downloading video: 62% (74/120 segments) 4.2 Mbps");
            logLines.Add("[19:43:40] ! Audio locale ta-IN is not available for episode 5, skipping it.");
            logLines.Add("[19:43:41] Error: the current subscription does not have access to this content");
            logLines.Add("[19:43:41] {\"event\":\"episode_done\",\"episode\":5,\"ok\":false,\"error\":\"playback error: the current subscription does not have access to this content\"}");
        }

        Set(vm, "LogText", string.Join(Environment.NewLine, logLines));
    }

    /// <summary>
    /// Writes a property through reflection. The view model keeps most state
    /// private so the UI cannot corrupt it; the renderer is the one caller that
    /// needs to seed it.
    /// </summary>
    private static void Set(object target, string name, object? value)
    {
        var type = target.GetType();
        var property = type.GetProperty(name,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (property is null)
        {
            Console.WriteLine($"demo: no property {name}");
            return;
        }
        property.SetValue(target, value);
    }

    /// <summary>Writes a backing field directly, bypassing property side effects.</summary>
    private static void SetField(object target, string name, object? value)
    {
        var type = target.GetType();
        var field = type.GetField(name,
            BindingFlags.Instance | BindingFlags.NonPublic);
        if (field is null)
        {
            Console.WriteLine($"demo: no field {name}");
            return;
        }
        field.SetValue(target, value);
    }

    private static void SeedSeasonCache(MainViewModel vm, string seasonId, List<EpisodeRow> rows)
    {
        var cacheField = typeof(MainViewModel).GetField("_seasonCache", BindingFlags.Instance | BindingFlags.NonPublic);
        var entryType = typeof(MainViewModel).GetNestedType("SeasonCacheEntry", BindingFlags.NonPublic);
        if (cacheField is null || entryType is null) return;

        var cache = cacheField.GetValue(vm);
        var entry = Activator.CreateInstance(entryType);
        var rowsProp = entryType.GetProperty("Rows");
        if (cache is null || entry is null || rowsProp is null) return;

        var list = (List<EpisodeRow>)rowsProp.GetValue(entry)!;
        list.AddRange(rows);
        cache.GetType().GetProperty("Item")!.SetValue(cache, entry, new object[] { seasonId });
    }

    private static void InvokeMethod(object target, string name, params object?[] args)
    {
        var method = target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        method?.Invoke(target, args);
    }
}
