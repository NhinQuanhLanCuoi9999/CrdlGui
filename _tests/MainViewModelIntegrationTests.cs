using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using CrdlGui.Models;
using CrdlGui.Services;
using CrdlGui.ViewModels;
using Xunit;

namespace CrdlGui.Tests;

[CollectionDefinition("WpfApp", DisableParallelization = true)]
public sealed class WpfAppCollectionDefinition
{
}

[Collection("WpfApp")]
public sealed class MainViewModelIntegrationTests
{
    private static readonly string AppDataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CrdlGui");

    private static readonly string CookieFilePath = Path.Combine(AppDataDir, "cookie.bin");
    private static readonly string SettingsFilePath = Path.Combine(AppDataDir, "settings.json");

    private sealed class RecordingHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;
        public List<string> Urls { get; } = new();

        public RecordingHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Urls.Add(request.RequestUri?.ToString() ?? "");
            return Task.FromResult(_responder(request));
        }
    }

    private static readonly Lazy<Dispatcher> SharedStaDispatcher = new(() =>
    {
        Dispatcher? created = null;
        using var ready = new ManualResetEventSlim(false);
        var uiThread = new Thread(() =>
        {
            if (Application.Current is null)
            {
                _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            }
            created = Application.Current!.Dispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(created));
            ready.Set();
            Dispatcher.Run();
        })
        {
            IsBackground = true,
            Name = "WpfTestStaThread"
        };
        uiThread.SetApartmentState(ApartmentState.STA);
        uiThread.Start();
        ready.Wait();
        return created!;
    });

    private static void RunOnStaDispatcher(Func<Task> body)
    {
        var dispatcher = SharedStaDispatcher.Value;
        Task? innerTask = null;
        dispatcher.Invoke(() => { innerTask = body(); });
        innerTask!.GetAwaiter().GetResult();
    }

    private static IDisposable PreserveUserLocalAppData()
    {
        var hadCookie = File.Exists(CookieFilePath);
        var cookieBytes = hadCookie ? File.ReadAllBytes(CookieFilePath) : null;
        var hadSettings = File.Exists(SettingsFilePath);
        var settingsBytes = hadSettings ? File.ReadAllBytes(SettingsFilePath) : null;
        var prevLang = Loc.Instance.CurrentLanguage;

        return new RestoreScope(() =>
        {
            Loc.Instance.CurrentLanguage = prevLang;
            if (hadCookie)
            {
                Directory.CreateDirectory(AppDataDir);
                File.WriteAllBytes(CookieFilePath, cookieBytes!);
            }
            else if (File.Exists(CookieFilePath))
            {
                File.Delete(CookieFilePath);
            }

            if (hadSettings)
            {
                Directory.CreateDirectory(AppDataDir);
                File.WriteAllBytes(SettingsFilePath, settingsBytes!);
            }
            else if (File.Exists(SettingsFilePath))
            {
                File.Delete(SettingsFilePath);
            }
        });
    }

    private sealed class RestoreScope(Action onDispose) : IDisposable
    {
        public void Dispose() => onDispose();
    }

    private static async Task WaitUntilIdleAsync(MainViewModel vm)
    {
        for (var i = 0; i < 200; i++)
        {
            if (!vm.IsBusy) return;
            await Task.Delay(25);
        }
        throw new TimeoutException("MainViewModel remained busy.");
    }

    [Fact]
    public void EpisodeRow_IsDirectUrl_RendersUrlCode()
    {
        var row = new EpisodeRow
        {
            Id = "GSER1",
            IsDirectUrl = true,
            Season = 0,
            Episode = 0,
            Title = "https://www.crunchyroll.com/series/GSER1/demo",
            Url = "https://www.crunchyroll.com/series/GSER1/demo"
        };

        Assert.Equal("URL", row.Code);
        Assert.Equal("URL  https://www.crunchyroll.com/series/GSER1/demo", row.Display);
    }

    [Fact]
    public void MainViewModel_Pr86CliFirst_PrefersCliForAuthSearchAndListWithoutHittingCrunchyrollClient()
    {
        using var _ = PreserveUserLocalAppData();
        var tempDir = Directory.CreateTempSubdirectory("vm-cli-first-");
        try
        {
            var mockCli = Path.Combine(tempDir.FullName, "mock-pr86.cmd");
            File.WriteAllText(mockCli, """
                @echo off
                for %%A in (%*) do (
                  if "%%~A"=="--check-auth" goto do_auth
                  if "%%~A"=="--search" goto do_search
                  if "%%~A"=="--list" goto do_list
                )
                exit /b 1
                :do_auth
                echo {"event":"check","check":"auth","ok":true,"premium":true,"country":"US"}
                exit /b 0
                :do_search
                echo {"event":"search_result","id":"GSER1","title":"Cli Series","slug":"cli-series","url":"https://www.crunchyroll.com/series/GSER1/cli-series"}
                exit /b 0
                :do_list
                for %%A in (%*) do (
                  echo %%~A | findstr /b "season/" >nul && goto do_eps
                )
                echo {"event":"season","id":"GSEA1","season_number":1,"series_id":"GSER1"}
                exit /b 0
                :do_eps
                echo {"event":"episode","id":"GEP1","season":1,"episode":1,"title":"Cli Ep 1","slug":"cli-ep-1","url":"https://www.crunchyroll.com/watch/GEP1/cli-ep-1","series_id":"GSER1","audio":["ja-JP"],"subs":["en-US"]}
                exit /b 0
                """);

            var caps = CrdlCapabilities.ParseHelpOutput(
                "  -check\n  -check-auth\n  -check-license\n  -search string\n  -list string\n  -wvd string\n  -json-progress\n  -output-dir string\n  -file string\n  -url string\n",
                exitCode: 2,
                executablePath: mockCli);

            using var handler = new RecordingHttpHandler(_ =>
                throw new InvalidOperationException("HTTP client must NOT be called when PR #86 CLI flags are supported!"));
            using var client = new CrunchyrollClient(handler);

            RunOnStaDispatcher(async () =>
            {
                Loc.Instance.CurrentLanguage = "en";
                var vm = new MainViewModel(client, caps);
                try
                {
                    vm.CookieInput = "cli-cookie-123456";

                    vm.TestCookieCommand.Execute(null);
                    await WaitUntilIdleAsync(vm);
                    Assert.True(vm.CookieOk);
                    Assert.True(vm.CookiePremium);
                    Assert.Contains("US", vm.CookieStatus);

                    vm.SearchQuery = "cli";
                    vm.SearchCommand.Execute(null);
                    await WaitUntilIdleAsync(vm);
                    var hit = Assert.Single(vm.SearchResults);
                    Assert.Equal("GSER1", hit.Id);

                    vm.SelectedSearchHit = hit;
                    vm.LoadSeriesCommand.Execute(null);
                    await WaitUntilIdleAsync(vm);
                    Assert.Single(vm.Seasons);
                    var ep = Assert.Single(vm.EpisodeRows);
                    Assert.Equal("GEP1", ep.Id);
                    Assert.Equal("Cli Ep 1", ep.Title);
                    Assert.Empty(handler.Urls);
                }
                finally
                {
                    vm.Shutdown();
                }
            });
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void MainViewModel_CloudflareChallenge_PreservesSavedCookie_AndEnablesDirectUrlDownload()
    {
        using var _ = PreserveUserLocalAppData();
        var root = Directory.CreateTempSubdirectory("vm-cf-direct-");
        try
        {
            var outDir = Path.Combine(root.FullName, "out");
            var wvdPath = Path.Combine(root.FullName, "dev.wvd");
            Directory.CreateDirectory(outDir);
            File.WriteAllText(wvdPath, "wvd");

            var mock160 = Path.Combine(root.FullName, "mock-160.cmd");
            File.WriteAllText(mock160, """
                @echo off
                for %%A in (%*) do (
                  if "%%~A"=="--json-progress" exit /b 2
                  if "%%~A"=="--wvd" exit /b 2
                  if "%%~A"=="--output-dir" exit /b 2
                )
                echo === [1/1] https://www.crunchyroll.com/series/GSER77/direct-show ===
                echo Downloading season 1 of Direct Show (1 episodes)
                echo Downloading: First Ep (S01E01) from Direct Show
                mkdir "Direct Show" 2>nul
                echo mkv> "Direct Show\Direct Show S01E01 - First Ep [1080p].mkv"
                echo Download finished! Output file: Direct Show\Direct Show S01E01 - First Ep [1080p].mkv
                exit /b 0
                """);

            var legacyCaps = CrdlCapabilities.ParseHelpOutput(
                "  -file string\n  -url string\n  -etp-rt string\n",
                exitCode: 2,
                executablePath: mock160);

            const string cfHtml = "<!DOCTYPE html><html><head><title>Just a moment...</title></head><body>cf</body></html>";
            var returnInvalidGrant = false;

            using var handler = new RecordingHttpHandler(_ =>
            {
                if (returnInvalidGrant)
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest)
                    {
                        Content = new StringContent("{\"error\":\"invalid_grant\",\"error_description\":\"expired\"}", Encoding.UTF8, "application/json")
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.Forbidden)
                {
                    Content = new StringContent(cfHtml, Encoding.UTF8, "text/html")
                };
            });
            using var client = new CrunchyrollClient(handler);

            // Seed a saved cookie on disk via SecureStore to verify Cloudflare does not wipe it.
            SecureStore.SaveCookie("persisted-cookie-abcdef");
            Assert.Equal("persisted-cookie-abcdef", SecureStore.LoadCookie());

            RunOnStaDispatcher(async () =>
            {
                Loc.Instance.CurrentLanguage = "en";
                var vm = new MainViewModel(client, legacyCaps);
                try
                {
                    vm.CookieInput = "persisted-cookie-abcdef";
                    vm.WvdPath = wvdPath;
                    vm.OutputDirectory = outDir;

                    // 1) Cloudflare 403 during TestCookie must NOT wipe saved cookie or leak raw HTML.
                    vm.TestCookieCommand.Execute(null);
                    await WaitUntilIdleAsync(vm);
                    Assert.False(vm.CookieOk);
                    Assert.Equal("#E5B24C", vm.CookieStatusBrush);
                    Assert.Equal("persisted-cookie-abcdef", SecureStore.LoadCookie());
                    Assert.DoesNotContain("<!DOCTYPE", vm.CookieStatus);
                    Assert.DoesNotContain("<!DOCTYPE", vm.LogText);

                    // 2) UseTypedUrlAsync hits Cloudflare -> enqueues selectable Direct URL row + enables Download.
                    vm.ManualUrl = "https://www.crunchyroll.com/series/GSER77/direct-show?utm=1";
                    vm.UseUrlCommand.Execute(null);
                    await WaitUntilIdleAsync(vm);

                    var directRow = Assert.Single(vm.EpisodeRows);
                    Assert.True(directRow.IsDirectUrl);
                    Assert.True(directRow.IsSelected);
                    Assert.Equal("URL", directRow.Code);
                    Assert.Equal("https://www.crunchyroll.com/series/GSER77/direct-show", directRow.Url);
                    Assert.Contains("Direct URL", vm.SeasonSummary);
                    Assert.Contains("Direct URL", vm.QueueSummary);
                    Assert.True(vm.DownloadCommand.CanExecute(null));

                    // 3) Download executes upstream 1.6.0 compat, relocates MKV, marks Direct URL row Done.
                    vm.DownloadCommand.Execute(null);
                    await WaitUntilIdleAsync(vm);
                    Assert.False(vm.RunFailed);
                    Assert.Equal(EpisodeState.Done, directRow.State);
                    Assert.True(File.Exists(OutputNaming.ExpectedPath(outDir, "Direct Show", 1, 1, "First Ep", "1080p")));

                    // 4) Genuine 400 invalid_grant DOES clear saved cookie.
                    returnInvalidGrant = true;
                    vm.TestCookieCommand.Execute(null);
                    await WaitUntilIdleAsync(vm);
                    Assert.False(vm.CookieOk);
                    Assert.Equal("#F06A6A", vm.CookieStatusBrush);
                    Assert.Null(SecureStore.LoadCookie());
                }
                finally
                {
                    vm.Shutdown();
                }
            });
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
