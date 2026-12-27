using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using DualSenseHub.Core.Abstractions;
using DualSenseHub.Core.Models;

namespace DualSenseHub.ModSearch;

/// <summary>
/// Searches public Nexus Mods mods through the official v3 API search endpoint.
/// The game domain is resolved through the official GraphQL games query so that
/// <c>filters.games</c> can scope results to the requested game. No HTML scraping is used.
/// An optional personal API key is sent only as the <c>apikey</c> header and never stored.
/// Candidates expose only verifiable source metadata; the service presents them as
/// <see cref="CompatibilityTrustStatus.Unverified"/> findings.
/// </summary>
public sealed class NexusModsSearchProvider : IModSearchProvider
{
    public const string DefaultSourceId = "nexusmods";
    public const string DefaultDisplayName = "Nexus Mods";
    public const string DefaultApplicationName = "DualSenseHub";
    public const string DefaultApplicationVersion = "1.0.0";

    internal const string UserAgent = "DualSenseHub-ModSearch";
    internal const int MaxResponseBytes = 2 * 1024 * 1024;

    private const string RateLimitMessage = "Nexus Mods ограничил частоту запросов. Повторите поиск позже.";
    private const string TimeoutMessage = "Nexus Mods не ответил вовремя.";
    private const string ConnectionFailureMessage = "Не удалось подключиться к Nexus Mods.";
    private const string ResponseFailureMessage = "Не удалось получить ответ Nexus Mods.";
    private const string TooLargeMessage = "Nexus Mods вернул слишком большой ответ поиска.";

    private static readonly Uri SearchEndpoint =
        new("https://api.nexusmods.com/v3/mods/search", UriKind.Absolute);

    private static readonly Uri GameLookupEndpoint =
        new("https://api.nexusmods.com/v2/graphql", UriKind.Absolute);

    private static readonly TimeSpan MaxRequestTimeout =
        TimeSpan.FromMilliseconds(uint.MaxValue - 1);

    private readonly HttpClient _httpClient;
    private readonly NexusModsSearchOptions _options;
    private readonly TimeProvider _timeProvider;

    public NexusModsSearchProvider(
        HttpClient httpClient,
        NexusModsSearchOptions? options = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);

        _options = ValidateOptions(options ?? new NexusModsSearchOptions());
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

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_options.RequestTimeout);

        try
        {
            IReadOnlyList<string> gameDomains = [];
            if (request.GameName is not null)
            {
                var lookup = await LookupGameDomainsAsync(request.GameName, timeoutCts.Token).ConfigureAwait(false);
                if (lookup.Failure is not null)
                {
                    return lookup.Failure;
                }

                gameDomains = lookup.Domains;
            }

            var body = NexusModsSearchRequestBuilder.BuildSearchBody(
                request.MaxResultsPerSource,
                gameDomains);
            using var requestMessage = BuildRequest(SearchEndpoint, body);
            using var response = await _httpClient
                .SendAsync(requestMessage, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                .ConfigureAwait(false);

            if (response.StatusCode != HttpStatusCode.OK)
            {
                return await ClassifyErrorResponseAsync(response).ConfigureAwait(false);
            }

            var responseBody = await ReadBodyAsync(response.Content, timeoutCts.Token).ConfigureAwait(false);
            if (responseBody is null)
            {
                return Failure(ModSearchSourceStatus.InvalidResponse, TooLargeMessage);
            }

            var parsed = NexusModsSearchResponseParser.Parse(responseBody);
            if (!parsed.IsValid)
            {
                return Failure(
                    ModSearchSourceStatus.InvalidResponse,
                    parsed.ErrorMessage ?? "Nexus Mods вернул некорректные данные поиска.");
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

    private async Task<GameLookupOutcome> LookupGameDomainsAsync(
        string gameName,
        CancellationToken cancellationToken)
    {
        var body = NexusModsSearchRequestBuilder.BuildGameLookupBody(gameName);
        using var requestMessage = BuildRequest(GameLookupEndpoint, body);
        using var response = await _httpClient
            .SendAsync(requestMessage, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        if (response.StatusCode != HttpStatusCode.OK)
        {
            return new GameLookupOutcome([], await ClassifyErrorResponseAsync(response).ConfigureAwait(false));
        }

        var responseBody = await ReadBodyAsync(response.Content, cancellationToken).ConfigureAwait(false);
        if (responseBody is null)
        {
            return new GameLookupOutcome(
                [],
                Failure(ModSearchSourceStatus.InvalidResponse, TooLargeMessage));
        }

        var parsed = NexusModsGameLookupResponseParser.Parse(responseBody, gameName);
        if (!parsed.IsValid)
        {
            return new GameLookupOutcome(
                [],
                Failure(
                    ModSearchSourceStatus.InvalidResponse,
                    parsed.ErrorMessage ?? "Nexus Mods вернул некорректный ответ при определении игры."));
        }

        return new GameLookupOutcome(parsed.Domains, null);
    }

    private HttpRequestMessage BuildRequest(Uri endpoint, string body)
    {
        var requestMessage = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        requestMessage.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        requestMessage.Headers.UserAgent.ParseAdd(UserAgent);
        requestMessage.Headers.TryAddWithoutValidation("Application-Name", _options.ApplicationName);
        requestMessage.Headers.TryAddWithoutValidation("Application-Version", _options.ApplicationVersion);
        if (_options.ApiKey is { Length: > 0 } apiKey)
        {
            requestMessage.Headers.TryAddWithoutValidation("apikey", apiKey);
        }

        return requestMessage;
    }

    private static NexusModsSearchOptions ValidateOptions(NexusModsSearchOptions options)
    {
        if (options.RequestTimeout <= TimeSpan.Zero
            || options.RequestTimeout == Timeout.InfiniteTimeSpan
            || options.RequestTimeout > MaxRequestTimeout)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "Таймаут запроса к Nexus Mods должен быть положительным и поддерживаемым таймером.");
        }

        var apiKey = options.ApiKey?.Trim();
        if (string.IsNullOrEmpty(apiKey))
        {
            apiKey = null;
        }
        else if (apiKey.Any(character => char.IsControl(character) || char.IsWhiteSpace(character)))
        {
            throw new ArgumentException(
                "API-ключ Nexus Mods не должен содержать пробелы или управляющие символы.",
                nameof(options));
        }

        var applicationName = ValidateApplicationHeader(
            options.ApplicationName,
            "Имя приложения Nexus Mods",
            nameof(options));
        var applicationVersion = ValidateApplicationHeader(
            options.ApplicationVersion,
            "Версия приложения Nexus Mods",
            nameof(options));

        return new NexusModsSearchOptions
        {
            ApiKey = apiKey,
            ApplicationName = applicationName,
            ApplicationVersion = applicationVersion,
            RequestTimeout = options.RequestTimeout
        };
    }

    private static string ValidateApplicationHeader(string? value, string fieldDescription, string paramName)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            throw new ArgumentException($"{fieldDescription} не должна быть пустой.", paramName);
        }

        if (trimmed.Length > 64 || trimmed.Any(char.IsControl))
        {
            throw new ArgumentException(
                $"{fieldDescription} не должна быть длиннее 64 символов и содержать управляющие символы.",
                paramName);
        }

        return trimmed;
    }

    private static async Task<string?> ReadBodyAsync(HttpContent? content, CancellationToken cancellationToken)
    {
        if (content is null)
        {
            return string.Empty;
        }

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

    private async Task<ModSearchProviderResult> ClassifyErrorResponseAsync(HttpResponseMessage response)
    {
        var statusCode = (int)response.StatusCode;
        if (statusCode == 429)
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
                "Nexus Mods отклонил авторизацию (HTTP 401). Проверьте необязательный API-ключ."),
            403 => Failure(
                ModSearchSourceStatus.Failed,
                "Nexus Mods отклонил запрос (HTTP 403)."),
            422 => Failure(
                ModSearchSourceStatus.Failed,
                "Nexus Mods отклонил параметры поискового запроса (HTTP 422)."),
            _ => Failure(
                ModSearchSourceStatus.Failed,
                $"Nexus Mods вернул ошибку HTTP {statusCode.ToString(CultureInfo.InvariantCulture)}.")
        };
    }

    private DateTimeOffset ResolveRetryAfter(HttpResponseMessage response)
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
                if (seconds <= 0)
                {
                    return now;
                }

                // Ignore absurd values that cannot be represented instead of failing the provider.
                if (seconds <= (DateTimeOffset.MaxValue - now).TotalSeconds)
                {
                    return now.AddSeconds(seconds);
                }
            }
            else if (DateTimeOffset.TryParse(
                    retryAfterRaw,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var retryAt))
            {
                return retryAt;
            }
        }

        DateTimeOffset? earliestWindowReset = null;
        ConsiderWindowReset(response, "x-rl-daily-remaining", "x-rl-daily-reset", now, ref earliestWindowReset);
        ConsiderWindowReset(response, "x-rl-hourly-remaining", "x-rl-hourly-reset", now, ref earliestWindowReset);
        if (earliestWindowReset is not null)
        {
            return earliestWindowReset.Value;
        }

        // Official guidance: the hourly quota resets at the start of every hour GMT.
        var nextHour = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, 0, 0, TimeSpan.Zero).AddHours(1);
        return nextHour;
    }

    private static void ConsiderWindowReset(
        HttpResponseMessage response,
        string remainingHeader,
        string resetHeader,
        DateTimeOffset now,
        ref DateTimeOffset? earliestReset)
    {
        if (!TryReadHeader(response, remainingHeader, out var remainingRaw)
            || !long.TryParse(remainingRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var remaining)
            || remaining != 0
            || !TryReadHeader(response, resetHeader, out var resetRaw)
            || !DateTimeOffset.TryParse(
                resetRaw,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var resetAt)
            || resetAt <= now)
        {
            return;
        }

        if (earliestReset is null || resetAt < earliestReset.Value)
        {
            earliestReset = resetAt;
        }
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

    private static string? BuildSuccessMessage(NexusModsSearchParseResult parsed)
    {
        return parsed.SkippedItems > 0
            ? $"Пропущено некорректных записей Nexus Mods: {parsed.SkippedItems.ToString(CultureInfo.InvariantCulture)}."
            : null;
    }

    private static ModSearchProviderResult Failure(ModSearchSourceStatus status, string message)
    {
        return new ModSearchProviderResult([], status, message, null);
    }

    private sealed record GameLookupOutcome(
        IReadOnlyList<string> Domains,
        ModSearchProviderResult? Failure);
}
