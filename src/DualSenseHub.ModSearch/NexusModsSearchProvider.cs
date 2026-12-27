using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using DualSenseHub.Core.Abstractions;
using DualSenseHub.Core.Models;

namespace DualSenseHub.ModSearch;

/// <summary>
/// Searches public Nexus Mods mods through the official v3 API search endpoint.
/// The game domain is resolved through the official GraphQL games query so that every search
/// request uses the same <c>filters.games</c> game scope; unresolved or ambiguous games are
/// reported without falling back to an unscoped search. No HTML scraping is used.
/// An optional personal API key is sent only as the <c>apikey</c> header and never stored or logged.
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
    private const string NoGameNameMessage =
        "Nexus Mods: название игры не указано, поэтому игру нельзя сопоставить с Nexus Mods; поиск не выполнен.";
    private const string PartialWarning =
        "Nexus Mods: часть поисковых запросов не выполнена; показаны результаты успешно завершённых запросов.";

    private static readonly Uri SearchEndpoint =
        new("https://api.nexusmods.com/v3/mods/search", UriKind.Absolute);

    private static readonly Uri GameLookupEndpoint =
        new("https://api.nexusmods.com/v2/graphql", UriKind.Absolute);

    private static readonly TimeSpan MaxRequestTimeout =
        TimeSpan.FromMilliseconds(uint.MaxValue - 1);

    private readonly HttpClient _httpClient;
    private readonly NexusModsSearchOptions _options;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Creates a provider over an injected <see cref="HttpClient"/>.
    /// The caller remains responsible for transport security. For API-key safety, create the client
    /// through <see cref="CreateHttpClient"/> (or otherwise disable automatic redirects and cookies),
    /// because this provider cannot disable automatic redirects on an externally constructed client.
    /// </summary>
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

    /// <summary>
    /// Creates the safe default <see cref="HttpClient"/> for the Nexus provider: automatic redirects
    /// and cookies are disabled so the optional <c>apikey</c> header cannot be forwarded to another host.
    /// The provider enforces timeouts itself with a linked cancellation token.
    /// </summary>
    public static HttpClient CreateHttpClient()
    {
        var client = new HttpClient(CreateHttpMessageHandler(), disposeHandler: true)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        return client;
    }

    internal static SocketsHttpHandler CreateHttpMessageHandler()
    {
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false
        };
    }

    public async Task<ModSearchProviderResult> SearchAsync(
        ModSearchRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        var candidates = new List<ModSearchCandidate>();
        var skippedItems = 0;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_options.RequestTimeout);

        try
        {
            if (string.IsNullOrWhiteSpace(request.GameName))
            {
                return UnresolvedGameResult(NoGameNameMessage);
            }

            var originalGameName = request.GameName;
            var normalizedGameName = NexusModsSearchRequestBuilder.NormalizeGameNameForLookup(originalGameName);
            if (!NexusModsSearchRequestBuilder.IsUsableGameLookupName(normalizedGameName))
            {
                return GameNotFoundResult(originalGameName);
            }

            var lookup = await LookupGameDomainAsync(normalizedGameName, timeoutCts.Token).ConfigureAwait(false);
            if (lookup.Failure is not null)
            {
                return FailureOrPartial(
                    candidates,
                    lookup.Failure.Status,
                    lookup.Failure.Message ?? "Nexus Mods не смог определить игру.",
                    lookup.Failure.RetryAfterAt,
                    skippedItems);
            }

            if (lookup.Match == NexusGameLookupMatch.NotFound)
            {
                return GameNotFoundResult(originalGameName);
            }

            if (lookup.Match == NexusGameLookupMatch.Ambiguous)
            {
                return UnresolvedGameResult(
                    $"Nexus Mods: сопоставление игры «{originalGameName}» с Nexus Mods неоднозначно; поиск не выполнен.");
            }

            var gameDomain = lookup.Domain
                ?? throw new InvalidOperationException("Game lookup succeeded without a domain.");
            var queries = NexusModsSearchRequestBuilder.BuildSearchQueries(request.Keywords);
            var seenStableIds = new HashSet<string>(StringComparer.Ordinal);

            foreach (var query in queries)
            {
                var body = NexusModsSearchRequestBuilder.BuildSearchBody(
                    query,
                    request.MaxResultsPerSource,
                    new[] { gameDomain });
                using var requestMessage = BuildRequest(SearchEndpoint, body);
                using var response = await _httpClient
                    .SendAsync(requestMessage, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                    .ConfigureAwait(false);

                if (response.StatusCode != HttpStatusCode.OK)
                {
                    var failure = await ClassifyErrorResponseAsync(response).ConfigureAwait(false);
                    return FailureOrPartial(
                        candidates,
                        failure.Status,
                        failure.Message ?? "Nexus Mods вернул ошибку поиска.",
                        failure.RetryAfterAt,
                        skippedItems);
                }

                var responseBody = await ReadBodyAsync(response.Content, timeoutCts.Token).ConfigureAwait(false);
                if (responseBody is null)
                {
                    return FailureOrPartial(
                        candidates,
                        ModSearchSourceStatus.InvalidResponse,
                        TooLargeMessage,
                        null,
                        skippedItems);
                }

                var parsed = NexusModsSearchResponseParser.Parse(responseBody);
                if (!parsed.IsValid)
                {
                    return FailureOrPartial(
                        candidates,
                        ModSearchSourceStatus.InvalidResponse,
                        parsed.ErrorMessage ?? "Nexus Mods вернул некорректные данные поиска.",
                        null,
                        skippedItems);
                }

                skippedItems += parsed.SkippedItems;
                foreach (var candidate in parsed.Candidates)
                {
                    if (seenStableIds.Add(candidate.StableId))
                    {
                        candidates.Add(candidate);
                    }
                }
            }

            return new ModSearchProviderResult(
                candidates,
                ModSearchSourceStatus.Succeeded,
                BuildSuccessMessage(skippedItems),
                null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return FailureOrPartial(
                candidates,
                ModSearchSourceStatus.TimedOut,
                TimeoutMessage,
                null,
                skippedItems);
        }
        catch (HttpRequestException)
        {
            return FailureOrPartial(
                candidates,
                ModSearchSourceStatus.Failed,
                ConnectionFailureMessage,
                null,
                skippedItems);
        }
        catch (IOException)
        {
            return FailureOrPartial(
                candidates,
                ModSearchSourceStatus.Failed,
                ResponseFailureMessage,
                null,
                skippedItems);
        }
    }

    private static ModSearchProviderResult FailureOrPartial(
        IReadOnlyList<ModSearchCandidate> collectedCandidates,
        ModSearchSourceStatus status,
        string message,
        DateTimeOffset? retryAfterAt,
        int skippedItems)
    {
        if (collectedCandidates.Count == 0)
        {
            return new ModSearchProviderResult([], status, message, retryAfterAt);
        }

        return new ModSearchProviderResult(
            collectedCandidates.ToArray(),
            ModSearchSourceStatus.PartialSuccess,
            BuildPartialMessage(message, skippedItems),
            retryAfterAt);
    }

    private static string BuildPartialMessage(string failureMessage, int skippedItems)
    {
        var parts = new List<string>(3) { PartialWarning };
        if (!string.IsNullOrWhiteSpace(failureMessage))
        {
            parts.Add(failureMessage.Trim());
        }

        if (skippedItems > 0)
        {
            parts.Add(
                $"Пропущено некорректных записей Nexus Mods: {skippedItems.ToString(CultureInfo.InvariantCulture)}.");
        }

        return string.Join(" ", parts);
    }

    private async Task<GameLookupOutcome> LookupGameDomainAsync(
        string normalizedGameName,
        CancellationToken cancellationToken)
    {
        var body = NexusModsSearchRequestBuilder.BuildGameLookupBody(normalizedGameName);
        using var requestMessage = BuildRequest(GameLookupEndpoint, body);
        using var response = await _httpClient
            .SendAsync(requestMessage, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        if (response.StatusCode != HttpStatusCode.OK)
        {
            return new GameLookupOutcome(
                null,
                NexusGameLookupMatch.NotFound,
                await ClassifyErrorResponseAsync(response).ConfigureAwait(false));
        }

        var responseBody = await ReadBodyAsync(response.Content, cancellationToken).ConfigureAwait(false);
        if (responseBody is null)
        {
            return new GameLookupOutcome(
                null,
                NexusGameLookupMatch.NotFound,
                Failure(ModSearchSourceStatus.InvalidResponse, TooLargeMessage));
        }

        var parsed = NexusModsGameLookupResponseParser.Parse(responseBody, normalizedGameName);
        if (!parsed.IsValid)
        {
            return new GameLookupOutcome(
                null,
                NexusGameLookupMatch.NotFound,
                Failure(
                    ModSearchSourceStatus.InvalidResponse,
                    parsed.ErrorMessage ?? "Nexus Mods вернул некорректный ответ при определении игры."));
        }

        return new GameLookupOutcome(parsed.Domain, parsed.Match, null);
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
        else if (apiKey.Any(character => character is < '!' or > '~'))
        {
            throw new ArgumentException(
                "API-ключ Nexus Mods должен состоять только из печатных ASCII-символов без пробелов и управляющих символов.",
                nameof(options.ApiKey));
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

        if (TryReadHeader(response, "retry-after", out var retryAfterRaw)
            && TryParseRetryAfter(retryAfterRaw, now, out var retryAfter))
        {
            return retryAfter;
        }

        // Official help documents 20,000 requests/24h, then 500/hour, with daily resets at
        // 00:00 GMT and hourly resets at the start of every hour GMT. It does not document
        // the X-Rl-* header names or formats, so future reset values are treated only as
        // optional hints: take the earliest future hint but never wait past the next full
        // hour UTC. Thus a daily-exhausted hint cannot force a day-long wait when the hourly
        // window can still be used.
        var nextHourUtc = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, 0, 0, TimeSpan.Zero).AddHours(1);
        var earliestReset = nextHourUtc;
        ConsiderResetHeader(response, "x-rl-hourly-reset", now, ref earliestReset);
        ConsiderResetHeader(response, "x-rl-daily-reset", now, ref earliestReset);
        return earliestReset;
    }

    private static bool TryParseRetryAfter(string raw, DateTimeOffset now, out DateTimeOffset retryAfter)
    {
        if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds))
        {
            if (seconds <= 0)
            {
                retryAfter = now;
                return true;
            }

            // Ignore absurd values that cannot be represented instead of failing the provider.
            if (seconds <= (DateTimeOffset.MaxValue - now).TotalSeconds)
            {
                retryAfter = now.AddSeconds(seconds);
                return true;
            }

            retryAfter = default;
            return false;
        }

        var parsedDate = DateTimeOffset.TryParse(
            raw,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsedRetryAfter);
        if (!parsedDate)
        {
            retryAfter = default;
            return false;
        }

        retryAfter = parsedRetryAfter <= now ? now : parsedRetryAfter;
        return true;
    }

    private static void ConsiderResetHeader(
        HttpResponseMessage response,
        string headerName,
        DateTimeOffset now,
        ref DateTimeOffset earliestReset)
    {
        if (!TryReadHeader(response, headerName, out var resetRaw)
            || !DateTimeOffset.TryParse(
                resetRaw,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var resetAt)
            || resetAt <= now)
        {
            return;
        }

        if (resetAt < earliestReset)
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

    private static string? BuildSuccessMessage(int skippedItems)
    {
        return skippedItems > 0
            ? $"Пропущено некорректных записей Nexus Mods: {skippedItems.ToString(CultureInfo.InvariantCulture)}."
            : null;
    }

    private static ModSearchProviderResult GameNotFoundResult(string gameName)
    {
        return UnresolvedGameResult(
            $"Nexus Mods: игра «{gameName}» не найдена среди игр Nexus Mods; поиск не выполнен.");
    }

    private static ModSearchProviderResult UnresolvedGameResult(string message)
    {
        return new ModSearchProviderResult([], ModSearchSourceStatus.Succeeded, message, null);
    }

    private static ModSearchProviderResult Failure(ModSearchSourceStatus status, string message)
    {
        return new ModSearchProviderResult([], status, message, null);
    }

    private sealed record GameLookupOutcome(
        string? Domain,
        NexusGameLookupMatch Match,
        ModSearchProviderResult? Failure);
}
