using System.Globalization;
using System.Net;
using System.Text;
using DualSenseHub.Core.Models;

namespace DualSenseHub.ModSearch.Tests;

public sealed class GitHubModSearchProviderTests
{
    private const string ValidItemJson = """
        {
          "total_count": 1,
          "incomplete_results": false,
          "items": [
            {
              "id": 9876543210,
              "name": "Hades-DualSense-Mod",
              "full_name": "ExampleAuthor/Hades-DualSense-Mod",
              "html_url": "https://github.com/ExampleAuthor/Hades-DualSense-Mod",
              "description": "Adaptive triggers and haptic feedback for Hades",
              "owner": { "login": "ExampleAuthor" },
              "language": "C#",
              "topics": ["dualsense", "hades", "adaptive-triggers"],
              "pushed_at": "2026-11-20T12:30:00Z",
              "updated_at": "2026-12-01T08:00:00Z"
            }
          ]
        }
        """;

    private static readonly DateTimeOffset FixedNow =
        new(2026, 12, 26, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task SearchAsync_MapsRepositoryAndSendsOfficialApiRequest()
    {
        var (provider, handler) = CreateProvider(
            (_, _) => Task.FromResult(JsonResponse(HttpStatusCode.OK, ValidItemJson)),
            timeProvider: new FixedTimeProvider(FixedNow));
        var request = new ModSearchRequest("Hades", 1145360, ["roguelike"]);

        var result = await provider.SearchAsync(request);

        Assert.Equal(ModSearchSourceStatus.Succeeded, result.Status);
        Assert.Null(result.Message);
        Assert.Null(result.RetryAfterAt);
        var candidate = Assert.Single(result.Candidates);
        Assert.Equal("github:9876543210", candidate.StableId);
        Assert.Equal("ExampleAuthor/Hades-DualSense-Mod", candidate.Title);
        Assert.Equal("Adaptive triggers and haptic feedback for Hades", candidate.Description);
        Assert.Equal("https://github.com/ExampleAuthor/Hades-DualSense-Mod", candidate.SourceUrl);
        Assert.Equal("ExampleAuthor", candidate.Author);
        Assert.Null(candidate.UpdatedAt);
        Assert.Equal(new DateTimeOffset(2026, 11, 20, 12, 30, 0, TimeSpan.Zero), candidate.RepositoryActivityAt);
        Assert.Null(candidate.Category);
        Assert.Null(candidate.DownloadUrl);
        Assert.Null(candidate.Version);
        Assert.Equal(new[] { "C#", "dualsense", "hades", "adaptive-triggers" }, candidate.Tags);

        Assert.Equal(1, handler.CallCount);
        var captured = Assert.IsType<CapturedRequest>(handler.LastRequest);
        Assert.Equal(HttpMethod.Get, captured.Method);
        Assert.Equal("https://api.github.com/search/repositories", captured.RequestUri.GetLeftPart(UriPartial.Path));
        Assert.Equal("application/vnd.github+json", captured.GetHeader("Accept"));
        Assert.Equal("DualSenseHub-ModSearch", captured.GetHeader("User-Agent"));
        Assert.Equal("2026-03-10", captured.GetHeader("X-GitHub-Api-Version"));
        Assert.Null(captured.GetHeader("Authorization"));

        var query = captured.ParseQuery();
        Assert.Equal("30", query["per_page"]);
        Assert.Equal(
            "(\"Hades\" OR 1145360) (\"dualsense\" OR \"roguelike\" OR \"adaptive triggers\" OR \"haptic feedback\" OR \"playstation icons\") in:name,description,topics",
            query["q"]);
    }

    [Fact]
    public async Task SearchAsync_WithOptionalTokenSendsBearerAuthorization()
    {
        var (provider, handler) = CreateProvider(
            (_, _) => Task.FromResult(JsonResponse(HttpStatusCode.OK, ValidItemJson)),
            new GitHubModSearchOptions { AccessToken = "  test-token  " });

        await provider.SearchAsync(new ModSearchRequest("Hades", null));

        var captured = Assert.IsType<CapturedRequest>(handler.LastRequest);
        Assert.Equal("Bearer test-token", captured.GetHeader("Authorization"));
    }

    [Fact]
    public async Task SearchAsync_WithWhitespaceTokenDoesNotSendAuthorization()
    {
        var (provider, handler) = CreateProvider(
            (_, _) => Task.FromResult(JsonResponse(HttpStatusCode.OK, ValidItemJson)),
            new GitHubModSearchOptions { AccessToken = "   " });

        await provider.SearchAsync(new ModSearchRequest("Hades", null));

        var captured = Assert.IsType<CapturedRequest>(handler.LastRequest);
        Assert.Null(captured.GetHeader("Authorization"));
    }

    [Fact]
    public async Task SearchAsync_EmptyResponseIsSuccessfulWithNoCandidates()
    {
        var (provider, _) = CreateProvider(
            (_, _) => Task.FromResult(JsonResponse(
                HttpStatusCode.OK,
                """{ "total_count": 0, "incomplete_results": false, "items": [] }""")));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.Succeeded, result.Status);
        Assert.Empty(result.Candidates);
        Assert.Null(result.Message);
    }

    [Fact]
    public async Task SearchAsync_IncompleteResultsReturnsCandidatesAndWarning()
    {
        var json = ValidItemJson.Replace("\"incomplete_results\": false", "\"incomplete_results\": true", StringComparison.Ordinal);
        var (provider, _) = CreateProvider(
            (_, _) => Task.FromResult(JsonResponse(HttpStatusCode.OK, json)));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.Succeeded, result.Status);
        Assert.Single(result.Candidates);
        Assert.Equal("GitHub вернул неполные результаты поиска.", result.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{ "total_count": "zero", "items": [] }""")]
    [InlineData("""{ "total_count": -1, "items": [] }""")]
    [InlineData("""{ "total_count": 0, "items": {} }""")]
    [InlineData("""{ "total_count": 0, "items": null }""")]
    [InlineData("""{ "total_count": 0, "items": [], "incomplete_results": "yes" }""")]
    public async Task SearchAsync_InvalidEnvelopeOrJsonReturnsInvalidResponse(string payload)
    {
        var (provider, _) = CreateProvider(
            (_, _) => Task.FromResult(JsonResponse(HttpStatusCode.OK, payload)));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.InvalidResponse, result.Status);
        Assert.Empty(result.Candidates);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
    }

    [Fact]
    public async Task SearchAsync_SkipsMalformedItemsAndPreservesValidOnes()
    {
        const string json = """
            {
              "total_count": 7,
              "incomplete_results": false,
              "items": [
                {
                  "id": 42,
                  "full_name": "Owner/Valid",
                  "html_url": "https://github.com/Owner/Valid",
                  "description": "Adaptive triggers mod",
                  "owner": { "login": "OwnerLogin" },
                  "pushed_at": "2026-11-01T10:00:00+02:00",
                  "updated_at": "2026-12-01T00:00:00Z"
                },
                {
                  "id": 43,
                  "full_name": "Owner/Insecure",
                  "html_url": "http://github.com/Owner/Insecure"
                },
                {
                  "id": 44,
                  "full_name": "Owner/OtherHost",
                  "html_url": "https://example.com/Owner/OtherHost"
                },
                {
                  "id": 45,
                  "full_name": "Owner/Script",
                  "html_url": "javascript:alert(1)"
                },
                {
                  "id": 46,
                  "html_url": "https://github.com/Owner/NoTitle"
                },
                {
                  "id": 47,
                  "full_name": "Owner/Query",
                  "html_url": "https://github.com/Owner/Query?tab=readme"
                },
                {
                  "full_name": "Owner/Fallback-Repo",
                  "html_url": "https://github.com/Owner/Fallback-Repo",
                  "updated_at": "2026-10-01T00:00:00Z"
                }
              ]
            }
            """;
        var (provider, _) = CreateProvider(
            (_, _) => Task.FromResult(JsonResponse(HttpStatusCode.OK, json)));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.Succeeded, result.Status);
        Assert.Equal("Пропущено некорректных записей GitHub: 5.", result.Message);
        Assert.Equal(2, result.Candidates.Count);

        var valid = result.Candidates[0];
        Assert.Equal("github:42", valid.StableId);
        Assert.Equal("Owner/Valid", valid.Title);
        Assert.Equal("https://github.com/Owner/Valid", valid.SourceUrl);
        Assert.Equal("OwnerLogin", valid.Author);
        Assert.Null(valid.UpdatedAt);
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 8, 0, 0, TimeSpan.Zero), valid.RepositoryActivityAt);

        var fallback = result.Candidates[1];
        Assert.Equal("github:owner/fallback-repo", fallback.StableId);
        Assert.Equal("Owner/Fallback-Repo", fallback.Title);
        Assert.Equal("https://github.com/Owner/Fallback-Repo", fallback.SourceUrl);
        Assert.Equal("Owner", fallback.Author);
        Assert.Null(fallback.UpdatedAt);
        Assert.Equal(new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero), fallback.RepositoryActivityAt);
        Assert.Null(fallback.Description);
        Assert.Empty(fallback.Tags);
    }

    [Fact]
    public async Task SearchAsync_PreservesMultilineDescription()
    {
        const string json = """
            {
              "items": [
                {
                  "id": 99,
                  "full_name": "Owner/Multiline",
                  "html_url": "https://github.com/Owner/Multiline",
                  "description": "Adds adaptive triggers\r\nand haptic feedback"
                }
              ]
            }
            """;
        var (provider, _) = CreateProvider(
            (_, _) => Task.FromResult(JsonResponse(HttpStatusCode.OK, json)));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.Succeeded, result.Status);
        var candidate = Assert.Single(result.Candidates);
        Assert.Equal("Adds adaptive triggers\r\nand haptic feedback", candidate.Description);
    }

    [Fact]
    public async Task SearchAsync_AllItemsMalformedReturnsInvalidResponse()
    {
        const string json = """
            {
              "items": [
                { "id": 1, "full_name": "Owner/One", "html_url": "javascript:alert(1)" },
                { "id": 2, "full_name": "Owner/Two", "html_url": "ftp://github.com/Owner/Two" },
                "not an object"
              ]
            }
            """;
        var (provider, _) = CreateProvider(
            (_, _) => Task.FromResult(JsonResponse(HttpStatusCode.OK, json)));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.InvalidResponse, result.Status);
        Assert.Empty(result.Candidates);
        Assert.Equal("GitHub вернул результаты без корректных данных или ссылок.", result.Message);
    }

    [Fact]
    public async Task SearchAsync_TimeoutReturnsTimedOut()
    {
        var (provider, handler) = CreateProvider(
            async (_, cancellationToken) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return new HttpResponseMessage(HttpStatusCode.OK);
            },
            new GitHubModSearchOptions { RequestTimeout = TimeSpan.FromMilliseconds(50) });

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.TimedOut, result.Status);
        Assert.Empty(result.Candidates);
        Assert.Equal("GitHub не ответил вовремя.", result.Message);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task SearchAsync_TimeoutWhileReadingBodyReturnsTimedOut()
    {
        var (provider, _) = CreateProvider(
            (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new StallingStream())
            }),
            new GitHubModSearchOptions { RequestTimeout = TimeSpan.FromMilliseconds(50) });

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.TimedOut, result.Status);
        Assert.Empty(result.Candidates);
    }

    [Fact]
    public async Task SearchAsync_CallerCancellationPropagates()
    {
        var (provider, handler) = CreateProvider(
            async (_, cancellationToken) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return new HttpResponseMessage(HttpStatusCode.OK);
            },
            new GitHubModSearchOptions { RequestTimeout = TimeSpan.FromSeconds(30) });

        using var preCanceled = new CancellationTokenSource();
        preCanceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => provider.SearchAsync(new ModSearchRequest("Hades", null), preCanceled.Token));
        Assert.Equal(0, handler.CallCount);

        using var cancellation = new CancellationTokenSource();
        var searchTask = provider.SearchAsync(new ModSearchRequest("Hades", null), cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => searchTask);
    }

    [Fact]
    public async Task SearchAsync_RateLimited403UsesResetHeader()
    {
        var resetAt = FixedNow.AddMinutes(7);
        var (provider, _) = CreateProvider(
            (_, _) =>
            {
                var response = JsonResponse(
                    HttpStatusCode.Forbidden,
                    """{ "message": "API rate limit exceeded" }""",
                    message => message.Headers.TryAddWithoutValidation("x-ratelimit-remaining", "0"));
                response.Headers.TryAddWithoutValidation(
                    "x-ratelimit-reset",
                    resetAt.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
                return Task.FromResult(response);
            },
            timeProvider: new FixedTimeProvider(FixedNow));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.RateLimited, result.Status);
        Assert.Empty(result.Candidates);
        Assert.Equal(resetAt, result.RetryAfterAt);
        Assert.Contains("ограничил частоту запросов", result.Message);
    }

    [Fact]
    public async Task SearchAsync_429WithRetryAfterPrefersRetryAfterHeader()
    {
        var resetAt = FixedNow.AddMinutes(30);
        var (provider, _) = CreateProvider(
            (_, _) =>
            {
                var response = JsonResponse(
                    HttpStatusCode.TooManyRequests,
                    """{ "message": "secondary rate limit" }""");
                response.Headers.TryAddWithoutValidation("Retry-After", "120");
                response.Headers.TryAddWithoutValidation(
                    "x-ratelimit-reset",
                    resetAt.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
                return Task.FromResult(response);
            },
            timeProvider: new FixedTimeProvider(FixedNow));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.RateLimited, result.Status);
        Assert.Equal(FixedNow.AddSeconds(120), result.RetryAfterAt);
    }

    [Fact]
    public async Task SearchAsync_ForbiddenWithoutRateLimitHeadersIsFailure()
    {
        var (provider, _) = CreateProvider(
            (_, _) => Task.FromResult(JsonResponse(
                HttpStatusCode.Forbidden,
                """{ "message": "Resource not accessible" }""",
                response =>
                {
                    response.Headers.TryAddWithoutValidation("x-ratelimit-remaining", "7");
                    response.Headers.TryAddWithoutValidation("x-ratelimit-reset", "2000000000");
                })));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.Failed, result.Status);
        Assert.Empty(result.Candidates);
        Assert.Null(result.RetryAfterAt);
        Assert.Contains("403", result.Message);
    }

    [Fact]
    public async Task SearchAsync_SecondaryRateLimited403WithRemainingBudgetReturnsRateLimited()
    {
        var (provider, _) = CreateProvider(
            (_, _) =>
            {
                var response = JsonResponse(
                    HttpStatusCode.Forbidden,
                    """{ "message": "You have exceeded a secondary rate limit. Please wait a few minutes before you try again." }""",
                    message => message.Headers.TryAddWithoutValidation("x-ratelimit-remaining", "7"));
                response.Headers.TryAddWithoutValidation(
                    "x-ratelimit-reset",
                    FixedNow.AddMinutes(30).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
                return Task.FromResult(response);
            },
            timeProvider: new FixedTimeProvider(FixedNow));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.RateLimited, result.Status);
        Assert.Empty(result.Candidates);
        Assert.Contains("ограничил частоту запросов", result.Message);
        Assert.Equal(FixedNow.AddMinutes(1), result.RetryAfterAt);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "401")]
    [InlineData(HttpStatusCode.UnprocessableEntity, "422")]
    [InlineData(HttpStatusCode.InternalServerError, "500")]
    [InlineData(HttpStatusCode.NotFound, "404")]
    public async Task SearchAsync_NonSuccessHttpStatusReturnsFailed(
        HttpStatusCode statusCode,
        string expectedStatusText)
    {
        var (provider, _) = CreateProvider(
            (_, _) => Task.FromResult(JsonResponse(statusCode, """{ "message": "error" }""")));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.Failed, result.Status);
        Assert.Empty(result.Candidates);
        Assert.Contains(expectedStatusText, result.Message);
    }

    [Fact]
    public async Task SearchAsync_NetworkFailureReturnsSafeMessage()
    {
        var (provider, _) = CreateProvider(
            (_, _) => Task.FromException<HttpResponseMessage>(
                new HttpRequestException("sensitive transport detail")));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.Failed, result.Status);
        Assert.Equal("Не удалось подключиться к GitHub.", result.Message);
        Assert.DoesNotContain("sensitive", result.Message);
    }

    [Fact]
    public async Task SearchAsync_OversizedResponseReturnsInvalidResponse()
    {
        var body = "{\"items\":[]}" + new string(' ', GitHubModSearchProvider.MaxResponseBytes);
        var (provider, _) = CreateProvider(
            (_, _) => Task.FromResult(JsonResponse(HttpStatusCode.OK, body)));

        var result = await provider.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(ModSearchSourceStatus.InvalidResponse, result.Status);
        Assert.Equal("GitHub вернул слишком большой ответ поиска.", result.Message);
    }

    [Fact]
    public void Constructor_ValidatesClientAndOptions()
    {
        Assert.Throws<ArgumentNullException>(() => new GitHubModSearchProvider(null!));

        var httpClient = new HttpClient(new StubHttpMessageHandler(
            (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))));
        Assert.Throws<ArgumentOutOfRangeException>(() => new GitHubModSearchProvider(
            httpClient,
            new GitHubModSearchOptions { RequestTimeout = TimeSpan.Zero }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new GitHubModSearchProvider(
            httpClient,
            new GitHubModSearchOptions { RequestTimeout = Timeout.InfiniteTimeSpan }));
        Assert.Throws<ArgumentException>(() => new GitHubModSearchProvider(
            httpClient,
            new GitHubModSearchOptions { AccessToken = "line\nbreak" }));
    }

    private static (GitHubModSearchProvider Provider, StubHttpMessageHandler Handler) CreateProvider(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder,
        GitHubModSearchOptions? options = null,
        TimeProvider? timeProvider = null)
    {
        var handler = new StubHttpMessageHandler(responder);
        var client = new HttpClient(handler);
        return (new GitHubModSearchProvider(client, options, timeProvider), handler);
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
