using System.ComponentModel;
using System.Globalization;

namespace CrdlGui.Services;

/// <summary>
/// Lightweight runtime localization service supporting English ("en", default)
/// and Vietnamese ("vi") with live WPF binding updates via indexer notification.
/// Intentionally WPF-free so it stays self-contained with zero NuGet packages.
/// </summary>
public sealed class Loc : INotifyPropertyChanged
{
    private const string IndexerName = "Item[]";

    public static Loc Instance { get; } = new();

    private string _currentLanguage = "en";

    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? LanguageChanged;

    public static string Normalize(string? code) =>
        string.Equals(code?.Trim(), "vi", StringComparison.OrdinalIgnoreCase) ? "vi" : "en";

    public string CurrentLanguage
    {
        get => _currentLanguage;
        set
        {
            var normalized = Normalize(value);
            if (string.Equals(_currentLanguage, normalized, StringComparison.Ordinal)) return;
            _currentLanguage = normalized;

            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(IndexerName));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CurrentLanguage)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEnglish)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsVietnamese)));
            LanguageChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool IsEnglish => _currentLanguage == "en";
    public bool IsVietnamese => _currentLanguage == "vi";

    public string this[string key] => Get(key);

    public string Get(string key)
    {
        var table = _currentLanguage == "vi" ? Vi : En;
        if (table.TryGetValue(key, out var value)) return value;
        if (En.TryGetValue(key, out var fallback)) return fallback;
        return key;
    }

    public string Format(string key, params object?[] args)
    {
        var template = Get(key);
        return args.Length == 0
            ? template
            : string.Format(CultureInfo.InvariantCulture, template, args);
    }

    private static readonly Dictionary<string, string> En = new(StringComparer.Ordinal)
    {
        // Header & language switcher
        ["Lang.EnTooltip"] = "Switch interface to English",
        ["Lang.ViTooltip"] = "Switch interface to Vietnamese",
        ["Backend.ChipFull"] = "crdl.exe · PR #86",
        ["Backend.ChipMaster"] = "crdl.exe · master",
        ["Backend.ChipLegacy"] = "crdl.exe · 1.6.0",
        ["Backend.ChipMissing"] = "crdl.exe · missing",
        ["Backend.ChipUnsupported"] = "crdl.exe · error",
        ["Backend.TipFull"] = "crdl.exe (PR #86 fork): full CLI support (--json-progress, --wvd, --output-dir, --check-license). Click to re-probe.",
        ["Backend.TipMaster"] = "Stock crdl.exe (master) in compatibility mode: auth, search, listing, and .wvd checks run natively in C#; downloads stage .wvd and parse text progress. Live --check-license is unavailable. Click to re-probe.",
        ["Backend.TipLegacy"] = "Stock crdl.exe (1.6.0) in compatibility mode: auth, search, listing, and .wvd checks run natively in C#; downloads stage .wvd, relocate .mkv files, and parse text progress. Live --check-license is unavailable. Click to re-probe.",
        ["Backend.TipMissing"] = "crdl.exe not found — auth, search, episode listing, and offline .wvd checks still work natively. Place crdl.exe beside CrdlGui.exe to enable downloads, then click to re-scan.",
        ["Backend.TipUnsupported"] = "crdl.exe could not be verified ({0}). Auth, search, listing, and offline .wvd checks still work natively. Click to re-probe.",

        // Setup expander
        ["Setup.Header"] = "CONNECTION & DEVICE",
        ["Setup.Summary"] = "{0} · {1} · delay {2}m",
        ["Setup.CookieLabel"] = "Cookie etp_rt",
        ["Setup.CookieEmpty"] = "Not entered",
        ["Setup.CookieChars"] = "{0} chars",
        ["Setup.Verify"] = "Verify",
        ["Setup.CookieHintDefault"] = "Paste your etp_rt cookie value (F12 → Application → Cookies).",
        ["Setup.CookieHintLoaded"] = "Saved cookie loaded. Click Verify to confirm it is still active.",
        ["Setup.CookieHintPremium"] = "Cookie is valid for Premium content.",
        ["Setup.CookieHintNoPremium"] = "Cookie is active, but this account has no Premium entitlement — playback will be refused.",
        ["Setup.CookieHintInvalid"] = "Grab a fresh cookie: F12 → Application → Cookies → etp_rt.",
        ["Setup.CookieHintCloudflare"] = "Cloudflare blocked direct C# HTTP requests (saved cookie preserved). Use a pr/cli-support crdl.exe build for CLI verification, or paste a /series/ or /watch/ URL below to download directly.",
        ["Setup.PremiumWarning"] = "Cookie is valid, but this account does NOT have Premium. Search and episode listing still work, but downloads will be refused with \"does not have access to this content\".",

        ["Setup.WvdLabel"] = "Widevine device (.wvd)",
        ["Setup.BrowseWvdTooltip"] = "Choose .wvd file",
        ["Setup.TestLicenseBtn"] = "Test live license (1 request to Widevine)",
        ["Setup.TestLicenseTooltip"] = "Sends 1 challenge to the public license server. Avoid clicking repeatedly.",
        ["Setup.TestLicenseTooltipUnsupported"] = "Unavailable in upstream compatibility mode — requires a pr/cli-support (PR #86) crdl.exe build with --check-license. Offline .wvd verification above still works.",
        ["Setup.TestLicenseTooltipMissing"] = "crdl.exe not found — live license test requires a pr/cli-support (PR #86) crdl.exe build. Offline .wvd verification above still works.",
        ["Setup.TestLicenseUnsupportedNote"] = "Live license test requires PR #86 crdl.exe (--check-license); offline check above still works.",

        ["Setup.OutputDirLabel"] = "Output folder",
        ["Setup.BrowseOutputTooltip"] = "Choose output folder",
        ["Setup.VideoLabel"] = "Video",
        ["Setup.AudioLabel"] = "Audio",
        ["Setup.DelayLabel"] = "Episode delay (min)",
        ["Setup.DelayWarning"] = "Setting 0 minutes risks Crunchyroll rate limiting. Recommended: 2–3 minutes.",

        // Check statuses
        ["Status.NotChecked"] = "Not checked",
        ["Status.Checking"] = "Checking…",
        ["Cookie.StatusEmpty"] = "No cookie entered",
        ["Cookie.StatusValidPremium"] = "✓ Valid · Premium · {0}",
        ["Cookie.StatusValidNoPremium"] = "✓ Valid · NO Premium · {0}",
        ["Cookie.StatusCloudflare"] = "⚠ Blocked by Cloudflare (C#)",
        ["Cookie.InvalidFallback"] = "invalid",
        ["Device.StatusMissing"] = "No valid .wvd file selected",
        ["Device.StatusCheckingLicense"] = "Checking + license…",
        ["Device.InvalidFallback"] = "invalid file",
        ["Device.LicenseOk"] = "license OK ({0} content keys)",
        ["Device.LicenseFail"] = "license FAIL: {0}",

        // Search panel
        ["Search.PanelHeader"] = "FIND SERIES",
        ["Search.Button"] = "Search",
        ["Search.UrlLabel"] = "Or paste a series / watch URL",
        ["Search.UseUrlButton"] = "Use",
        ["Search.LoadSeasonsButton"] = "Load season list",

        // Episodes panel
        ["Episodes.PanelHeader"] = "SEASONS & EPISODES",
        ["Episodes.NoSeries"] = "No series selected",
        ["Episodes.SelectSeasonHint"] = "Select a season to view episodes",
        ["Episodes.SeasonSummarySelected"] = "{0} · {1}/{2} selected",
        ["Episodes.SeasonSummaryCount"] = "{0} · {1} episodes",
        ["Episodes.SeasonLabel"] = "Season",
        ["Episodes.BtnAll"] = "All",
        ["Episodes.BtnAllTip"] = "Select all episodes in the open season",
        ["Episodes.BtnMissing"] = "Missing",
        ["Episodes.BtnMissingTip"] = "Select only episodes not yet on disk",
        ["Episodes.BtnNone"] = "None",
        ["Episodes.BtnNoneTip"] = "Clear selection in the open season",
        ["Episodes.BtnRefresh"] = "Refresh",
        ["Episodes.BtnRefreshTip"] = "Reload episode list from Crunchyroll",
        ["Episodes.BtnClearQueue"] = "Clear queue",
        ["Episodes.BtnClearQueueTip"] = "Clear remembered selections across all seasons",
        ["Episodes.ColSelectAllTip"] = "Select / deselect all episodes in this season",
        ["Episodes.ColState"] = "ST",
        ["Episodes.ColCode"] = "EP",
        ["Episodes.ColTitle"] = "EPISODE",
        ["Episodes.ColStatus"] = "STATUS",
        ["Episodes.OnDisk"] = "on disk",
        ["Episodes.SkippedNoSub"] = "skipped — no subscription",
        ["Episodes.DirectUrlQueued"] = "ready — direct URL",
        ["Episodes.DirectSeriesLabel"] = "Direct series URL ({0})",
        ["Episodes.DirectWatchLabel"] = "Direct watch URL ({0})",
        ["Episodes.DirectUrlSummary"] = "Direct URL · {0}/{1} selected",

        // Track tabs
        ["Tabs.Audio"] = "Audio",
        ["Tabs.Subtitles"] = "Subtitles",
        ["Tabs.Captions"] = "CC",
        ["Tabs.DubWarning"] = "Multiple dubs open concurrent playback sessions; 3 or more dubs can trigger TOO_MANY_ACTIVE_STREAMS.",

        // Output & run dock
        ["Output.PanelHeader"] = "PROGRESS & OUTPUT",
        ["Output.Download"] = "Download",
        ["Output.DownloadCount"] = "Download ({0})",
        ["Output.DownloadMultiSeason"] = "Download ({0} · {1}S)",
        ["Output.Cancel"] = "Cancel",
        ["Output.CleanTemp"] = "Clean temp",
        ["Output.ProgressLabel"] = "Progress",

        // Queue summary
        ["Queue.Empty"] = "No episodes selected — check rows above or click All / Missing",
        ["Queue.CurrentSeason"] = "Current season",
        ["Queue.DirectUrl"] = "Direct URL",
        ["Queue.SingleSeason"] = "Selected: {0} ({1}{2} eps)",
        ["Queue.MultiSeason"] = "Sequential queue: {0}  ·  Total {1} eps",

        // Command names
        ["Cmd.TestCookie"] = "Verify cookie",
        ["Cmd.TestDevice"] = "Verify wvd",
        ["Cmd.TestDeviceLicense"] = "Verify wvd + license",
        ["Cmd.Search"] = "Search",
        ["Cmd.SearchQuery"] = "Search \"{0}\"",
        ["Cmd.LoadSeasons"] = "Load seasons",
        ["Cmd.LoadEpisodes"] = "Load episodes",
        ["Cmd.LoadEpisodesSeason"] = "Load episodes · {0}",
        ["Cmd.RefreshEpisodes"] = "Reload episodes",
        ["Cmd.Download"] = "Download",
        ["Cmd.UseUrl"] = "Use URL",
        ["Cmd.RefreshCapabilities"] = "Probe crdl.exe",

        // Status bar lines
        ["Status.Ready"] = "Ready",
        ["Status.Running"] = "{0}…",
        ["Status.Done"] = "{0}: done",
        ["Status.Error"] = "{0}: error",
        ["Status.ErrorExit"] = "{0}: error (exit {1})",
        ["Status.Cancelled"] = "{0}: cancelled",
        ["Status.SeasonStart"] = "{0}Starting {1} episodes",
        ["Status.DownloadingEp"] = "{0}Downloading {1}",
        ["Status.DownloadingEpDetail"] = "Downloading {0} · {1}",
        ["Status.EpisodeFallback"] = "episode {0}",
        ["Status.RateLimited"] = "{0}Rate limited — retrying in {1}m{2}s",
        ["Status.StoppedNoSub"] = "Stopped: account has no subscription",
        ["Status.BatchCancelled"] = "Cancelled ({0}/{1} episodes)",
        ["Status.BatchDoneMultiFail"] = "Finished {0} seasons with {1} failed ({2}/{3})",
        ["Status.BatchDoneMultiOk"] = "Finished {0}/{1} episodes ({2} seasons)",
        ["Status.BatchDoneSingleFail"] = "Finished with {0} failed out of {1}",
        ["Status.BatchDoneSingleOk"] = "Finished {0}/{1} episodes",
        ["Status.WaitingNextSeason"] = "[{0} · {1}/{2}] Waiting {3}m{4:00}s before next season…",
        ["Status.LicenseUnsupportedUpstream"] = "Live license test requires PR #86 crdl.exe (--check-license)",
        ["Status.LicenseUnsupportedMissing"] = "Live license test skipped: crdl.exe not found",
        ["Status.CloudflareBlocked"] = "Blocked by Cloudflare (C# HTTP) — use PR #86 crdl.exe or direct URL",
        ["Status.DirectUrlReady"] = "Direct URL queued — click Download to run via crdl.exe",

        // Console log lines
        ["Log.CleanTemp"] = "Deleted {0} temp files.",
        ["Log.UnexpectedError"] = "[{0}] Unexpected error: {1}",
        ["Log.BusyOtherTask"] = "[{0}] Another task is running; please wait or click Cancel.",
        ["Log.CrdlNotFound"] = "[{0}] crdl.exe not found.",
        ["Log.CrdlUnsupported"] = "[{0}] crdl.exe does not support required download flags (--file / --url).",
        ["Log.BackendProbed"] = "[Backend] {0}",
        ["Log.CompatDownloadMode"] = "[Download] Upstream compatibility mode ({0}): text-log parser + .mkv verification active.",
        ["Log.LicenseUnsupportedUpstream"] = "[Verify wvd + license] Skipped: current crdl.exe does not support --check-license (upstream compatibility mode). Offline .wvd inspection remains available.",
        ["Log.LicenseUnsupportedMissing"] = "[Verify wvd + license] Skipped: crdl.exe not found (live license check requires PR #86 crdl.exe).",
        ["Log.SearchHits"] = "[Search] Found {0} series.",
        ["Log.SeasonsLoaded"] = "[Load seasons] Loaded {0} seasons.",
        ["Log.EpisodesLoaded"] = "[Load episodes] Loaded {0} episodes.",
        ["Log.WatchResolved"] = "[Use URL] Resolved watch link to series: {0}",
        ["Log.ResolveWatchFailed"] = "[Use URL] Could not resolve series information for watch URL.",
        ["Log.CloudflareAuthBlocked"] = "[Verify cookie] Direct C# HTTP check was blocked by Cloudflare challenge; saved cookie preserved. Use pr/cli-support crdl.exe or paste a /series/ or /watch/ URL directly.",
        ["Log.CloudflareMetadataBlocked"] = "[{0}] Direct C# HTTP request was blocked by Cloudflare challenge. Use pr/cli-support crdl.exe, or paste a /series/ or /watch/ URL directly to download with upstream crdl.exe.",
        ["Log.CloudflareDirectUrlFallback"] = "[Use URL] Cloudflare blocked direct C# metadata lookup; queued URL directly for upstream crdl.exe download.",
        ["Log.DirectUrlQueuedFallback"] = "[Use URL] Queued direct URL for crdl.exe download (episode list unavailable).",
        ["Log.Cancelled"] = "[{0}] cancelled.",
        ["Log.NeedCookieSearch"] = "A cookie is required to search.",
        ["Log.NeedCookieUrl"] = "A cookie is required before loading seasons from a URL.",
        ["Log.InvalidUrl"] = "Invalid URL: expected /series/<id> or /watch/<id>.",
        ["Log.NeedCookieSeasons"] = "A cookie is required to load seasons.",
        ["Log.NeedCookieEpisodes"] = "A cookie is required to load episodes.",
        ["Log.MissingCookie"] = "Missing cookie.",
        ["Log.NoEpisodesSelected"] = "No episodes selected to download.",
        ["Log.NoSubAbort"] = "Cookie is valid, but this account has no subscription — download aborted.",
        ["Log.QueueStart"] = "» Starting sequential queue: {0} seasons ({1} episodes).",
        ["Log.SubRefusedStop"] = "[Download] Crunchyroll refused playback — account has no subscription. Stopped entire queue.",
        ["Log.WaitBetweenSeasons"] = "» Waiting {0} before switching to {1} ({2}/{3})…",
        ["Log.WaitCancelled"] = "[Download] Cancelled while waiting between seasons.",
        ["Log.Cancelling"] = "Cancelling…",

        // Short error labels
        ["Err.Generic"] = "error",
        ["Err.NoSubscription"] = "no subscription",
        ["Err.TooManyStreams"] = "too many streams",
        ["Err.RateLimit"] = "rate limited",
        ["Err.MissingDrmKey"] = "missing DRM key",
        ["Err.NoPssh"] = "no PSSH",

        // Dialogs
        ["Dialog.NoSubTitle"] = "No subscription",
        ["Dialog.NoSubBody"] = "This account does not have an active subscription for this content.\n\nCrunchyroll refused playback (\"the current subscription does not have access to this content\"). This error will not clear on its own — retrying or switching episodes will not help.\n\nUse an account with an active subscription, then verify the cookie again.",
        ["Dialog.BrowseWvdTitle"] = "Select Widevine device",
        ["Dialog.BrowseWvdFilter"] = "Widevine device (*.wvd)|*.wvd|Key pair (client_id.bin;private_key.pem)|client_id.bin;private_key.pem|All files|*.*",
        ["Dialog.BrowseOutputTitle"] = "Select output folder",
        ["Dialog.CrashTitle"] = "Unexpected error",
        ["Dialog.CrashSavedAt"] = "Details saved to:"
    };

    private static readonly Dictionary<string, string> Vi = new(StringComparer.Ordinal)
    {
        // Header & language switcher
        ["Lang.EnTooltip"] = "Chuyển giao diện sang tiếng Anh",
        ["Lang.ViTooltip"] = "Chuyển giao diện sang tiếng Việt",
        ["Backend.ChipFull"] = "crdl.exe · PR #86",
        ["Backend.ChipMaster"] = "crdl.exe · master",
        ["Backend.ChipLegacy"] = "crdl.exe · 1.6.0",
        ["Backend.ChipMissing"] = "crdl.exe · thiếu",
        ["Backend.ChipUnsupported"] = "crdl.exe · lỗi",
        ["Backend.TipFull"] = "crdl.exe (nhánh PR #86): hỗ trợ đầy đủ CLI (--json-progress, --wvd, --output-dir, --check-license). Bấm để kiểm tra lại.",
        ["Backend.TipMaster"] = "crdl.exe bản gốc (master) ở chế độ tương thích: kiểm tra cookie, tìm kiếm, danh sách và .wvd chạy bằng C#; tải xuống cách ly .wvd và đọc log chữ. Không hỗ trợ --check-license. Bấm để kiểm tra lại.",
        ["Backend.TipLegacy"] = "crdl.exe bản gốc (1.6.0) ở chế độ tương thích: kiểm tra cookie, tìm kiếm, danh sách và .wvd chạy bằng C#; tải xuống cách ly .wvd, di chuyển tệp .mkv và đọc log chữ. Không hỗ trợ --check-license. Bấm để kiểm tra lại.",
        ["Backend.TipMissing"] = "Chưa tìm thấy crdl.exe — kiểm tra cookie, tìm kiếm, danh sách tập và .wvd ngoại tuyến vẫn chạy bình thường. Đặt crdl.exe cạnh CrdlGui.exe để tải xuống rồi bấm để quét lại.",
        ["Backend.TipUnsupported"] = "Không thể xác minh crdl.exe ({0}). Kiểm tra cookie, tìm kiếm, danh sách và .wvd ngoại tuyến vẫn hoạt động. Bấm để kiểm tra lại.",

        // Setup expander
        ["Setup.Header"] = "KẾT NỐI & THIẾT BỊ",
        ["Setup.Summary"] = "{0} · {1} · chờ {2}p",
        ["Setup.CookieLabel"] = "Cookie etp_rt",
        ["Setup.CookieEmpty"] = "Chưa nhập",
        ["Setup.CookieChars"] = "{0} ký tự",
        ["Setup.Verify"] = "Kiểm tra",
        ["Setup.CookieHintDefault"] = "Dán giá trị cookie etp_rt (F12 → Application → Cookies).",
        ["Setup.CookieHintLoaded"] = "Đã nạp cookie đã lưu. Bấm Kiểm tra để xác nhận còn sống.",
        ["Setup.CookieHintPremium"] = "Cookie dùng được cho nội dung Premium.",
        ["Setup.CookieHintNoPremium"] = "Cookie sống nhưng tài khoản không có quyền Premium — phát nội dung sẽ bị từ chối.",
        ["Setup.CookieHintInvalid"] = "Lấy lại cookie mới: F12 → Application → Cookies → etp_rt.",
        ["Setup.CookieHintCloudflare"] = "Cloudflare đã chặn request HTTP C# trực tiếp (cookie đã lưu vẫn được giữ). Hãy dùng crdl.exe nhánh pr/cli-support, hoặc dán trực tiếp URL /series/ hoặc /watch/ ở dưới để tải thẳng.",
        ["Setup.PremiumWarning"] = "Cookie hợp lệ nhưng tài khoản KHÔNG có Premium. Tìm kiếm và danh sách tập vẫn chạy, nhưng tải xuống sẽ bị từ chối với lỗi \"does not have access to this content\".",

        ["Setup.WvdLabel"] = "Thiết bị Widevine (.wvd)",
        ["Setup.BrowseWvdTooltip"] = "Chọn tệp .wvd",
        ["Setup.TestLicenseBtn"] = "Kiểm tra license thật (1 request tới Widevine)",
        ["Setup.TestLicenseTooltip"] = "Gửi 1 challenge tới license server công khai. Không nên bấm nhiều lần.",
        ["Setup.TestLicenseTooltipUnsupported"] = "Không khả dụng ở chế độ tương thích bản gốc — cần crdl.exe nhánh pr/cli-support (PR #86) hỗ trợ --check-license. Kiểm tra .wvd ngoại tuyến ở trên vẫn hoạt động.",
        ["Setup.TestLicenseTooltipMissing"] = "Chưa tìm thấy crdl.exe — kiểm tra license thật cần crdl.exe nhánh pr/cli-support (PR #86). Kiểm tra .wvd ngoại tuyến ở trên vẫn hoạt động.",
        ["Setup.TestLicenseUnsupportedNote"] = "Cần crdl.exe bản PR #86 (--check-license); kiểm tra ngoại tuyến ở trên vẫn hoạt động.",

        ["Setup.OutputDirLabel"] = "Thư mục lưu",
        ["Setup.BrowseOutputTooltip"] = "Chọn thư mục lưu",
        ["Setup.VideoLabel"] = "Video",
        ["Setup.AudioLabel"] = "Audio",
        ["Setup.DelayLabel"] = "Chờ giữa tập (phút)",
        ["Setup.DelayWarning"] = "Đặt 0 phút sẽ dễ bị Crunchyroll chặn (rate limit). Khuyến nghị 2–3 phút.",

        // Check statuses
        ["Status.NotChecked"] = "Chưa kiểm tra",
        ["Status.Checking"] = "Đang kiểm tra…",
        ["Cookie.StatusEmpty"] = "Chưa nhập cookie",
        ["Cookie.StatusValidPremium"] = "✓ Hợp lệ · Premium · {0}",
        ["Cookie.StatusValidNoPremium"] = "✓ Hợp lệ · KHÔNG có Premium · {0}",
        ["Cookie.StatusCloudflare"] = "⚠ Bị Cloudflare chặn (C#)",
        ["Cookie.InvalidFallback"] = "không hợp lệ",
        ["Device.StatusMissing"] = "Chưa chọn tệp .wvd hợp lệ",
        ["Device.StatusCheckingLicense"] = "Đang kiểm tra + license…",
        ["Device.InvalidFallback"] = "tệp không hợp lệ",
        ["Device.LicenseOk"] = "license OK ({0} khóa nội dung)",
        ["Device.LicenseFail"] = "license LỖI: {0}",

        // Search panel
        ["Search.PanelHeader"] = "TÌM SERIES",
        ["Search.Button"] = "Tìm",
        ["Search.UrlLabel"] = "Hoặc dán URL series / watch",
        ["Search.UseUrlButton"] = "Dùng",
        ["Search.LoadSeasonsButton"] = "Tải danh sách season",

        // Episodes panel
        ["Episodes.PanelHeader"] = "SEASON & TẬP PHIM",
        ["Episodes.NoSeries"] = "Chưa chọn series",
        ["Episodes.SelectSeasonHint"] = "Chọn season để xem tập",
        ["Episodes.SeasonSummarySelected"] = "{0} · {1}/{2} tập đã chọn",
        ["Episodes.SeasonSummaryCount"] = "{0} · {1} tập",
        ["Episodes.SeasonLabel"] = "Season",
        ["Episodes.BtnAll"] = "Tất cả",
        ["Episodes.BtnAllTip"] = "Chọn tất cả tập trong season đang mở",
        ["Episodes.BtnMissing"] = "Chưa tải",
        ["Episodes.BtnMissingTip"] = "Chỉ chọn các tập chưa có tệp trên đĩa",
        ["Episodes.BtnNone"] = "Bỏ chọn",
        ["Episodes.BtnNoneTip"] = "Bỏ chọn tất cả tập trong season đang mở",
        ["Episodes.BtnRefresh"] = "Tải lại",
        ["Episodes.BtnRefreshTip"] = "Tải lại danh sách tập từ Crunchyroll",
        ["Episodes.BtnClearQueue"] = "Xoá hàng đợi",
        ["Episodes.BtnClearQueueTip"] = "Bỏ chọn tất cả tập đã ghi nhớ ở mọi season",
        ["Episodes.ColSelectAllTip"] = "Chọn / bỏ chọn tất cả tập trong season này",
        ["Episodes.ColState"] = "TT",
        ["Episodes.ColCode"] = "MÃ",
        ["Episodes.ColTitle"] = "TÊN TẬP",
        ["Episodes.ColStatus"] = "TRẠNG THÁI",
        ["Episodes.OnDisk"] = "đã có trên đĩa",
        ["Episodes.SkippedNoSub"] = "bỏ qua — chưa có đăng ký",
        ["Episodes.DirectUrlQueued"] = "sẵn sàng — URL trực tiếp",
        ["Episodes.DirectSeriesLabel"] = "URL series trực tiếp ({0})",
        ["Episodes.DirectWatchLabel"] = "URL tập phim trực tiếp ({0})",
        ["Episodes.DirectUrlSummary"] = "URL trực tiếp · đã chọn {0}/{1}",

        // Track tabs
        ["Tabs.Audio"] = "Audio",
        ["Tabs.Subtitles"] = "Phụ đề",
        ["Tabs.Captions"] = "CC",
        ["Tabs.DubWarning"] = "Nhiều dub sẽ mở nhiều phiên phát đồng thời; từ 3 dub trở lên dễ bị TOO_MANY_ACTIVE_STREAMS.",

        // Output & run dock
        ["Output.PanelHeader"] = "TIẾN TRÌNH & NHẬT KÝ",
        ["Output.Download"] = "Tải xuống",
        ["Output.DownloadCount"] = "Tải xuống ({0})",
        ["Output.DownloadMultiSeason"] = "Tải xuống ({0} · {1}S)",
        ["Output.Cancel"] = "Huỷ",
        ["Output.CleanTemp"] = "Dọn tệp tạm",
        ["Output.ProgressLabel"] = "Tiến độ",

        // Queue summary
        ["Queue.Empty"] = "Chưa chọn tập nào — tick tập ở bảng trên hoặc bấm Tất cả / Chưa tải",
        ["Queue.CurrentSeason"] = "Season hiện tại",
        ["Queue.DirectUrl"] = "URL trực tiếp",
        ["Queue.SingleSeason"] = "Đã chọn: {0} ({1}{2} tập)",
        ["Queue.MultiSeason"] = "Hàng đợi tuần tự: {0}  ·  Tổng {1} tập",

        // Command names
        ["Cmd.TestCookie"] = "Kiểm tra cookie",
        ["Cmd.TestDevice"] = "Kiểm tra wvd",
        ["Cmd.TestDeviceLicense"] = "Kiểm tra wvd + license",
        ["Cmd.Search"] = "Tìm kiếm",
        ["Cmd.SearchQuery"] = "Tìm \"{0}\"",
        ["Cmd.LoadSeasons"] = "Tải danh sách season",
        ["Cmd.LoadEpisodes"] = "Tải danh sách tập",
        ["Cmd.LoadEpisodesSeason"] = "Tải danh sách tập · {0}",
        ["Cmd.RefreshEpisodes"] = "Tải lại danh sách tập",
        ["Cmd.Download"] = "Tải xuống",
        ["Cmd.UseUrl"] = "Dùng URL",
        ["Cmd.RefreshCapabilities"] = "Kiểm tra crdl.exe",

        // Status bar lines
        ["Status.Ready"] = "Sẵn sàng",
        ["Status.Running"] = "{0}…",
        ["Status.Done"] = "{0}: xong",
        ["Status.Error"] = "{0}: lỗi",
        ["Status.ErrorExit"] = "{0}: lỗi (exit {1})",
        ["Status.Cancelled"] = "{0}: đã huỷ",
        ["Status.SeasonStart"] = "{0}Bắt đầu {1} tập",
        ["Status.DownloadingEp"] = "{0}Đang tải {1}",
        ["Status.DownloadingEpDetail"] = "Đang tải {0} · {1}",
        ["Status.EpisodeFallback"] = "tập {0}",
        ["Status.RateLimited"] = "{0}Bị rate limit — thử lại sau {1}m{2}s",
        ["Status.StoppedNoSub"] = "Dừng: tài khoản chưa có đăng ký",
        ["Status.BatchCancelled"] = "Đã huỷ ({0}/{1} tập)",
        ["Status.BatchDoneMultiFail"] = "Hoàn tất {0} season với {1} tập lỗi ({2}/{3})",
        ["Status.BatchDoneMultiOk"] = "Hoàn tất {0}/{1} tập ({2} season)",
        ["Status.BatchDoneSingleFail"] = "Hoàn tất với {0} tập lỗi trên {1}",
        ["Status.BatchDoneSingleOk"] = "Hoàn tất {0}/{1} tập",
        ["Status.WaitingNextSeason"] = "[{0} · {1}/{2}] Chờ {3}m{4:00}s trước khi tải tiếp…",
        ["Status.LicenseUnsupportedUpstream"] = "Kiểm tra license thật cần crdl.exe bản PR #86 (--check-license)",
        ["Status.LicenseUnsupportedMissing"] = "Đã bỏ qua kiểm tra license: thiếu crdl.exe",
        ["Status.CloudflareBlocked"] = "Bị Cloudflare chặn (HTTP C#) — dùng crdl.exe PR #86 hoặc dán URL trực tiếp",
        ["Status.DirectUrlReady"] = "Đã thêm URL trực tiếp — bấm Tải xuống để chạy bằng crdl.exe",

        // Console log lines
        ["Log.CleanTemp"] = "Đã xoá {0} tệp tạm.",
        ["Log.UnexpectedError"] = "[{0}] Lỗi không mong đợi: {1}",
        ["Log.BusyOtherTask"] = "[{0}] Đang có tác vụ khác chạy, vui lòng đợi hoặc bấm Huỷ.",
        ["Log.CrdlNotFound"] = "[{0}] Không tìm thấy crdl.exe.",
        ["Log.CrdlUnsupported"] = "[{0}] crdl.exe không hỗ trợ các cờ tải xuống bắt buộc (--file / --url).",
        ["Log.BackendProbed"] = "[Backend] {0}",
        ["Log.CompatDownloadMode"] = "[Tải xuống] Chế độ tương thích bản gốc ({0}): dùng bộ phân tích log chữ và xác minh tệp .mkv.",
        ["Log.LicenseUnsupportedUpstream"] = "[Kiểm tra wvd + license] Đã bỏ qua: crdl.exe hiện tại không hỗ trợ --check-license (chế độ tương thích bản gốc). Kiểm tra .wvd ngoại tuyến vẫn dùng bình thường.",
        ["Log.LicenseUnsupportedMissing"] = "[Kiểm tra wvd + license] Đã bỏ qua: không tìm thấy crdl.exe (kiểm tra license thật cần crdl.exe bản PR #86).",
        ["Log.SearchHits"] = "[Tìm kiếm] Tìm thấy {0} series.",
        ["Log.SeasonsLoaded"] = "[Tải danh sách season] Đã tải {0} season.",
        ["Log.EpisodesLoaded"] = "[Tải danh sách tập] Đã tải {0} tập.",
        ["Log.WatchResolved"] = "[Dùng URL] Đã ánh xạ link tập phim sang series: {0}",
        ["Log.ResolveWatchFailed"] = "[Dùng URL] Không tìm thấy thông tin series cho URL tập phim này.",
        ["Log.CloudflareAuthBlocked"] = "[Kiểm tra cookie] Request HTTP C# bị Cloudflare challenge chặn; cookie đã lưu vẫn được giữ nguyên. Hãy dùng crdl.exe bản pr/cli-support hoặc dán trực tiếp URL /series/ hay /watch/.",
        ["Log.CloudflareMetadataBlocked"] = "[{0}] Request HTTP C# bị Cloudflare challenge chặn. Hãy dùng crdl.exe bản pr/cli-support, hoặc dán trực tiếp URL /series/ hay /watch/ để tải bằng crdl.exe bản gốc.",
        ["Log.CloudflareDirectUrlFallback"] = "[Dùng URL] Cloudflare chặn lấy thông tin bằng C#; đã thêm thẳng URL vào hàng đợi để tải bằng crdl.exe bản gốc.",
        ["Log.DirectUrlQueuedFallback"] = "[Dùng URL] Đã thêm thẳng URL vào hàng đợi tải bằng crdl.exe (chưa lấy được danh sách tập).",
        ["Log.Cancelled"] = "[{0}] đã huỷ.",
        ["Log.NeedCookieSearch"] = "Cần cookie để tìm kiếm.",
        ["Log.NeedCookieUrl"] = "Cần cookie trước khi tải danh sách season từ URL.",
        ["Log.InvalidUrl"] = "URL không hợp lệ: cần /series/<id> hoặc /watch/<id>.",
        ["Log.NeedCookieSeasons"] = "Cần cookie để tải danh sách season.",
        ["Log.NeedCookieEpisodes"] = "Cần cookie để tải danh sách tập.",
        ["Log.MissingCookie"] = "Thiếu cookie.",
        ["Log.NoEpisodesSelected"] = "Chưa chọn tập nào để tải.",
        ["Log.NoSubAbort"] = "Cookie hợp lệ nhưng tài khoản không có đăng ký — không bắt đầu tải.",
        ["Log.QueueStart"] = "» Bắt đầu hàng đợi tuần tự: {0} season ({1} tập).",
        ["Log.SubRefusedStop"] = "[Tải xuống] Crunchyroll từ chối quyền phát — tài khoản chưa có đăng ký. Đã dừng toàn bộ hàng đợi.",
        ["Log.WaitBetweenSeasons"] = "» Chờ {0} trước khi chuyển sang {1} ({2}/{3})…",
        ["Log.WaitCancelled"] = "[Tải xuống] Đã huỷ trong lúc chờ chuyển season.",
        ["Log.Cancelling"] = "Đang huỷ…",

        // Short error labels
        ["Err.Generic"] = "lỗi",
        ["Err.NoSubscription"] = "chưa có đăng ký",
        ["Err.TooManyStreams"] = "quá nhiều stream",
        ["Err.RateLimit"] = "bị rate limit",
        ["Err.MissingDrmKey"] = "thiếu key DRM",
        ["Err.NoPssh"] = "không có PSSH",

        // Dialogs
        ["Dialog.NoSubTitle"] = "Chưa có đăng ký",
        ["Dialog.NoSubBody"] = "Tài khoản chưa có đăng ký nội dung này.\n\nCrunchyroll từ chối cấp quyền phát (\"the current subscription does not have access to this content\"). Lỗi này không tự hết — tải lại hay đổi tập cũng vô ích.\n\nCần một tài khoản có gói đăng ký còn hiệu lực, rồi kiểm tra lại cookie.",
        ["Dialog.BrowseWvdTitle"] = "Chọn thiết bị Widevine",
        ["Dialog.BrowseWvdFilter"] = "Thiết bị Widevine (*.wvd)|*.wvd|Cặp khóa (client_id.bin;private_key.pem)|client_id.bin;private_key.pem|Tất cả tệp|*.*",
        ["Dialog.BrowseOutputTitle"] = "Chọn thư mục lưu",
        ["Dialog.CrashTitle"] = "Lỗi không mong đợi",
        ["Dialog.CrashSavedAt"] = "Chi tiết đã lưu tại:"
    };
}
