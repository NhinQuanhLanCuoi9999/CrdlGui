using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using CrdlGui.Services;
using Xunit;

namespace CrdlGui.Tests;

public sealed class CrunchyrollClientTests
{
    private const string SecretCookie = "super-secret-etp-rt-cookie-value-987654";

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, int, Task<HttpResponseMessage>> _handler;
        private int _calls;

        public List<(HttpMethod Method, string Url, string? Auth, string? Cookie, string? Body)> Requests { get; } = new();

        public StubHttpHandler(Func<HttpRequestMessage, int, Task<HttpResponseMessage>> handler)
        {
            _handler = handler;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var idx = Interlocked.Increment(ref _calls);
            var body = request.Content is not null
                ? await request.Content.ReadAsStringAsync(cancellationToken)
                : null;
            var auth = request.Headers.Authorization?.ToString();
            var cookie = request.Headers.TryGetValues("Cookie", out var vals) ? string.Join("; ", vals) : null;

            Requests.Add((request.Method, request.RequestUri?.ToString() ?? "", auth, cookie, body));
            return await _handler(request, idx);
        }
    }

    private static string MakeJwt(object payloadObj)
    {
        var header = Base64Url(Encoding.UTF8.GetBytes("{\"alg\":\"RS256\",\"typ\":\"JWT\"}"));
        var payload = Base64Url(JsonSerializer.SerializeToUtf8Bytes(payloadObj));
        return $"{header}.{payload}.fakesig";
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static HttpResponseMessage JsonResponse(HttpStatusCode code, object obj) =>
        new(code)
        {
            Content = new StringContent(JsonSerializer.Serialize(obj), Encoding.UTF8, "application/json")
        };

    [Fact]
    public async Task CheckAuthAsync_PremiumAndNonPremiumClaims_ParsesJwtCorrectly()
    {
        var exp = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds();
        var premiumJwt = MakeJwt(new
        {
            benefits = new[] { "cr_premium", "cr_fan_pack" },
            country = "US",
            profile_type = "main",
            etp_user_id = "usr-123",
            account_id = "acc-456",
            exp
        });

        using var handler = new StubHttpHandler((_, _) => Task.FromResult(JsonResponse(HttpStatusCode.OK, new
        {
            access_token = premiumJwt,
            account_id = "acc-456"
        })));

        using var client = new CrunchyrollClient(handler);
        var res = await client.CheckAuthAsync(SecretCookie);

        Assert.True(res.Ok);
        Assert.True(res.Premium);
        Assert.Equal("US", res.Country);
        Assert.Equal("main", res.ProfileType);
        Assert.Equal("usr-123", res.UserId);
        Assert.Equal("acc-456", res.AccountId);
        Assert.Contains("cr_premium", res.Benefits);
        Assert.NotNull(res.AccessExpiresUtc);

        var ev = res.ToCheckEvent();
        Assert.Equal("auth", ev.Check);
        Assert.True(ev.Ok);
        Assert.Equal("true", ev.Get("premium"));
        Assert.Equal("US", ev.Get("country"));

        // Non-premium JWT (even with unrelated benefit)
        var freeJwt = MakeJwt(new
        {
            benefits = new[] { "free_tier_only" },
            country = "VN",
            etp_user_id = "usr-free",
            exp
        });

        using var freeHandler = new StubHttpHandler((_, _) => Task.FromResult(JsonResponse(HttpStatusCode.OK, new
        {
            access_token = freeJwt
        })));
        using var freeClient = new CrunchyrollClient(freeHandler);
        var freeRes = await freeClient.CheckAuthAsync(SecretCookie);

        Assert.True(freeRes.Ok);
        Assert.False(freeRes.Premium);
        Assert.Equal("VN", freeRes.Country);
        Assert.Equal("false", freeRes.ToCheckEvent().Get("premium"));

        // Verify token POST form & cookie header
        Assert.Single(handler.Requests);
        var req = handler.Requests[0];
        Assert.Equal(HttpMethod.Post, req.Method);
        Assert.Contains("/auth/v1/token", req.Url);
        Assert.Contains("grant_type=etp_rt_cookie", req.Body);
        Assert.Contains($"etp_rt={SecretCookie}", req.Cookie);
    }

    [Fact]
    public async Task CheckAuthAsync_Http400InvalidGrant_ReturnsRejectedResultWithoutCookieLeak()
    {
        using var handler = new StubHttpHandler((_, _) => Task.FromResult(JsonResponse(HttpStatusCode.BadRequest, new
        {
            error = "invalid_grant",
            error_description = $"expired etp_rt cookie {SecretCookie}"
        })));

        using var client = new CrunchyrollClient(handler);
        var res = await client.CheckAuthAsync(SecretCookie);

        Assert.False(res.Ok);
        Assert.False(res.Premium);
        Assert.Equal(400, res.StatusCode);
        Assert.Contains("invalid_grant", res.Error);
        Assert.DoesNotContain(SecretCookie, res.Error);
        Assert.DoesNotContain(SecretCookie, res.Detail);
    }

    [Fact]
    public async Task AuthenticatedCalls_Http401_RefreshesTokenOnceAndRetries()
    {
        var token1 = MakeJwt(new { benefits = new[] { "cr_premium" }, country = "US" });
        var token2 = MakeJwt(new { benefits = new[] { "cr_premium" }, country = "US", refreshed = true });
        var tokenCalls = 0;
        var searchCalls = 0;

        using var handler = new StubHttpHandler((req, _) =>
        {
            var url = req.RequestUri!.ToString();
            if (url.Contains("/auth/v1/token"))
            {
                tokenCalls++;
                var tok = tokenCalls == 1 ? token1 : token2;
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new { access_token = tok }));
            }

            if (url.Contains("/discover/search"))
            {
                searchCalls++;
                if (searchCalls == 1)
                {
                    Assert.Equal($"Bearer {token1}", req.Headers.Authorization?.ToString());
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
                }
                Assert.Equal($"Bearer {token2}", req.Headers.Authorization?.ToString());
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new
                {
                    data = new[]
                    {
                        new
                        {
                            type = "series",
                            items = new[]
                            {
                                new { id = "GYZJ43JMR", type = "series", title = "Slime", slug_title = "slime" }
                            }
                        }
                    }
                }));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        using var client = new CrunchyrollClient(handler);
        var hits = await client.SearchSeriesAsync("slime", 10, SecretCookie);

        Assert.Equal(2, tokenCalls);
        Assert.Equal(2, searchCalls);
        Assert.Single(hits);
        Assert.Equal("GYZJ43JMR", hits[0].Id);
    }

    [Fact]
    public async Task AuthenticatedCalls_Double401_FailsWithoutInfiniteRefreshLoop()
    {
        var tokenCalls = 0;
        var apiCalls = 0;

        using var handler = new StubHttpHandler((req, _) =>
        {
            if (req.RequestUri!.ToString().Contains("/auth/v1/token"))
            {
                tokenCalls++;
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new
                {
                    access_token = MakeJwt(new { seq = tokenCalls })
                }));
            }

            apiCalls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        });

        using var client = new CrunchyrollClient(handler);
        var ex = await Assert.ThrowsAsync<CrunchyrollApiException>(() =>
            client.SearchSeriesAsync("slime", 10, SecretCookie));

        Assert.Equal(HttpStatusCode.Unauthorized, ex.StatusCode);
        Assert.True(ex.IsAuthRejected);
        Assert.Equal(2, tokenCalls);
        Assert.Equal(2, apiCalls);
    }

    [Fact]
    public async Task SearchSeriesAsync_DeduplicatesTopResultsAndFiltersNonSeries()
    {
        var token = MakeJwt(new { benefits = new[] { "cr_premium" } });
        using var handler = new StubHttpHandler((req, _) =>
        {
            if (req.RequestUri!.ToString().Contains("/auth/v1/token"))
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new { access_token = token }));

            return Task.FromResult(JsonResponse(HttpStatusCode.OK, new
            {
                data = new object[]
                {
                    new
                    {
                        type = "top_results",
                        items = new object[]
                        {
                            new
                            {
                                id = "G1",
                                type = "series",
                                title = "Frieren",
                                slug_title = "frieren",
                                images = new
                                {
                                    poster_tall = new[] { new[] { new { source = "https://img/frieren.jpg" } } }
                                }
                            },
                            new { id = "EP1", type = "episode", title = "Not A Series", slug_title = "ep1" }
                        }
                    },
                    new
                    {
                        type = "series",
                        items = new object[]
                        {
                            new { id = "G1", type = "series", title = "Frieren Duplicate", slug_title = "frieren" },
                            new { id = "G2", type = "series", title = "86", slug_title = "86-eighty-six" }
                        }
                    }
                }
            }));
        });

        using var client = new CrunchyrollClient(handler);
        var hits = await client.SearchSeriesAsync("frieren", 25, SecretCookie);

        Assert.Equal(2, hits.Count);
        Assert.Equal("G1", hits[0].Id);
        Assert.Equal("Frieren", hits[0].Title);
        Assert.Equal("https://www.crunchyroll.com/series/G1/frieren", hits[0].Url);
        Assert.Equal("https://img/frieren.jpg", hits[0].Poster);
        Assert.Equal("G2", hits[1].Id);
        Assert.Equal("https://www.crunchyroll.com/series/G2/86-eighty-six", hits[1].Url);
    }

    [Fact]
    public async Task ListSeasonsAndResolveContent_HandlesSeriesAndWatchUrls()
    {
        var token = MakeJwt(new { benefits = new[] { "cr_premium" } });
        using var handler = new StubHttpHandler((req, _) =>
        {
            var url = req.RequestUri!.ToString();
            if (url.Contains("/auth/v1/token"))
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new { access_token = token }));

            if (url.Contains("/cms/objects/G_EP_WATCH"))
            {
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new
                {
                    data = new[]
                    {
                        new
                        {
                            id = "G_EP_WATCH",
                            type = "episode",
                            title = "Undertaker",
                            slug_title = "undertaker",
                            episode_metadata = new
                            {
                                series_id = "G_SERIES_86",
                                series_title = "86 EIGHTY-SIX",
                                season_id = "G_SEASON_1",
                                season_number = 1,
                                episode_number = 1
                            }
                        }
                    }
                }));
            }

            if (url.Contains("/cms/series/G_SERIES_86/seasons"))
            {
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new
                {
                    data = new[]
                    {
                        new { id = "G_SEASON_1", season_number = 1 },
                        new { id = "G_SEASON_2", season_number = 2 }
                    }
                }));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        using var client = new CrunchyrollClient(handler);

        // /watch/ URL resolves via /cms/objects/{id} -> parent series_id -> seasons
        var fromWatch = await client.ListSeasonsAsync(
            "https://www.crunchyroll.com/fr/watch/G_EP_WATCH/undertaker?t=10",
            SecretCookie);
        Assert.Equal(2, fromWatch.Count);
        Assert.Equal("G_SEASON_1", fromWatch[0].Id);
        Assert.Equal("G_SERIES_86", fromWatch[0].SeriesId);

        // Bare episode ID that 404s on /series/{id}/seasons also falls back to /objects/{id}
        var fromBareWatch = await client.ListSeasonsAsync("G_EP_WATCH", SecretCookie);
        Assert.Equal(2, fromBareWatch.Count);

        // Direct /series/ URL goes straight to /seasons
        var fromSeries = await client.ListSeasonsAsync(
            "https://www.crunchyroll.com/series/G_SERIES_86/86-eighty-six",
            SecretCookie);
        Assert.Equal(2, fromSeries.Count);

        var resolved = await client.ResolveContentAsync(
            "https://www.crunchyroll.com/watch/G_EP_WATCH/undertaker",
            SecretCookie);
        Assert.NotNull(resolved);
        Assert.Equal("episode", resolved!.ContentType);
        Assert.Equal("G_SERIES_86", resolved.SeriesId);
        Assert.Equal("86 EIGHTY-SIX", resolved.SeriesTitle);
        Assert.Equal(1, resolved.SeasonNumber);
        Assert.Equal(1, resolved.EpisodeNumber);
    }

    [Fact]
    public async Task ListEpisodesAsync_ExtractsAudioSubsAndAudioGuid()
    {
        var token = MakeJwt(new { benefits = new[] { "cr_premium" } });
        using var handler = new StubHttpHandler((req, _) =>
        {
            var url = req.RequestUri!.ToString();
            if (url.Contains("/auth/v1/token"))
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new { access_token = token }));

            if (url.Contains("/cms/seasons/G_SEASON_1/episodes"))
            {
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new
                {
                    data = new[]
                    {
                        new
                        {
                            id = "GEP01",
                            season_number = 1,
                            episode_number = 1,
                            title = "Undertaker",
                            slug_title = "undertaker",
                            series_id = "G_SERIES_86",
                            versions = new[]
                            {
                                new { audio_locale = "ja-JP", guid = "GEP01" },
                                new { audio_locale = "en-US", guid = "GEP01_EN" }
                            },
                            subtitle_locales = new[] { "en-US", "vi-VN", "fr-FR" }
                        }
                    }
                }));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        using var client = new CrunchyrollClient(handler);
        var eps = await client.ListEpisodesAsync("G_SEASON_1", SecretCookie);

        var ep = Assert.Single(eps);
        Assert.Equal("GEP01", ep.Id);
        Assert.Equal(1, ep.Season);
        Assert.Equal(1, ep.Episode);
        Assert.Equal("Undertaker", ep.Title);
        Assert.Equal("undertaker", ep.Slug);
        Assert.Equal("G_SERIES_86", ep.SeriesId);
        Assert.Equal("https://www.crunchyroll.com/watch/GEP01/undertaker", ep.Url);
        Assert.Equal(new[] { "ja-JP", "en-US" }, ep.Audio);
        Assert.Equal("GEP01", ep.AudioGuid["ja-JP"]);
        Assert.Equal("GEP01_EN", ep.AudioGuid["en-US"]);
        Assert.Equal(new[] { "en-US", "vi-VN", "fr-FR" }, ep.Subs);
    }

    [Fact]
    public async Task ErrorPaths_NeverLeakCookieOrAccessToken()
    {
        const string secretAccessToken = "eyJhbGciOiJSUzI1NiJ9.super_secret_access_token_payload_12345.sig";

        using var handler = new StubHttpHandler((req, _) =>
        {
            var url = req.RequestUri!.ToString();
            if (url.Contains("/auth/v1/token"))
            {
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new
                {
                    access_token = secretAccessToken
                }));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)
            {
                Content = new StringContent(
                    $"upstream failure cookie={SecretCookie} Authorization: Bearer {secretAccessToken} raw={secretAccessToken}",
                    Encoding.UTF8,
                    "text/plain")
            });
        });

        using var client = new CrunchyrollClient(handler);

        var searchEx = await Assert.ThrowsAsync<CrunchyrollApiException>(() =>
            client.SearchSeriesAsync("test", 5, SecretCookie));
        Assert.DoesNotContain(SecretCookie, searchEx.Message);
        Assert.DoesNotContain(secretAccessToken, searchEx.Message);

        var seasonsEx = await Assert.ThrowsAsync<CrunchyrollApiException>(() =>
            client.ListSeasonsAsync("GSERIES1", SecretCookie));
        Assert.DoesNotContain(SecretCookie, seasonsEx.Message);
        Assert.DoesNotContain(secretAccessToken, seasonsEx.Message);

        var episodesEx = await Assert.ThrowsAsync<CrunchyrollApiException>(() =>
            client.ListEpisodesAsync("GSEASON1", SecretCookie));
        Assert.DoesNotContain(SecretCookie, episodesEx.Message);
        Assert.DoesNotContain(secretAccessToken, episodesEx.Message);

        var resolveEx = await Assert.ThrowsAsync<CrunchyrollApiException>(() =>
            client.ResolveContentAsync("https://www.crunchyroll.com/watch/GEP1", SecretCookie));
        Assert.DoesNotContain(SecretCookie, resolveEx.Message);
        Assert.DoesNotContain(secretAccessToken, resolveEx.Message);
    }

    [Fact]
    public async Task NetworkException_MasksCookieAndToken()
    {
        const string secretAccessToken = "token-in-exception-9999";

        using var handler = new StubHttpHandler((req, _) =>
        {
            if (req.RequestUri!.ToString().Contains("/auth/v1/token"))
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new { access_token = secretAccessToken }));

            throw new HttpRequestException($"Transport failed with cookie {SecretCookie} and token {secretAccessToken}");
        });

        using var client = new CrunchyrollClient(handler);
        var ex = await Assert.ThrowsAsync<CrunchyrollApiException>(() =>
            client.SearchSeriesAsync("test", 5, SecretCookie));

        Assert.DoesNotContain(SecretCookie, ex.Message);
        Assert.DoesNotContain(secretAccessToken, ex.Message);
    }

    [Fact]
    public async Task CheckAuthAsync_Cloudflare403HtmlChallenge_SetsBlockedFlagAndOmitsHtml()
    {
        const string cfHtml = "<!DOCTYPE html><html lang=\"en-US\"><head><title>Just a moment...</title></head><body><script src=\"/cdn-cgi/challenge-platform/h/b/orchestrate\"></script></body></html>";

        using var handler = new StubHttpHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = new StringContent(cfHtml, Encoding.UTF8, "text/html")
        }));

        using var client = new CrunchyrollClient(handler);
        var res = await client.CheckAuthAsync(SecretCookie);

        Assert.False(res.Ok);
        Assert.True(res.IsBlockedByChallenge);
        Assert.False(res.IsAuthRejected);
        Assert.Equal(403, res.StatusCode);
        Assert.DoesNotContain("<!DOCTYPE", res.Error ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<html", res.Error ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Just a moment", res.Detail ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Cloudflare", res.Error ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Equal("true", res.ToCheckEvent().Get("blocked_by_challenge"));
    }

    [Fact]
    public async Task CheckAuthAsync_CfMitigated503Header_SetsBlockedFlagWithoutAuthRejection()
    {
        using var handler = new StubHttpHandler((_, _) =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            {
                Content = new StringContent("Checking if the site connection is secure", Encoding.UTF8, "text/plain")
            };
            resp.Headers.TryAddWithoutValidation("cf-mitigated", "challenge");
            return Task.FromResult(resp);
        });

        using var client = new CrunchyrollClient(handler);
        var res = await client.CheckAuthAsync(SecretCookie);

        Assert.False(res.Ok);
        Assert.True(res.IsBlockedByChallenge);
        Assert.False(res.IsAuthRejected);
        Assert.Equal(503, res.StatusCode);
    }

    [Fact]
    public async Task CheckAuthAsync_JsonInvalidGrant_SetsAuthRejectedTrueAndBlockedFalse()
    {
        using var handler = new StubHttpHandler((_, _) => Task.FromResult(JsonResponse(HttpStatusCode.Forbidden, new
        {
            error = "invalid_grant",
            error_description = "cookie revoked"
        })));

        using var client = new CrunchyrollClient(handler);
        var res = await client.CheckAuthAsync(SecretCookie);

        Assert.False(res.Ok);
        Assert.False(res.IsBlockedByChallenge);
        Assert.True(res.IsAuthRejected);
        Assert.Equal(403, res.StatusCode);
    }

    [Fact]
    public async Task MetadataEndpoints_CloudflareChallenge_ThrowWithBlockedFlagAndNoRawHtml()
    {
        var token = MakeJwt(new { benefits = new[] { "cr_premium" } });
        const string cfHtml = "<!DOCTYPE html><html><head><title>Just a moment...</title></head><body>Enable JavaScript and cookies to continue</body></html>";

        using var handler = new StubHttpHandler((req, _) =>
        {
            if (req.RequestUri!.ToString().Contains("/auth/v1/token"))
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new { access_token = token }));

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)
            {
                Content = new StringContent(cfHtml, Encoding.UTF8, "text/html")
            });
        });

        using var client = new CrunchyrollClient(handler);

        var ex1 = await Assert.ThrowsAsync<CrunchyrollApiException>(() => client.SearchSeriesAsync("slime", 10, SecretCookie));
        var ex2 = await Assert.ThrowsAsync<CrunchyrollApiException>(() => client.ResolveContentAsync("https://www.crunchyroll.com/watch/GEP1", SecretCookie));
        var ex3 = await Assert.ThrowsAsync<CrunchyrollApiException>(() => client.ListSeasonsAsync("GSER1", SecretCookie));
        var ex4 = await Assert.ThrowsAsync<CrunchyrollApiException>(() => client.ListEpisodesAsync("GSEA1", SecretCookie));

        foreach (var ex in new[] { ex1, ex2, ex3, ex4 })
        {
            Assert.True(ex.IsBlockedByChallenge);
            Assert.False(ex.IsAuthRejected);
            Assert.Equal(HttpStatusCode.Forbidden, ex.StatusCode);
            Assert.DoesNotContain("<!DOCTYPE", ex.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("<html", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task MetadataEndpoint_Http401WithCfMitigated_ThrowsChallengeWithoutRefreshing()
    {
        var tokenCalls = 0;
        var token = MakeJwt(new { benefits = new[] { "cr_premium" } });

        using var handler = new StubHttpHandler((req, _) =>
        {
            if (req.RequestUri!.ToString().Contains("/auth/v1/token"))
            {
                tokenCalls++;
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new { access_token = token }));
            }

            var resp = new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent("<html><title>Just a moment...</title></html>", Encoding.UTF8, "text/html")
            };
            resp.Headers.TryAddWithoutValidation("cf-mitigated", "challenge");
            return Task.FromResult(resp);
        });

        using var client = new CrunchyrollClient(handler);
        var ex = await Assert.ThrowsAsync<CrunchyrollApiException>(() => client.SearchSeriesAsync("slime", 10, SecretCookie));

        Assert.True(ex.IsBlockedByChallenge);
        Assert.False(ex.IsAuthRejected);
        Assert.Equal(1, tokenCalls);
    }

    [Fact]
    public async Task MetadataEndpoint_HtmlErrorBodies_NeverDumpRawHtml()
    {
        var token = MakeJwt(new { benefits = new[] { "cr_premium" } });
        var mediaType = "text/plain";
        using var handler = new StubHttpHandler((req, _) =>
        {
            if (req.RequestUri!.ToString().Contains("/auth/v1/token"))
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new { access_token = token }));

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)
            {
                Content = new StringContent("<!DOCTYPE html><html><body>500 Bad Gateway <secret></body></html>", Encoding.UTF8, mediaType)
            });
        });

        using var client = new CrunchyrollClient(handler);

        // Plain-text HTML payload on 500 hits SummarizeErrorBody -> omits raw HTML without challenge flag
        var plainHtmlEx = await Assert.ThrowsAsync<CrunchyrollApiException>(() => client.SearchSeriesAsync("slime", 5, SecretCookie));
        Assert.False(plainHtmlEx.IsBlockedByChallenge);
        Assert.Contains("HTML error response omitted", plainHtmlEx.Message);
        Assert.DoesNotContain("<!DOCTYPE", plainHtmlEx.Message);

        // text/html HTML document interstitial on 500 is treated as a challenge/interstitial without raw HTML
        mediaType = "text/html";
        var htmlInterstitialEx = await Assert.ThrowsAsync<CrunchyrollApiException>(() => client.SearchSeriesAsync("slime", 5, SecretCookie));
        Assert.True(htmlInterstitialEx.IsBlockedByChallenge);
        Assert.DoesNotContain("<!DOCTYPE", htmlInterstitialEx.Message);
    }
}
