using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using DualSenseHub.Core.Abstractions;
using DualSenseHub.Core.Models;

namespace DualSenseHub.ModSearch;

/// <summary>
/// Searches public GitHub repositories through the official repository search API.
/// No token is required; an optional token can be supplied via <see cref="GitHubModSearchOptions"/>.
/// Candidates expose only verifiable repository metadata; the service presents them as
/// <see cref="CompatibilityTrustStatus.Unverified"/> findings and never scrapes GitHub HTML pages.
/// </summary>
public sealed class GitHubModSearchProvider : IModSearchProvider
{
    public const string DefaultSourceId = "github";
    public const string DefaultDisplayName = "GitHub";

    internal const string ApiVersion = "2026-03-10";
    internal const string UserAgent = "DualSenseHub-ModSearch";
    internal const int MaxResponseBytes = 2 * 1024 * 1024;

    private const string RateLimitMessage =
        "GitHub ограничил частоту запросов поиска. Повторите поиск позже или настройте необязательный токен доступа.";
    private const string TimeoutMessage = "GitHub не ответил вовремя.";
    private const string ConnectionFailureMessage = "Не удалось подключиться к GitHub.";
    private const string ResponseFailureMessage = "Не удалось получить ответ GitHub.";
    private const string TooLargeMessage = "GitHub вернул слишком большой ответ поиска.";

    private static readonly Uri SearchEndpoint =
        new("https://api.github.com/search/repositories", UriKind.Absolute);

    private static readonly TimeSpan MaxRequestTimeout =
        TimeSpan.FromMilliseconds(uint.MaxValue - 1);

    private readonly HttpClient _httpClient;
    private readonly GitHubModSearchOptions _options;
    private readonly TimeProvider _timeProvider;

    public GitHubModSearchProvider(
        HttpClient httpClient,
        GitHubModSearchOptions? options = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);

        _options = ValidateOptions(options ?? new GitHubModSearchOptions());
        _httpClient = httpClient;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public string SourceId => DefaultSourceId;

    public string DisplayName => DefaultDisplayName;

    public async Task<ModSearchProviderResult> SearchAsync(
        ModSearchRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        var query = GitHubSearchQueryBuilder.Build(request);
        var requestUri = BuildSearchUri(query, request.MaxResultsPerSource);

        using var requestMessage = new HttpRequestMessage(HttpMethod.Get, requestUri);
        requestMessage.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        requestMessage.Headers.UserAgent.ParseAdd(UserAgent);
        requestMessage.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", ApiVersion);
        if (_options.AccessToken is { Length: > 0 } accessToken)
        {
            requestMessage.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_options.RequestTimeout);

        try
        {
            using var response = await _httpClient
                .SendAsync(requestMessage, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                .ConfigureAwait(false);

            if (response.StatusCode != HttpStatusCode.OK)
            {
                return await ClassifyErrorResponseAsync(response, timeoutCts.Token).ConfigureAwait(false);
            }

            var body = await ReadBodyAsync(response.Content, timeoutCts.Token).ConfigureAwait(false);
            if (body is null)
            {
                return Failure(ModSearchSourceStatus.InvalidResponse, TooLargeMessage);
            }

            var parsed = GitHubSearchResponseParser.Parse(body);
            if (!parsed.IsValid)
            {
                return Failure(
                    ModSearchSourceStatus.InvalidResponse,
                    parsed.ErrorMessage ?? "GitHub вернул некорректные данные поиска.");
            }

            return new ModSearchProviderResult(
                parsed.Candidates,
                ModSearchSourceStatus.Succeeded,
                BuildSuccessMessage(parsed),
                null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return Failure(ModSearchSourceStatus.TimedOut, TimeoutMessage);
        }
        catch (HttpRequestException)
        {
            return Failure(ModSearchSourceStatus.Failed, ConnectionFailureMessage);
        }
        catch (IOException)
        {
            return Failure(ModSearchSourceStatus.Failed, ResponseFailureMessage);
        }
    }

    private static GitHubModSearchOptions ValidateOptions(GitHubModSearchOptions options)
    {
        if (options.RequestTimeout <= TimeSpan.Zero
            || options.RequestTimeout == Timeout.InfiniteTimeSpan
            || options.RequestTimeout > MaxRequestTimeout)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "Таймаут запроса к GitHub должен быть положительным и поддерживаемым таймером.");
        }

        var accessToken = options.AccessToken?.Trim();
        if (string.IsNullOrEmpty(accessToken))
        {
            accessToken = null;
        }
        else if (accessToken.Any(character => char.IsControl(character) || char.IsWhiteSpace(character)))
        {
            throw new ArgumentException(
                "Токен доступа GitHub не должен содержать пробелы или управляющие символы.",
                nameof(options));
        }

        return new GitHubModSearchOptions
        {
            AccessToken = accessToken,
            RequestTimeout = options.RequestTimeout
        };
    }

    private static Uri BuildSearchUri(string query, int perPage)
    {
        var builder = new StringBuilder();
        builder.Append(SearchEndpoint.AbsoluteUri)
            .Append("?q=").Append(Uri.EscapeDataString(query))
            .Append("&per_page=").Append(perPage.ToString(CultureInfo.InvariantCulture));
        return new Uri(builder.ToString(), UriKind.Absolute);
    }

    private static async Task<string?> ReadBodyAsync(HttpContent content, CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaxResponseBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        var text = Encoding.UTF8.GetString(buffer.GetBuffer(), 0, checked((int)buffer.Length));
        return text.Length > 0 && text[0] == '\uFEFF' ? text[1..] : text;
    }

    private async Task<ModSearchProviderResult> ClassifyErrorResponseAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        var statusCode = (int)response.StatusCode;
        if (statusCode == 429
            || (statusCode == 403 && await IsRateLimitedAsync(response, cancellationToken).ConfigureAwait(false)))
        {
            return new ModSearchProviderResult(
                [],
                ModSearchSourceStatus.RateLimited,
                RateLimitMessage,
                ResolveRetryAfter(response));
        }

        return statusCode switch
        {
            401 => Failure(
                ModSearchSourceStatus.Failed,
                "GitHub отклонил авторизацию (HTTP 401). Проверьте необязательный токен доступа."),
            403 => Failure(
                ModSearchSourceStatus.Failed,
                "GitHub отклонил запрос (HTTP 403). Проверьте права доступа."),
            422 => Failure(
                ModSearchSourceStatus.Failed,
                "GitHub отклонил параметры поискового запроса (HTTP 422)."),
            _ => Failure(
                ModSearchSourceStatus.Failed,
                $"GitHub вернул ошибку HTTP {statusCode.ToString(CultureInfo.InvariantCulture)}.")
        };
    }

    private DateTimeOffset? ResolveRetryAfter(HttpResponseMessage response)
    {
        var now = _timeProvider.GetUtcNow();

        if (TryReadHeader(response, "retry-after", out var retryAfterRaw))
        {
            if (long.TryParse(
                    retryAfterRaw,
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var seconds))
            {
                return seconds > 0 ? now.AddSeconds(seconds) : now;
            }

            if (DateTimeOffset.TryParse(
                    retryAfterRaw,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var retryAt))
            {
                return retryAt;
            }
        }

        var remainingIsZero = TryReadHeader(response, "x-ratelimit-remaining", out var remaining)
            && string.Equals(remaining, "0", StringComparison.Ordinal);
        if (remainingIsZero
            && TryReadHeader(response, "x-ratelimit-reset", out var resetRaw)
            && long.TryParse(
                resetRaw,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var unixSeconds)
            && unixSeconds >= 0)
        {
            try
            {
                return DateTimeOffset.FromUnixTimeSeconds(unixSeconds);
            }
            catch (ArgumentOutOfRangeException)
            {
                // Fall through to the conservative one-minute wait.
            }
        }

        // Official guidance: for a secondary limit without Retry-After and with remaining budget,
        // wait at least one minute before retrying; a primary limit without a usable reset header
        // gets the same conservative fallback.
        return now.AddMinutes(1);
    }

    private static async Task<bool> IsRateLimitedAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        if (TryReadHeader(response, "retry-after", out _))
        {
            return true;
        }

        if (TryReadHeader(response, "x-ratelimit-remaining", out var remaining)
            && string.Equals(remaining, "0", StringComparison.Ordinal))
        {
            return true;
        }

        // Primary limit responses have x-ratelimit-remaining: 0. Secondary limit responses are 403/429
        // with an error message naming the rate limit and may keep a non-zero remaining budget and no
        // Retry-After header, so check the bounded JSON error body before treating 403 as permissions failure.
        var body = await ReadBodyAsync(response.Content, cancellationToken).ConfigureAwait(false);
        return body is not null && IsRateLimitErrorMessage(body);
    }

    private static bool IsRateLimitErrorMessage(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("message", out var messageElement)
                && messageElement.ValueKind == JsonValueKind.String
                && IsRateLimitMessage(messageElement.GetString());
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool IsRateLimitMessage(string? message)
    {
        return !string.IsNullOrWhiteSpace(message)
            && (message.Contains("rate limit", StringComparison.OrdinalIgnoreCase)
                || message.Contains("abuse detection", StringComparison.OrdinalIgnoreCase));
    }

    private static bool TryReadHeader(HttpResponseMessage response, string headerName, out string value)
    {
        value = string.Empty;
        if (!response.Headers.TryGetValues(headerName, out var values))
        {
            return false;
        }

        foreach (var item in values)
        {
            value = item.Trim();
            return true;
        }

        return false;
    }

    private static string? BuildSuccessMessage(GitHubSearchParseResult parsed)
    {
        var parts = new List<string>(2);
        if (parsed.IncompleteResults)
        {
            parts.Add("GitHub вернул неполные результаты поиска.");
        }

        if (parsed.SkippedItems > 0)
        {
            parts.Add($"Пропущено некорректных записей GitHub: {parsed.SkippedItems.ToString(CultureInfo.InvariantCulture)}.");
        }

        return parts.Count == 0 ? null : string.Join(" ", parts);
    }

    private static ModSearchProviderResult Failure(ModSearchSourceStatus status, string message)
    {
        return new ModSearchProviderResult([], status, message, null);
    }
}
