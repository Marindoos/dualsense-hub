using System.Globalization;
using DualSenseHub.Core.Abstractions;
using DualSenseHub.Core.Models;
using DualSenseHub.Core.Validation;

namespace DualSenseHub.ModSearch;

/// <summary>
/// Searches the local compatibility catalog and all configured providers, isolates source failures,
/// validates and normalizes candidates, then filters, ranks and deduplicates findings.
/// Local catalog findings keep their catalog trust status; external provider findings are always
/// <see cref="CompatibilityTrustStatus.Unverified"/>. Matching keywords or metadata never promotes trust.
/// </summary>
public sealed class ModSearchService : IModSearchService
{
    private const string LocalCatalogDisplayName = "Локальный каталог";

    private readonly ICompatibilityRepository _compatibilityRepository;
    private readonly IReadOnlyList<ProviderRegistration> _providers;

    public ModSearchService(
        ICompatibilityRepository compatibilityRepository,
        IEnumerable<IModSearchProvider> providers)
    {
        ArgumentNullException.ThrowIfNull(compatibilityRepository);
        ArgumentNullException.ThrowIfNull(providers);

        _compatibilityRepository = compatibilityRepository;
        var registrations = new List<ProviderRegistration>();
        var sourceIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ModSearchSourceIds.LocalCatalog };
        foreach (var provider in providers)
        {
            if (provider is null)
            {
                throw new ArgumentException("Список провайдеров не должен содержать null.", nameof(providers));
            }

            var sourceId = provider.SourceId?.Trim();
            var displayName = provider.DisplayName?.Trim();
            if (string.IsNullOrWhiteSpace(sourceId) || string.IsNullOrWhiteSpace(displayName))
            {
                throw new ArgumentException(
                    "Провайдер поиска должен иметь непустые SourceId и DisplayName.",
                    nameof(providers));
            }

            if (!sourceIds.Add(sourceId))
            {
                throw new ArgumentException($"Источник поиска \"{sourceId}\" указан повторно.", nameof(providers));
            }

            registrations.Add(new ProviderRegistration(provider, sourceId, displayName));
        }

        _providers = registrations;
    }

    public async Task<ModSearchResponse> SearchAsync(
        ModSearchRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        var tasks = new List<Task<SourceOutcome>>(_providers.Count + 1)
        {
            SearchLocalCatalogAsync(request, cancellationToken)
        };
        tasks.AddRange(_providers.Select(provider => ExecuteProviderAsync(provider, request, cancellationToken)));
        var outcomes = await Task.WhenAll(tasks).ConfigureAwait(false);

        var envelopes = new List<CandidateEnvelope>();
        var droppedBySource = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var outcome in outcomes)
        {
            if (outcome.Status is not (ModSearchSourceStatus.Succeeded or ModSearchSourceStatus.PartialSuccess))
            {
                continue;
            }

            var dropped = 0;
            foreach (var sourceCandidate in outcome.Candidates)
            {
                if (!TryNormalizeCandidate(
                        sourceCandidate?.Candidate,
                        outcome.IsLocalCatalog,
                        out var normalized))
                {
                    dropped++;
                    continue;
                }

                var evaluation = Evaluate(normalized, request, outcome.IsLocalCatalog);
                if (!evaluation.Accepted)
                {
                    continue;
                }

                envelopes.Add(new CandidateEnvelope(
                    normalized,
                    outcome.SourceId,
                    outcome.IsLocalCatalog,
                    sourceCandidate!.TrustStatus,
                    evaluation.Score,
                    evaluation.MatchedTerms));
            }

            droppedBySource[outcome.SourceId] = dropped;
        }

        // Higher relevance wins. Ties use the mod date itself (UpdatedAt), then local catalog
        // preference, then repository activity (RepositoryActivityAt) when mod dates are equal or
        // absent, followed by title, original URL, source and stable ID so results never depend on
        // provider completion order.
        envelopes.Sort(CompareEnvelopes);

        var deduplicated = Deduplicate(envelopes);
        var results = new List<ModSearchResult>();
        var resultCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in deduplicated)
        {
            resultCounts.TryGetValue(entry.Envelope.SourceId, out var count);
            if (count >= request.MaxResultsPerSource)
            {
                continue;
            }

            resultCounts[entry.Envelope.SourceId] = count + 1;
            var envelope = entry.Envelope;
            results.Add(new ModSearchResult
            {
                StableId = envelope.Candidate.StableId,
                SourceId = envelope.SourceId,
                Title = envelope.Candidate.Title,
                Description = envelope.Candidate.Description,
                SourceUrl = envelope.Candidate.SourceUrl,
                DownloadUrl = envelope.Candidate.DownloadUrl,
                Author = envelope.Candidate.Author,
                Version = envelope.Candidate.Version,
                UpdatedAt = envelope.Candidate.UpdatedAt,
                RepositoryActivityAt = envelope.Candidate.RepositoryActivityAt,
                Category = envelope.Candidate.Category,
                Features = envelope.Candidate.Features,
                Limitations = envelope.Candidate.Limitations,
                KnownConflicts = envelope.Candidate.KnownConflicts,
                MatchedTerms = entry.MatchedTerms.ToArray(),
                RelevanceScore = envelope.Score,
                TrustStatus = envelope.TrustStatus
            });
        }

        var sourceStates = new List<ModSearchSourceState>(outcomes.Length);
        foreach (var outcome in outcomes)
        {
            if (outcome.Status is not (ModSearchSourceStatus.Succeeded or ModSearchSourceStatus.PartialSuccess))
            {
                sourceStates.Add(new ModSearchSourceState(
                    outcome.SourceId,
                    outcome.DisplayName,
                    outcome.Status,
                    0,
                    string.IsNullOrWhiteSpace(outcome.Message)
                        ? DefaultSourceMessage(outcome.Status)
                        : outcome.Message,
                    outcome.RetryAfterAt));
                continue;
            }

            resultCounts.TryGetValue(outcome.SourceId, out var count);
            var message = BuildSuccessMessage(outcome.Message, droppedBySource.GetValueOrDefault(outcome.SourceId));
            if (outcome.Status == ModSearchSourceStatus.PartialSuccess && message is null)
            {
                message = "Источник поиска вернул частичные результаты.";
            }

            sourceStates.Add(new ModSearchSourceState(
                outcome.SourceId,
                outcome.DisplayName,
                outcome.Status,
                count,
                message,
                outcome.Status == ModSearchSourceStatus.PartialSuccess ? outcome.RetryAfterAt : null));
        }

        return new ModSearchResponse(results, sourceStates);
    }

    private async Task<SourceOutcome> SearchLocalCatalogAsync(
        ModSearchRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            IReadOnlyList<CompatibilityEntry> entries;
            if (request.SteamAppId is int steamAppId)
            {
                entries = await _compatibilityRepository
                    .GetEntriesBySteamAppIdAsync(steamAppId, cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                entries = await _compatibilityRepository
                    .GetAllAsync(cancellationToken)
                    .ConfigureAwait(false);
            }

            var candidates = new List<SourceCandidate?>();
            foreach (var entry in entries)
            {
                if (entry is null)
                {
                    continue;
                }

                if (request.SteamAppId is null
                    && !MatchesCatalogGameName(entry.GameName, request.GameName!))
                {
                    continue;
                }

                foreach (var mod in entry.Mods)
                {
                    if (mod is null)
                    {
                        continue;
                    }

                    var trustStatus = Enum.IsDefined(mod.TrustStatus)
                        ? mod.TrustStatus
                        : CompatibilityTrustStatus.Unverified;
                    candidates.Add(new SourceCandidate(
                        new ModSearchCandidate
                        {
                            StableId = string.IsNullOrWhiteSpace(mod.Id)
                                ? string.Empty
                                : $"catalog:{mod.Id.Trim()}",
                            Title = mod.Name,
                            Description = mod.Description,
                            SourceUrl = mod.SourceUrl,
                            DownloadUrl = mod.DownloadUrl,
                            Author = mod.Author,
                            Version = mod.Version,
                            UpdatedAt = mod.UpdatedAt,
                            Category = mod.Category,
                            Features = mod.Features is null
                                ? []
                                : mod.Features
                                    .Where(feature => feature is not null)
                                    .Select(feature => new ModSearchFeature(feature.Feature, feature.Value))
                                    .ToArray(),
                            Limitations = mod.Limitations,
                            KnownConflicts = mod.KnownConflicts,
                            Tags = []
                        },
                        trustStatus));
                }
            }

            return new SourceOutcome(
                ModSearchSourceIds.LocalCatalog,
                LocalCatalogDisplayName,
                ModSearchSourceStatus.Succeeded,
                candidates,
                null,
                null,
                true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return new SourceOutcome(
                ModSearchSourceIds.LocalCatalog,
                LocalCatalogDisplayName,
                ModSearchSourceStatus.Failed,
                [],
                "Не удалось прочитать локальный каталог совместимости.",
                null,
                true);
        }
    }

    private static async Task<SourceOutcome> ExecuteProviderAsync(
        ProviderRegistration registration,
        ModSearchRequest request,
        CancellationToken cancellationToken)
    {
        ModSearchProviderResult? result;
        try
        {
            result = await registration.Provider
                .SearchAsync(request, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return FailureOutcome(
                registration,
                ModSearchSourceStatus.TimedOut,
                "Источник поиска не ответил вовремя.");
        }
        catch (Exception)
        {
            return FailureOutcome(
                registration,
                ModSearchSourceStatus.Failed,
                "Источник поиска завершился с ошибкой.");
        }

        if (result is null)
        {
            return FailureOutcome(
                registration,
                ModSearchSourceStatus.Failed,
                "Источник поиска вернул пустой ответ.");
        }

        if (!Enum.IsDefined(result.Status))
        {
            return FailureOutcome(
                registration,
                ModSearchSourceStatus.InvalidResponse,
                "Источник поиска вернул неизвестное состояние.");
        }

        if (result.Status is not (ModSearchSourceStatus.Succeeded or ModSearchSourceStatus.PartialSuccess))
        {
            return new SourceOutcome(
                registration.SourceId,
                registration.DisplayName,
                result.Status,
                [],
                result.Message,
                result.RetryAfterAt,
                false);
        }

        if (result.Candidates is null)
        {
            return FailureOutcome(
                registration,
                ModSearchSourceStatus.InvalidResponse,
                "Источник поиска вернул некорректные данные.");
        }

        return new SourceOutcome(
            registration.SourceId,
            registration.DisplayName,
            result.Status,
            WrapProviderCandidates(result.Candidates),
            result.Message,
            result.RetryAfterAt,
            false);
    }

    private static IReadOnlyList<SourceCandidate?> WrapProviderCandidates(
        IReadOnlyList<ModSearchCandidate> candidates)
    {
        var wrapped = new List<SourceCandidate?>(candidates.Count);
        foreach (var candidate in candidates)
        {
            wrapped.Add(candidate is null
                ? null
                : new SourceCandidate(candidate, CompatibilityTrustStatus.Unverified));
        }

        return wrapped;
    }

    private static SourceOutcome FailureOutcome(
        ProviderRegistration registration,
        ModSearchSourceStatus status,
        string message)
    {
        return new SourceOutcome(
            registration.SourceId,
            registration.DisplayName,
            status,
            [],
            message,
            null,
            false);
    }

    private static bool MatchesCatalogGameName(string? catalogGameName, string queryGameName)
    {
        var catalogTokens = ModSearchText.Tokenize(catalogGameName);
        var queryTokens = ModSearchText.Tokenize(queryGameName);
        return queryTokens.Length > 0 && ModSearchText.ContainsExactPhrase(catalogTokens, queryTokens);
    }

    private static bool TryNormalizeCandidate(
        ModSearchCandidate? candidate,
        bool isLocalCatalog,
        out ModSearchCandidate normalized)
    {
        normalized = null!;
        if (candidate is null)
        {
            return false;
        }

        if (candidate.Category is CompatibilityCategory category && !Enum.IsDefined(category))
        {
            return false;
        }

        var stableId = candidate.StableId?.Trim();
        if (string.IsNullOrWhiteSpace(stableId) || stableId.Length > 256 || stableId.Any(char.IsControl))
        {
            return false;
        }

        var title = candidate.Title?.Trim();
        if (string.IsNullOrWhiteSpace(title) || title.Length > 512 || title.Any(char.IsControl))
        {
            return false;
        }

        if (!TryValidateHttpUrl(candidate.SourceUrl, isLocalCatalog, out var sourceUrl))
        {
            return false;
        }

        string? downloadUrl = null;
        if (!string.IsNullOrWhiteSpace(candidate.DownloadUrl))
        {
            if (!TryValidateHttpUrl(candidate.DownloadUrl, isLocalCatalog, out var validatedDownloadUrl))
            {
                return false;
            }

            downloadUrl = validatedDownloadUrl;
        }

        var description = NormalizeOptionalText(candidate.Description, 4000, allowLineBreaks: true);
        var author = NormalizeOptionalText(candidate.Author, 256);
        var version = NormalizeOptionalText(candidate.Version, 128);
        var features = new List<ModSearchFeature>();
        if (candidate.Features is not null)
        {
            var seenFeatures = new HashSet<DualSenseFeature>();
            foreach (var feature in candidate.Features)
            {
                if (feature is null
                    || !Enum.IsDefined(feature.Feature)
                    || !seenFeatures.Add(feature.Feature))
                {
                    continue;
                }

                features.Add(new ModSearchFeature(feature.Feature, feature.Value));
            }
        }

        var limitations = NormalizeOptionalUnboundedText(candidate.Limitations);
        var knownConflicts = NormalizeOptionalUnboundedText(candidate.KnownConflicts);
        var tags = new List<string>();
        if (candidate.Tags is not null)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var tag in candidate.Tags)
            {
                if (tags.Count >= 20)
                {
                    break;
                }

                var value = NormalizeOptionalText(tag, 64);
                if (value is not null && seen.Add(value))
                {
                    tags.Add(value);
                }
            }
        }

        normalized = new ModSearchCandidate
        {
            StableId = stableId,
            Title = title,
            Description = description,
            SourceUrl = sourceUrl,
            DownloadUrl = downloadUrl,
            Author = author,
            Version = version,
            UpdatedAt = candidate.UpdatedAt,
            RepositoryActivityAt = candidate.RepositoryActivityAt,
            Category = candidate.Category,
            Features = features,
            Limitations = limitations,
            KnownConflicts = knownConflicts,
            Tags = tags
        };
        return true;
    }

    private static bool TryValidateHttpUrl(string? value, bool isLocalCatalog, out string trimmedUrl)
    {
        // Local catalog data was already accepted by the importer, so it must use the exact same
        // URL rule here and never disappear from search. External provider data stays stricter.
        return isLocalCatalog
            ? CompatibilityUrl.TryValidateHttpUrl(value, out trimmedUrl, out _)
            : ModSearchUrl.TryValidateHttpUrl(value, out trimmedUrl, out _);
    }

    private static string? NormalizeOptionalText(string? value, int maxLength, bool allowLineBreaks = false)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        if (ContainsDisallowedControl(trimmed, allowLineBreaks))
        {
            return null;
        }

        return trimmed.Length > maxLength ? trimmed[..maxLength] : trimmed;
    }

    private static string? NormalizeOptionalUnboundedText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        return ContainsDisallowedControl(trimmed, allowLineBreaks: true) ? null : trimmed;
    }

    private static bool ContainsDisallowedControl(string value, bool allowLineBreaks)
    {
        foreach (var character in value)
        {
            if (allowLineBreaks && character is '\r' or '\n' or '\t')
            {
                continue;
            }

            if (char.IsControl(character))
            {
                return true;
            }
        }

        return false;
    }

    private static CandidateEvaluation Evaluate(
        ModSearchCandidate candidate,
        ModSearchRequest request,
        bool localDirect)
    {
        var titleTokens = ModSearchText.Tokenize(candidate.Title);
        var descriptionTokens = ModSearchText.Tokenize(candidate.Description);
        var tagTokens = ModSearchText.Tokenize(string.Join(" ", candidate.Tags));
        var fieldTokens = new[] { titleTokens, descriptionTokens, tagTokens };
        var score = localDirect ? 50d : 0d;
        var identityMatched = localDirect;

        if (!localDirect)
        {
            if (request.GameName is not null)
            {
                // Only complete name phrases count; the significant-token bag-of-words fallback was
                // removed because "It Takes Two" must not match unrelated "takes two" wording.
                var namePhrases = ModSearchText.GetGameNamePhrases(request.GameName);
                if (namePhrases.Any(phrase => ModSearchText.ContainsExactPhrase(titleTokens, phrase)))
                {
                    score += 50;
                    identityMatched = true;
                }
                else if (namePhrases.Any(phrase =>
                             ModSearchText.ContainsExactPhrase(descriptionTokens, phrase)
                             || ModSearchText.ContainsExactPhrase(tagTokens, phrase)))
                {
                    score += 30;
                    identityMatched = true;
                }
            }

            if (request.SteamAppId is int steamAppId)
            {
                var appIdToken = steamAppId.ToString(CultureInfo.InvariantCulture);
                if (fieldTokens.Any(tokens => tokens.Contains(appIdToken, StringComparer.Ordinal)))
                {
                    score += 25;
                    identityMatched = true;
                }
            }
        }

        var matchedTerms = new List<string>();
        var termMatched = false;
        foreach (var term in ModSearchTerms.Canonical)
        {
            if (!fieldTokens.Any(tokens => ModSearchText.MatchesAnyAlias(tokens, term.AliasTokens)))
            {
                continue;
            }

            score += term.Weight;
            termMatched = true;
            if (!matchedTerms.Contains(term.Label, StringComparer.OrdinalIgnoreCase))
            {
                matchedTerms.Add(term.Label);
            }
        }

        foreach (var keyword in ModSearchTerms.GetAdditionalTerms(request.Keywords))
        {
            if (!fieldTokens.Any(tokens => ModSearchText.MatchesPhrase(tokens, keyword.Tokens)))
            {
                continue;
            }

            score += keyword.Weight;
            termMatched = true;
            if (!matchedTerms.Contains(keyword.Label, StringComparer.OrdinalIgnoreCase))
            {
                matchedTerms.Add(keyword.Label);
            }
        }

        var accepted = identityMatched && (localDirect || termMatched);
        return new CandidateEvaluation(accepted, score, matchedTerms);
    }

    private static int CompareEnvelopes(CandidateEnvelope left, CandidateEnvelope right)
    {
        var result = right.Score.CompareTo(left.Score);
        if (result != 0)
        {
            return result;
        }

        // The mod's own date is authoritative; repository activity is only a later tie-breaker
        // and must never displace a local record that has a known mod date.
        result = CompareDatesDescending(left.Candidate.UpdatedAt, right.Candidate.UpdatedAt);
        if (result != 0)
        {
            return result;
        }

        result = right.IsLocalCatalog.CompareTo(left.IsLocalCatalog);
        if (result != 0)
        {
            return result;
        }

        result = CompareDatesDescending(
            left.Candidate.RepositoryActivityAt,
            right.Candidate.RepositoryActivityAt);
        if (result != 0)
        {
            return result;
        }

        result = StringComparer.OrdinalIgnoreCase.Compare(left.Candidate.Title, right.Candidate.Title);
        if (result != 0)
        {
            return result;
        }

        result = StringComparer.Ordinal.Compare(left.Candidate.SourceUrl, right.Candidate.SourceUrl);
        if (result != 0)
        {
            return result;
        }

        result = StringComparer.Ordinal.Compare(left.SourceId, right.SourceId);
        if (result != 0)
        {
            return result;
        }

        return StringComparer.Ordinal.Compare(left.Candidate.StableId, right.Candidate.StableId);
    }

    private static int CompareDatesDescending(DateTimeOffset? left, DateTimeOffset? right)
    {
        var result = right.HasValue.CompareTo(left.HasValue);
        if (result != 0)
        {
            return result;
        }

        return right.GetValueOrDefault().CompareTo(left.GetValueOrDefault());
    }

    private static List<DedupEntry> Deduplicate(IReadOnlyList<CandidateEnvelope> ordered)
    {
        if (ordered.Count == 0)
        {
            return [];
        }

        var localEntries = new List<DedupEntry>();
        var localByStableId = new Dictionary<string, DedupEntry>(StringComparer.Ordinal);
        var external = new List<CandidateEnvelope>();
        foreach (var envelope in ordered)
        {
            if (!envelope.IsLocalCatalog)
            {
                external.Add(envelope);
                continue;
            }

            // Local catalog records deduplicate only by their own StableId. Different local IDs
            // are never merged by URL, and a local record always represents a group that shares
            // its URL with an external finding.
            if (localByStableId.TryGetValue(envelope.Candidate.StableId, out var existing))
            {
                existing.MergeMatchedTerms(envelope.MatchedTerms);
                continue;
            }

            var entry = new DedupEntry(envelope);
            localByStableId[envelope.Candidate.StableId] = entry;
            localEntries.Add(entry);
        }

        // External candidates deduplicate among themselves by (SourceId, StableId) and canonical
        // URL, including transitive chains.
        var parent = new int[external.Count];
        for (var index = 0; index < parent.Length; index++)
        {
            parent[index] = index;
        }

        var firstExternalByKey = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var index = 0; index < external.Count; index++)
        {
            var envelope = external[index];
            RegisterKey($"id:{envelope.SourceId}\u001F{envelope.Candidate.StableId}", index);
            RegisterKey($"url:{ModSearchUrl.CanonicalKey(envelope.Candidate.SourceUrl)}", index);
        }

        var externalGroups = new Dictionary<int, List<CandidateEnvelope>>();
        var externalRootOrder = new List<int>();
        for (var index = 0; index < external.Count; index++)
        {
            var root = Find(parent, index);
            if (!externalGroups.TryGetValue(root, out var group))
            {
                group = [];
                externalGroups[root] = group;
                externalRootOrder.Add(root);
            }

            group.Add(external[index]);
        }

        var entries = new List<DedupEntry>(localEntries);
        foreach (var root in externalRootOrder)
        {
            var group = externalGroups[root];
            var localTarget = FindBestLocalTarget(group, localEntries);
            if (localTarget is not null)
            {
                // The local record stays the representative: its fields, score and trust status
                // are kept; the external duplicate only contributes matched terms.
                foreach (var envelope in group)
                {
                    localTarget.MergeMatchedTerms(envelope.MatchedTerms);
                }

                continue;
            }

            var entry = new DedupEntry(group[0]);
            for (var index = 1; index < group.Count; index++)
            {
                entry.MergeMatchedTerms(group[index].MatchedTerms);
            }

            entries.Add(entry);
        }

        entries.Sort((left, right) => CompareEnvelopes(left.Envelope, right.Envelope));
        return entries;

        void RegisterKey(string key, int index)
        {
            if (firstExternalByKey.TryGetValue(key, out var firstIndex))
            {
                Union(parent, firstIndex, index);
            }
            else
            {
                firstExternalByKey[key] = index;
            }
        }
    }

    private static DedupEntry? FindBestLocalTarget(
        IReadOnlyList<CandidateEnvelope> externalGroup,
        IReadOnlyList<DedupEntry> localEntries)
    {
        if (localEntries.Count == 0)
        {
            return null;
        }

        var externalUrls = new HashSet<string>(
            externalGroup.Select(envelope => ModSearchUrl.CanonicalKey(envelope.Candidate.SourceUrl)),
            StringComparer.Ordinal);

        // localEntries is ordered best-first. If several local records share the URL (with
        // different local IDs), the external duplicate attaches to the best local record only;
        // local records are never merged with each other.
        return localEntries.FirstOrDefault(entry =>
            externalUrls.Contains(ModSearchUrl.CanonicalKey(entry.Envelope.Candidate.SourceUrl)));
    }

    private static int Find(int[] parent, int index)
    {
        while (parent[index] != index)
        {
            parent[index] = parent[parent[index]];
            index = parent[index];
        }

        return index;
    }

    private static void Union(int[] parent, int left, int right)
    {
        var leftRoot = Find(parent, left);
        var rightRoot = Find(parent, right);
        if (leftRoot == rightRoot)
        {
            return;
        }

        if (leftRoot < rightRoot)
        {
            parent[rightRoot] = leftRoot;
        }
        else
        {
            parent[leftRoot] = rightRoot;
        }
    }

    private static string? BuildSuccessMessage(string? providerMessage, int dropped)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(providerMessage))
        {
            parts.Add(providerMessage.Trim());
        }

        if (dropped > 0)
        {
            parts.Add($"Пропущено результатов с некорректными данными: {dropped}.");
        }

        return parts.Count == 0 ? null : string.Join(" ", parts);
    }

    private static string DefaultSourceMessage(ModSearchSourceStatus status)
    {
        return status switch
        {
            ModSearchSourceStatus.RateLimited => "Источник поиска ограничил частоту запросов.",
            ModSearchSourceStatus.TimedOut => "Источник поиска не ответил вовремя.",
            ModSearchSourceStatus.InvalidResponse => "Источник поиска вернул некорректные данные.",
            ModSearchSourceStatus.Failed => "Источник поиска завершился с ошибкой.",
            ModSearchSourceStatus.PartialSuccess => "Источник поиска вернул частичные результаты.",
            _ => "Источник поиска недоступен."
        };
    }

    private sealed record ProviderRegistration(IModSearchProvider Provider, string SourceId, string DisplayName);

    private sealed record SourceCandidate(ModSearchCandidate Candidate, CompatibilityTrustStatus TrustStatus);

    private sealed record SourceOutcome(
        string SourceId,
        string DisplayName,
        ModSearchSourceStatus Status,
        IReadOnlyList<SourceCandidate?> Candidates,
        string? Message,
        DateTimeOffset? RetryAfterAt,
        bool IsLocalCatalog);

    private sealed record CandidateEnvelope(
        ModSearchCandidate Candidate,
        string SourceId,
        bool IsLocalCatalog,
        CompatibilityTrustStatus TrustStatus,
        double Score,
        IReadOnlyList<string> MatchedTerms);

    private sealed record CandidateEvaluation(bool Accepted, double Score, IReadOnlyList<string> MatchedTerms);

    private sealed class DedupEntry(CandidateEnvelope envelope)
    {
        private readonly List<string> _matchedTerms = [.. envelope.MatchedTerms];

        public CandidateEnvelope Envelope { get; } = envelope;
        public IReadOnlyList<string> MatchedTerms => _matchedTerms;

        public void MergeMatchedTerms(IEnumerable<string> terms)
        {
            foreach (var term in terms)
            {
                if (!_matchedTerms.Contains(term, StringComparer.OrdinalIgnoreCase))
                {
                    _matchedTerms.Add(term);
                }
            }
        }
    }
}
