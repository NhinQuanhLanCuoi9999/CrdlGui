using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using CrdlGui.Models;
using CrdlGui.Services;

namespace CrdlGui.ViewModels;

/// <summary>
/// Drives the whole window: native C# verification/search/listing, capability
/// probing for crdl.exe, and capability-aware download orchestration.
/// </summary>
public sealed partial class MainViewModel : ObservableObject
{
    [GeneratedRegex(@"(?i)(Bearer\s+)[A-Za-z0-9\-_.~+/]+=*")]
    private static partial Regex BearerTokenRegex();

    [GeneratedRegex(@"(?i)(etp_rt=)[^\s;&""']+")]
    private static partial Regex EtpRtCookieParamRegex();

    private sealed class SeasonCacheEntry
    {
        public List<EpisodeRow> Rows { get; } = new();
        public Dictionary<string, EpisodeEntry> Episodes { get; } = new();
    }

    private readonly Dispatcher? _dispatcher;
    private readonly CrunchyrollClient _crClient;
    private readonly bool _ownsCrClient;
    private readonly bool _probeOnStartup;
    private readonly object _logLock = new();
    private readonly object _runLock = new();
    private readonly StringBuilder _log = new();
    private readonly Dictionary<string, SeasonCacheEntry> _seasonCache = new();
    private CrdlCapabilities _capabilities = CrdlCapabilities.Missing();
    private int _logFlushPending;
    private volatile bool _isShuttingDown;
    private bool _suppressSeasonAutoLoad;
    private bool _bulkUpdatingSelection;
    private bool _cookieBlockedByChallenge;
    private bool _lastEpisodesBlockedByChallenge;
    private CrdlRunner? _activeRunner;
    private CancellationTokenSource? _runCts;
    private CancellationTokenSource? _batchCts;
    private AppSettings _settings = AppSettings.Load();

    private Func<string>? _cookieStatusProvider;
    private Func<string>? _cookieHintProvider;
    private Func<string>? _deviceStatusProvider;
    private Func<string>? _deviceDetailProvider;
    private Func<string>? _statusLineProvider;

    public MainViewModel() : this(crClient: null, initialCapabilities: null, probeOnStartup: true)
    {
    }

    public MainViewModel(CrunchyrollClient? crClient, CrdlCapabilities? initialCapabilities = null)
        : this(crClient, initialCapabilities, probeOnStartup: initialCapabilities is null)
    {
    }

    private MainViewModel(CrunchyrollClient? crClient, CrdlCapabilities? initialCapabilities, bool probeOnStartup)
    {
        _dispatcher = Application.Current?.Dispatcher;
        _crClient = crClient ?? new CrunchyrollClient();
        _ownsCrClient = crClient is null;
        _probeOnStartup = probeOnStartup;

        // Apply persisted language before initializing any localized UI strings.
        Loc.Instance.CurrentLanguage = _settings.Language;
        Loc.Instance.LanguageChanged += OnLanguageChanged;

        if (initialCapabilities is not null)
        {
            _capabilities = initialCapabilities;
            CrdlPath = initialCapabilities.Exists
                ? (initialCapabilities.ExecutablePath ?? CrdlLocator.FindCrdl() ?? "crdl.exe")
                : "";
            FfmpegPath = CrdlLocator.FindFfmpeg(string.IsNullOrEmpty(CrdlPath) ? null : CrdlPath) ?? "";
        }
        else
        {
            CrdlPath = CrdlLocator.FindCrdl() ?? "";
            FfmpegPath = CrdlLocator.FindFfmpeg(CrdlPath) ?? "";
            _capabilities = probeOnStartup && !string.IsNullOrEmpty(CrdlPath)
                ? CrdlCapabilities.Probe(CrdlPath)
                : CrdlCapabilities.Missing(string.IsNullOrEmpty(CrdlPath) ? null : CrdlPath);
        }

        WvdPath = _settings.WvdPath ?? CrdlLocator.FindDefaultWvd() ?? "";
        OutputDirectory = _settings.OutputDirectory ?? DefaultOutputDirectory();
        SelectedVideoQuality = _settings.VideoQuality;
        SelectedAudioQuality = _settings.AudioQuality;
        DelayMinutes = _settings.DelayMinutes;

        var savedCookie = SecureStore.LoadCookie();
        if (!string.IsNullOrEmpty(savedCookie))
        {
            CookieInput = savedCookie;
            SetLocalizedCookieHint(() => Loc.Instance["Setup.CookieHintLoaded"]);
        }
        else
        {
            SetLocalizedCookieHint(() => Loc.Instance["Setup.CookieHintDefault"]);
        }

        CookieCheckState = CheckState.Unchecked;
        SetLocalizedCookieStatus(() => Loc.Instance["Status.NotChecked"]);
        DeviceCheckState = CheckState.Unchecked;
        SetLocalizedDeviceStatus(() => Loc.Instance["Status.NotChecked"]);
        SetLocalizedStatusLine(() => Loc.Instance["Status.Ready"]);

        SetLanguageCommand = new RelayCommand(p => SetLanguage(p as string));
        RefreshCapabilitiesCommand = new RelayCommand(() => RunCommand(RefreshCapabilitiesAsync, () => Loc.Instance["Cmd.RefreshCapabilities"]), () => !IsBusy);
        TestCookieCommand = new RelayCommand(() => RunCommand(TestCookieAsync, () => Loc.Instance["Cmd.TestCookie"]), () => !IsBusy);
        TestDeviceCommand = new RelayCommand(() => RunCommand(() => TestDeviceAsync(withLicense: false), () => Loc.Instance["Cmd.TestDevice"]), () => !IsBusy);
        TestDeviceLicenseCommand = new RelayCommand(() => RunCommand(() => TestDeviceAsync(withLicense: true), () => Loc.Instance["Cmd.TestDeviceLicense"]), () => !IsBusy && SupportsLiveLicenseCheck);
        SearchCommand = new RelayCommand(() => RunCommand(SearchAsync, () => Loc.Instance["Cmd.Search"]),
            () => !IsBusy && SearchQuery.Trim().Length > 0 && CookieInput.Trim().Length > 0);
        LoadSeriesCommand = new RelayCommand(() => RunCommand(() => LoadSeasonsAsync(), () => Loc.Instance["Cmd.LoadSeasons"]),
            () => !IsBusy && SelectedSearchHit is not null && CookieInput.Trim().Length > 0);
        DownloadCommand = new RelayCommand(() => RunCommand(DownloadAsync, () => Loc.Instance["Cmd.Download"]), CanDownload);
        CancelCommand = new RelayCommand(Cancel, () => IsBusy);
        CleanTempCommand = new RelayCommand(() => { var n = TempCleaner.Clean(); AppendLog(Loc.Instance.Format("Log.CleanTemp", n)); }, () => !IsBusy);
        UseUrlCommand = new RelayCommand(() => RunCommand(UseTypedUrlAsync, () => Loc.Instance["Cmd.UseUrl"]), () => !IsBusy && !string.IsNullOrWhiteSpace(ManualUrl));
        SelectAllSeasonCommand = new RelayCommand(() => SetSeasonSelection(_ => true), () => !IsBusy && EpisodeRows.Count > 0);
        SelectMissingSeasonCommand = new RelayCommand(SelectMissingInCurrentSeason, () => !IsBusy && EpisodeRows.Count > 0);
        ClearSeasonSelectionCommand = new RelayCommand(() => SetSeasonSelection(_ => false), () => !IsBusy && EpisodeRows.Any(r => r.IsSelected));
        ClearAllQueueCommand = new RelayCommand(ClearAllSelections, () => !IsBusy && TotalSelectedEpisodes > 0);
        RefreshSeasonCommand = new RelayCommand(() => RunCommand(() => LoadEpisodesAsync(forceReload: true), () => Loc.Instance["Cmd.RefreshEpisodes"]),
            () => !IsBusy && SelectedSeason is not null && CookieInput.Trim().Length > 0);
    }

    // ------------------------------------------------------------- localization

    public Loc Loc => Loc.Instance;

    public bool IsEnglish
    {
        get => Loc.Instance.IsEnglish;
        set { if (value) SetLanguage("en"); }
    }

    public bool IsVietnamese
    {
        get => Loc.Instance.IsVietnamese;
        set { if (value) SetLanguage("vi"); }
    }

    public void SetLanguage(string? language)
    {
        var normalized = Loc.Normalize(language);
        Loc.Instance.CurrentLanguage = normalized;
        if (!string.Equals(_settings.Language, normalized, StringComparison.Ordinal))
        {
            _settings.Language = normalized;
            _settings.Save();
        }
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (_isShuttingDown) return;
        var dispatcher = _dispatcher ?? Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            PostToUi(RefreshLocalizedProperties);
            return;
        }
        RefreshLocalizedProperties();
    }

    private void RefreshLocalizedProperties()
    {
        OnPropertyChanged(nameof(IsEnglish));
        OnPropertyChanged(nameof(IsVietnamese));
        OnPropertyChanged(nameof(ToolchainSummary));
        OnPropertyChanged(nameof(CrdlBadgeText));
        OnPropertyChanged(nameof(CrdlBadgeTooltip));
        OnPropertyChanged(nameof(TestLicenseTooltip));
        OnPropertyChanged(nameof(LicenseUnsupportedNote));
        OnPropertyChanged(nameof(SetupSummary));
        OnPropertyChanged(nameof(CookieLengthHint));
        OnPropertyChanged(nameof(PremiumWarning));
        OnPropertyChanged(nameof(DelayWarning));
        OnPropertyChanged(nameof(SeriesTitle));
        OnPropertyChanged(nameof(SeasonSummary));
        OnPropertyChanged(nameof(DownloadButtonText));
        OnPropertyChanged(nameof(QueueSummary));
        OnPropertyChanged(nameof(AudioTabHeader));
        OnPropertyChanged(nameof(SubtitleTabHeader));
        OnPropertyChanged(nameof(CaptionTabHeader));
        OnPropertyChanged(nameof(DubWarning));

        if (_cookieStatusProvider is not null)
        {
            if (Set(ref _cookieStatus, _cookieStatusProvider(), nameof(CookieStatus)))
                OnPropertyChanged(nameof(CookieStatusBrush));
        }
        if (_cookieHintProvider is not null)
            Set(ref _cookieHint, _cookieHintProvider(), nameof(CookieHint));
        if (_deviceStatusProvider is not null)
        {
            if (Set(ref _deviceStatus, _deviceStatusProvider(), nameof(DeviceStatus)))
                OnPropertyChanged(nameof(DeviceStatusBrush));
        }
        if (_deviceDetailProvider is not null)
            Set(ref _deviceDetail, _deviceDetailProvider(), nameof(DeviceDetail));
        if (_statusLineProvider is not null)
            Set(ref _statusLine, _statusLineProvider(), nameof(StatusLine));

        var onDiskText = Loc.Instance["Episodes.OnDisk"];
        var seen = new HashSet<EpisodeRow>(ReferenceEqualityComparer.Instance);
        foreach (var entry in _seasonCache.Values)
        {
            foreach (var row in entry.Rows)
            {
                if (seen.Add(row))
                    RefreshLocalizedRow(row, onDiskText);
            }
        }
        foreach (var row in EpisodeRows)
        {
            if (seen.Add(row))
                RefreshLocalizedRow(row, onDiskText);
        }
    }

    private static void RefreshLocalizedRow(EpisodeRow row, string onDiskText)
    {
        if (row.State == EpisodeState.Pending)
        {
            if (row.DetailKey is { Length: > 0 } dk)
                row.Detail = Loc.Instance[dk];
            else if (row.IsOnDisk)
                row.Detail = onDiskText;
        }
        else if (row.State == EpisodeState.Failed && row.ErrorKey is { Length: > 0 } ek)
        {
            row.Error = Loc.Instance[ek];
        }
    }

    private void SetLocalizedCookieStatus(Func<string> provider)
    {
        _cookieStatusProvider = provider;
        if (Set(ref _cookieStatus, provider(), nameof(CookieStatus)))
            OnPropertyChanged(nameof(CookieStatusBrush));
    }

    private void SetLocalizedCookieHint(Func<string> provider)
    {
        _cookieHintProvider = provider;
        Set(ref _cookieHint, provider(), nameof(CookieHint));
    }

    private void SetLocalizedDeviceStatus(Func<string> provider)
    {
        _deviceStatusProvider = provider;
        if (Set(ref _deviceStatus, provider(), nameof(DeviceStatus)))
            OnPropertyChanged(nameof(DeviceStatusBrush));
    }

    private void SetLocalizedDeviceDetail(Func<string> provider)
    {
        _deviceDetailProvider = provider;
        Set(ref _deviceDetail, provider(), nameof(DeviceDetail));
    }

    private void SetLocalizedStatusLine(Func<string> provider)
    {
        _statusLineProvider = provider;
        Set(ref _statusLine, provider(), nameof(StatusLine));
    }

    // ---------------------------------------------------------------- binaries

    public string CrdlPath { get; private set; }
    public string FfmpegPath { get; private set; }
    public CrdlCapabilities Capabilities => _capabilities;

    public bool HasCrdl => !string.IsNullOrEmpty(CrdlPath);
    public bool HasFfmpeg => !string.IsNullOrEmpty(FfmpegPath);

    public string ToolchainSummary =>
        (HasCrdl ? $"✓ {CrdlBadgeText}" : $"✗ {CrdlBadgeText}") + "   " +
        (HasFfmpeg ? "✓ ffmpeg 9.x" : "✗ ffmpeg");

    public bool ToolchainReady => HasCrdl && _capabilities.CanDownload;

    public bool SupportsLiveLicenseCheck => HasCrdl && _capabilities.HasCheck && _capabilities.HasCheckLicense;
    private bool PreferCliAuth => HasCrdl && _capabilities.HasCheckAuth && _capabilities.HasJsonProgress;
    private bool PreferCliSearch => HasCrdl && _capabilities.HasSearch && _capabilities.HasJsonProgress;
    private bool PreferCliList => HasCrdl && _capabilities.HasList && _capabilities.HasJsonProgress;

    public string CrdlStatusBrush => _capabilities.Flavor switch
    {
        CrdlBinaryFlavor.FullCli => "#52C97E",
        CrdlBinaryFlavor.UpstreamMaster or CrdlBinaryFlavor.Upstream160 => "#E5B24C",
        _ => "#F06A6A"
    };

    public string CrdlBadgeText => _capabilities.Flavor switch
    {
        CrdlBinaryFlavor.FullCli => Loc.Instance["Backend.ChipFull"],
        CrdlBinaryFlavor.UpstreamMaster => Loc.Instance["Backend.ChipMaster"],
        CrdlBinaryFlavor.Upstream160 => Loc.Instance["Backend.ChipLegacy"],
        CrdlBinaryFlavor.Missing => Loc.Instance["Backend.ChipMissing"],
        _ => Loc.Instance["Backend.ChipUnsupported"]
    };

    public string CrdlBadgeTooltip => _capabilities.Flavor switch
    {
        CrdlBinaryFlavor.FullCli => Loc.Instance["Backend.TipFull"],
        CrdlBinaryFlavor.UpstreamMaster => Loc.Instance["Backend.TipMaster"],
        CrdlBinaryFlavor.Upstream160 => Loc.Instance["Backend.TipLegacy"],
        CrdlBinaryFlavor.Missing => Loc.Instance["Backend.TipMissing"],
        _ => Loc.Instance.Format("Backend.TipUnsupported", _capabilities.ProbeError ?? Loc.Instance["Err.Generic"])
    };

    public string TestLicenseTooltip => SupportsLiveLicenseCheck
        ? Loc.Instance["Setup.TestLicenseTooltip"]
        : Loc.Instance[HasCrdl ? "Setup.TestLicenseTooltipUnsupported" : "Setup.TestLicenseTooltipMissing"];

    public string LicenseUnsupportedNote => Loc.Instance["Setup.TestLicenseUnsupportedNote"];
    public Visibility LicenseUnsupportedNoteVisible =>
        SupportsLiveLicenseCheck ? Visibility.Collapsed : Visibility.Visible;

    internal void ApplyCapabilities(CrdlCapabilities capabilities, string? crdlPath = null, string? ffmpegPath = null)
    {
        if (crdlPath is not null) CrdlPath = crdlPath;
        if (ffmpegPath is not null) FfmpegPath = ffmpegPath;
        _capabilities = capabilities ?? CrdlCapabilities.Missing();

        OnPropertyChanged(nameof(CrdlPath));
        OnPropertyChanged(nameof(FfmpegPath));
        OnPropertyChanged(nameof(Capabilities));
        OnPropertyChanged(nameof(HasCrdl));
        OnPropertyChanged(nameof(HasFfmpeg));
        OnPropertyChanged(nameof(ToolchainSummary));
        OnPropertyChanged(nameof(ToolchainReady));
        OnPropertyChanged(nameof(SupportsLiveLicenseCheck));
        OnPropertyChanged(nameof(CrdlStatusBrush));
        OnPropertyChanged(nameof(CrdlBadgeText));
        OnPropertyChanged(nameof(CrdlBadgeTooltip));
        OnPropertyChanged(nameof(TestLicenseTooltip));
        OnPropertyChanged(nameof(LicenseUnsupportedNoteVisible));
        RaiseAllCanExecute();
    }

    private bool _isSetupExpanded = true;
    public bool IsSetupExpanded { get => _isSetupExpanded; set => Set(ref _isSetupExpanded, value); }

    public string SetupSummary => Loc.Instance.Format("Setup.Summary", SelectedVideoQuality, SelectedAudioQuality, DelayMinutes);

    // ------------------------------------------------------------------- setup

    private string _cookieInput = "";
    public string CookieInput
    {
        get => _cookieInput;
        set
        {
            if (!Set(ref _cookieInput, value)) return;
            OnPropertyChanged(nameof(CookieLengthHint));
            // Search/list/download all need a cookie, so their availability has
            // to be re-evaluated as soon as one is typed or cleared. The setter is
            // reachable from the constructor, before the commands exist, so a null
            // check is required rather than an ordering assumption.
            if (SearchCommand is not null) RaiseAllCanExecute();
        }
    }

    public string CookieLengthHint =>
        string.IsNullOrWhiteSpace(_cookieInput)
            ? Loc.Instance["Setup.CookieEmpty"]
            : Loc.Instance.Format("Setup.CookieChars", _cookieInput.Trim().Length);

    private string _cookieHint = "";
    public string CookieHint
    {
        get => _cookieHint;
        set
        {
            _cookieHintProvider = null;
            Set(ref _cookieHint, value);
        }
    }

    private CheckState _cookieCheckState = CheckState.Unchecked;
    public CheckState CookieCheckState
    {
        get => _cookieCheckState;
        set
        {
            if (Set(ref _cookieCheckState, value))
                OnPropertyChanged(nameof(CookieStatusBrush));
        }
    }

    private string _cookieStatus = "";
    public string CookieStatus
    {
        get => _cookieStatus;
        set
        {
            _cookieStatusProvider = null;
            if (Set(ref _cookieStatus, value))
                OnPropertyChanged(nameof(CookieStatusBrush));
        }
    }

    private bool _cookieOk;
    public bool CookieOk
    {
        get => _cookieOk;
        set
        {
            if (!Set(ref _cookieOk, value)) return;
            OnPropertyChanged(nameof(PremiumWarningVisible));
            OnPropertyChanged(nameof(CookieStatusBrush));
        }
    }

    private bool _cookiePremium;
    public bool CookiePremium
    {
        get => _cookiePremium;
        set
        {
            if (!Set(ref _cookiePremium, value)) return;
            OnPropertyChanged(nameof(PremiumWarningVisible));
            OnPropertyChanged(nameof(CookieStatusBrush));
        }
    }

    public string CookieStatusBrush => _cookieCheckState switch
    {
        CheckState.Checking => "#4DB8FF",
        CheckState.Unchecked => "#9898A3",
        _ => _cookieBlockedByChallenge
            ? "#E5B24C"
            : (_cookieOk ? (_cookiePremium ? "#52C97E" : "#E5B24C") : "#F06A6A")
    };

    /// <summary>
    /// Shown when the cookie is valid but the account has no premium benefit.
    /// Crunchyroll serves catalogue metadata to such accounts, so list/search
    /// succeed and only playback fails — worth warning about before a long run.
    /// </summary>
    public Visibility PremiumWarningVisible =>
        _cookieOk && !_cookiePremium ? Visibility.Visible : Visibility.Collapsed;

    public string PremiumWarning => Loc.Instance["Setup.PremiumWarning"];

    private string _wvdPath = "";
    public string WvdPath { get => _wvdPath; set => Set(ref _wvdPath, value); }

    private CheckState _deviceCheckState = CheckState.Unchecked;
    public CheckState DeviceCheckState
    {
        get => _deviceCheckState;
        set
        {
            if (Set(ref _deviceCheckState, value))
                OnPropertyChanged(nameof(DeviceStatusBrush));
        }
    }

    private string _deviceStatus = "";
    public string DeviceStatus
    {
        get => _deviceStatus;
        set
        {
            _deviceStatusProvider = null;
            if (Set(ref _deviceStatus, value))
                OnPropertyChanged(nameof(DeviceStatusBrush));
        }
    }

    private bool _deviceOk;
    public bool DeviceOk
    {
        get => _deviceOk;
        set
        {
            if (Set(ref _deviceOk, value))
                OnPropertyChanged(nameof(DeviceStatusBrush));
        }
    }

    public string DeviceStatusBrush => _deviceCheckState switch
    {
        CheckState.Checking => "#4DB8FF",
        CheckState.Unchecked => "#9898A3",
        _ => _deviceOk ? "#52C97E" : "#F06A6A"
    };

    private string _deviceDetail = "";
    public string DeviceDetail
    {
        get => _deviceDetail;
        set
        {
            _deviceDetailProvider = null;
            Set(ref _deviceDetail, value);
        }
    }

    private string _outputDirectory = "";
    public string OutputDirectory { get => _outputDirectory; set => Set(ref _outputDirectory, value); }

    public string[] VideoQualities { get; } = { "1080p", "720p", "480p", "360p" };
    public string[] AudioQualities { get; } = { "192k", "128k", "96k" };

    private string _selectedVideoQuality = "1080p";
    public string SelectedVideoQuality
    {
        get => _selectedVideoQuality;
        set
        {
            if (!Set(ref _selectedVideoQuality, value)) return;
            OnPropertyChanged(nameof(SetupSummary));
            RefreshDownloadedFlags();
        }
    }

    private string _selectedAudioQuality = "192k";
    public string SelectedAudioQuality
    {
        get => _selectedAudioQuality;
        set
        {
            if (Set(ref _selectedAudioQuality, value))
                OnPropertyChanged(nameof(SetupSummary));
        }
    }

    private int _delayMinutes = 3;
    public int DelayMinutes
    {
        get => _delayMinutes;
        set
        {
            if (Set(ref _delayMinutes, value))
            {
                OnPropertyChanged(nameof(SetupSummary));
                OnPropertyChanged(nameof(DelayWarning));
                OnPropertyChanged(nameof(DelayWarningVisible));
            }
        }
    }

    public string DelayWarning => Loc.Instance["Setup.DelayWarning"];
    public Visibility DelayWarningVisible => _delayMinutes <= 0 ? Visibility.Visible : Visibility.Collapsed;

    // ------------------------------------------------------------------ search

    private string _searchQuery = "";
    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            if (!Set(ref _searchQuery, value)) return;
            SearchCommand.RaiseCanExecuteChanged();
        }
    }

    public ObservableCollection<SearchHit> SearchResults { get; } = new();

    private SearchHit? _selectedSearchHit;
    public SearchHit? SelectedSearchHit
    {
        get => _selectedSearchHit;
        set
        {
            if (!Set(ref _selectedSearchHit, value)) return;
            OnPropertyChanged(nameof(SeriesTitle));
            LoadSeriesCommand.RaiseCanExecuteChanged();
        }
    }

    public string SeriesTitle => _selectedSearchHit?.Title ?? Loc.Instance["Episodes.NoSeries"];

    private string _manualUrl = "";
    public string ManualUrl
    {
        get => _manualUrl;
        set { if (Set(ref _manualUrl, value)) UseUrlCommand.RaiseCanExecuteChanged(); }
    }

    // ----------------------------------------------------------------- listing

    public ObservableCollection<SeasonEntry> Seasons { get; } = new();

    private SeasonEntry? _selectedSeason;
    public SeasonEntry? SelectedSeason
    {
        get => _selectedSeason;
        set
        {
            if (Set(ref _selectedSeason, value))
            {
                OnPropertyChanged(nameof(SeasonSummary));
                RefreshSeasonCommand?.RaiseCanExecuteChanged();
                if (!_suppressSeasonAutoLoad && value is not null && !IsBusy)
                {
                    if (_seasonCache.ContainsKey(value.Id))
                        DisplayCachedSeason(value);
                    else
                        RunCommand(() => LoadEpisodesAsync(forceReload: false), () => Loc.Instance["Cmd.LoadEpisodes"]);
                }
            }
        }
    }

    public string SeasonSummary
    {
        get
        {
            if (_selectedSeason is null)
            {
                if (EpisodeRows.Any(r => r.IsDirectUrl))
                    return Loc.Instance.Format("Episodes.DirectUrlSummary", EpisodeRows.Count(r => r.IsSelected), EpisodeRows.Count);
                return Loc.Instance["Episodes.SelectSeasonHint"];
            }
            var selected = EpisodeRows.Count(r => r.IsSelected);
            return selected > 0
                ? Loc.Instance.Format("Episodes.SeasonSummarySelected", _selectedSeason.Display, selected, EpisodeRows.Count)
                : Loc.Instance.Format("Episodes.SeasonSummaryCount", _selectedSeason.Display, EpisodeRows.Count);
        }
    }

    public ObservableCollection<EpisodeRow> EpisodeRows { get; } = new();

    public bool? SelectAllCurrentSeason
    {
        get
        {
            if (EpisodeRows.Count == 0) return false;
            var count = EpisodeRows.Count(r => r.IsSelected);
            if (count == 0) return false;
            if (count == EpisodeRows.Count) return true;
            return null;
        }
        set
        {
            if (IsBusy || EpisodeRows.Count == 0) return;
            var allSelected = EpisodeRows.All(r => r.IsSelected);
            SetSeasonSelection(_ => !allSelected);
        }
    }

    public int TotalSelectedEpisodes
    {
        get
        {
            if (_seasonCache.Count > 0)
                return _seasonCache.Values.Sum(c => c.Rows.Count(r => r.IsSelected));
            return EpisodeRows.Count(r => r.IsSelected);
        }
    }

    public int SelectedSeasonCount
    {
        get
        {
            if (_seasonCache.Count > 0)
                return Seasons.Count(s => _seasonCache.TryGetValue(s.Id, out var c) && c.Rows.Any(r => r.IsSelected));
            return EpisodeRows.Any(r => r.IsSelected) ? 1 : 0;
        }
    }

    public bool HasQueueSelection => TotalSelectedEpisodes > 0;

    public string DownloadButtonText
    {
        get
        {
            var total = TotalSelectedEpisodes;
            if (total == 0) return Loc.Instance["Output.Download"];
            var seasons = SelectedSeasonCount;
            return seasons > 1
                ? Loc.Instance.Format("Output.DownloadMultiSeason", total, seasons)
                : Loc.Instance.Format("Output.DownloadCount", total);
        }
    }

    public string QueueSummary
    {
        get
        {
            var batches = GetQueuedSeasonBatches();
            if (batches.Count == 0)
                return Loc.Instance["Queue.Empty"];

            var total = batches.Sum(b => b.Rows.Count);
            if (batches.Count == 1)
            {
                var b = batches[0];
                var fallbackKey = b.Rows.Any(r => r.IsDirectUrl) ? "Queue.DirectUrl" : "Queue.CurrentSeason";
                var label = b.Season?.Display ?? Loc.Instance[fallbackKey];
                var cap = b.Season is { EpisodeCount: > 0 } ? $"/{b.Season.EpisodeCount}" : "";
                return Loc.Instance.Format("Queue.SingleSeason", label, b.Rows.Count, cap);
            }

            var chain = string.Join(" → ", batches.Select(b => $"{b.Season?.Display ?? "?"} ({b.Rows.Count})"));
            return Loc.Instance.Format("Queue.MultiSeason", chain, total);
        }
    }

    public LocaleList AudioLocales { get; } = new();
    public LocaleList SubtitleLocales { get; } = new();
    public LocaleList CaptionLocales { get; } = new();

    public string AudioTabHeader => FormatTabHeader(Loc.Instance["Tabs.Audio"], AudioLocales.Items);
    public string SubtitleTabHeader => FormatTabHeader(Loc.Instance["Tabs.Subtitles"], SubtitleLocales.Items);
    public string CaptionTabHeader => FormatTabHeader(Loc.Instance["Tabs.Captions"], CaptionLocales.Items);

    private static string FormatTabHeader(string label, ObservableCollection<LocaleOption> items)
    {
        var count = items.Count(i => i.Selected);
        return count > 0 ? $"{label} ({count})" : label;
    }

    private void RaiseLocaleTabHeaders()
    {
        OnPropertyChanged(nameof(AudioTabHeader));
        OnPropertyChanged(nameof(SubtitleTabHeader));
        OnPropertyChanged(nameof(CaptionTabHeader));
    }

    private int _selectedDubCount;
    public string DubWarning => Loc.Instance["Tabs.DubWarning"];
    public Visibility DubWarningVisible => _selectedDubCount >= 3 ? Visibility.Visible : Visibility.Collapsed;

    // --------------------------------------------------------------------- run

    private bool _isBusy;
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!Set(ref _isBusy, value)) return;
            OnPropertyChanged(nameof(IsIdle));
            OnPropertyChanged(nameof(IdleVisibility));
            OnPropertyChanged(nameof(BusyVisibility));
            RaiseAllCanExecute();
        }
    }

    public bool IsIdle => !_isBusy;
    public Visibility IdleVisibility => _isBusy ? Visibility.Collapsed : Visibility.Visible;
    public Visibility BusyVisibility => _isBusy ? Visibility.Visible : Visibility.Collapsed;

    private double _progressPercent;
    public double ProgressPercent { get => _progressPercent; set => Set(ref _progressPercent, value); }

    private string _statusLine = "";
    public string StatusLine
    {
        get => _statusLine;
        set
        {
            _statusLineProvider = null;
            Set(ref _statusLine, value);
        }
    }

    private bool _runFailed;
    public bool RunFailed { get => _runFailed; set => Set(ref _runFailed, value); }

    private string _logText = "";
    public string LogText { get => _logText; private set => Set(ref _logText, value); }

    public RelayCommand SetLanguageCommand { get; }
    public RelayCommand RefreshCapabilitiesCommand { get; }
    public RelayCommand TestCookieCommand { get; }
    public RelayCommand TestDeviceCommand { get; }
    public RelayCommand TestDeviceLicenseCommand { get; }
    public RelayCommand SearchCommand { get; }
    public RelayCommand LoadSeriesCommand { get; }
    public RelayCommand DownloadCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand CleanTempCommand { get; }
    public RelayCommand UseUrlCommand { get; }
    public RelayCommand SelectAllSeasonCommand { get; }
    public RelayCommand SelectMissingSeasonCommand { get; }
    public RelayCommand ClearSeasonSelectionCommand { get; }
    public RelayCommand ClearAllQueueCommand { get; }
    public RelayCommand RefreshSeasonCommand { get; }

    // =============================================================== operations

    private async void RunCommand(Func<Task> action, Func<string> labelProvider)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            var label = labelProvider();
            App.WriteCrashLog($"Command:{label}", ex);
            AppendLog(Loc.Instance.Format("Log.UnexpectedError", label, ex.Message));
            SetLocalizedStatusLine(() => Loc.Instance.Format("Status.Error", labelProvider()));
        }
    }

    private async Task RefreshCapabilitiesAsync()
    {
        if (_isShuttingDown || IsBusy) return;

        var whatProvider = () => Loc.Instance["Cmd.RefreshCapabilities"];
        IsBusy = true;
        var cts = new CancellationTokenSource();
        lock (_runLock) _runCts = cts;
        SetLocalizedStatusLine(() => Loc.Instance.Format("Status.Running", whatProvider()));

        try
        {
            CrdlCapabilities.ClearCache();
            var crdl = CrdlLocator.FindCrdl() ?? "";
            var ffmpeg = CrdlLocator.FindFfmpeg(crdl) ?? "";
            var caps = string.IsNullOrEmpty(crdl)
                ? CrdlCapabilities.Missing()
                : await CrdlCapabilities.ProbeAsync(crdl, cancellationToken: cts.Token);

            ApplyCapabilities(caps, crdl, ffmpeg);
            AppendLog(Loc.Instance.Format("Log.BackendProbed", caps.Summary));
            SetLocalizedStatusLine(() => Loc.Instance.Format("Status.Done", whatProvider()));
        }
        catch (OperationCanceledException)
        {
            AppendLog(Loc.Instance.Format("Log.Cancelled", whatProvider()));
            SetLocalizedStatusLine(() => Loc.Instance.Format("Status.Cancelled", whatProvider()));
        }
        catch (Exception ex)
        {
            App.WriteCrashLog($"RefreshCapabilities", ex);
            AppendLog($"[{whatProvider()}] {ex.Message}");
            SetLocalizedStatusLine(() => Loc.Instance.Format("Status.Error", whatProvider()));
        }
        finally
        {
            lock (_runLock)
            {
                if (ReferenceEquals(_runCts, cts)) _runCts = null;
            }
            cts.Dispose();
            IsBusy = false;
        }
    }

    private readonly record struct NativeCallResult<T>(
        bool Completed,
        T? Result,
        bool BlockedByChallenge = false);

    private enum SeasonLoadOutcome
    {
        Succeeded,
        BlockedByChallenge,
        Failed
    }

    private async Task<NativeCallResult<T>> RunNativeAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        Func<string> whatProvider,
        string? logSummary = null,
        bool suppressChallengeLog = false)
    {
        if (_isShuttingDown) return new NativeCallResult<T>(false, default);
        var what = whatProvider();
        if (IsBusy)
        {
            AppendLog(Loc.Instance.Format("Log.BusyOtherTask", what));
            return new NativeCallResult<T>(false, default);
        }

        IsBusy = true;
        SetLocalizedStatusLine(() => Loc.Instance.Format("Status.Running", whatProvider()));
        AppendLog(string.IsNullOrEmpty(logSummary) ? $"» {what}" : $"» {what}: {logSummary}");

        var cts = new CancellationTokenSource();
        lock (_runLock) _runCts = cts;

        try
        {
            var result = await operation(cts.Token);
            SetLocalizedStatusLine(() => Loc.Instance.Format("Status.Done", whatProvider()));
            return new NativeCallResult<T>(true, result);
        }
        catch (OperationCanceledException)
        {
            AppendLog(Loc.Instance.Format("Log.Cancelled", whatProvider()));
            SetLocalizedStatusLine(() => Loc.Instance.Format("Status.Cancelled", whatProvider()));
            return new NativeCallResult<T>(false, default);
        }
        catch (CrunchyrollApiException ex) when (ex.IsBlockedByChallenge)
        {
            if (!suppressChallengeLog)
                AppendLog(Loc.Instance.Format("Log.CloudflareMetadataBlocked", whatProvider()));
            SetLocalizedStatusLine(() => Loc.Instance["Status.CloudflareBlocked"]);
            return new NativeCallResult<T>(false, default, BlockedByChallenge: true);
        }
        catch (Exception ex)
        {
            App.WriteCrashLog($"RunNativeAsync:{whatProvider()}", ex);
            AppendLog($"[{whatProvider()}] {ex.Message}");
            SetLocalizedStatusLine(() => Loc.Instance.Format("Status.Error", whatProvider()));
            return new NativeCallResult<T>(false, default);
        }
        finally
        {
            lock (_runLock)
            {
                if (ReferenceEquals(_runCts, cts)) _runCts = null;
            }
            cts.Dispose();
            IsBusy = false;
        }
    }

    private async Task<CrdlResult?> RunCrdlAsync(
        List<string> args,
        Action<CrdlEvent>? onEvent,
        Func<string> whatProvider,
        bool insideBatch = false)
    {
        if (_isShuttingDown) return null;
        var what = whatProvider();
        if (!insideBatch && IsBusy)
        {
            AppendLog(Loc.Instance.Format("Log.BusyOtherTask", what));
            return null;
        }
        if (string.IsNullOrEmpty(CrdlPath))
        {
            AppendLog(Loc.Instance.Format("Log.CrdlNotFound", what));
            return null;
        }

        if (!insideBatch) IsBusy = true;
        SetLocalizedStatusLine(() => Loc.Instance.Format("Status.Running", whatProvider()));
        AppendLog($"» {what}: crdl.exe {FormatArgsForLog(args)}");

        var runner = new CrdlRunner();
        var cts = new CancellationTokenSource();
        lock (_runLock)
        {
            _activeRunner = runner;
            _runCts = cts;
        }

        var runEnded = 0;
        Action<string> logHandler = AppendLog;
        Action<CrdlEvent>? eventHandler = onEvent is null
            ? null
            : ev =>
            {
                if (Volatile.Read(ref runEnded) != 0) return;
                PostToUi(() =>
                {
                    if (Volatile.Read(ref runEnded) != 0) return;
                    onEvent(ev);
                }, DispatcherPriority.Normal);
            };

        runner.LogReceived += logHandler;
        if (eventHandler is not null) runner.EventReceived += eventHandler;

        try
        {
            var result = await runner.RunAsync(CrdlPath, args, cts.Token);
            // Wait for any queued Normal-priority UI events from this run to finish
            // before callers inspect updated view-model state.
            await FlushUiAsync(DispatcherPriority.Normal);

            var exitCode = result.ExitCode;
            var ok = result.Ok;
            SetLocalizedStatusLine(() => ok
                ? Loc.Instance.Format("Status.Done", whatProvider())
                : Loc.Instance.Format("Status.ErrorExit", whatProvider(), exitCode));
            if (!result.Ok && !string.IsNullOrWhiteSpace(result.StdErr))
                AppendLog(result.StdErr.TrimEnd());
            return result;
        }
        catch (OperationCanceledException)
        {
            AppendLog(Loc.Instance.Format("Log.Cancelled", whatProvider()));
            SetLocalizedStatusLine(() => Loc.Instance.Format("Status.Cancelled", whatProvider()));
            return null;
        }
        catch (Exception ex)
        {
            App.WriteCrashLog($"RunCrdlAsync:{whatProvider()}", ex);
            AppendLog($"[{whatProvider()}] {ex.Message}");
            SetLocalizedStatusLine(() => Loc.Instance.Format("Status.Error", whatProvider()));
            return null;
        }
        finally
        {
            Interlocked.Exchange(ref runEnded, 1);
            runner.LogReceived -= logHandler;
            if (eventHandler is not null) runner.EventReceived -= eventHandler;

            lock (_runLock)
            {
                if (ReferenceEquals(_activeRunner, runner)) _activeRunner = null;
                if (ReferenceEquals(_runCts, cts)) _runCts = null;
            }
            cts.Dispose();
            if (!insideBatch) IsBusy = false;
        }
    }

    private async Task<UpstreamDownloadResult?> RunDownloadBatchAsync(
        DownloadRequest request,
        string urlFile,
        DownloadCommandOptions cmdOptions,
        IReadOnlyList<UpstreamExpectedEpisode> expectedEpisodes,
        Action<CrdlEvent> onEvent,
        Func<string> whatProvider)
    {
        if (_isShuttingDown) return null;
        var what = whatProvider();
        if (!HasCrdl)
        {
            AppendLog(Loc.Instance.Format("Log.CrdlNotFound", what));
            return null;
        }
        if (!_capabilities.CanDownload)
        {
            AppendLog(Loc.Instance.Format("Log.CrdlUnsupported", what));
            return null;
        }

        SetLocalizedStatusLine(() => Loc.Instance.Format("Status.Running", whatProvider()));
        if (_capabilities.RequiresUpstreamCompat)
            AppendLog(Loc.Instance.Format("Log.CompatDownloadMode", _capabilities.Summary));

        var previewArgs = CrdlCommands.Download(request, urlFile, cmdOptions);
        AppendLog($"» {what}: crdl.exe {FormatArgsForLog(previewArgs)}");

        var runner = new CrdlRunner();
        var cts = new CancellationTokenSource();
        lock (_runLock)
        {
            _activeRunner = runner;
            _runCts = cts;
        }

        var runEnded = 0;
        void ForwardEvent(CrdlEvent ev)
        {
            if (Volatile.Read(ref runEnded) != 0) return;
            PostToUi(() =>
            {
                if (Volatile.Read(ref runEnded) != 0) return;
                onEvent(ev);
            }, DispatcherPriority.Normal);
        }

        try
        {
            var result = await UpstreamDownloadAdapter.RunAsync(
                crdlExe: CrdlPath,
                request: request,
                urlsFilePath: urlFile,
                options: cmdOptions,
                expectedEpisodes: expectedEpisodes,
                onEvent: ForwardEvent,
                onLog: AppendLog,
                runner: runner,
                ffmpegExePath: string.IsNullOrEmpty(FfmpegPath) ? null : FfmpegPath,
                cancellation: cts.Token);

            await FlushUiAsync(DispatcherPriority.Normal);

            if (!result.Ok && result.FatalError is { Length: > 0 } fatal && result.CompletedEpisodes == 0)
                AppendLog($"[{what}] {fatal}");
            else if (cmdOptions.SupportsJsonProgress && !result.ProcessResult.Ok && !string.IsNullOrWhiteSpace(result.ProcessResult.StdErr))
                AppendLog(result.ProcessResult.StdErr.TrimEnd());

            return result;
        }
        catch (OperationCanceledException)
        {
            AppendLog(Loc.Instance.Format("Log.Cancelled", whatProvider()));
            SetLocalizedStatusLine(() => Loc.Instance.Format("Status.Cancelled", whatProvider()));
            return null;
        }
        catch (Exception ex)
        {
            App.WriteCrashLog($"RunDownloadBatchAsync:{whatProvider()}", ex);
            AppendLog($"[{whatProvider()}] {ex.Message}");
            SetLocalizedStatusLine(() => Loc.Instance.Format("Status.Error", whatProvider()));
            return null;
        }
        finally
        {
            Interlocked.Exchange(ref runEnded, 1);
            lock (_runLock)
            {
                if (ReferenceEquals(_activeRunner, runner)) _activeRunner = null;
                if (ReferenceEquals(_runCts, cts)) _runCts = null;
            }
            cts.Dispose();
        }
    }

    private async Task TestCookieAsync()
    {
        _cookieBlockedByChallenge = false;
        var cookie = CookieInput.Trim();
        if (cookie.Length == 0)
        {
            CookieOk = false;
            CookiePremium = false;
            CookieCheckState = CheckState.Unchecked;
            SetLocalizedCookieStatus(() => Loc.Instance["Cookie.StatusEmpty"]);
            return;
        }

        CookieOk = false;
        CookiePremium = false;
        CookieCheckState = CheckState.Checking;
        SetLocalizedCookieStatus(() => Loc.Instance["Status.Checking"]);

        // Prefer crdl.exe --check-auth when PR #86 CLI flags are available so
        // verification uses crdl.exe's TLS/HTTP stack and avoids Cloudflare 403s.
        if (PreferCliAuth)
        {
            var receivedAuthCheck = false;
            var cliDetail = "";
            var result = await RunCrdlAsync(CrdlCommands.CheckAuth(cookie), ev =>
            {
                if (ev.Name != "check" || ev.Str("check") != "auth") return;
                receivedAuthCheck = true;
                CookieOk = ev.Bool("ok") == true;
                CookieCheckState = CheckState.Done;
                if (CookieOk)
                {
                    var premium = ev.Bool("premium") == true;
                    CookiePremium = premium;
                    var country = ev.Str("country") ?? "?";
                    SetLocalizedCookieStatus(() => premium
                        ? Loc.Instance.Format("Cookie.StatusValidPremium", country)
                        : Loc.Instance.Format("Cookie.StatusValidNoPremium", country));
                    SetLocalizedCookieHint(() => premium
                        ? Loc.Instance["Setup.CookieHintPremium"]
                        : Loc.Instance["Setup.CookieHintNoPremium"]);
                }
                else
                {
                    CookiePremium = false;
                    cliDetail = ev.Str("detail") ?? ev.Str("error") ?? "";
                    SetLocalizedCookieStatus(() => "✗ " + (string.IsNullOrEmpty(cliDetail) ? Loc.Instance["Cookie.InvalidFallback"] : cliDetail));
                    SetLocalizedCookieHint(() => Loc.Instance["Setup.CookieHintInvalid"]);
                }
            }, () => Loc.Instance["Cmd.TestCookie"]);

            if (result is null)
            {
                if (!receivedAuthCheck)
                {
                    CookieCheckState = CheckState.Unchecked;
                    SetLocalizedCookieStatus(() => Loc.Instance["Status.NotChecked"]);
                }
                return;
            }
            if (!receivedAuthCheck)
            {
                CookieOk = false;
                CookiePremium = false;
                CookieCheckState = CheckState.Done;
                SetLocalizedCookieStatus(() => "✗ " + Loc.Instance["Cookie.InvalidFallback"]);
            }
            if (CookieOk)
                SecureStore.SaveCookie(cookie);
            else if (receivedAuthCheck && !LooksLikeChallengeText(cliDetail))
                SecureStore.SaveCookie("");
            return;
        }

        var call = await RunNativeAsync(
            ct => _crClient.CheckAuthAsync(cookie, ct),
            () => Loc.Instance["Cmd.TestCookie"],
            "POST /auth/v1/token (native)");

        if (!call.Completed || call.Result is null)
        {
            CookieCheckState = CheckState.Unchecked;
            SetLocalizedCookieStatus(() => Loc.Instance["Status.NotChecked"]);
            return;
        }

        var authResult = call.Result;
        CookieCheckState = CheckState.Done;
        if (authResult.Ok)
        {
            var premium = authResult.Premium;
            var country = string.IsNullOrWhiteSpace(authResult.Country) ? "?" : authResult.Country;
            CookieOk = true;
            CookiePremium = premium;
            SetLocalizedCookieStatus(() => premium
                ? Loc.Instance.Format("Cookie.StatusValidPremium", country)
                : Loc.Instance.Format("Cookie.StatusValidNoPremium", country));
            SetLocalizedCookieHint(() => premium
                ? Loc.Instance["Setup.CookieHintPremium"]
                : Loc.Instance["Setup.CookieHintNoPremium"]);
            AppendLog($"[auth] ok=true premium={(premium ? "true" : "false")} country={country}");
            SecureStore.SaveCookie(cookie);
        }
        else if (authResult.IsBlockedByChallenge)
        {
            _cookieBlockedByChallenge = true;
            CookieOk = false;
            CookiePremium = false;
            OnPropertyChanged(nameof(CookieStatusBrush));
            SetLocalizedCookieStatus(() => Loc.Instance["Cookie.StatusCloudflare"]);
            SetLocalizedCookieHint(() => Loc.Instance["Setup.CookieHintCloudflare"]);
            SetLocalizedStatusLine(() => Loc.Instance["Status.CloudflareBlocked"]);
            AppendLog(Loc.Instance["Log.CloudflareAuthBlocked"]);
        }
        else
        {
            CookieOk = false;
            CookiePremium = false;
            var detail = !string.IsNullOrWhiteSpace(authResult.Error)
                ? authResult.Error
                : (authResult.Detail ?? Loc.Instance["Cookie.InvalidFallback"]);
            SetLocalizedCookieStatus(() => "✗ " + detail);
            SetLocalizedCookieHint(() => Loc.Instance["Setup.CookieHintInvalid"]);
            SetLocalizedStatusLine(() => Loc.Instance.Format("Status.Error", Loc.Instance["Cmd.TestCookie"]));
            AppendLog($"[auth] ok=false {detail}");

            // Only clear the stored cookie when Crunchyroll explicitly rejected it.
            if (authResult.IsAuthRejected)
                SecureStore.SaveCookie("");
        }
    }

    private static bool LooksLikeChallengeText(string? text) =>
        !string.IsNullOrEmpty(text) &&
        (text.Contains("Just a moment", StringComparison.OrdinalIgnoreCase) ||
         text.Contains("Cloudflare", StringComparison.OrdinalIgnoreCase) ||
         text.Contains("cf-mitigated", StringComparison.OrdinalIgnoreCase));

    private async Task TestDeviceAsync(bool withLicense)
    {
        if (withLicense && !SupportsLiveLicenseCheck)
        {
            AppendLog(Loc.Instance[HasCrdl ? "Log.LicenseUnsupportedUpstream" : "Log.LicenseUnsupportedMissing"]);
            SetLocalizedStatusLine(() => Loc.Instance[HasCrdl ? "Status.LicenseUnsupportedUpstream" : "Status.LicenseUnsupportedMissing"]);
            return;
        }

        var path = WvdPath.Trim();
        if (path.Length == 0 || !File.Exists(path))
        {
            DeviceOk = false;
            DeviceDetail = "";
            DeviceCheckState = CheckState.Unchecked;
            SetLocalizedDeviceStatus(() => Loc.Instance["Device.StatusMissing"]);
            return;
        }

        if (!withLicense)
        {
            DeviceOk = false;
            DeviceDetail = "";
            DeviceCheckState = CheckState.Checking;
            SetLocalizedDeviceStatus(() => Loc.Instance["Status.Checking"]);

            var call = await RunNativeAsync(
                ct => Task.Run(() => WvdInspector.InspectFile(path), ct),
                () => Loc.Instance["Cmd.TestDevice"],
                $"{Path.GetFileName(path)} (offline)");

            if (!call.Completed || call.Result is null)
            {
                DeviceCheckState = CheckState.Unchecked;
                SetLocalizedDeviceStatus(() => Loc.Instance["Status.NotChecked"]);
                return;
            }
            var inspection = call.Result;

            DeviceCheckState = CheckState.Done;
            if (inspection.Ok)
            {
                var type = inspection.DeviceType ?? "?";
                var sl = inspection.SecurityLevel;
                DeviceOk = true;
                SetLocalizedDeviceStatus(() => string.IsNullOrEmpty(sl) ? $"✓ {type}" : $"✓ {type} · {sl}");

                var summary = inspection.FormatDeviceSummary();
                var detailParts = new List<string>(2);
                if (!string.IsNullOrEmpty(summary)) detailParts.Add(summary);
                if (!string.IsNullOrEmpty(inspection.Warning)) detailParts.Add("⚠ " + inspection.Warning);
                DeviceDetail = string.Join(" · ", detailParts);

                AppendLog($"[wvd] ok=true {type}{(string.IsNullOrEmpty(sl) ? "" : " " + sl)}{(string.IsNullOrEmpty(DeviceDetail) ? "" : " · " + DeviceDetail)}");
                _settings.WvdPath = path;
                _settings.Save();
            }
            else
            {
                DeviceOk = false;
                var err = inspection.Error ?? Loc.Instance["Device.InvalidFallback"];
                SetLocalizedDeviceStatus(() => "✗ " + err);
                DeviceDetail = inspection.Detail ?? "";
                SetLocalizedStatusLine(() => Loc.Instance.Format("Status.Error", Loc.Instance["Cmd.TestDevice"]));
                AppendLog($"[wvd] ok=false {err}");
            }
            return;
        }

        DeviceOk = false;
        DeviceDetail = "";
        DeviceCheckState = CheckState.Checking;
        SetLocalizedDeviceStatus(() => Loc.Instance["Device.StatusCheckingLicense"]);

        var effectivePath = ResolveCliWvdPath(path);
        var args = CrdlCommands.CheckDeviceLicense(effectivePath);
        var receivedDeviceCheck = false;

        var result = await RunCrdlAsync(args, ev =>
        {
            if (ev.Name != "check") return;
            var kind = ev.Str("check") ?? "";
            if (kind == "device")
            {
                receivedDeviceCheck = true;
                DeviceOk = ev.Bool("ok") == true;
                DeviceCheckState = CheckState.Done;
                if (DeviceOk)
                {
                    var sl = ev.Str("security_level") ?? "?";
                    var type = ev.Str("device_type") ?? "?";
                    SetLocalizedDeviceStatus(() => $"✓ {type} · {sl}");
                    var warn = ev.Str("warning");
                    DeviceDetail = warn is { Length: > 0 }
                        ? "⚠ " + warn
                        : "";
                }
                else
                {
                    var err = ev.Str("error");
                    SetLocalizedDeviceStatus(() => "✗ " + (err ?? Loc.Instance["Device.InvalidFallback"]));
                    DeviceDetail = ev.Str("detail") ?? "";
                }
            }
            else if (kind == "device_load" && ev.Bool("ok") == true)
            {
                var parts = new List<string>();
                if (ev.Str("system_id") is { Length: > 0 } sysid) parts.Add($"sysid {sysid}");
                if (ev.Str("cert_created") is { Length: > 0 } created) parts.Add($"cert {created}");
                if (ev.Str("company") is { Length: > 0 } company) parts.Add(company);
                if (parts.Count > 0)
                    DeviceDetail = string.Join(" · ", parts);
            }
            else if (kind == "license")
            {
                var ok = ev.Bool("ok") == true;
                var keys = ev.Str("content_keys") ?? "0";
                var err = ev.Str("detail") ?? ev.Str("error") ?? "";
                SetLocalizedDeviceDetail(() => ok
                    ? Loc.Instance.Format("Device.LicenseOk", keys)
                    : Loc.Instance.Format("Device.LicenseFail", err));
            }
        }, () => Loc.Instance["Cmd.TestDeviceLicense"]);

        if (result is null && !receivedDeviceCheck)
        {
            DeviceCheckState = CheckState.Unchecked;
            SetLocalizedDeviceStatus(() => Loc.Instance["Status.NotChecked"]);
        }
        else if (result is not null && !receivedDeviceCheck)
        {
            DeviceOk = false;
            DeviceCheckState = CheckState.Done;
            SetLocalizedDeviceStatus(() => "✗ " + Loc.Instance["Device.InvalidFallback"]);
        }

        if (DeviceOk)
        {
            _settings.WvdPath = path;
            _settings.Save();
        }
    }

    private static string ResolveCliWvdPath(string path)
    {
        if (string.Equals(Path.GetFileName(path), "private_key.pem", StringComparison.OrdinalIgnoreCase))
        {
            var siblingClientId = Path.Combine(Path.GetDirectoryName(path) ?? "", "client_id.bin");
            if (File.Exists(siblingClientId))
                return siblingClientId;
        }
        return path;
    }

    private async Task SearchAsync()
    {
        var query = SearchQuery.Trim();
        if (query.Length == 0) return;

        var cookie = CookieInput.Trim();
        if (cookie.Length == 0)
        {
            AppendLog(Loc.Instance["Log.NeedCookieSearch"]);
            return;
        }

        SearchResults.Clear();
        SelectedSearchHit = null;
        ClearSeriesState();

        if (PreferCliSearch)
        {
            await RunCrdlAsync(CrdlCommands.Search(query, 25, cookie), ev =>
            {
                if (ev.Name != "search_result") return;
                var id = ev.Str("id");
                if (string.IsNullOrEmpty(id)) return;

                SearchResults.Add(new SearchHit
                {
                    Id = id,
                    Title = ev.Str("title") ?? "",
                    Slug = ev.Str("slug") ?? "",
                    Url = ev.Str("url") ?? "",
                    Poster = ev.Str("poster")
                });
            }, () => Loc.Instance.Format("Cmd.SearchQuery", query));
            return;
        }

        var call = await RunNativeAsync(
            ct => _crClient.SearchSeriesAsync(query, 25, cookie, ct),
            () => Loc.Instance.Format("Cmd.SearchQuery", query),
            "GET /content/v2/discover/search (native)");

        if (!call.Completed || call.Result is null) return;

        foreach (var hit in call.Result)
            SearchResults.Add(hit);

        AppendLog(Loc.Instance.Format("Log.SearchHits", call.Result.Count));
    }

    private async Task UseTypedUrlAsync()
    {
        var url = ManualUrl.Trim();
        if (url.Length == 0) return;

        var cookie = CookieInput.Trim();
        if (cookie.Length == 0)
        {
            AppendLog(Loc.Instance["Log.NeedCookieUrl"]);
            return;
        }

        var parsed = ParseCrunchyrollUrl(url);
        if (parsed is null)
        {
            AppendLog(Loc.Instance["Log.InvalidUrl"]);
            return;
        }

        var (kind, id) = parsed.Value;
        var cleanUrl = StripQueryAndFragment(url);

        if (PreferCliList)
        {
            SelectedSearchHit = new SearchHit { Id = id, Title = cleanUrl, Url = cleanUrl, Slug = "" };
            await LoadSeasonsCoreAsync();
            if (Seasons.Count == 0 && kind == "watch" && !_isShuttingDown)
                EnqueueDirectUrlRow(kind, id, cleanUrl, fromCloudflare: false);
            return;
        }

        var call = await RunNativeAsync(
            ct => _crClient.ResolveContentAsync(cleanUrl, cookie, ct),
            () => Loc.Instance["Cmd.UseUrl"],
            $"GET /content/v2/cms/objects/{id} (native)",
            suppressChallengeLog: true);

        if (call.BlockedByChallenge)
        {
            EnqueueDirectUrlRow(kind, id, cleanUrl, fromCloudflare: true);
            return;
        }

        if (!call.Completed) return;

        var resolved = call.Result;
        if (resolved is null && kind == "watch")
        {
            AppendLog(Loc.Instance["Log.ResolveWatchFailed"]);
            SetLocalizedStatusLine(() => Loc.Instance.Format("Status.Error", Loc.Instance["Cmd.UseUrl"]));
            return;
        }

        var effectiveSeriesId = !string.IsNullOrEmpty(resolved?.SeriesId) ? resolved.SeriesId : id;
        if (string.IsNullOrEmpty(effectiveSeriesId))
        {
            AppendLog(Loc.Instance["Log.ResolveWatchFailed"]);
            SetLocalizedStatusLine(() => Loc.Instance.Format("Status.Error", Loc.Instance["Cmd.UseUrl"]));
            return;
        }

        var effectiveTitle = !string.IsNullOrEmpty(resolved?.SeriesTitle)
            ? resolved.SeriesTitle
            : (!string.IsNullOrEmpty(resolved?.Title) ? resolved.Title : cleanUrl);

        if (kind == "watch" && !string.IsNullOrEmpty(resolved?.SeriesTitle))
            AppendLog(Loc.Instance.Format("Log.WatchResolved", resolved.SeriesTitle));

        SelectedSearchHit = new SearchHit
        {
            Id = effectiveSeriesId,
            Title = effectiveTitle,
            Url = cleanUrl,
            Slug = resolved?.Slug ?? ""
        };

        var seasonOutcome = await LoadSeasonsCoreAsync(
            preferredSeasonId: resolved?.SeasonId,
            suppressChallengeLog: true);

        if ((seasonOutcome == SeasonLoadOutcome.BlockedByChallenge || _lastEpisodesBlockedByChallenge) && !_isShuttingDown)
        {
            EnqueueDirectUrlRow(kind, id, cleanUrl, fromCloudflare: true);
        }
    }

    private void EnqueueDirectUrlRow(string kind, string id, string cleanUrl, bool fromCloudflare)
    {
        ClearSeriesState();
        SelectedSearchHit = new SearchHit
        {
            Id = id,
            Title = Loc.Instance.Format(kind == "series" ? "Episodes.DirectSeriesLabel" : "Episodes.DirectWatchLabel", id),
            Url = cleanUrl,
            Slug = ""
        };

        var row = new EpisodeRow
        {
            Id = id,
            IsDirectUrl = true,
            Season = 0,
            Episode = 0,
            Title = cleanUrl,
            Url = cleanUrl,
            IsSelected = true,
            DetailKey = "Episodes.DirectUrlQueued",
            Detail = Loc.Instance["Episodes.DirectUrlQueued"]
        };
        row.PropertyChanged += OnEpisodeRowChanged;
        EpisodeRows.Add(row);

        SyncSelectionState();
        SetLocalizedStatusLine(() => Loc.Instance["Status.DirectUrlReady"]);
        AppendLog(Loc.Instance[fromCloudflare ? "Log.CloudflareDirectUrlFallback" : "Log.DirectUrlQueuedFallback"]);
    }

    private static string StripQueryAndFragment(string url)
    {
        var queryIdx = url.IndexOfAny(['?', '#']);
        return queryIdx >= 0 ? url[..queryIdx] : url;
    }

    private static (string Kind, string Id)? ParseCrunchyrollUrl(string url)
    {
        var cleaned = StripQueryAndFragment(url.Trim());
        var parts = cleaned.TrimEnd('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length - 1; i++)
        {
            if (parts[i].Equals("series", StringComparison.OrdinalIgnoreCase) && parts[i + 1].Length > 0)
                return ("series", parts[i + 1]);
            if (parts[i].Equals("watch", StringComparison.OrdinalIgnoreCase) && parts[i + 1].Length > 0)
                return ("watch", parts[i + 1]);
        }
        return null;
    }

    private Task LoadSeasonsAsync(string? preferredSeasonId = null) =>
        LoadSeasonsCoreAsync(preferredSeasonId, suppressChallengeLog: false);

    private async Task<SeasonLoadOutcome> LoadSeasonsCoreAsync(string? preferredSeasonId = null, bool suppressChallengeLog = false)
    {
        var hit = SelectedSearchHit;
        if (hit is null) return SeasonLoadOutcome.Failed;

        var cookie = CookieInput.Trim();
        if (cookie.Length == 0)
        {
            AppendLog(Loc.Instance["Log.NeedCookieSeasons"]);
            return SeasonLoadOutcome.Failed;
        }

        ClearSeriesState();
        _lastEpisodesBlockedByChallenge = false;

        if (PreferCliList)
        {
            var result = await RunCrdlAsync(CrdlCommands.ListSeasons(hit.Id, cookie), ev =>
            {
                if (ev.Name != "season") return;
                var entry = new SeasonEntry
                {
                    Id = ev.Str("id") ?? "",
                    SeasonNumber = ev.Int("season_number") ?? 0,
                    SeriesId = ev.Str("series_id") ?? hit.Id
                };
                Seasons.Add(entry);
            }, () => Loc.Instance["Cmd.LoadSeasons"]);

            if (Seasons.Count > 0 && !_isShuttingDown)
            {
                _suppressSeasonAutoLoad = true;
                try
                {
                    SelectedSeason = Seasons[0];
                }
                finally
                {
                    _suppressSeasonAutoLoad = false;
                }
                await LoadEpisodesAsync(forceReload: false);
            }
            return result is { Ok: true } || Seasons.Count > 0 ? SeasonLoadOutcome.Succeeded : SeasonLoadOutcome.Failed;
        }

        var call = await RunNativeAsync(
            ct => _crClient.ListSeasonsAsync(hit.Id, cookie, ct),
            () => Loc.Instance["Cmd.LoadSeasons"],
            $"GET /content/v2/cms/series/{hit.Id}/seasons (native)",
            suppressChallengeLog: suppressChallengeLog);

        if (call.BlockedByChallenge)
            return SeasonLoadOutcome.BlockedByChallenge;

        if (!call.Completed || call.Result is null)
            return SeasonLoadOutcome.Failed;

        foreach (var entry in call.Result)
            Seasons.Add(entry);

        AppendLog(Loc.Instance.Format("Log.SeasonsLoaded", call.Result.Count));

        if (Seasons.Count > 0 && !_isShuttingDown)
        {
            var initialSeason = !string.IsNullOrEmpty(preferredSeasonId)
                ? Seasons.FirstOrDefault(s => string.Equals(s.Id, preferredSeasonId, StringComparison.OrdinalIgnoreCase)) ?? Seasons[0]
                : Seasons[0];

            _suppressSeasonAutoLoad = true;
            try
            {
                SelectedSeason = initialSeason;
            }
            finally
            {
                _suppressSeasonAutoLoad = false;
            }
            await LoadEpisodesAsync(forceReload: false);
        }

        return SeasonLoadOutcome.Succeeded;
    }

    private void ClearSeriesState()
    {
        _seasonCache.Clear();
        Seasons.Clear();
        EpisodeRows.Clear();
        _episodeIndex.Clear();
        AudioLocales.Reset(Array.Empty<string>());
        SubtitleLocales.Reset(Array.Empty<string>());
        CaptionLocales.Reset(Array.Empty<string>());
        RaiseLocaleTabHeaders();
        SyncSelectionState();
    }

    private void DisplayCachedSeason(SeasonEntry season)
    {
        if (!_seasonCache.TryGetValue(season.Id, out var entry)) return;

        EpisodeRows.Clear();
        _episodeIndex.Clear();
        foreach (var kv in entry.Episodes) _episodeIndex[kv.Key] = kv.Value;
        foreach (var row in entry.Rows) EpisodeRows.Add(row);

        RefreshLocalePickers();
        RefreshDownloadedFlags();
        SyncSelectionState();
    }

    private async Task LoadEpisodesAsync(bool forceReload = false)
    {
        var season = SelectedSeason;
        if (season is null || IsBusy || _isShuttingDown) return;

        if (!forceReload && _seasonCache.ContainsKey(season.Id))
        {
            DisplayCachedSeason(season);
            return;
        }

        var cookie = CookieInput.Trim();
        if (cookie.Length == 0)
        {
            AppendLog(Loc.Instance["Log.NeedCookieEpisodes"]);
            return;
        }

        // Preserve any previous episode selections when refreshing a season.
        var previousSelectedUrls = new HashSet<string>(StringComparer.Ordinal);
        if (_seasonCache.TryGetValue(season.Id, out var existing))
        {
            foreach (var r in existing.Rows.Where(r => r.IsSelected && r.Url.Length > 0))
                previousSelectedUrls.Add(r.Url);
        }

        var cacheEntry = new SeasonCacheEntry();
        EpisodeRows.Clear();
        _episodeIndex.Clear();
        _lastEpisodesBlockedByChallenge = false;

        if (PreferCliList)
        {
            var result = await RunCrdlAsync(CrdlCommands.ListEpisodes(season.Id, cookie), ev =>
            {
                if (ev.Name != "episode") return;

                var entry = new EpisodeEntry
                {
                    Id = ev.Str("id") ?? "",
                    Season = ev.Int("season") ?? 0,
                    Episode = ev.Int("episode") ?? 0,
                    Title = ev.Str("title") ?? "",
                    Slug = ev.Str("slug") ?? "",
                    Url = ev.Str("url") ?? "",
                    SeriesId = ev.Str("series_id") ?? ""
                };

                if (ev.Raw.TryGetValue("audio", out var audioJson))
                    entry.Audio = ParseStringList(audioJson);
                if (ev.Raw.TryGetValue("subs", out var subsJson))
                    entry.Subs = ParseStringList(subsJson);
                if (ev.Raw.TryGetValue("audio_guid", out var guidJson))
                    entry.AudioGuid = ParseStringMap(guidJson);

                var row = new EpisodeRow
                {
                    Id = entry.Id,
                    Season = entry.Season,
                    Episode = entry.Episode,
                    Title = entry.Title,
                    Url = entry.Url,
                    IsSelected = previousSelectedUrls.Contains(entry.Url)
                };
                row.PropertyChanged += OnEpisodeRowChanged;

                cacheEntry.Episodes[entry.Id] = entry;
                cacheEntry.Rows.Add(row);

                _episodeIndex[entry.Id] = entry;
                _seriesId = entry.SeriesId;
                EpisodeRows.Add(row);
            }, () => Loc.Instance.Format("Cmd.LoadEpisodesSeason", season.Display));

            if (result is { Ok: true } || cacheEntry.Rows.Count > 0)
            {
                _seasonCache[season.Id] = cacheEntry;
            }
        }
        else
        {
            var call = await RunNativeAsync(
                ct => _crClient.ListEpisodesAsync(season.Id, cookie, ct),
                () => Loc.Instance.Format("Cmd.LoadEpisodesSeason", season.Display),
                $"GET /content/v2/cms/seasons/{season.Id}/episodes (native)");

            if (call.BlockedByChallenge)
                _lastEpisodesBlockedByChallenge = true;

            if (call.Completed && call.Result is not null)
            {
                foreach (var entry in call.Result)
                {
                    var row = new EpisodeRow
                    {
                        Id = entry.Id,
                        Season = entry.Season,
                        Episode = entry.Episode,
                        Title = entry.Title,
                        Url = entry.Url,
                        IsSelected = previousSelectedUrls.Contains(entry.Url)
                    };
                    row.PropertyChanged += OnEpisodeRowChanged;

                    cacheEntry.Episodes[entry.Id] = entry;
                    cacheEntry.Rows.Add(row);

                    _episodeIndex[entry.Id] = entry;
                    _seriesId = entry.SeriesId;
                    EpisodeRows.Add(row);
                }

                _seasonCache[season.Id] = cacheEntry;
                AppendLog(Loc.Instance.Format("Log.EpisodesLoaded", call.Result.Count));
            }
        }

        RefreshLocalePickers();
        RefreshDownloadedFlags();
        SyncSelectionState();
    }

    private void OnEpisodeRowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(EpisodeRow.IsSelected) || _bulkUpdatingSelection) return;
        SyncSelectionState();
    }

    private void SetSeasonSelection(Func<EpisodeRow, bool> predicate)
    {
        if (EpisodeRows.Count == 0) return;
        _bulkUpdatingSelection = true;
        try
        {
            foreach (var row in EpisodeRows)
                row.IsSelected = predicate(row);
        }
        finally
        {
            _bulkUpdatingSelection = false;
        }
        SyncSelectionState();
    }

    private void SelectMissingInCurrentSeason()
    {
        RefreshDownloadedFlags();
        SetSeasonSelection(r => !r.IsOnDisk);
    }

    private void ClearAllSelections()
    {
        _bulkUpdatingSelection = true;
        try
        {
            foreach (var entry in _seasonCache.Values)
            {
                foreach (var row in entry.Rows)
                    row.IsSelected = false;
            }
            foreach (var row in EpisodeRows)
                row.IsSelected = false;
        }
        finally
        {
            _bulkUpdatingSelection = false;
        }
        SyncSelectionState();
    }

    private void SyncSelectionState()
    {
        foreach (var season in Seasons)
        {
            if (_seasonCache.TryGetValue(season.Id, out var entry))
            {
                season.EpisodeCount = entry.Rows.Count;
                season.SelectedCount = entry.Rows.Count(r => r.IsSelected);
            }
            else if (ReferenceEquals(season, _selectedSeason))
            {
                season.EpisodeCount = EpisodeRows.Count;
                season.SelectedCount = EpisodeRows.Count(r => r.IsSelected);
            }
            else
            {
                season.SelectedCount = 0;
            }
        }

        OnPropertyChanged(nameof(SeasonSummary));
        OnPropertyChanged(nameof(SelectAllCurrentSeason));
        OnPropertyChanged(nameof(TotalSelectedEpisodes));
        OnPropertyChanged(nameof(SelectedSeasonCount));
        OnPropertyChanged(nameof(HasQueueSelection));
        OnPropertyChanged(nameof(DownloadButtonText));
        OnPropertyChanged(nameof(QueueSummary));

        DownloadCommand?.RaiseCanExecuteChanged();
        SelectAllSeasonCommand?.RaiseCanExecuteChanged();
        SelectMissingSeasonCommand?.RaiseCanExecuteChanged();
        ClearSeasonSelectionCommand?.RaiseCanExecuteChanged();
        ClearAllQueueCommand?.RaiseCanExecuteChanged();
        RefreshSeasonCommand?.RaiseCanExecuteChanged();
    }

    private List<(SeasonEntry? Season, List<EpisodeRow> Rows)> GetQueuedSeasonBatches()
    {
        var batches = new List<(SeasonEntry? Season, List<EpisodeRow> Rows)>();

        if (_seasonCache.Count > 0)
        {
            foreach (var season in Seasons)
            {
                if (!_seasonCache.TryGetValue(season.Id, out var entry)) continue;
                var selected = entry.Rows.Where(r => r.IsSelected && r.Url.Length > 0).ToList();
                if (selected.Count > 0)
                    batches.Add((season, selected));
            }
            return batches;
        }

        var fallback = EpisodeRows.Where(r => r.IsSelected && r.Url.Length > 0).ToList();
        if (fallback.Count > 0)
            batches.Add((_selectedSeason, fallback));
        return batches;
    }

    /// <summary>Series ID learned from the episode list, used when the user pasted a watch URL.</summary>
    private string _seriesId = "";

    private static List<string> ParseStringList(string json)
    {
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<List<string>>(json) ?? new();
        }
        catch (System.Text.Json.JsonException)
        {
            return new();
        }
    }

    private static Dictionary<string, string> ParseStringMap(string json)
    {
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new();
        }
        catch (System.Text.Json.JsonException)
        {
            return new();
        }
    }

    /// <summary>
    /// Rebuilds the dub/sub pickers from the union of what the loaded episodes
    /// offer, with the original audio first. Selections are preserved by code.
    /// </summary>
    private void RefreshLocalePickers()
    {
        var audio = new SortedSet<string>(StringComparer.Ordinal);
        var subs = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var row in _episodeIndex.Values)
        {
            foreach (var a in row.Audio) audio.Add(a);
            foreach (var s in row.Subs) subs.Add(s);
        }

        var keepAudio = AudioLocales.SelectedCodes.ToHashSet();
        var keepSubs = SubtitleLocales.SelectedCodes.ToHashSet();
        var keepCaptions = CaptionLocales.SelectedCodes.ToHashSet();

        AudioLocales.Reset(audio, new[] { "ja-JP" });
        SubtitleLocales.Reset(subs, new[] { "en-US" });
        CaptionLocales.Reset(subs);

        foreach (var item in AudioLocales.Items)
            item.Selected = keepAudio.Count > 0 ? keepAudio.Contains(item.Code) : item.Code == "ja-JP";
        foreach (var item in SubtitleLocales.Items)
            item.Selected = keepSubs.Count > 0 ? keepSubs.Contains(item.Code) : item.Code == "en-US";
        foreach (var item in CaptionLocales.Items)
            item.Selected = keepCaptions.Contains(item.Code);

        foreach (var item in AudioLocales.Items)
            item.PropertyChanged += OnLocaleChanged;
        foreach (var item in SubtitleLocales.Items)
            item.PropertyChanged += OnLocaleChanged;
        foreach (var item in CaptionLocales.Items)
            item.PropertyChanged += OnLocaleChanged;

        _selectedDubCount = AudioLocales.SelectedCodes.Count();
        OnPropertyChanged(nameof(DubWarningVisible));
        RaiseLocaleTabHeaders();
    }

    private void OnLocaleChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(LocaleOption.Selected)) return;
        _selectedDubCount = AudioLocales.SelectedCodes.Count();
        OnPropertyChanged(nameof(DubWarningVisible));
        RaiseLocaleTabHeaders();
    }

    /// <summary>Extras captured during listing that the row itself does not carry.</summary>
    private readonly Dictionary<string, EpisodeEntry> _episodeIndex = new();

    private void RefreshDownloadedFlags()
    {
        if (EpisodeRows.Count == 0) return;
        var seriesTitle = SelectedSearchHit?.Title ?? "";
        if (seriesTitle.Length == 0) return;

        var onDiskText = Loc.Instance["Episodes.OnDisk"];
        foreach (var row in EpisodeRows)
        {
            if (row.IsDirectUrl) continue;
            var wasOnDisk = row.IsOnDisk;
            var exists = OutputNaming.AlreadyDownloaded(
                OutputDirectory, seriesTitle, row.Season, row.Episode, row.Title, SelectedVideoQuality);
            row.IsOnDisk = exists;
            if (exists && row.State == EpisodeState.Pending)
            {
                row.DetailKey = null;
                row.Detail = onDiskText;
            }
            else if (!exists && wasOnDisk && row.State == EpisodeState.Pending)
            {
                row.DetailKey = null;
                row.Detail = "";
            }
        }
    }

    // ----------------------------------------------------------------- download

    private bool CanDownload() =>
        !IsBusy && ToolchainReady && TotalSelectedEpisodes > 0 && CookieInput.Trim().Length > 0;

    /// <summary>
    /// Crunchyroll's entitlement refusal. It is not transient: no retry, no delay
    /// and no different episode will change the answer, so the run has to stop
    /// on the first one instead of walking the rest of the season.
    /// </summary>
    private static bool IsSubscriptionError(string? error) =>
        error is not null &&
        error.Contains("does not have access", StringComparison.OrdinalIgnoreCase);

    private void ShowSubscriptionMessage()
    {
        MessageBox.Show(
            Loc.Instance["Dialog.NoSubBody"],
            Loc.Instance["Dialog.NoSubTitle"],
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }

    private async Task DownloadAsync()
    {
        if (IsBusy || _isShuttingDown) return;

        var cookie = CookieInput.Trim();
        if (cookie.Length == 0)
        {
            AppendLog(Loc.Instance["Log.MissingCookie"]);
            return;
        }

        var batches = GetQueuedSeasonBatches();
        if (batches.Count == 0)
        {
            AppendLog(Loc.Instance["Log.NoEpisodesSelected"]);
            return;
        }

        // The account check already proved there is no entitlement. Starting the
        // run would only burn a delay per episode to arrive at the same refusal.
        if (CookieOk && !CookiePremium)
        {
            AppendLog(Loc.Instance["Log.NoSubAbort"]);
            ShowSubscriptionMessage();
            return;
        }

        // Refresh crdl.exe capabilities before downloading (cache hit when unchanged).
        if (_probeOnStartup)
        {
            var crdl = !string.IsNullOrEmpty(CrdlPath) && File.Exists(CrdlPath)
                ? CrdlPath
                : (CrdlLocator.FindCrdl() ?? "");
            var ffmpeg = CrdlLocator.FindFfmpeg(crdl) ?? "";
            var caps = string.IsNullOrEmpty(crdl)
                ? CrdlCapabilities.Missing()
                : await CrdlCapabilities.ProbeAsync(crdl);
            ApplyCapabilities(caps, crdl, ffmpeg);
        }

        if (!HasCrdl || !_capabilities.CanDownload)
        {
            AppendLog(Loc.Instance.Format(HasCrdl ? "Log.CrdlUnsupported" : "Log.CrdlNotFound", Loc.Instance["Cmd.Download"]));
            RunFailed = true;
            SetLocalizedStatusLine(() => Loc.Instance.Format("Status.Error", Loc.Instance["Cmd.Download"]));
            return;
        }

        var cmdOptions = new DownloadCommandOptions(
            supportsJsonProgress: _capabilities.HasJsonProgress,
            supportsWvdFlag: _capabilities.HasWvd,
            supportsOutputDirFlag: _capabilities.HasOutputDir);

        var request = new DownloadRequest
        {
            Cookie = cookie,
            WvdPath = string.IsNullOrWhiteSpace(WvdPath) ? null : WvdPath,
            OutputDirectory = OutputDirectory,
            VideoQuality = SelectedVideoQuality,
            AudioQuality = SelectedAudioQuality,
            DownloadDelay = TimeSpan.FromMinutes(Math.Max(0, DelayMinutes)),
            AudioLocales = AudioLocales.SelectedCodes.ToList(),
            SubtitleLocales = SubtitleLocales.SelectedCodes.ToList(),
            CaptionLocales = CaptionLocales.SelectedCodes.ToList()
        };

        var seriesTitle = SelectedSearchHit?.Title ?? "";
        var hasValidSeriesTitle = !string.IsNullOrWhiteSpace(seriesTitle)
            && !seriesTitle.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            && !seriesTitle.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        var effectiveOutDir = !string.IsNullOrWhiteSpace(request.OutputDirectory)
            ? Path.GetFullPath(request.OutputDirectory)
            : CrdlLocator.WorkingDirectoryFor(CrdlPath);

        // Reset only the selected rows across all queued seasons.
        foreach (var (_, rows) in batches)
        {
            foreach (var row in rows)
            {
                row.State = EpisodeState.Pending;
                row.Error = null;
                row.ErrorKey = null;
                row.Detail = "";
                row.DetailKey = null;
            }
        }

        ProgressPercent = 0;
        RunFailed = false;

        var grandTotal = batches.Sum(b => b.Rows.Count);
        var grandCompleted = 0;
        var grandFailed = 0;
        var anyProcessFailed = false;
        var subscriptionBlocked = false;
        var wasCancelled = false;

        IsBusy = true;
        var batchCts = new CancellationTokenSource();
        lock (_runLock) _batchCts = batchCts;

        try
        {
            if (batches.Count > 1)
                AppendLog(Loc.Instance.Format("Log.QueueStart", batches.Count, grandTotal));

            for (var batchIndex = 0; batchIndex < batches.Count; batchIndex++)
            {
                if (batchCts.IsCancellationRequested || _isShuttingDown || subscriptionBlocked)
                {
                    wasCancelled = !subscriptionBlocked;
                    break;
                }

                var (season, selectedRows) = batches[batchIndex];
                var seasonLabel = season?.Display ?? $"Season {batchIndex + 1}";
                var stepPrefix = batches.Count > 1
                    ? $"[{seasonLabel} · {batchIndex + 1}/{batches.Count}] "
                    : "";

                // Wait the configured delay between seasons to avoid Crunchyroll rate limits.
                if (batchIndex > 0 && request.DownloadDelay > TimeSpan.Zero)
                {
                    var waited = await WaitBetweenSeasonsAsync(
                        request.DownloadDelay, seasonLabel, batchIndex + 1, batches.Count, batchCts.Token);
                    if (!waited)
                    {
                        wasCancelled = true;
                        break;
                    }
                }

                // Switch the active view to the season currently being downloaded so
                // the user sees each episode row update live.
                if (season is not null && !ReferenceEquals(SelectedSeason, season))
                {
                    _suppressSeasonAutoLoad = true;
                    try
                    {
                        SelectedSeason = season;
                    }
                    finally
                    {
                        _suppressSeasonAutoLoad = false;
                    }
                    DisplayCachedSeason(season);
                }

                var seasonUrls = selectedRows.Select(r => r.Url).ToList();
                var expectedEpisodes = selectedRows.Select(r => new UpstreamExpectedEpisode
                {
                    Url = r.Url,
                    Id = r.Id,
                    Season = r.Season,
                    Episode = r.Episode,
                    Title = r.Title,
                    SeriesTitle = !r.IsDirectUrl && hasValidSeriesTitle ? seriesTitle : "",
                    ExpectedOutputPath = !r.IsDirectUrl && hasValidSeriesTitle
                        ? OutputNaming.ExpectedPath(effectiveOutDir, seriesTitle, r.Season, r.Episode, r.Title, request.VideoQuality)
                        : null
                }).ToList();

                string? urlFile = null;

                try
                {
                    urlFile = CrdlCommands.WriteUrlList(seasonUrls);
                    var dlResult = await RunDownloadBatchAsync(
                        request,
                        urlFile,
                        cmdOptions,
                        expectedEpisodes,
                        ev =>
                        {
                            switch (ev.Name)
                            {
                                case "season_start":
                                    {
                                        var episodes = ev.Int("episodes") ?? seasonUrls.Count;
                                        SetLocalizedStatusLine(() => Loc.Instance.Format("Status.SeasonStart", stepPrefix, episodes));
                                    }
                                    break;

                                case "episode_start":
                                    {
                                        var index = ev.Int("episode") ?? 0;
                                        var row = FindTargetRow(selectedRows, ev, isStart: true);
                                        if (row is not null) row.State = EpisodeState.Running;
                                        var code = row?.Code;
                                        SetLocalizedStatusLine(() => Loc.Instance.Format(
                                            "Status.DownloadingEp",
                                            stepPrefix,
                                            code ?? Loc.Instance.Format("Status.EpisodeFallback", index)));
                                    }
                                    break;

                                case "track_start":
                                case "track_done":
                                    {
                                        var running = selectedRows.FirstOrDefault(r => r.State == EpisodeState.Running);
                                        if (running is null) return;
                                        var title = ev.Str("title") ?? "";
                                        running.DetailKey = null;
                                        running.Detail = ev.Name == "track_done"
                                            ? title.Replace("Downloading ", "") + " ✓"
                                            : title.Replace("Downloading ", "") + "…";
                                    }
                                    break;

                                case "rate_limited":
                                    {
                                        var seconds = ev.Int("retry_in_s") ?? 0;
                                        SetLocalizedStatusLine(() => Loc.Instance.Format("Status.RateLimited", stepPrefix, seconds / 60, seconds % 60));
                                    }
                                    break;

                                case "episode_done":
                                    {
                                        var row = FindTargetRow(selectedRows, ev, isStart: false);
                                        var ok = ev.Bool("ok") == true;
                                        if (row is not null)
                                        {
                                            row.State = ok ? EpisodeState.Done : EpisodeState.Failed;
                                            if (ok)
                                            {
                                                if (!row.IsDirectUrl) row.IsOnDisk = true;
                                                row.ErrorKey = null;
                                                if (row.IsDirectUrl && string.IsNullOrEmpty(row.Detail))
                                                    row.Detail = "✓";
                                            }
                                            else
                                            {
                                                var (errText, errKey) = ResolveShortError(ev.Str("error"));
                                                row.ErrorKey = errKey;
                                                row.Error = errText;
                                            }
                                        }
                                        grandCompleted++;
                                        if (!ok) grandFailed++;
                                        ProgressPercent = grandTotal == 0 ? 0 : grandCompleted * 100.0 / grandTotal;

                                        // Stop the whole queue on the first entitlement refusal.
                                        if (!ok && !subscriptionBlocked && IsSubscriptionError(ev.Str("error")))
                                        {
                                            subscriptionBlocked = true;
                                            ProgressPercent = 0;
                                            var skippedText = Loc.Instance["Episodes.SkippedNoSub"];
                                            foreach (var (_, remainingRows) in batches)
                                            {
                                                foreach (var pending in remainingRows.Where(r => r.State == EpisodeState.Pending))
                                                {
                                                    pending.DetailKey = "Episodes.SkippedNoSub";
                                                    pending.Detail = skippedText;
                                                }
                                            }
                                            SetLocalizedStatusLine(() => Loc.Instance["Status.StoppedNoSub"]);
                                            AppendLog(Loc.Instance["Log.SubRefusedStop"]);
                                            CancelActiveRun();
                                        }
                                    }
                                    break;
                            }
                        },
                        () => stepPrefix + Loc.Instance["Cmd.Download"]);

                    if (batchCts.IsCancellationRequested && !subscriptionBlocked)
                    {
                        wasCancelled = true;
                        break;
                    }
                    if (dlResult is null || !dlResult.Ok)
                        anyProcessFailed = true;
                }
                finally
                {
                    if (urlFile is not null)
                    {
                        try { File.Delete(urlFile); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    }
                }
            }

            RunFailed = anyProcessFailed || grandFailed > 0;
            var finalCompleted = grandCompleted;
            var finalTotal = grandTotal;
            var finalFailed = grandFailed;
            var finalBatchCount = batches.Count;

            if (subscriptionBlocked)
            {
                SetLocalizedStatusLine(() => Loc.Instance["Status.StoppedNoSub"]);
            }
            else if (wasCancelled)
            {
                SetLocalizedStatusLine(() => Loc.Instance.Format("Status.BatchCancelled", finalCompleted, finalTotal));
            }
            else if (anyProcessFailed && finalFailed == 0)
            {
                SetLocalizedStatusLine(() => Loc.Instance.Format("Status.Error", Loc.Instance["Cmd.Download"]));
            }
            else if (finalBatchCount > 1)
            {
                SetLocalizedStatusLine(() => finalFailed > 0
                    ? Loc.Instance.Format("Status.BatchDoneMultiFail", finalBatchCount, finalFailed, finalCompleted, finalTotal)
                    : Loc.Instance.Format("Status.BatchDoneMultiOk", finalCompleted, finalTotal, finalBatchCount));
            }
            else
            {
                SetLocalizedStatusLine(() => finalFailed > 0
                    ? Loc.Instance.Format("Status.BatchDoneSingleFail", finalFailed, finalTotal)
                    : Loc.Instance.Format("Status.BatchDoneSingleOk", finalCompleted, finalTotal));
            }
        }
        finally
        {
            lock (_runLock)
            {
                if (ReferenceEquals(_batchCts, batchCts)) _batchCts = null;
            }
            batchCts.Dispose();
            IsBusy = false;

            if (grandFailed > 0 || wasCancelled) TempCleaner.Clean(TimeSpan.Zero);
            _settings.WvdPath = WvdPath;
            _settings.OutputDirectory = OutputDirectory;
            _settings.VideoQuality = SelectedVideoQuality;
            _settings.AudioQuality = SelectedAudioQuality;
            _settings.DelayMinutes = DelayMinutes;
            _settings.Language = Loc.Instance.CurrentLanguage;
            _settings.Save();

            RefreshDownloadedFlags();
            SyncSelectionState();
        }

        if (subscriptionBlocked && !_isShuttingDown)
        {
            SetLocalizedStatusLine(() => Loc.Instance["Status.StoppedNoSub"]);
            ShowSubscriptionMessage();
        }
    }

    private static EpisodeRow? FindTargetRow(List<EpisodeRow> selectedRows, CrdlEvent ev, bool isStart)
    {
        var preferredState = isStart ? EpisodeState.Pending : EpisodeState.Running;

        var id = ev.Str("id");
        if (!string.IsNullOrEmpty(id))
        {
            var byId = selectedRows.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase) && r.State == preferredState)
                ?? selectedRows.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));
            if (byId is not null) return byId;
        }

        var url = ev.Str("url");
        if (!string.IsNullOrEmpty(url))
        {
            var byUrl = selectedRows.FirstOrDefault(r => string.Equals(r.Url, url, StringComparison.OrdinalIgnoreCase) && r.State == preferredState)
                ?? selectedRows.FirstOrDefault(r => string.Equals(r.Url, url, StringComparison.OrdinalIgnoreCase));
            if (byUrl is not null) return byUrl;
        }

        var episodeNumber = ev.Int("episode") ?? 0;
        return selectedRows.FirstOrDefault(r => r.Episode == episodeNumber && r.State == preferredState)
            ?? selectedRows.FirstOrDefault(r => r.Episode == episodeNumber)
            ?? selectedRows.FirstOrDefault(r => r.State == preferredState);
    }

    private async Task<bool> WaitBetweenSeasonsAsync(
        TimeSpan delay,
        string nextSeasonLabel,
        int nextStep,
        int totalSteps,
        CancellationToken cancellation)
    {
        var remaining = (int)Math.Ceiling(delay.TotalSeconds);
        AppendLog(Loc.Instance.Format("Log.WaitBetweenSeasons", CrdlCommands.FormatDelay(delay), nextSeasonLabel, nextStep, totalSteps));
        while (remaining > 0)
        {
            var m = remaining / 60;
            var s = remaining % 60;
            SetLocalizedStatusLine(() => Loc.Instance.Format("Status.WaitingNextSeason", nextSeasonLabel, nextStep, totalSteps, m, s));
            try
            {
                await Task.Delay(1000, cancellation);
            }
            catch (OperationCanceledException)
            {
                AppendLog(Loc.Instance["Log.WaitCancelled"]);
                return false;
            }
            remaining--;
        }
        return true;
    }

    private void Cancel()
    {
        CancelActiveRun();
        AppendLog(Loc.Instance["Log.Cancelling"]);
    }

    public void Shutdown()
    {
        _isShuttingDown = true;
        Loc.Instance.LanguageChanged -= OnLanguageChanged;
        CancelActiveRun();
        if (_ownsCrClient) _crClient.Dispose();
    }

    private void CancelActiveRun()
    {
        CrdlRunner? runner;
        CancellationTokenSource? runCts;
        CancellationTokenSource? batchCts;
        lock (_runLock)
        {
            runner = _activeRunner;
            runCts = _runCts;
            batchCts = _batchCts;
        }

        runner?.Cancel();
        if (batchCts is not null)
        {
            try { batchCts.Cancel(); }
            catch (ObjectDisposedException) { }
        }
        if (runCts is not null)
        {
            try { runCts.Cancel(); }
            catch (ObjectDisposedException) { }
        }
    }

    /// <summary>
    /// Condenses the tool's error strings into something that fits in a row.
    /// The most common one is a missing premium entitlement, which is worth
    /// calling out plainly because no retry will ever fix it.
    /// </summary>
    private static string ShortError(string? error) => ResolveShortError(error).Text;

    private static (string Text, string? Key) ResolveShortError(string? error)
    {
        if (string.IsNullOrWhiteSpace(error))
            return (Loc.Instance["Err.Generic"], "Err.Generic");

        if (error.Contains("does not have access", StringComparison.OrdinalIgnoreCase))
            return (Loc.Instance["Err.NoSubscription"], "Err.NoSubscription");
        if (error.Contains("TOO_MANY_ACTIVE_STREAMS", StringComparison.OrdinalIgnoreCase))
            return (Loc.Instance["Err.TooManyStreams"], "Err.TooManyStreams");
        if (error.Contains("rate limit", StringComparison.OrdinalIgnoreCase))
            return (Loc.Instance["Err.RateLimit"], "Err.RateLimit");
        if (error.Contains("no license key", StringComparison.OrdinalIgnoreCase))
            return (Loc.Instance["Err.MissingDrmKey"], "Err.MissingDrmKey");
        if (error.Contains("PSSH", StringComparison.OrdinalIgnoreCase))
            return (Loc.Instance["Err.NoPssh"], "Err.NoPssh");

        var text = error.Length <= 60 ? error : error[..57] + "…";
        return (text, null);
    }

    // -------------------------------------------------------------------- misc

    private void PostToUi(Action action, DispatcherPriority priority = DispatcherPriority.Normal)
    {
        if (_isShuttingDown) return;
        var dispatcher = _dispatcher ?? Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
            return;

        if (dispatcher.CheckAccess())
        {
            try { action(); }
            catch (Exception ex) { App.WriteCrashLog("UIAction", ex); }
            return;
        }

        try
        {
            dispatcher.BeginInvoke(priority, new Action(() =>
            {
                if (_isShuttingDown) return;
                try { action(); }
                catch (Exception ex) { App.WriteCrashLog("UIAction", ex); }
            }));
        }
        catch (Exception ex) when (ex is TaskCanceledException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
        {
            // Window or Dispatcher is shutting down.
        }
    }

    private async Task FlushUiAsync(DispatcherPriority priority = DispatcherPriority.Normal)
    {
        if (_isShuttingDown) return;
        var dispatcher = _dispatcher ?? Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
            return;

        try
        {
            await dispatcher.InvokeAsync(() => { }, priority);
        }
        catch (Exception ex) when (ex is TaskCanceledException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
        {
        }
    }

    private void AppendLog(string line)
    {
        if (string.IsNullOrEmpty(line)) return;
        var clean = RedactSecrets(CrdlRunner.StripAnsi(line));
        lock (_logLock)
        {
            _log.AppendLine($"[{DateTime.Now:HH:mm:ss}] {clean}");
            // Cap the buffer so a multi-hour season does not grow without bound.
            if (_log.Length > 400_000)
                _log.Remove(0, _log.Length - 300_000);
        }

        if (_isShuttingDown) return;
        if (Interlocked.Exchange(ref _logFlushPending, 1) == 0)
        {
            var dispatcher = _dispatcher ?? Application.Current?.Dispatcher;
            if (dispatcher is null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
            {
                Interlocked.Exchange(ref _logFlushPending, 0);
                return;
            }

            PostToUi(() =>
            {
                Interlocked.Exchange(ref _logFlushPending, 0);
                string text;
                lock (_logLock) text = _log.ToString();
                LogText = text;
            }, DispatcherPriority.Background);
        }
    }

    private string RedactSecrets(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var result = text;
        var cookie = _cookieInput.Trim();
        if (cookie.Length >= 8)
            result = result.Replace(cookie, "***", StringComparison.Ordinal);
        result = EtpRtCookieParamRegex().Replace(result, "$1***");
        result = BearerTokenRegex().Replace(result, "$1***");
        return result;
    }

    private static string FormatArgsForLog(IReadOnlyList<string> args) =>
        CrdlCommands.FormatArgsForLog(args);

    private void RaiseAllCanExecute()
    {
        // Called from property setters that the constructor reaches before the
        // commands are assigned, so every one of these has to tolerate null.
        if (TestCookieCommand is null) return;

        RefreshCapabilitiesCommand.RaiseCanExecuteChanged();
        TestCookieCommand.RaiseCanExecuteChanged();
        TestDeviceCommand.RaiseCanExecuteChanged();
        TestDeviceLicenseCommand.RaiseCanExecuteChanged();
        SearchCommand.RaiseCanExecuteChanged();
        LoadSeriesCommand.RaiseCanExecuteChanged();
        DownloadCommand.RaiseCanExecuteChanged();
        CancelCommand.RaiseCanExecuteChanged();
        CleanTempCommand.RaiseCanExecuteChanged();
        UseUrlCommand.RaiseCanExecuteChanged();
        SelectAllSeasonCommand.RaiseCanExecuteChanged();
        SelectMissingSeasonCommand.RaiseCanExecuteChanged();
        ClearSeasonSelectionCommand.RaiseCanExecuteChanged();
        ClearAllQueueCommand.RaiseCanExecuteChanged();
        RefreshSeasonCommand.RaiseCanExecuteChanged();
    }

    private static string DefaultOutputDirectory()
    {
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        return Path.Combine(string.IsNullOrEmpty(docs) ? Path.GetTempPath() : docs, "Crunchyroll");
    }
}
