using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using DualSenseHub.Core.Models;

namespace DualSenseHub.ModSearch.Tests;

public sealed class NexusModsSearchProviderTests
{
    private const string GraphQlEndpoint = "https://api.nexusmods.com/v2/graphql";
    private const string SearchEndpoint = "https://api.nexusmods.com/v3/mods/search";

    private static readonly DateTimeOffset FixedNow =
        new(2026, 12, 26, 10, 20, 0, TimeSpan.Zero);

    private const string HadesLookupJson = """
        {
          "data": {
            "games": {
              "nodes": [
                { "name": "Hades", "domainName": "hades" }
              ]
            }
          }
        }
        """;

    private const string ValidModJson = """
        {
          "id": "17983028068567",
          "game_scoped_id": "215",
          "game": { "id": "4187", "domain_name": "starfield", "name": "Starfield" },
          "name": "DualSense - PS5 Icons",
          "summary": "Change Xbox icons to PlayStation icons.\r\nUseful for DualSense owners.",
          "version": "1.0",
          "author": { "id": "37818760", "name": "EASKATER" },
          "category": { "id": "15", "name": "User Interface" },
          "thumbnail_url": "https://staticdelivery.nexusmods.com/mods/4187/images/thumbnails/215/215.jpeg",
          "blurred_thumbnail_url": "https://images.nexusmods.com/mod-images/4187/tb/med/215.jpeg",
          "endorsements": 1787,
          "downloads": 91428,
          "unique_downloads": 53711,
          "file_size_kilobytes": 8543,
          "created_at": "2023-09-01T06:49:41Z",
          "updated_at": "2023-09-03T02:08:07Z",
          "adult": false,
          "supports_vortex": true
        }
        """;

    [Fact]
    public void SourceIdAndDisplayName_UseStableIdentifiers()
    {
        var (provider, _) = CreateProvider(Router());

        Assert.Equal("nexusmods", provider.SourceId);
        Assert.Equal("Nexus Mods", provider.DisplayName);
    }

    [Fact]
    public void CreateHttpClientFactory_DisablesAutoRedirectsAndCookies()
    {
        using var handler = NexusModsSearchProvider.CreateHttpMessageHandler();
        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseCookies);

        using var client = NexusModsSearchProvider.CreateHttpClient();
        Assert.Equal(Timeout.InfiniteTimeSpan, client.Timeout);
    }

    [Fact]
    public void OptionsToString_DoesNotRevealApiKey()
    {
        var options = new NexusModsSearchOptions { ApiKey = "secret-local-key-123" };

        Assert.DoesNotContain("secret-local-key-123", options.ToString() ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SearchAsync_ResolvesGameDomainMapsOfficialResponseAndUsesAllQueriesWithSharedGameFilter()
    {
        var keywords = new[] { "hud" };
        var expectedQueries = ExpectedSearchQueries(keywords);
        var (provider, handler) = CreateProvider(Router(
            lookupJson: LookupJson(("Starfield", "starfield")),
            searchJson: WrapMods(ValidModJson)));

        var result = await provider.SearchAsync(
            new ModSearchRequest("Starfield", 1716740, keywords, maxResultsPerSource: 25));

        Assert.Equal(ModSearchSourceStatus.Succeeded, result.Status);
        Assert.Null(result.Message);
        Assert.Null(result.RetryAfterAt);
        var candidate = Assert.Single(result.Candidates);
        Assert.Equal("nexusmods:17983028068567", candidate.StableId);
        Assert.Equal("DualSense - PS5 Icons", candidate.Title);
        Assert.Equal(
            "Change Xbox icons to PlayStation icons.\r\nUseful for DualSense owners.",
            candidate.Description);
        Assert.Equal("https://www.nexusmods.com/starfield/mods/215", candidate.SourceUrl);
        Assert.Null(candidate.DownloadUrl);
        Assert.Equal("EASKATER", candidate.Author);
        Assert.Equal("1.0", candidate.Version);
        Assert.Equal(new DateTimeOffset(2023, 9, 3, 2, 8, 7, TimeSpan.Zero), candidate.UpdatedAt);
        Assert.Null(candidate.RepositoryActivityAt);
        Assert.Null(candidate.Category);
        Assert.Equal(new[] { "Starfield" }, candidate.Tags);

        Assert.Equal(1 + expectedQueries.Length, handler.CallCount);
        var lookupRequest = Assert.Single(handler.Requests, request => request.RequestUri.AbsoluteUri == GraphQlEndpoint);
        Assert.Equal(HttpMethod.Post, lookupRequest.Method);
        Assert.Equal("application/json", lookupRequest.GetHeader("Accept"));
        Assert.Equal("DualSenseHub-ModSearch", lookupRequest.GetHeader("User-Agent"));
        Assert.Equal("DualSenseHub", lookupRequest.GetHeader("Application-Name"));
        Assert.Equal("1.0.0", lookupRequest.GetHeader("Application-Version"));
        Assert.Null(lookupRequest.GetHeader("apikey"));
        Assert.StartsWith("application/json", lookupRequest.GetContentHeader("Content-Type"), StringComparison.Ordinal);
        using (var lookupBody = JsonDocument.Parse(lookupRequest.Body!))
        {
            var root = lookupBody.RootElement;
            var query = root.GetProperty("query").GetString();
            Assert.NotNull(query);
            Assert.Contains("games(filter:", query, StringComparison.Ordinal);
            Assert.Contains("op: WILDCARD", query, StringComparison.Ordinal);
            Assert.Contains("sort: [{ name: { direction: ASC } }]", query, StringComparison.Ordinal);
            Assert.Contains("count: 50", query, StringComparison.Ordinal);
            Assert.Contains("nodes { name domainName }", query, StringComparison.Ordinal);
            Assert.Equal("Starfield", root.GetProperty("variables").GetProperty("name").GetString());
        }

        AssertSearchBodies(handler, expectedQueries, "starfield", 25);
        Assert.Contains("hud", expectedQueries);
        foreach (var searchRequest in SearchRequests(handler))
        {
            Assert.Equal(HttpMethod.Post, searchRequest.Method);
            Assert.Equal("application/json", searchRequest.GetHeader("Accept"));
            Assert.Equal("DualSenseHub-ModSearch", searchRequest.GetHeader("User-Agent"));
            Assert.Equal("DualSenseHub", searchRequest.GetHeader("Application-Name"));
            Assert.Equal("1.0.0", searchRequest.GetHeader("Application-Version"));
            Assert.Null(searchRequest.GetHeader("apikey"));
            Assert.StartsWith("application/json", searchRequest.GetContentHeader("Content-Type"), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task SearchAsync_WithCustomOptionsSendsApiKeyAndApplicationHeadersOnEveryRequest()
    {
        var (provider, handler) = CreateProvider(
            Router(lookupJson: HadesLookupJson, searchJson: WrapMods(ValidModJson)),
            new NexusModsSearchOptions
            {
                ApiKey = "  test-nexus-key  ",
                ApplicationName = "  DualSense Hub Custom  ",
                ApplicationVersion = " 9.8.7 "
            });

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.Succeeded, result.Status);
        Assert.Equal(ExpectedCallCount(), handler.CallCount);
        Assert.All(handler.Requests, request =>
        {
            Assert.Equal("test-nexus-key", request.GetHeader("apikey"));
            Assert.Equal("DualSense Hub Custom", request.GetHeader("Application-Name"));
            Assert.Equal("9.8.7", request.GetHeader("Application-Version"));
        });
    }

    [Fact]
    public async Task SearchAsync_WhitespaceApiKeyDoesNotSendApiKeyHeader()
    {
        var (provider, handler) = CreateProvider(
            Router(lookupJson: HadesLookupJson, searchJson: WrapMods(ValidModJson)),
            new NexusModsSearchOptions { ApiKey = "   " });

        await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ExpectedCallCount(), handler.CallCount);
        Assert.All(handler.Requests, request => Assert.Null(request.GetHeader("apikey")));
    }

    [Fact]
    public async Task SearchAsync_WithoutGameNameDoesNotCallHttpAndExplainsMissingName()
    {
        var (provider, handler) = CreateProvider(Router());

        var result = await provider.SearchAsync(new ModSearchRequest(null, 1145360, ["roguelike"], 12));

        Assert.Equal(ModSearchSourceStatus.Succeeded, result.Status);
        Assert.Empty(result.Candidates);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
        Assert.Contains("название игры", result.Message);
        Assert.Null(result.RetryAfterAt);
        Assert.Equal(0, handler.CallCount);
    }

    [Theory]
    [InlineData("®™")]
    [InlineData("A®")]
    public async Task SearchAsync_GameNameWithOnlyNeutralMarksDoesNotCallHttpAndIsReportedNotFound(string gameName)
    {
        var (provider, handler) = CreateProvider(Router());

        var result = await provider.SearchAsync(new ModSearchRequest(gameName, null));

        Assert.Equal(ModSearchSourceStatus.Succeeded, result.Status);
        Assert.Empty(result.Candidates);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
        Assert.Contains("не найдена", result.Message);
        Assert.Null(result.RetryAfterAt);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task SearchAsync_GameLookupPrefersExactMatchOverSequelDomain()
    {
        var expectedQueries = ExpectedSearchQueries(null);
        var (provider, handler) = CreateProvider(Router(
            lookupJson: LookupJson(("Hades II", "hades2"), ("Hades", "hades")),
            searchJson: WrapMods()));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.Succeeded, result.Status);
        Assert.Empty(result.Candidates);
        Assert.Null(result.Message);
        Assert.Equal(ExpectedCallCount(), handler.CallCount);
        AssertSearchBodies(handler, expectedQueries, "hades", 30);
        Assert.DoesNotContain(handler.Requests, request =>
            request.RequestUri.AbsoluteUri == SearchEndpoint
            && request.Body?.Contains("hades2", StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task SearchAsync_GameLookupWithOnlySequelReturnsNotFoundWithoutSearch()
    {
        var (provider, handler) = CreateProvider(Router(
            lookupJson: LookupJson(("Hades II", "hades2")),
            search: (_, _) => throw new InvalidOperationException("Search must not run when the game is not found.")));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.Succeeded, result.Status);
        Assert.Empty(result.Candidates);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
        Assert.Contains("не найдена", result.Message);
        Assert.Contains("Hades", result.Message);
        Assert.Null(result.RetryAfterAt);
        Assert.Equal(1, handler.CallCount);
        Assert.Empty(SearchRequests(handler));
    }

    [Fact]
    public async Task SearchAsync_GameLookupWithMultipleExactDomainsIsAmbiguousWithoutSearch()
    {
        var (provider, handler) = CreateProvider(Router(
            lookupJson: LookupJson(("Hades", "hades"), ("Hades", "hades-alt")),
            search: (_, _) => throw new InvalidOperationException("Search must not run when the match is ambiguous.")));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.Succeeded, result.Status);
        Assert.Empty(result.Candidates);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
        Assert.Contains("неоднозначно", result.Message);
        Assert.Null(result.RetryAfterAt);
        Assert.Equal(1, handler.CallCount);
        Assert.Empty(SearchRequests(handler));
    }

    [Fact]
    public async Task SearchAsync_GameLookupWithDuplicateExactSameDomainResolves()
    {
        var expectedQueries = ExpectedSearchQueries(null);
        var (provider, handler) = CreateProvider(Router(
            lookupJson: LookupJson(("Hades", "hades"), ("Hades", "hades")),
            searchJson: WrapMods()));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.Succeeded, result.Status);
        Assert.Null(result.Message);
        Assert.Equal(ExpectedCallCount(), handler.CallCount);
        AssertSearchBodies(handler, expectedQueries, "hades", 30);
    }

    [Fact]
    public async Task SearchAsync_GameLookupWithNoMatchingGameDoesNotFallBackToGlobalSearch()
    {
        var (provider, handler) = CreateProvider(Router(
            lookupJson: LookupJson(("Celeste", "celeste")),
            search: (_, _) => throw new InvalidOperationException("Search must not run without a matched game.")));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.Succeeded, result.Status);
        Assert.Empty(result.Candidates);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
        Assert.Contains("не найдена", result.Message);
        Assert.Null(result.RetryAfterAt);
        Assert.Equal(1, handler.CallCount);
        Assert.Empty(SearchRequests(handler));
    }

    [Fact]
    public async Task SearchAsync_GameLookupSkipsUnrelatedAndMalformedNodes()
    {
        const string lookupJson = """
            {
              "data": {
                "games": {
                  "nodes": [
                    "not an object",
                    { "name": "Bad Domain", "domainName": "../evil" },
                    { "name": "Uppercase", "domainName": "Hades" },
                    { "name": "", "domainName": "empty" },
                    { "name": "Celeste", "domainName": "celeste" },
                    { "name": "Hades II", "domainName": "hades2" },
                    { "name": "Hades", "domainName": "hades" }
                  ]
                }
              }
            }
            """;
        var expectedQueries = ExpectedSearchQueries(null);
        var (provider, handler) = CreateProvider(Router(
            lookupJson: lookupJson,
            searchJson: WrapMods()));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.Succeeded, result.Status);
        Assert.Null(result.Message);
        Assert.Equal(ExpectedCallCount(), handler.CallCount);
        AssertSearchBodies(handler, expectedQueries, "hades", 30);
    }

    [Fact]
    public async Task SearchAsync_GameLookupWithOnlyMalformedNodesReturnsNotFoundWithoutSearch()
    {
        const string lookupJson = """
            {
              "data": {
                "games": {
                  "nodes": [
                    "not an object",
                    { "name": "Hades", "domainName": "../evil" },
                    { "name": "", "domainName": "hades" }
                  ]
                }
              }
            }
            """;
        var (provider, handler) = CreateProvider(Router(
            lookupJson: lookupJson,
            search: (_, _) => throw new InvalidOperationException("Search must not run after malformed lookup nodes.")));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.Succeeded, result.Status);
        Assert.Empty(result.Candidates);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
        Assert.Contains("не найдена", result.Message);
        Assert.Equal(1, handler.CallCount);
        Assert.Empty(SearchRequests(handler));
    }

    [Fact]
    public async Task SearchAsync_MarvelSpiderManRejectsSequelsAndRemasteredWithoutSearch()
    {
        var (provider, handler) = CreateProvider(Router(
            lookupJson: LookupJson(
                ("Marvel's Spider-Man 2", "marvelsspiderman2"),
                ("Marvel's Spider-Man Remastered", "marvelsspidermanremastered"),
                ("Marvel's Spider-Man: Miles Morales", "spidermanmilesmorales")),
            search: (_, _) => throw new InvalidOperationException("Search must not run for non-exact game matches.")));

        var result = await provider.SearchAsync(new ModSearchRequest("Marvel’s Spider-Man", null));

        Assert.Equal(ModSearchSourceStatus.Succeeded, result.Status);
        Assert.Empty(result.Candidates);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
        Assert.Contains("не найдена", result.Message);
        Assert.Equal(1, handler.CallCount);
        Assert.Empty(SearchRequests(handler));
        Assert.Equal("Marvel's Spider-Man", GetLookupGameName(handler));
    }

    [Theory]
    [InlineData("The Witcher® 3: Wild Hunt", "The Witcher 3: Wild Hunt", "The Witcher 3: Wild Hunt", "witcher3")]
    [InlineData("DARK SOULS™ III", "DARK SOULS III", "DARK SOULS III", "darksoulsiii")]
    [InlineData("Marvel’s Spider-Man", "Marvel's Spider-Man", "Marvel's Spider-Man", "marvelsspiderman")]
    [InlineData("Assassin‘s Creed© II™", "Assassin's Creed II", "Assassin's Creed II", "assassinscreed2")]
    public async Task SearchAsync_NormalizesGameNameForGraphQLLookupAndResolvesExactMatch(
        string requestedGameName,
        string expectedLookupName,
        string nodeName,
        string expectedDomain)
    {
        var expectedQueries = ExpectedSearchQueries(null);
        var (provider, handler) = CreateProvider(Router(
            lookupJson: LookupJson((nodeName, expectedDomain)),
            searchJson: WrapMods()));

        var result = await provider.SearchAsync(new ModSearchRequest(requestedGameName, null));

        Assert.Equal(ModSearchSourceStatus.Succeeded, result.Status);
        Assert.Null(result.Message);
        Assert.Equal(expectedLookupName, GetLookupGameName(handler));
        Assert.DoesNotContain("®", handler.LastRequest!.Body!, StringComparison.Ordinal);
        Assert.Equal(ExpectedCallCount(), handler.CallCount);
        AssertSearchBodies(handler, expectedQueries, expectedDomain, 30);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{ "data": { "games": { "nodes": {} } } }""")]
    [InlineData("""{ "data": { "games": { "nodes": [] } }, "errors": [{ "message": "boom" }] }""")]
    [InlineData("""{ "errors": "bad" }""")]
    [InlineData("""{ "errors": [] }""")]
    public async Task SearchAsync_InvalidGameLookupReturnsInvalidResponseWithoutSearch(string lookupPayload)
    {
        var (provider, handler) = CreateProvider(Router(
            lookup: (_, _) => Task.FromResult(JsonResponse(HttpStatusCode.OK, lookupPayload)),
            search: (_, _) => throw new InvalidOperationException("Search must not run after invalid lookup.")));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.InvalidResponse, result.Status);
        Assert.Empty(result.Candidates);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
        Assert.Null(result.RetryAfterAt);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task SearchAsync_LookupRateLimitedReturnsRateLimitedWithoutSearch()
    {
        var (provider, handler) = CreateProvider(
            Router(
                lookup: (_, _) => Task.FromResult(JsonResponse(
                    HttpStatusCode.TooManyRequests,
                    """{ "title": "Too Many Requests" }""",
                    response => response.Headers.TryAddWithoutValidation("Retry-After", "60"))),
                search: (_, _) => throw new InvalidOperationException("Search must not run after rate limit.")),
            timeProvider: new FixedTimeProvider(FixedNow));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.RateLimited, result.Status);
        Assert.Empty(result.Candidates);
        Assert.Equal(FixedNow.AddSeconds(60), result.RetryAfterAt);
        Assert.Contains("ограничил частоту запросов", result.Message);
        Assert.Equal(1, handler.CallCount);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "401")]
    [InlineData(HttpStatusCode.Forbidden, "403")]
    [InlineData(HttpStatusCode.InternalServerError, "500")]
    public async Task SearchAsync_LookupNonSuccessReturnsFailedWithoutSearch(
        HttpStatusCode statusCode,
        string expectedStatusText)
    {
        var (provider, handler) = CreateProvider(Router(
            lookup: (_, _) => Task.FromResult(JsonResponse(statusCode, """{ "title": "error" }""")),
            search: (_, _) => throw new InvalidOperationException("Search must not run after lookup failure.")));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.Failed, result.Status);
        Assert.Empty(result.Candidates);
        Assert.Contains(expectedStatusText, result.Message);
        Assert.Null(result.RetryAfterAt);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task SearchAsync_ResponseWithoutBodyReturnsInvalidResponse()
    {
        var (provider, handler) = CreateProvider(Router(
            lookupJson: HadesLookupJson,
            search: (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = null! })));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.InvalidResponse, result.Status);
        Assert.Empty(result.Candidates);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
        Assert.Null(result.RetryAfterAt);
        Assert.Equal(2, handler.CallCount);
        Assert.Single(SearchRequests(handler));
    }

    [Fact]
    public async Task SearchAsync_OversizedLookupResponseReturnsInvalidResponse()
    {
        var body = "{}" + new string(' ', NexusModsSearchProvider.MaxResponseBytes);
        var (provider, handler) = CreateProvider(Router(
            lookup: (_, _) => Task.FromResult(JsonResponse(HttpStatusCode.OK, body)),
            search: (_, _) => throw new InvalidOperationException("Search must not run after oversized lookup.")));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.InvalidResponse, result.Status);
        Assert.Equal("Nexus Mods вернул слишком большой ответ поиска.", result.Message);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task SearchAsync_EmptyResponseIsSuccessfulWithNoCandidates()
    {
        var (provider, handler) = CreateProvider(Router(
            lookupJson: HadesLookupJson,
            searchJson: WrapMods()));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.Succeeded, result.Status);
        Assert.Empty(result.Candidates);
        Assert.Null(result.Message);
        Assert.Null(result.RetryAfterAt);
        Assert.Equal(ExpectedCallCount(), handler.CallCount);
        Assert.Equal(ExpectedSearchQueries(null).Length, SearchRequests(handler).Length);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{ "data": {} }""")]
    [InlineData("""{ "data": { "mods": {} } }""")]
    [InlineData("""{ "data": { "mods": null } }""")]
    [InlineData("""{ "data": { "mods": [] }, "meta": [] }""")]
    [InlineData("""{ "data": { "mods": [] }, "meta": { "total_count": "zero" } }""")]
    [InlineData("""{ "data": { "mods": [] }, "meta": { "total_count": -1 } }""")]
    [InlineData("""{ "data": { "mods": [] }, "meta": { "page": 0 } }""")]
    [InlineData("""{ "data": { "mods": [] }, "meta": { "page_size": 0 } }""")]
    [InlineData("""{ "data": { "mods": [] }, "meta": { "page": "one" } }""")]
    public async Task SearchAsync_InvalidEnvelopeOrJsonReturnsInvalidResponse(string searchPayload)
    {
        var (provider, handler) = CreateProvider(Router(
            lookupJson: HadesLookupJson,
            searchJson: searchPayload));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.InvalidResponse, result.Status);
        Assert.Empty(result.Candidates);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
        Assert.Null(result.RetryAfterAt);
        Assert.Equal(2, handler.CallCount);
        Assert.Single(SearchRequests(handler));
    }

    [Fact]
    public async Task SearchAsync_SkipsMalformedItemsAndKeepsValidOnes()
    {
        const string fallbackMod = """
            {
              "game_scoped_id": "42",
              "game": { "domain_name": "stardewvalley", "name": "Stardew Valley" },
              "name": "  DualSense Stardew  ",
              "summary": "line1\r\nline2",
              "updated_at": "not-a-date"
            }
            """;
        const string validWithoutGameName = """
            {
              "id": "abc",
              "game_scoped_id": "7",
              "game": { "domain_name": "hades" },
              "name": "DualSense Hades",
              "summary": "bad\u0001summary",
              "version": "1\u0002",
              "author": { "name": "Bad\u0003" },
              "updated_at": 123
            }
            """;
        const string missingName = """
            { "id": "1", "game_scoped_id": "215", "game": { "domain_name": "starfield" } }
            """;
        const string whitespaceName = """
            { "id": "1", "game_scoped_id": "215", "game": { "domain_name": "starfield" }, "name": "   " }
            """;
        const string controlName = """
            { "id": "1", "game_scoped_id": "215", "game": { "domain_name": "starfield" }, "name": "Bad\u0001Name" }
            """;
        const string uppercaseDomain = """
            { "id": "1", "game_scoped_id": "215", "game": { "domain_name": "Starfield" }, "name": "Bad Domain" }
            """;
        const string traversalDomain = """
            { "id": "1", "game_scoped_id": "215", "game": { "domain_name": "../evil" }, "name": "Bad Traversal" }
            """;
        const string zeroScopedId = """
            { "id": "1", "game_scoped_id": "0", "game": { "domain_name": "starfield" }, "name": "Zero ID" }
            """;
        const string leadingZeroScopedId = """
            { "id": "1", "game_scoped_id": "012", "game": { "domain_name": "starfield" }, "name": "Leading Zero" }
            """;
        const string numericScopedId = """
            { "id": "1", "game_scoped_id": 215, "game": { "domain_name": "starfield" }, "name": "Numeric ID" }
            """;
        const string missingGame = """
            { "id": "1", "game_scoped_id": "215", "name": "Missing Game" }
            """;
        const string missingScopedId = """
            { "id": "1", "game": { "domain_name": "starfield" }, "name": "Missing Scoped ID" }
            """;
        var searchJson = WrapMods(
            ValidModJson,
            fallbackMod,
            "\"not an object\"",
            missingName,
            whitespaceName,
            controlName,
            uppercaseDomain,
            traversalDomain,
            zeroScopedId,
            leadingZeroScopedId,
            numericScopedId,
            missingGame,
            missingScopedId,
            validWithoutGameName);
        var searchCalls = 0;
        var (provider, handler) = CreateProvider(Router(
            lookupJson: HadesLookupJson,
            search: (_, _) =>
            {
                searchCalls++;
                return Task.FromResult(JsonResponse(
                    HttpStatusCode.OK,
                    searchCalls == 1 ? searchJson : WrapMods()));
            }));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.Succeeded, result.Status);
        Assert.Equal("Пропущено некорректных записей Nexus Mods: 11.", result.Message);
        Assert.Equal(3, result.Candidates.Count);
        Assert.Equal(ExpectedCallCount(), handler.CallCount);

        var full = result.Candidates[0];
        Assert.Equal("nexusmods:17983028068567", full.StableId);
        Assert.Equal("DualSense - PS5 Icons", full.Title);
        Assert.Equal(
            "Change Xbox icons to PlayStation icons.\r\nUseful for DualSense owners.",
            full.Description);
        Assert.Equal("https://www.nexusmods.com/starfield/mods/215", full.SourceUrl);
        Assert.Equal("EASKATER", full.Author);
        Assert.Equal("1.0", full.Version);
        Assert.Equal(new DateTimeOffset(2023, 9, 3, 2, 8, 7, TimeSpan.Zero), full.UpdatedAt);
        Assert.Equal(new[] { "Starfield" }, full.Tags);

        var fallback = result.Candidates[1];
        Assert.Equal("nexusmods:stardewvalley:42", fallback.StableId);
        Assert.Equal("DualSense Stardew", fallback.Title);
        Assert.Equal("line1\r\nline2", fallback.Description);
        Assert.Equal("https://www.nexusmods.com/stardewvalley/mods/42", fallback.SourceUrl);
        Assert.Null(fallback.Author);
        Assert.Null(fallback.Version);
        Assert.Null(fallback.UpdatedAt);
        Assert.Null(fallback.RepositoryActivityAt);
        Assert.Equal(new[] { "Stardew Valley" }, fallback.Tags);

        var withoutGameName = result.Candidates[2];
        Assert.Equal("nexusmods:hades:7", withoutGameName.StableId);
        Assert.Equal("DualSense Hades", withoutGameName.Title);
        Assert.Null(withoutGameName.Description);
        Assert.Equal("https://www.nexusmods.com/hades/mods/7", withoutGameName.SourceUrl);
        Assert.Null(withoutGameName.Author);
        Assert.Null(withoutGameName.Version);
        Assert.Null(withoutGameName.UpdatedAt);
        Assert.Empty(withoutGameName.Tags);
    }

    [Fact]
    public async Task SearchAsync_AllMalformedItemsReturnsInvalidResponse()
    {
        var (provider, handler) = CreateProvider(Router(
            lookupJson: HadesLookupJson,
            searchJson: WrapMods(
                """{ "game_scoped_id": "1", "game": { "domain_name": "Bad" }, "name": "X" }""",
                "\"not an object\"")));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.InvalidResponse, result.Status);
        Assert.Empty(result.Candidates);
        Assert.Equal("Nexus Mods вернул результаты без корректных данных или ссылок.", result.Message);
        Assert.Equal(2, handler.CallCount);
        Assert.Single(SearchRequests(handler));
    }

    [Fact]
    public async Task SearchAsync_MergesQueriesAndDeduplicatesByStableIdKeepingFirstOccurrence()
    {
        var expectedQueries = ExpectedSearchQueries(null);
        var searchHandler = SearchByQuery(query => query switch
        {
            "dual sense" => WrapMods(
                ModJson("1", "Hades DualSense"),
                ModJson("2", "Hades Second")),
            "ps5" => WrapMods(
                ModJson("1", "Changed Duplicate Title Must Not Replace First"),
                ModJson("3", "PS5 Button Icons")),
            "playstation" => WrapMods(
                ModJson("2", "Hades Second Again"),
                ModJson("4", "PlayStation Icons")),
            _ => WrapMods()
        });
        var (provider, handler) = CreateProvider(Router(
            lookupJson: HadesLookupJson,
            search: searchHandler));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.Succeeded, result.Status);
        Assert.Null(result.Message);
        Assert.Equal(
            new[] { "nexusmods:1", "nexusmods:2", "nexusmods:3", "nexusmods:4" },
            result.Candidates.Select(candidate => candidate.StableId));
        Assert.Equal(
            new[]
            {
                "Hades DualSense",
                "Hades Second",
                "PS5 Button Icons",
                "PlayStation Icons"
            },
            result.Candidates.Select(candidate => candidate.Title));
        Assert.Equal(ExpectedCallCount(), handler.CallCount);
        AssertSearchBodies(handler, expectedQueries, "hades", 30);
    }

    [Fact]
    public async Task SearchAsync_SharedTimeoutCoversMultipleSearchQueriesAndStopsFurtherRequests()
    {
        var observedQueries = new List<string>();
        var handler = new StubHttpMessageHandler(Router(
            lookup: (_, _) => Task.FromResult(JsonResponse(HttpStatusCode.OK, HadesLookupJson)),
            search: async (request, cancellationToken) =>
            {
                var query = await ReadQueryAsync(request, cancellationToken);
                observedQueries.Add(query);
                if (query == "dual sense")
                {
                    return JsonResponse(HttpStatusCode.OK, WrapMods());
                }

                if (query == "ps5")
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                }

                throw new InvalidOperationException("No further query should run after the shared timeout.");
            }));
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var provider = new NexusModsSearchProvider(
            client,
            new NexusModsSearchOptions { RequestTimeout = TimeSpan.FromMilliseconds(100) });

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.TimedOut, result.Status);
        Assert.Empty(result.Candidates);
        Assert.Equal("Nexus Mods не ответил вовремя.", result.Message);
        Assert.Null(result.RetryAfterAt);
        Assert.Equal(new[] { "dual sense", "ps5" }, observedQueries);
        Assert.Equal(3, handler.CallCount);
        Assert.Equal(2, SearchRequests(handler).Length);
    }

    [Fact]
    public async Task SearchAsync_RateLimited429WithRetryAfterSecondsUsesIt()
    {
        var (provider, handler) = CreateProvider(
            Router(
                lookupJson: HadesLookupJson,
                search: (_, _) => Task.FromResult(JsonResponse(
                    HttpStatusCode.TooManyRequests,
                    """{ "title": "Too Many Requests" }""",
                    response => response.Headers.TryAddWithoutValidation("Retry-After", "120")))),
            timeProvider: new FixedTimeProvider(FixedNow));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.RateLimited, result.Status);
        Assert.Empty(result.Candidates);
        Assert.Equal(FixedNow.AddSeconds(120), result.RetryAfterAt);
        Assert.Contains("ограничил частоту запросов", result.Message);
        Assert.Equal(2, handler.CallCount);
        Assert.Single(SearchRequests(handler));
    }

    [Fact]
    public async Task SearchAsync_RateLimited429WithRetryAfterHttpDateUsesIt()
    {
        var (provider, handler) = CreateProvider(
            Router(
                lookupJson: HadesLookupJson,
                search: (_, _) => Task.FromResult(JsonResponse(
                    HttpStatusCode.TooManyRequests,
                    """{ "title": "Too Many Requests" }""",
                    response => response.Headers.TryAddWithoutValidation(
                        "Retry-After",
                        "Sat, 26 Dec 2026 10:25:00 GMT")))),
            timeProvider: new FixedTimeProvider(FixedNow));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.RateLimited, result.Status);
        Assert.Equal(new DateTimeOffset(2026, 12, 26, 10, 25, 0, TimeSpan.Zero), result.RetryAfterAt);
        Assert.Equal(2, handler.CallCount);
    }

    [Fact]
    public async Task SearchAsync_RateLimited429WithPastRetryAfterHttpDateUsesCurrentTime()
    {
        var (provider, handler) = CreateProvider(
            Router(
                lookupJson: HadesLookupJson,
                search: (_, _) => Task.FromResult(JsonResponse(
                    HttpStatusCode.TooManyRequests,
                    """{ "title": "Too Many Requests" }""",
                    response => response.Headers.TryAddWithoutValidation(
                        "Retry-After",
                        "Sat, 26 Dec 2026 10:15:00 GMT")))),
            timeProvider: new FixedTimeProvider(FixedNow));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.RateLimited, result.Status);
        Assert.Equal(FixedNow, result.RetryAfterAt);
        Assert.Equal(2, handler.CallCount);
    }

    [Fact]
    public async Task SearchAsync_RateLimited429RetryAfterTakesPriorityOverResetHeaders()
    {
        var (provider, _) = CreateProvider(
            Router(
                lookupJson: HadesLookupJson,
                search: (_, _) => Task.FromResult(JsonResponse(
                    HttpStatusCode.TooManyRequests,
                    """{ "title": "Too Many Requests" }""",
                    response =>
                    {
                        response.Headers.TryAddWithoutValidation("Retry-After", "120");
                        response.Headers.TryAddWithoutValidation("X-Rl-Hourly-Remaining", "0");
                        response.Headers.TryAddWithoutValidation("X-Rl-Hourly-Reset", "2026-12-26T10:35:00Z");
                    }))),
            timeProvider: new FixedTimeProvider(FixedNow));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.RateLimited, result.Status);
        Assert.Equal(FixedNow.AddSeconds(120), result.RetryAfterAt);
    }

    [Fact]
    public async Task SearchAsync_RateLimited429UsesEarliestFutureResetHeaderWhenRetryAfterAbsent()
    {
        var (provider, handler) = CreateProvider(
            Router(
                lookupJson: HadesLookupJson,
                search: (_, _) => Task.FromResult(JsonResponse(
                    HttpStatusCode.TooManyRequests,
                    """{ "title": "Too Many Requests" }""",
                    response =>
                    {
                        response.Headers.TryAddWithoutValidation("X-Rl-Daily-Remaining", "0");
                        response.Headers.TryAddWithoutValidation("X-Rl-Daily-Reset", "2026-12-27T00:00:00Z");
                        response.Headers.TryAddWithoutValidation("X-Rl-Hourly-Remaining", "0");
                        response.Headers.TryAddWithoutValidation("X-Rl-Hourly-Reset", "2026-12-26T11:00:00Z");
                    }))),
            timeProvider: new FixedTimeProvider(FixedNow));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.RateLimited, result.Status);
        Assert.Equal(new DateTimeOffset(2026, 12, 26, 11, 0, 0, TimeSpan.Zero), result.RetryAfterAt);
        Assert.Equal(2, handler.CallCount);
    }

    [Fact]
    public async Task SearchAsync_RateLimited429UsesHourlyResetWithOffsetFormat()
    {
        var (provider, handler) = CreateProvider(
            Router(
                lookupJson: HadesLookupJson,
                search: (_, _) => Task.FromResult(JsonResponse(
                    HttpStatusCode.TooManyRequests,
                    """{ "title": "Too Many Requests" }""",
                    response =>
                    {
                        response.Headers.TryAddWithoutValidation("X-Rl-Daily-Remaining", "100");
                        response.Headers.TryAddWithoutValidation("X-Rl-Daily-Reset", "2026-12-27T00:00:00Z");
                        response.Headers.TryAddWithoutValidation("X-Rl-Hourly-Remaining", "0");
                        response.Headers.TryAddWithoutValidation("X-Rl-Hourly-Reset", "2026-12-26 11:00:00 +0000");
                    }))),
            timeProvider: new FixedTimeProvider(FixedNow));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.RateLimited, result.Status);
        Assert.Equal(new DateTimeOffset(2026, 12, 26, 11, 0, 0, TimeSpan.Zero), result.RetryAfterAt);
    }

    [Fact]
    public async Task SearchAsync_RateLimited429WithHourlyResetEarlierThanNextHourUsesServerWindow()
    {
        var (provider, _) = CreateProvider(
            Router(
                lookupJson: HadesLookupJson,
                search: (_, _) => Task.FromResult(JsonResponse(
                    HttpStatusCode.TooManyRequests,
                    """{ "title": "Too Many Requests" }""",
                    response =>
                    {
                        response.Headers.TryAddWithoutValidation("X-Rl-Daily-Remaining", "100");
                        response.Headers.TryAddWithoutValidation("X-Rl-Daily-Reset", "2026-12-27T00:00:00Z");
                        response.Headers.TryAddWithoutValidation("X-Rl-Hourly-Remaining", "0");
                        response.Headers.TryAddWithoutValidation("X-Rl-Hourly-Reset", "2026-12-26T10:35:00Z");
                    }))),
            timeProvider: new FixedTimeProvider(FixedNow));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.RateLimited, result.Status);
        Assert.Equal(new DateTimeOffset(2026, 12, 26, 10, 35, 0, TimeSpan.Zero), result.RetryAfterAt);
    }

    [Fact]
    public async Task SearchAsync_RateLimited429DailyExhaustedWithHourlyBudgetUsesHourlyResetInsteadOfDailyReset()
    {
        var (provider, _) = CreateProvider(
            Router(
                lookupJson: HadesLookupJson,
                search: (_, _) => Task.FromResult(JsonResponse(
                    HttpStatusCode.TooManyRequests,
                    """{ "title": "Too Many Requests" }""",
                    response =>
                    {
                        response.Headers.TryAddWithoutValidation("X-Rl-Daily-Remaining", "0");
                        response.Headers.TryAddWithoutValidation("X-Rl-Daily-Reset", "2026-12-27T00:00:00Z");
                        response.Headers.TryAddWithoutValidation("X-Rl-Hourly-Remaining", "7");
                        response.Headers.TryAddWithoutValidation("X-Rl-Hourly-Reset", "2026-12-26T11:00:00Z");
                    }))),
            timeProvider: new FixedTimeProvider(FixedNow));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.RateLimited, result.Status);
        Assert.Equal(new DateTimeOffset(2026, 12, 26, 11, 0, 0, TimeSpan.Zero), result.RetryAfterAt);
    }

    [Fact]
    public async Task SearchAsync_RateLimited429DailyResetOnlyUsesNextHourInsteadOfDailyReset()
    {
        var (provider, _) = CreateProvider(
            Router(
                lookupJson: HadesLookupJson,
                search: (_, _) => Task.FromResult(JsonResponse(
                    HttpStatusCode.TooManyRequests,
                    """{ "title": "Too Many Requests" }""",
                    response =>
                    {
                        response.Headers.TryAddWithoutValidation("X-Rl-Daily-Remaining", "0");
                        response.Headers.TryAddWithoutValidation("X-Rl-Daily-Reset", "2026-12-27T00:00:00Z");
                        response.Headers.TryAddWithoutValidation("X-Rl-Hourly-Remaining", "7");
                    }))),
            timeProvider: new FixedTimeProvider(FixedNow));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.RateLimited, result.Status);
        Assert.Equal(new DateTimeOffset(2026, 12, 26, 11, 0, 0, TimeSpan.Zero), result.RetryAfterAt);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("soon")]
    [InlineData("99999999999999")]
    [InlineData("99999999999999999999999")]
    public async Task SearchAsync_RateLimited429WithoutUsableHeadersUsesNextHourGmt(string? retryAfter)
    {
        var (provider, _) = CreateProvider(
            Router(
                lookupJson: HadesLookupJson,
                search: (_, _) => Task.FromResult(JsonResponse(
                    HttpStatusCode.TooManyRequests,
                    """{ "title": "Too Many Requests" }""",
                    response =>
                    {
                        if (retryAfter is not null)
                        {
                            response.Headers.TryAddWithoutValidation("Retry-After", retryAfter);
                        }
                    }))),
            timeProvider: new FixedTimeProvider(FixedNow));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.RateLimited, result.Status);
        Assert.Equal(new DateTimeOffset(2026, 12, 26, 11, 0, 0, TimeSpan.Zero), result.RetryAfterAt);
    }

    [Fact]
    public async Task SearchAsync_RateLimited429WithNonPositiveRetryAfterUsesCurrentTime()
    {
        var (provider, _) = CreateProvider(
            Router(
                lookupJson: HadesLookupJson,
                search: (_, _) => Task.FromResult(JsonResponse(
                    HttpStatusCode.TooManyRequests,
                    """{ "title": "Too Many Requests" }""",
                    response => response.Headers.TryAddWithoutValidation("Retry-After", "-5")))),
            timeProvider: new FixedTimeProvider(FixedNow));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.RateLimited, result.Status);
        Assert.Equal(FixedNow, result.RetryAfterAt);
    }

    [Fact]
    public async Task SearchAsync_RateLimited429PastResetFallsBackToNextHourGmt()
    {
        var (provider, _) = CreateProvider(
            Router(
                lookupJson: HadesLookupJson,
                search: (_, _) => Task.FromResult(JsonResponse(
                    HttpStatusCode.TooManyRequests,
                    """{ "title": "Too Many Requests" }""",
                    response =>
                    {
                        response.Headers.TryAddWithoutValidation("X-Rl-Hourly-Remaining", "0");
                        response.Headers.TryAddWithoutValidation("X-Rl-Hourly-Reset", "2026-12-26T10:00:00Z");
                    }))),
            timeProvider: new FixedTimeProvider(FixedNow));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.RateLimited, result.Status);
        Assert.Equal(new DateTimeOffset(2026, 12, 26, 11, 0, 0, TimeSpan.Zero), result.RetryAfterAt);
    }

    [Fact]
    public async Task SearchAsync_RateLimited429OnLaterQueryPreservesPartialResultsAndWarning()
    {
        var observedQueries = new List<string>();
        var (provider, handler) = CreateProvider(
            Router(
                lookupJson: HadesLookupJson,
                search: async (request, cancellationToken) =>
                {
                    var query = await ReadQueryAsync(request, cancellationToken);
                    observedQueries.Add(query);
                    return query == "dual sense"
                        ? JsonResponse(
                            HttpStatusCode.OK,
                            WrapMods(ValidModJson, "\"not an object\""))
                        : JsonResponse(HttpStatusCode.TooManyRequests, """{ "title": "Too Many Requests" }""");
                }),
            timeProvider: new FixedTimeProvider(FixedNow));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.PartialSuccess, result.Status);
        var candidate = Assert.Single(result.Candidates);
        Assert.Equal("nexusmods:17983028068567", candidate.StableId);
        Assert.Equal(new DateTimeOffset(2026, 12, 26, 11, 0, 0, TimeSpan.Zero), result.RetryAfterAt);
        Assert.Contains("часть поисковых запросов не выполнена", result.Message);
        Assert.Contains("ограничил частоту запросов", result.Message);
        Assert.Contains("Пропущено некорректных записей Nexus Mods: 1.", result.Message);
        Assert.Equal(new[] { "dual sense", "ps5" }, observedQueries);
        Assert.Equal(3, handler.CallCount);
    }

    [Fact]
    public async Task SearchAsync_InvalidJsonOnLaterQueryPreservesPartialResultsAndWarning()
    {
        var observedQueries = new List<string>();
        var (provider, handler) = CreateProvider(
            Router(
                lookupJson: HadesLookupJson,
                search: async (request, cancellationToken) =>
                {
                    var query = await ReadQueryAsync(request, cancellationToken);
                    observedQueries.Add(query);
                    return query == "dual sense"
                        ? JsonResponse(HttpStatusCode.OK, WrapMods(ValidModJson))
                        : JsonResponse(HttpStatusCode.OK, "not json");
                }));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.PartialSuccess, result.Status);
        var candidate = Assert.Single(result.Candidates);
        Assert.Equal("nexusmods:17983028068567", candidate.StableId);
        Assert.Null(result.RetryAfterAt);
        Assert.Contains("часть поисковых запросов не выполнена", result.Message);
        Assert.Contains("некорректный JSON", result.Message);
        Assert.Equal(new[] { "dual sense", "ps5" }, observedQueries);
        Assert.Equal(3, handler.CallCount);
    }

    [Theory]
    [InlineData("network", "Не удалось подключиться к Nexus Mods.")]
    [InlineData("io", "Не удалось получить ответ Nexus Mods.")]
    [InlineData("timeout", "Nexus Mods не ответил вовремя.")]
    public async Task SearchAsync_LaterQueryTransportFailurePreservesPartialResultsAndWarning(
        string failureKind,
        string expectedFailureMessage)
    {
        var observedQueries = new List<string>();
        var (provider, handler) = CreateProvider(
            Router(
                lookupJson: HadesLookupJson,
                search: async (request, cancellationToken) =>
                {
                    var query = await ReadQueryAsync(request, cancellationToken);
                    observedQueries.Add(query);
                    if (query == "dual sense")
                    {
                        return JsonResponse(HttpStatusCode.OK, WrapMods(ValidModJson));
                    }

                    Exception failure = failureKind switch
                    {
                        "network" => new HttpRequestException("sensitive network detail"),
                        "io" => new IOException("sensitive io detail"),
                        _ => new TaskCanceledException("sensitive timeout detail")
                    };
                    return await Task.FromException<HttpResponseMessage>(failure);
                }));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.PartialSuccess, result.Status);
        var candidate = Assert.Single(result.Candidates);
        Assert.Equal("nexusmods:17983028068567", candidate.StableId);
        Assert.Null(result.RetryAfterAt);
        Assert.Contains("часть поисковых запросов не выполнена", result.Message);
        Assert.Contains(expectedFailureMessage, result.Message);
        Assert.DoesNotContain("sensitive", result.Message);
        Assert.Equal(new[] { "dual sense", "ps5" }, observedQueries);
        Assert.Equal(3, handler.CallCount);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "401")]
    [InlineData(HttpStatusCode.Forbidden, "403")]
    [InlineData(HttpStatusCode.UnprocessableEntity, "422")]
    [InlineData(HttpStatusCode.InternalServerError, "500")]
    [InlineData(HttpStatusCode.NotFound, "404")]
    public async Task SearchAsync_NonSuccessHttpStatusReturnsFailed(
        HttpStatusCode statusCode,
        string expectedStatusText)
    {
        var (provider, handler) = CreateProvider(Router(
            lookupJson: HadesLookupJson,
            search: (_, _) => Task.FromResult(JsonResponse(statusCode, """{ "title": "error" }"""))));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.Failed, result.Status);
        Assert.Empty(result.Candidates);
        Assert.Contains(expectedStatusText, result.Message);
        Assert.Null(result.RetryAfterAt);
        Assert.Equal(2, handler.CallCount);
        Assert.Single(SearchRequests(handler));
    }

    [Fact]
    public async Task SearchAsync_RedirectResponseIsFailedWithoutLeakingApiKey()
    {
        var (provider, handler) = CreateProvider(
            Router(
                lookupJson: HadesLookupJson,
                search: (_, _) => Task.FromResult(JsonResponse(
                    HttpStatusCode.Found,
                    string.Empty,
                    response => response.Headers.TryAddWithoutValidation("Location", "https://evil.example/collect")))),
            new NexusModsSearchOptions { ApiKey = "local-test-key-123" });

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.Failed, result.Status);
        Assert.Empty(result.Candidates);
        Assert.Contains("302", result.Message);
        Assert.DoesNotContain("local-test-key-123", result.Message);
        Assert.Equal(2, handler.CallCount);
        Assert.All(handler.Requests, request =>
            Assert.Equal("api.nexusmods.com", request.RequestUri.Host));
    }

    [Fact]
    public async Task SearchAsync_LookupNetworkFailureReturnsSafeMessage()
    {
        var (provider, handler) = CreateProvider(Router(
            lookup: (_, _) => Task.FromException<HttpResponseMessage>(
                new HttpRequestException("sensitive lookup detail")),
            search: (_, _) => throw new InvalidOperationException("Search must not run after lookup network failure.")));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.Failed, result.Status);
        Assert.Equal("Не удалось подключиться к Nexus Mods.", result.Message);
        Assert.DoesNotContain("sensitive", result.Message);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task SearchAsync_NetworkFailureReturnsSafeMessage()
    {
        var (provider, handler) = CreateProvider(Router(
            lookupJson: HadesLookupJson,
            search: (_, _) => Task.FromException<HttpResponseMessage>(
                new HttpRequestException("sensitive transport detail"))));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.Failed, result.Status);
        Assert.Equal("Не удалось подключиться к Nexus Mods.", result.Message);
        Assert.DoesNotContain("sensitive", result.Message);
        Assert.Equal(2, handler.CallCount);
        Assert.Single(SearchRequests(handler));
    }

    [Fact]
    public async Task SearchAsync_LookupIoFailureReturnsSafeMessage()
    {
        var (provider, handler) = CreateProvider(Router(
            lookup: (_, _) => Task.FromException<HttpResponseMessage>(
                new IOException("sensitive lookup io detail")),
            search: (_, _) => throw new InvalidOperationException("Search must not run after lookup IO failure.")));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.Failed, result.Status);
        Assert.Equal("Не удалось получить ответ Nexus Mods.", result.Message);
        Assert.DoesNotContain("sensitive", result.Message);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task SearchAsync_IoFailureReturnsSafeMessage()
    {
        var (provider, handler) = CreateProvider(Router(
            lookupJson: HadesLookupJson,
            search: (_, _) => Task.FromException<HttpResponseMessage>(
                new IOException("sensitive io detail"))));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.Failed, result.Status);
        Assert.Equal("Не удалось получить ответ Nexus Mods.", result.Message);
        Assert.DoesNotContain("sensitive", result.Message);
        Assert.Equal(2, handler.CallCount);
    }

    [Fact]
    public async Task SearchAsync_LookupTimeoutReturnsTimedOut()
    {
        var (provider, handler) = CreateProvider(
            Router(
                lookup: async (_, cancellationToken) =>
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                    return new HttpResponseMessage(HttpStatusCode.OK);
                },
                search: (_, _) => throw new InvalidOperationException("Search must not run after lookup timeout.")),
            new NexusModsSearchOptions { RequestTimeout = TimeSpan.FromMilliseconds(50) });

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.TimedOut, result.Status);
        Assert.Empty(result.Candidates);
        Assert.Equal("Nexus Mods не ответил вовремя.", result.Message);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task SearchAsync_SearchTimeoutReturnsTimedOut()
    {
        var (provider, handler) = CreateProvider(
            Router(
                lookupJson: HadesLookupJson,
                search: async (_, cancellationToken) =>
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                    return new HttpResponseMessage(HttpStatusCode.OK);
                }),
            new NexusModsSearchOptions { RequestTimeout = TimeSpan.FromMilliseconds(50) });

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.TimedOut, result.Status);
        Assert.Empty(result.Candidates);
        Assert.Equal("Nexus Mods не ответил вовремя.", result.Message);
        Assert.Equal(2, handler.CallCount);
    }

    [Fact]
    public async Task SearchAsync_TimeoutWhileReadingBodyReturnsTimedOut()
    {
        var (provider, handler) = CreateProvider(
            Router(
                lookupJson: HadesLookupJson,
                search: (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StreamContent(new StallingStream())
                })),
            new NexusModsSearchOptions { RequestTimeout = TimeSpan.FromMilliseconds(50) });

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.TimedOut, result.Status);
        Assert.Empty(result.Candidates);
        Assert.Equal(2, handler.CallCount);
    }

    [Fact]
    public async Task SearchAsync_CallerCancellationPropagates()
    {
        var (provider, handler) = CreateProvider(Router(lookupJson: HadesLookupJson, searchJson: WrapMods(ValidModJson)));

        using var preCanceled = new CancellationTokenSource();
        preCanceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => provider.SearchAsync(new ModSearchRequest("Hades", null), preCanceled.Token));
        Assert.Equal(0, handler.CallCount);

        var searchStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var activeHandler = new StubHttpMessageHandler(Router(
            lookupJson: HadesLookupJson,
            search: async (_, cancellationToken) =>
            {
                searchStarted.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return new HttpResponseMessage(HttpStatusCode.OK);
            }));
        var activeProvider = new NexusModsSearchProvider(
            new HttpClient(activeHandler) { Timeout = Timeout.InfiniteTimeSpan },
            new NexusModsSearchOptions { RequestTimeout = TimeSpan.FromSeconds(30) });
        using var cancellation = new CancellationTokenSource();
        var searchTask = activeProvider.SearchAsync(new ModSearchRequest("Hades", null), cancellation.Token);
        await searchStarted.Task;
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => searchTask);
        Assert.Equal(2, activeHandler.CallCount);
    }

    [Fact]
    public async Task SearchAsync_OversizedResponseReturnsInvalidResponse()
    {
        var body = "{}" + new string(' ', NexusModsSearchProvider.MaxResponseBytes);
        var (provider, handler) = CreateProvider(Router(
            lookupJson: HadesLookupJson,
            search: (_, _) => Task.FromResult(JsonResponse(HttpStatusCode.OK, body))));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.InvalidResponse, result.Status);
        Assert.Equal("Nexus Mods вернул слишком большой ответ поиска.", result.Message);
        Assert.Equal(2, handler.CallCount);
        Assert.Single(SearchRequests(handler));
    }

    [Fact]
    public async Task SearchAsync_WithServiceUsesGameTagIdentityAndMarksResultsUnverified()
    {
        const string lookupJson = """
            {
              "data": {
                "games": {
                  "nodes": [
                    { "name": "Cyberpunk 2077", "domainName": "cyberpunk2077" },
                    { "name": "Starfield", "domainName": "starfield" }
                  ]
                }
              }
            }
            """;
        const string rightGameMod = """
            {
              "id": "17983028068567",
              "game_scoped_id": "215",
              "game": { "domain_name": "cyberpunk2077", "name": "Cyberpunk 2077" },
              "name": "Enhanced DualSense Support",
              "summary": "Adds haptic feedback.",
              "updated_at": "2026-12-01T10:00:00Z"
            }
            """;
        const string otherGameMod = """
            {
              "id": "2",
              "game_scoped_id": "500",
              "game": { "domain_name": "starfield", "name": "Starfield" },
              "name": "Starfield DualSense Icons"
            }
            """;
        const string unrelatedMod = """
            {
              "id": "3",
              "game_scoped_id": "501",
              "game": { "domain_name": "cyberpunk2077", "name": "Cyberpunk 2077" },
              "name": "Photomode Unlock",
              "summary": "Camera options."
            }
            """;
        var handler = new StubHttpMessageHandler(Router(
            lookupJson: lookupJson,
            searchJson: WrapMods(rightGameMod, otherGameMod, unrelatedMod)));
        var provider = new NexusModsSearchProvider(new HttpClient(handler));
        var service = new ModSearchService(new FakeCompatibilityRepository(), [provider]);

        var response = await service.SearchAsync(new ModSearchRequest("Cyberpunk 2077", null));

        Assert.False(response.HasSourceFailures);
        var result = Assert.Single(response.Results);
        Assert.Equal("nexusmods", result.SourceId);
        Assert.Equal("nexusmods:17983028068567", result.StableId);
        Assert.Equal("Enhanced DualSense Support", result.Title);
        Assert.Equal("https://www.nexusmods.com/cyberpunk2077/mods/215", result.SourceUrl);
        Assert.Equal(CompatibilityTrustStatus.Unverified, result.TrustStatus);
        Assert.Equal(new[] { "dualsense", "haptic feedback" }, result.MatchedTerms);
        Assert.Equal(60d, result.RelevanceScore);

        var state = Assert.Single(response.Sources, source => source.SourceId == "nexusmods");
        Assert.Equal("Nexus Mods", state.DisplayName);
        Assert.Equal(ModSearchSourceStatus.Succeeded, state.Status);
        Assert.Equal(1, state.ResultCount);
        Assert.Null(state.Message);
        Assert.Equal(ExpectedCallCount(), handler.CallCount);
    }

    [Fact]
    public async Task SearchAsync_WithServiceAcceptsPlaystationAliasesAndTriggerModsWithoutDualSenseKeyword()
    {
        var searchHandler = SearchByQuery(query => query switch
        {
            "ps4" => WrapMods(ModJson(
                "14",
                "PS4 Button Icons",
                domain: "cyberpunk2077",
                gameName: "Cyberpunk 2077",
                scopedId: "14")),
            "ps5" => WrapMods(ModJson(
                "10",
                "PS5 Button Icons",
                domain: "cyberpunk2077",
                gameName: "Cyberpunk 2077",
                scopedId: "10")),
            "ps icons" => WrapMods(ModJson(
                "16",
                "PS Icons",
                domain: "cyberpunk2077",
                gameName: "Cyberpunk 2077",
                scopedId: "16")),
            "playstation" => WrapMods(
                ModJson(
                    "12",
                    "Playstation Prompts",
                    domain: "cyberpunk2077",
                    gameName: "Cyberpunk 2077",
                    scopedId: "12"),
                ModJson(
                    "15",
                    "Button Icons Pack",
                    domain: "cyberpunk2077",
                    gameName: "Cyberpunk 2077",
                    scopedId: "15")),
            "adaptive trigger" => WrapMods(ModJson(
                "11",
                "Adaptive Triggers for Cyberpunk",
                domain: "cyberpunk2077",
                gameName: "Cyberpunk 2077",
                scopedId: "11")),
            _ => WrapMods()
        });
        var handler = new StubHttpMessageHandler(Router(
            lookupJson: LookupJson(("Cyberpunk 2077", "cyberpunk2077")),
            search: searchHandler));
        var provider = new NexusModsSearchProvider(new HttpClient(handler));
        var service = new ModSearchService(new FakeCompatibilityRepository(), [provider]);

        var response = await service.SearchAsync(new ModSearchRequest("Cyberpunk 2077", null));

        Assert.False(response.HasSourceFailures);
        Assert.Equal(5, response.Results.Count);
        Assert.DoesNotContain(response.Results, result => result.StableId == "nexusmods:15");
        foreach (var (id, expectedTitle) in new[]
                 {
                     ("14", "PS4 Button Icons"),
                     ("10", "PS5 Button Icons"),
                     ("16", "PS Icons"),
                     ("12", "Playstation Prompts")
                 })
        {
            var result = Assert.Single(response.Results, item => item.StableId == $"nexusmods:{id}");
            Assert.Equal(expectedTitle, result.Title);
            Assert.Equal(CompatibilityTrustStatus.Unverified, result.TrustStatus);
            Assert.Equal(new[] { "playstation icons" }, result.MatchedTerms);
            Assert.DoesNotContain("dualsense", result.MatchedTerms, StringComparer.OrdinalIgnoreCase);
        }

        var triggers = Assert.Single(response.Results, result => result.StableId == "nexusmods:11");
        Assert.Equal("Adaptive Triggers for Cyberpunk", triggers.Title);
        Assert.Equal(CompatibilityTrustStatus.Unverified, triggers.TrustStatus);
        Assert.Equal(new[] { "adaptive triggers" }, triggers.MatchedTerms);
        Assert.DoesNotContain("dualsense", triggers.MatchedTerms, StringComparer.OrdinalIgnoreCase);

        var state = Assert.Single(response.Sources, source => source.SourceId == "nexusmods");
        Assert.Equal(ModSearchSourceStatus.Succeeded, state.Status);
        Assert.Equal(5, state.ResultCount);
        Assert.Equal(ExpectedCallCount(), handler.CallCount);
    }

    [Fact]
    public async Task SearchAsync_AgainstTokenRequiringApiFindsExpectedModsAndExcludesGenericButtonIcons()
    {
        var catalog = new (string Id, string Name)[]
        {
            ("101", "DualSense Support"),
            ("102", "Gyro Aiming"),
            ("103", "PS4 Button Icons"),
            ("104", "PS Icons"),
            ("105", "Playstation Prompts"),
            ("106", "Button Icons Pack")
        };
        var observedQueries = new List<string>();
        var handler = new StubHttpMessageHandler(Router(
            lookupJson: LookupJson(("Cyberpunk 2077", "cyberpunk2077")),
            search: async (request, cancellationToken) =>
            {
                var query = await ReadQueryAsync(request, cancellationToken);
                observedQueries.Add(query);
                var matchingMods = catalog
                    .Where(mod => ModNameContainsAllQueryTokens(mod.Name, query))
                    .Select(mod => ModJson(
                        mod.Id,
                        mod.Name,
                        domain: "cyberpunk2077",
                        gameName: "Cyberpunk 2077",
                        scopedId: mod.Id))
                    .ToArray();
                return JsonResponse(HttpStatusCode.OK, WrapMods(matchingMods));
            }));
        var provider = new NexusModsSearchProvider(new HttpClient(handler));
        var service = new ModSearchService(new FakeCompatibilityRepository(), [provider]);

        var response = await service.SearchAsync(new ModSearchRequest("Cyberpunk 2077", null));

        Assert.False(response.HasSourceFailures);
        Assert.Equal(ExpectedSearchQueries(null), observedQueries);
        Assert.Equal(5, response.Results.Count);
        Assert.DoesNotContain(response.Results, result => result.StableId == "nexusmods:106");

        var dualSense = Assert.Single(response.Results, result => result.StableId == "nexusmods:101");
        Assert.Equal("DualSense Support", dualSense.Title);
        Assert.Equal(new[] { "dualsense" }, dualSense.MatchedTerms);

        var gyro = Assert.Single(response.Results, result => result.StableId == "nexusmods:102");
        Assert.Equal("Gyro Aiming", gyro.Title);
        Assert.Equal(new[] { "gyroscope" }, gyro.MatchedTerms);

        foreach (var (id, expectedTitle) in new[]
                 {
                     ("103", "PS4 Button Icons"),
                     ("104", "PS Icons"),
                     ("105", "Playstation Prompts")
                 })
        {
            var result = Assert.Single(response.Results, item => item.StableId == $"nexusmods:{id}");
            Assert.Equal(expectedTitle, result.Title);
            Assert.Equal(new[] { "playstation icons" }, result.MatchedTerms);
            Assert.Equal(CompatibilityTrustStatus.Unverified, result.TrustStatus);
        }

        var state = Assert.Single(response.Sources, source => source.SourceId == "nexusmods");
        Assert.Equal(ModSearchSourceStatus.Succeeded, state.Status);
        Assert.Equal(5, state.ResultCount);
        Assert.Equal(ExpectedCallCount(), handler.CallCount);
    }

    [Fact]
    public void Constructor_ValidatesClientOptionsAndApplicationHeaders()
    {
        Assert.Throws<ArgumentNullException>(() => new NexusModsSearchProvider(null!));

        var httpClient = new HttpClient(new StubHttpMessageHandler(
            (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))));
        Assert.Throws<ArgumentOutOfRangeException>(() => new NexusModsSearchProvider(
            httpClient,
            new NexusModsSearchOptions { RequestTimeout = TimeSpan.Zero }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new NexusModsSearchProvider(
            httpClient,
            new NexusModsSearchOptions { RequestTimeout = Timeout.InfiniteTimeSpan }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new NexusModsSearchProvider(
            httpClient,
            new NexusModsSearchOptions { RequestTimeout = TimeSpan.FromDays(60) }));
        Assert.Throws<ArgumentException>(() => new NexusModsSearchProvider(
            httpClient,
            new NexusModsSearchOptions { ApiKey = "line\nbreak" }));
        Assert.Throws<ArgumentException>(() => new NexusModsSearchProvider(
            httpClient,
            new NexusModsSearchOptions { ApiKey = "has space" }));
        var nonAsciiKeyError = Assert.Throws<ArgumentException>(() => new NexusModsSearchProvider(
            httpClient,
            new NexusModsSearchOptions { ApiKey = "секретный-ключ" }));
        Assert.Contains("ASCII", nonAsciiKeyError.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("секретный-ключ", nonAsciiKeyError.Message, StringComparison.Ordinal);
        var nonAsciiLatinKeyError = Assert.Throws<ArgumentException>(() => new NexusModsSearchProvider(
            httpClient,
            new NexusModsSearchOptions { ApiKey = "key-é" }));
        Assert.Contains("ASCII", nonAsciiLatinKeyError.Message, StringComparison.Ordinal);

        Assert.Throws<ArgumentException>(() => new NexusModsSearchProvider(
            httpClient,
            new NexusModsSearchOptions { ApplicationName = " " }));
        Assert.Throws<ArgumentException>(() => new NexusModsSearchProvider(
            httpClient,
            new NexusModsSearchOptions { ApplicationName = "bad\nname" }));
        Assert.Throws<ArgumentException>(() => new NexusModsSearchProvider(
            httpClient,
            new NexusModsSearchOptions { ApplicationName = new string('a', 65) }));
        Assert.Throws<ArgumentException>(() => new NexusModsSearchProvider(
            httpClient,
            new NexusModsSearchOptions { ApplicationVersion = " " }));
        Assert.Throws<ArgumentException>(() => new NexusModsSearchProvider(
            httpClient,
            new NexusModsSearchOptions { ApplicationVersion = "bad\rversion" }));
        Assert.Throws<ArgumentException>(() => new NexusModsSearchProvider(
            httpClient,
            new NexusModsSearchOptions { ApplicationVersion = new string('1', 65) }));
    }

    private static (NexusModsSearchProvider Provider, StubHttpMessageHandler Handler) CreateProvider(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder,
        NexusModsSearchOptions? options = null,
        TimeProvider? timeProvider = null)
    {
        var handler = new StubHttpMessageHandler(responder);
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        return (new NexusModsSearchProvider(client, options, timeProvider), handler);
    }

    private static Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Router(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? lookup = null,
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? search = null,
        string? lookupJson = null,
        string? searchJson = null)
    {
        return (request, cancellationToken) =>
        {
            var uri = request.RequestUri!.AbsoluteUri;
            if (uri == GraphQlEndpoint)
            {
                if (lookup is not null)
                {
                    return lookup(request, cancellationToken);
                }

                if (lookupJson is not null)
                {
                    return Task.FromResult(JsonResponse(HttpStatusCode.OK, lookupJson));
                }

                throw new InvalidOperationException("Unexpected game lookup request.");
            }

            if (uri == SearchEndpoint)
            {
                if (search is not null)
                {
                    return search(request, cancellationToken);
                }

                if (searchJson is not null)
                {
                    return Task.FromResult(JsonResponse(HttpStatusCode.OK, searchJson));
                }

                throw new InvalidOperationException("Unexpected search request.");
            }

            throw new InvalidOperationException($"Unexpected request URI: {uri}");
        };
    }

    private static Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> SearchByQuery(
        Func<string, string> payloadForQuery)
    {
        return async (request, cancellationToken) =>
        {
            var query = await ReadQueryAsync(request, cancellationToken);
            return JsonResponse(HttpStatusCode.OK, payloadForQuery(query));
        };
    }

    private static async Task<string> ReadQueryAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var body = await request.Content!.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        using var document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty("query").GetString()!;
    }

    private static CapturedRequest[] SearchRequests(StubHttpMessageHandler handler)
    {
        return handler.Requests
            .Where(request => request.RequestUri.AbsoluteUri == SearchEndpoint)
            .ToArray();
    }

    private static bool ModNameContainsAllQueryTokens(string modName, string query)
    {
        var nameTokens = ModSearchText.Tokenize(modName);
        var queryTokens = ModSearchText.Tokenize(query);
        return queryTokens.Length > 0
            && queryTokens.All(queryToken => nameTokens.Any(
                nameToken => nameToken.Contains(queryToken, StringComparison.Ordinal)));
    }

    private static string[] ExpectedSearchQueries(IReadOnlyList<string>? keywords)
    {
        return NexusModsSearchRequestBuilder.BuildSearchQueries(keywords).ToArray();
    }

    private static int ExpectedCallCount(IReadOnlyList<string>? keywords = null)
    {
        return 1 + ExpectedSearchQueries(keywords).Length;
    }

    private static void AssertSearchBodies(
        StubHttpMessageHandler handler,
        IReadOnlyList<string> expectedQueries,
        string expectedDomain,
        int expectedPageSize)
    {
        var requests = SearchRequests(handler);
        Assert.Equal(expectedQueries.Count, requests.Length);
        for (var index = 0; index < requests.Length; index++)
        {
            using var document = JsonDocument.Parse(requests[index].Body!);
            var root = document.RootElement;
            Assert.Equal(expectedQueries[index], root.GetProperty("query").GetString());
            var filters = root.GetProperty("filters");
            Assert.Equal("exclude", filters.GetProperty("adult").GetString());
            Assert.Equal(
                new[] { expectedDomain },
                filters.GetProperty("games").EnumerateArray().Select(item => item.GetString()));
            var pagination = root.GetProperty("pagination");
            Assert.Equal("page", pagination.GetProperty("type").GetString());
            Assert.Equal(1, pagination.GetProperty("page").GetInt32());
            Assert.Equal(expectedPageSize, pagination.GetProperty("page_size").GetInt32());
        }
    }

    private static string GetLookupGameName(StubHttpMessageHandler handler)
    {
        var lookupRequest = Assert.Single(handler.Requests, request =>
            request.RequestUri.AbsoluteUri == GraphQlEndpoint);
        using var document = JsonDocument.Parse(lookupRequest.Body!);
        return document.RootElement.GetProperty("variables").GetProperty("name").GetString()!;
    }

    private static string LookupJson(params (string Name, string Domain)[] nodes)
    {
        return JsonSerializer.Serialize(new
        {
            data = new
            {
                games = new
                {
                    nodes = nodes.Select(node => new Dictionary<string, string>
                    {
                        ["name"] = node.Name,
                        ["domainName"] = node.Domain
                    }).ToArray()
                }
            }
        });
    }

    private static string ModJson(
        string? id,
        string name,
        string domain = "hades",
        string gameName = "Hades",
        string scopedId = "1",
        string? summary = null)
    {
        var payload = new Dictionary<string, object?>
        {
            ["game_scoped_id"] = scopedId,
            ["game"] = new Dictionary<string, object?>
            {
                ["domain_name"] = domain,
                ["name"] = gameName
            },
            ["name"] = name
        };
        if (id is not null)
        {
            payload["id"] = id;
        }

        if (summary is not null)
        {
            payload["summary"] = summary;
        }

        return JsonSerializer.Serialize(payload);
    }

    private static string WrapMods(params string[] mods)
    {
        return $$"""
            {
              "data": {
                "mods": [{{string.Join(",", mods)}}]
              },
              "meta": {
                "page": 1,
                "page_size": 25,
                "total_count": {{mods.Length.ToString(CultureInfo.InvariantCulture)}},
                "type": "page"
              }
            }
            """;
    }

    private static HttpResponseMessage JsonResponse(
        HttpStatusCode statusCode,
        string body,
        Action<HttpResponseMessage>? configure = null)
    {
        var response = new HttpResponseMessage(statusCode)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        configure?.Invoke(response);
        return response;
    }
}
