using DualSenseHub.Core.Models;

namespace DualSenseHub.ModSearch.Tests;

public sealed class ModSearchServiceTests
{
    private const string LocalCatalogDisplayName = "Локальный каталог";

    [Fact]
    public async Task SearchAsync_BySteamAppIdReadsLocalCatalogAndPreservesTrustStatus()
    {
        var updatedAt = new DateTimeOffset(2026, 11, 1, 10, 0, 0, TimeSpan.Zero);
        var repository = new FakeCompatibilityRepository
        {
            ByAppIdHandler = (_, _) => Task.FromResult<IReadOnlyList<CompatibilityEntry>>(
            [
                Entry("Hades", CatalogMod(
                    "mod-1",
                    "Hades Mod",
                    sourceUrl: "https://example.com/mods/hades",
                    description: "Adds adaptive triggers",
                    downloadUrl: "https://example.com/files/hades.zip",
                    updatedAt: updatedAt,
                    trustStatus: CompatibilityTrustStatus.Verified,
                    author: "CatalogAuthor",
                    version: "2.0",
                    category: CompatibilityCategory.AdaptiveTriggers))
            ])
        };
        var service = new ModSearchService(repository, []);

        var response = await service.SearchAsync(new ModSearchRequest("Hades", 1145360));

        Assert.Equal(new[] { 1145360 }, repository.RequestedAppIds);
        Assert.Equal(0, repository.GetAllCalls);
        Assert.False(response.HasSourceFailures);
        var result = Assert.Single(response.Results);
        Assert.Equal(ModSearchSourceIds.LocalCatalog, result.SourceId);
        Assert.Equal("catalog:mod-1", result.StableId);
        Assert.Equal("Hades Mod", result.Title);
        Assert.Equal("Adds adaptive triggers", result.Description);
        Assert.Equal("https://example.com/mods/hades", result.SourceUrl);
        Assert.Equal("https://example.com/files/hades.zip", result.DownloadUrl);
        Assert.Equal("CatalogAuthor", result.Author);
        Assert.Equal("2.0", result.Version);
        Assert.Equal(updatedAt, result.UpdatedAt);
        Assert.Null(result.RepositoryActivityAt);
        Assert.Equal(CompatibilityCategory.AdaptiveTriggers, result.Category);
        Assert.Equal(CompatibilityTrustStatus.Verified, result.TrustStatus);
        Assert.Equal(new[] { "adaptive triggers" }, result.MatchedTerms);
        Assert.Equal(60d, result.RelevanceScore);

        var state = Assert.Single(response.Sources);
        Assert.Equal(ModSearchSourceIds.LocalCatalog, state.SourceId);
        Assert.Equal(LocalCatalogDisplayName, state.DisplayName);
        Assert.Equal(ModSearchSourceStatus.Succeeded, state.Status);
        Assert.Equal(1, state.ResultCount);
        Assert.Null(state.Message);
        Assert.Null(state.RetryAfterAt);
    }

    [Fact]
    public async Task SearchAsync_PreservesLocalModFeaturesLimitationsAndConflictsThroughNormalizationAndDedup()
    {
        const string limitations = "Не работает в кооперативе.\r\nТребует отключения оверлея.";
        const string knownConflicts = "Конфликтует с модами HUD.";
        var repository = new FakeCompatibilityRepository
        {
            ByAppIdHandler = (_, _) => Task.FromResult<IReadOnlyList<CompatibilityEntry>>(
            [
                Entry(
                    "Hades",
                    CatalogMod(
                        "mod-details",
                        "Hades DualSense Mod",
                        sourceUrl: "https://github.com/Owner/Repo",
                        description: "adaptive triggers",
                        limitations: limitations,
                        knownConflicts: knownConflicts,
                        features:
                        [
                            new ModFeature
                            {
                                ModId = "mod-details",
                                Feature = DualSenseFeature.PlayStationIcons,
                                Value = true
                            },
                            new ModFeature
                            {
                                ModId = "mod-details",
                                Feature = DualSenseFeature.HapticFeedback,
                                Value = false
                            },
                            new ModFeature
                            {
                                ModId = "mod-details",
                                Feature = DualSenseFeature.Gyroscope,
                                Value = null
                            }
                        ]))
            ])
        };
        var provider = new FakeModSearchProvider("github", "GitHub", (_, _) => Task.FromResult(new ModSearchProviderResult(
            [
                Candidate(
                    "github:7",
                    "Hades DualSense Mod",
                    "haptic feedback",
                    sourceUrl: "https://github.com/Owner/Repo")
            ])));
        var service = new ModSearchService(repository, [provider]);

        var response = await service.SearchAsync(new ModSearchRequest("Hades", 1145360));

        var result = Assert.Single(response.Results);
        Assert.Equal(ModSearchSourceIds.LocalCatalog, result.SourceId);
        Assert.Equal("catalog:mod-details", result.StableId);
        Assert.Equal(CompatibilityTrustStatus.Verified, result.TrustStatus);
        Assert.Equal(new[] { "dualsense", "adaptive triggers", "haptic feedback" }, result.MatchedTerms);

        Assert.Equal(3, result.Features.Count);
        var icons = Assert.Single(result.Features, feature => feature.Feature == DualSenseFeature.PlayStationIcons);
        Assert.True(icons.Value);
        var haptics = Assert.Single(result.Features, feature => feature.Feature == DualSenseFeature.HapticFeedback);
        Assert.False(haptics.Value);
        var gyro = Assert.Single(result.Features, feature => feature.Feature == DualSenseFeature.Gyroscope);
        Assert.Null(gyro.Value);
        Assert.DoesNotContain(result.Features, feature => feature.Feature == DualSenseFeature.AdaptiveTriggers);
        Assert.Equal(limitations, result.Limitations);
        Assert.Equal(knownConflicts, result.KnownConflicts);
    }

    [Fact]
    public async Task SearchAsync_ByGameNameFiltersAndRanksLocalCatalogByDualSenseTerms()
    {
        var repository = new FakeCompatibilityRepository
        {
            AllHandler = _ => Task.FromResult<IReadOnlyList<CompatibilityEntry>>(
            [
                Entry("Hades", CatalogMod("plain", "Hades tool")),
                Entry(
                    "Hades",
                    CatalogMod(
                        "triggers",
                        "Hades DualSense adaptive triggers",
                        description: "Controller speaker support for PS5")),
                Entry("Hades II", CatalogMod("other", "Hades II DualSense")),
                Entry("Celeste", CatalogMod("celeste", "Celeste DualSense"))
            ])
        };
        var service = new ModSearchService(repository, []);

        var response = await service.SearchAsync(new ModSearchRequest("hades", null));

        Assert.Equal(1, repository.GetAllCalls);
        Assert.Equal(0, repository.GetEntriesByAppIdCalls);
        Assert.False(response.HasSourceFailures);
        Assert.Equal(
            new[] { "Hades DualSense adaptive triggers", "Hades II DualSense", "Hades tool" },
            response.Results.Select(result => result.Title));
        Assert.Equal(
            new[] { "dualsense", "adaptive triggers", "controller speaker" },
            response.Results[0].MatchedTerms);
        Assert.Equal(new[] { "dualsense" }, response.Results[1].MatchedTerms);
        Assert.Empty(response.Results[2].MatchedTerms);
        Assert.All(response.Results, result =>
        {
            Assert.Equal(ModSearchSourceIds.LocalCatalog, result.SourceId);
            Assert.Equal(CompatibilityTrustStatus.Verified, result.TrustStatus);
        });
        Assert.Equal(3, Assert.Single(response.Sources).ResultCount);
    }

    [Fact]
    public async Task SearchAsync_FiltersProviderCandidatesByIdentityAndTermsAndRanksByRelevance()
    {
        var provider = new FakeModSearchProvider("github", "GitHub", (_, _) => Task.FromResult(new ModSearchProviderResult(
            [
                Candidate("1", "Hades DualSense adaptive triggers", "Adds haptic feedback"),
                Candidate("2", "Hades Mod", "DualSense haptics support"),
                Candidate("3", "Hades Mod", "Nothing related"),
                Candidate("4", "Unrelated Game Mod", "DualSense adaptive triggers"),
                Candidate("5", "1145360 DualSense fix", "Patch for the game"),
                Candidate("6", "Hades Mod", "DualSense")
            ])));
        var service = new ModSearchService(new FakeCompatibilityRepository(), [provider]);
        var request = new ModSearchRequest("Hades", 1145360);

        var response = await service.SearchAsync(request);

        Assert.Same(request, provider.LastRequest);
        Assert.False(response.HasSourceFailures);
        Assert.Equal(new[] { "1", "2", "6", "5" }, response.Results.Select(result => result.StableId));
        Assert.Equal(90d, response.Results[0].RelevanceScore);
        Assert.Equal(new[] { "dualsense", "adaptive triggers", "haptic feedback" }, response.Results[0].MatchedTerms);
        Assert.Equal(80d, response.Results[1].RelevanceScore);
        Assert.Equal(new[] { "dualsense", "haptic feedback" }, response.Results[1].MatchedTerms);
        Assert.Equal(70d, response.Results[2].RelevanceScore);
        Assert.Equal(45d, response.Results[3].RelevanceScore);
        Assert.All(response.Results, result =>
        {
            Assert.Equal("github", result.SourceId);
            Assert.Equal(CompatibilityTrustStatus.Unverified, result.TrustStatus);
        });
        var githubState = response.Sources.Single(source => source.SourceId == "github");
        Assert.Equal(ModSearchSourceStatus.Succeeded, githubState.Status);
        Assert.Equal(4, githubState.ResultCount);
    }

    [Fact]
    public async Task SearchAsync_MatchesAdditionalKeywordsAndDoesNotDoubleScoreCanonicalKeyword()
    {
        var provider = new FakeModSearchProvider("github", "GitHub", (_, _) => Task.FromResult(new ModSearchProviderResult(
            [
                Candidate("rogue", "Hades Roguelike Toolkit"),
                Candidate("canonical", "Hades DualSense"),
                Candidate("unrelated", "Roguelike Toolkit", "DualSense")
            ])));
        var service = new ModSearchService(new FakeCompatibilityRepository(), [provider]);

        var response = await service.SearchAsync(
            new ModSearchRequest("Hades", null, ["roguelike", "DualSense"]));

        Assert.Equal(new[] { "canonical", "rogue" }, response.Results.Select(result => result.StableId));
        Assert.Equal(70d, response.Results[0].RelevanceScore);
        Assert.Equal(new[] { "dualsense" }, response.Results[0].MatchedTerms);
        Assert.Equal(56d, response.Results[1].RelevanceScore);
        Assert.Equal(new[] { "roguelike" }, response.Results[1].MatchedTerms);
        Assert.DoesNotContain(response.Results, result => result.StableId == "unrelated");
    }

    [Fact]
    public async Task SearchAsync_DeduplicatesByStableIdAndOriginalUrlUsingHigherRankedResult()
    {
        var provider = new FakeModSearchProvider("github", "GitHub", (_, _) => Task.FromResult(new ModSearchProviderResult(
            [
                Candidate("dup-1", "Hades DualSense", "adaptive triggers", sourceUrl: "https://github.com/Owner/Repo-A"),
                Candidate("dup-1", "Hades Mod secondary", "haptic feedback", sourceUrl: "https://github.com/Owner/Repo-B"),
                Candidate("dup-2", "Hades DualSense Edition", "gyroscope", sourceUrl: "https://github.com/owner/repo-a/"),
                Candidate("unique", "Hades Controller Speaker", sourceUrl: "https://github.com/Owner/Repo-D")
            ])));
        var service = new ModSearchService(new FakeCompatibilityRepository(), [provider]);

        var response = await service.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(2, response.Results.Count);
        var primary = response.Results[0];
        Assert.Equal("dup-1", primary.StableId);
        Assert.Equal("Hades DualSense", primary.Title);
        Assert.Equal("https://github.com/Owner/Repo-A", primary.SourceUrl);
        Assert.Equal(80d, primary.RelevanceScore);
        Assert.Equal(
            new[] { "dualsense", "adaptive triggers", "gyroscope", "haptic feedback" },
            primary.MatchedTerms);
        var unique = response.Results[1];
        Assert.Equal("unique", unique.StableId);
        Assert.Equal("https://github.com/Owner/Repo-D", unique.SourceUrl);
        Assert.Equal(2, response.Sources.Single(source => source.SourceId == "github").ResultCount);
        Assert.DoesNotContain(response.Results, result => result.SourceUrl == "https://github.com/Owner/Repo-B");
    }

    [Fact]
    public async Task SearchAsync_DeduplicatesTransitiveStableIdAndUrlChains()
    {
        var provider = new FakeModSearchProvider("github", "GitHub", (_, _) => Task.FromResult(new ModSearchProviderResult(
        [
            Candidate("x", "Hades DualSense adaptive triggers Alpha", sourceUrl: "https://github.com/Owner/Alpha"),
            Candidate("y", "Hades DualSense Beta", "gyroscope", sourceUrl: "https://github.com/Owner/Beta"),
            Candidate("x", "Hades Mod", "dualsense", sourceUrl: "https://github.com/Owner/Beta")
        ])));
        var service = new ModSearchService(new FakeCompatibilityRepository(), [provider]);

        var response = await service.SearchAsync(new ModSearchRequest("Hades", null));

        var result = Assert.Single(response.Results);
        Assert.Equal("x", result.StableId);
        Assert.Equal("https://github.com/Owner/Alpha", result.SourceUrl);
        Assert.Equal(new[] { "dualsense", "adaptive triggers", "gyroscope" }, result.MatchedTerms);
        Assert.Equal(1, response.Sources.Single(source => source.SourceId == "github").ResultCount);
    }

    [Fact]
    public async Task SearchAsync_DeduplicatesSameUrlAcrossLocalCatalogAndProvider()
    {
        var localUpdatedAt = new DateTimeOffset(2026, 1, 10, 8, 0, 0, TimeSpan.Zero);
        var repository = new FakeCompatibilityRepository
        {
            ByAppIdHandler = (_, _) => Task.FromResult<IReadOnlyList<CompatibilityEntry>>(
            [
                Entry(
                    "Hades",
                    CatalogMod(
                        "local-1",
                        "Hades DualSense Mod",
                        sourceUrl: "https://github.com/Owner/Repo",
                        description: "adaptive triggers",
                        updatedAt: localUpdatedAt))
            ])
        };
        var provider = new FakeModSearchProvider("github", "GitHub", (_, _) => Task.FromResult(new ModSearchProviderResult(
            [
                Candidate(
                    "github:7",
                    "Hades DualSense Mod",
                    "haptic feedback",
                    sourceUrl: "https://github.com/Owner/Repo",
                    repositoryActivityAt: new DateTimeOffset(2026, 12, 20, 8, 0, 0, TimeSpan.Zero))
            ])));
        var service = new ModSearchService(repository, [provider]);

        var response = await service.SearchAsync(new ModSearchRequest("Hades", 1145360));

        var result = Assert.Single(response.Results);
        Assert.Equal(ModSearchSourceIds.LocalCatalog, result.SourceId);
        Assert.Equal("catalog:local-1", result.StableId);
        Assert.Equal("Hades DualSense Mod", result.Title);
        Assert.Equal("1.0", result.Version);
        Assert.Equal(localUpdatedAt, result.UpdatedAt);
        Assert.Null(result.RepositoryActivityAt);
        Assert.Equal(CompatibilityTrustStatus.Verified, result.TrustStatus);
        Assert.Equal(80d, result.RelevanceScore);
        Assert.Equal(new[] { "dualsense", "adaptive triggers", "haptic feedback" }, result.MatchedTerms);
        Assert.Equal(1, response.Sources.Single(source => source.SourceId == ModSearchSourceIds.LocalCatalog).ResultCount);
        Assert.Equal(0, response.Sources.Single(source => source.SourceId == "github").ResultCount);
        Assert.False(response.HasSourceFailures);
    }

    [Fact]
    public async Task SearchAsync_KeepsLocalRepresentativeWhenGitHubHasHigherScoreAndNewerActivityDate()
    {
        var localUpdatedAt = new DateTimeOffset(2026, 2, 10, 9, 0, 0, TimeSpan.Zero);
        var repository = new FakeCompatibilityRepository
        {
            ByAppIdHandler = (_, _) => Task.FromResult<IReadOnlyList<CompatibilityEntry>>(
            [
                Entry(
                    "Hades",
                    CatalogMod(
                        "local-1",
                        "Hades DualSense Mod",
                        sourceUrl: "https://github.com/Owner/Shared-Repo",
                        description: "adaptive triggers",
                        author: "Local Author",
                        version: "3.1",
                        updatedAt: localUpdatedAt,
                        category: CompatibilityCategory.AdaptiveTriggers,
                        trustStatus: CompatibilityTrustStatus.Known))
            ])
        };
        var provider = new FakeModSearchProvider("github", "GitHub", (_, _) => Task.FromResult(new ModSearchProviderResult(
            [
                Candidate(
                    "github:99",
                    "Hades DualSense adaptive triggers haptic feedback",
                    "gyroscope controller speaker",
                    sourceUrl: "https://github.com/owner/shared-repo/",
                    author: "GitHub Author",
                    version: null,
                    repositoryActivityAt: new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero))
            ])));
        var service = new ModSearchService(repository, [provider]);

        var response = await service.SearchAsync(new ModSearchRequest("Hades", 1145360));

        var result = Assert.Single(response.Results);
        Assert.Equal(ModSearchSourceIds.LocalCatalog, result.SourceId);
        Assert.Equal("catalog:local-1", result.StableId);
        Assert.Equal("Hades DualSense Mod", result.Title);
        Assert.Equal("https://github.com/Owner/Shared-Repo", result.SourceUrl);
        Assert.Equal("Local Author", result.Author);
        Assert.Equal("3.1", result.Version);
        Assert.Equal(localUpdatedAt, result.UpdatedAt);
        Assert.Null(result.RepositoryActivityAt);
        Assert.Equal(CompatibilityCategory.AdaptiveTriggers, result.Category);
        Assert.Equal(CompatibilityTrustStatus.Known, result.TrustStatus);
        Assert.Equal(80d, result.RelevanceScore);
        Assert.Equal(
            new[]
            {
                "dualsense", "adaptive triggers", "haptic feedback", "controller speaker", "gyroscope"
            },
            result.MatchedTerms);
        Assert.Equal(1, response.Sources.Single(source => source.SourceId == ModSearchSourceIds.LocalCatalog).ResultCount);
        Assert.Equal(0, response.Sources.Single(source => source.SourceId == "github").ResultCount);
    }

    [Fact]
    public async Task SearchAsync_DifferentLocalIdsWithSameUrlAreNotMergedByUrl()
    {
        var repository = new FakeCompatibilityRepository
        {
            ByAppIdHandler = (_, _) => Task.FromResult<IReadOnlyList<CompatibilityEntry>>(
            [
                Entry(
                    "Hades",
                    CatalogMod(
                        "local-a",
                        "Hades DualSense Mod A",
                        sourceUrl: "https://example.com/mods/shared",
                        description: "adaptive triggers",
                        updatedAt: new DateTimeOffset(2026, 6, 2, 0, 0, 0, TimeSpan.Zero),
                        trustStatus: CompatibilityTrustStatus.Verified),
                    CatalogMod(
                        "local-b",
                        "Hades DualSense Mod B",
                        sourceUrl: "https://example.com/mods/shared",
                        description: "haptic feedback",
                        updatedAt: new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero),
                        trustStatus: CompatibilityTrustStatus.Known))
            ])
        };
        var provider = new FakeModSearchProvider("github", "GitHub", (_, _) => Task.FromResult(new ModSearchProviderResult(
            [
                Candidate(
                    "github:5",
                    "Hades DualSense Mod",
                    "gyroscope",
                    sourceUrl: "https://example.com/mods/shared",
                    repositoryActivityAt: new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero))
            ])));
        var service = new ModSearchService(repository, [provider]);

        var response = await service.SearchAsync(new ModSearchRequest("Hades", 1145360));

        Assert.Equal(2, response.Results.Count);
        Assert.All(response.Results, result => Assert.Equal(ModSearchSourceIds.LocalCatalog, result.SourceId));
        Assert.Equal(
            new[] { "catalog:local-a", "catalog:local-b" },
            response.Results.Select(result => result.StableId));
        var localA = response.Results[0];
        Assert.Equal("Hades DualSense Mod A", localA.Title);
        Assert.Equal(CompatibilityTrustStatus.Verified, localA.TrustStatus);
        Assert.Equal(80d, localA.RelevanceScore);
        Assert.Equal(new[] { "dualsense", "adaptive triggers", "gyroscope" }, localA.MatchedTerms);
        var localB = response.Results[1];
        Assert.Equal("Hades DualSense Mod B", localB.Title);
        Assert.Equal(CompatibilityTrustStatus.Known, localB.TrustStatus);
        Assert.Equal(80d, localB.RelevanceScore);
        Assert.Equal(new[] { "dualsense", "haptic feedback" }, localB.MatchedTerms);
        Assert.Equal(2, response.Sources.Single(source => source.SourceId == ModSearchSourceIds.LocalCatalog).ResultCount);
        Assert.Equal(0, response.Sources.Single(source => source.SourceId == "github").ResultCount);
    }

    [Fact]
    public async Task SearchAsync_PreservesMultilineLocalDescriptionAndMatchesTermsInIt()
    {
        const string description = "Adds adaptive triggers\r\nand haptic feedback";
        var repository = new FakeCompatibilityRepository
        {
            ByAppIdHandler = (_, _) => Task.FromResult<IReadOnlyList<CompatibilityEntry>>(
            [
                Entry("Hades", CatalogMod("multiline", "Hades Mod", description: description))
            ])
        };
        var service = new ModSearchService(repository, []);

        var response = await service.SearchAsync(new ModSearchRequest("Hades", 1145360));

        var result = Assert.Single(response.Results);
        Assert.Equal(description, result.Description);
        Assert.Equal(new[] { "adaptive triggers", "haptic feedback" }, result.MatchedTerms);
        Assert.Equal(70d, result.RelevanceScore);
    }

    [Fact]
    public async Task SearchAsync_AcceptsLocalCatalogUrlsWithSpacesLikeImporter()
    {
        const string sourceUrl = "https://example.com/mods/My Mod";
        const string downloadUrl = "https://example.com/files/My Mod.zip";
        var repository = new FakeCompatibilityRepository
        {
            ByAppIdHandler = (_, _) => Task.FromResult<IReadOnlyList<CompatibilityEntry>>(
            [
                Entry(
                    "Hades",
                    CatalogMod(
                        "spaced-url",
                        "Hades DualSense Mod",
                        sourceUrl: sourceUrl,
                        downloadUrl: downloadUrl))
            ])
        };
        var service = new ModSearchService(repository, []);

        var response = await service.SearchAsync(new ModSearchRequest("Hades", 1145360));

        Assert.False(response.HasSourceFailures);
        var result = Assert.Single(response.Results);
        Assert.Equal(sourceUrl, result.SourceUrl);
        Assert.Equal(downloadUrl, result.DownloadUrl);
        Assert.Null(Assert.Single(response.Sources).Message);
    }

    [Fact]
    public async Task SearchAsync_DropsLocalCatalogUrlsWithUserInfoOrControlCharacters()
    {
        var repository = new FakeCompatibilityRepository
        {
            ByAppIdHandler = (_, _) => Task.FromResult<IReadOnlyList<CompatibilityEntry>>(
            [
                Entry(
                    "Hades",
                    CatalogMod("valid", "Hades DualSense Mod", sourceUrl: "https://example.com/mods/My Mod"),
                    CatalogMod(
                        "userinfo",
                        "Hades DualSense Mod UserInfo",
                        sourceUrl: "https://github.com@evil.example/x"),
                    CatalogMod(
                        "newline",
                        "Hades DualSense Mod Newline",
                        sourceUrl: "https://example.com/mods/line\nbreak"))
            ])
        };
        var service = new ModSearchService(repository, []);

        var response = await service.SearchAsync(new ModSearchRequest("Hades", 1145360));

        Assert.False(response.HasSourceFailures);
        var result = Assert.Single(response.Results);
        Assert.Equal("catalog:valid", result.StableId);
        Assert.Equal("https://example.com/mods/My Mod", result.SourceUrl);
        var state = Assert.Single(response.Sources);
        Assert.Equal(ModSearchSourceStatus.Succeeded, state.Status);
        Assert.Equal(1, state.ResultCount);
        Assert.Equal("Пропущено результатов с некорректными данными: 2.", state.Message);
    }

    [Fact]
    public async Task SearchAsync_PartialProviderResultKeepsCandidatesAsUnverifiedAndReportsWarning()
    {
        var retryAt = new DateTimeOffset(2026, 12, 26, 11, 0, 0, TimeSpan.Zero);
        var repository = new FakeCompatibilityRepository
        {
            ByAppIdHandler = (_, _) => Task.FromResult<IReadOnlyList<CompatibilityEntry>>(
            [
                Entry("Hades", CatalogMod("local", "Hades DualSense Local"))
            ])
        };
        var provider = new FakeModSearchProvider("nexusmods", "Nexus Mods", (_, _) =>
            Task.FromResult(new ModSearchProviderResult(
                [
                    Candidate("nexusmods:1", "Hades DualSense Mod"),
                    Candidate("bad-url", "Hades DualSense Bad", sourceUrl: "javascript:alert(1)")
                ],
                ModSearchSourceStatus.PartialSuccess,
                "Частичный ответ Nexus Mods.",
                retryAt)));
        var service = new ModSearchService(repository, [provider]);

        var response = await service.SearchAsync(new ModSearchRequest("Hades", 1145360));

        Assert.True(response.HasSourceFailures);
        var external = Assert.Single(response.Results, result => result.SourceId == "nexusmods");
        Assert.Equal("nexusmods:1", external.StableId);
        Assert.Equal(CompatibilityTrustStatus.Unverified, external.TrustStatus);
        var local = Assert.Single(response.Results, result => result.SourceId == ModSearchSourceIds.LocalCatalog);
        Assert.Equal(CompatibilityTrustStatus.Verified, local.TrustStatus);

        var state = Assert.Single(response.Sources, source => source.SourceId == "nexusmods");
        Assert.Equal(ModSearchSourceStatus.PartialSuccess, state.Status);
        Assert.Equal(1, state.ResultCount);
        Assert.Equal(retryAt, state.RetryAfterAt);
        Assert.Equal(
            "Частичный ответ Nexus Mods. Пропущено результатов с некорректными данными: 1.",
            state.Message);
    }

    [Fact]
    public async Task SearchAsync_LocalCatalogFailureIsIsolatedFromProviderResults()
    {
        var repository = new FakeCompatibilityRepository
        {
            AllHandler = _ => Task.FromException<IReadOnlyList<CompatibilityEntry>>(
                new InvalidOperationException("db down"))
        };
        var provider = new FakeModSearchProvider("github", "GitHub", (_, _) => Task.FromResult(new ModSearchProviderResult(
            [
                Candidate("github:1", "Hades DualSense Mod", sourceUrl: "https://github.com/Owner/Repo")
            ])));
        var service = new ModSearchService(repository, [provider]);

        var response = await service.SearchAsync(new ModSearchRequest("Hades", null));

        var result = Assert.Single(response.Results);
        Assert.Equal("github", result.SourceId);
        Assert.Equal(CompatibilityTrustStatus.Unverified, result.TrustStatus);
        Assert.Equal(2, response.Sources.Count);
        Assert.True(response.HasSourceFailures);

        var local = response.Sources.Single(source => source.SourceId == ModSearchSourceIds.LocalCatalog);
        Assert.Equal(ModSearchSourceStatus.Failed, local.Status);
        Assert.Equal(0, local.ResultCount);
        Assert.Equal("Не удалось прочитать локальный каталог совместимости.", local.Message);
        Assert.DoesNotContain("db down", local.Message);

        var github = response.Sources.Single(source => source.SourceId == "github");
        Assert.Equal(ModSearchSourceStatus.Succeeded, github.Status);
        Assert.Equal(1, github.ResultCount);
    }

    [Fact]
    public async Task SearchAsync_IsolatesProviderExceptionsTimeoutsAndRateLimits()
    {
        var retryAt = new DateTimeOffset(2026, 12, 26, 11, 0, 0, TimeSpan.Zero);
        var repository = new FakeCompatibilityRepository
        {
            ByAppIdHandler = (_, _) => Task.FromResult<IReadOnlyList<CompatibilityEntry>>(
            [
                Entry("Hades", CatalogMod("local", "Hades DualSense Mod"))
            ])
        };
        var failing = new FakeModSearchProvider("failing", "Failing", (_, _) =>
            Task.FromException<ModSearchProviderResult>(new InvalidOperationException("secret failure")));
        var limited = new FakeModSearchProvider("limited", "Limited", (_, _) =>
            Task.FromResult(new ModSearchProviderResult(
                [],
                ModSearchSourceStatus.RateLimited,
                "Лимит источника.",
                retryAt)));
        var timingOut = new FakeModSearchProvider("slow", "Slow", (_, _) =>
            Task.FromException<ModSearchProviderResult>(new TaskCanceledException("timeout")));
        var succeeding = new FakeModSearchProvider("github", "GitHub", (_, _) =>
            Task.FromResult(new ModSearchProviderResult(
            [
                Candidate("github:1", "Hades DualSense Mod", sourceUrl: "https://github.com/ok/mod")
            ])));
        var service = new ModSearchService(
            repository,
            [failing, limited, timingOut, succeeding]);

        var response = await service.SearchAsync(new ModSearchRequest("Hades", 1145360));

        Assert.True(response.HasSourceFailures);
        Assert.Equal(
            new[] { ModSearchSourceIds.LocalCatalog, "failing", "limited", "slow", "github" },
            response.Sources.Select(source => source.SourceId));
        Assert.Equal(new[] { "catalog:local", "github:1" }, response.Results.Select(result => result.StableId));
        Assert.Equal(
            CompatibilityTrustStatus.Verified,
            response.Results.Single(result => result.SourceId == ModSearchSourceIds.LocalCatalog).TrustStatus);
        Assert.Equal(
            CompatibilityTrustStatus.Unverified,
            response.Results.Single(result => result.SourceId == "github").TrustStatus);
        Assert.Equal(1, failing.CallCount);
        Assert.Equal(1, limited.CallCount);
        Assert.Equal(1, timingOut.CallCount);
        Assert.Equal(1, succeeding.CallCount);

        var failedState = response.Sources.Single(source => source.SourceId == "failing");
        Assert.Equal(ModSearchSourceStatus.Failed, failedState.Status);
        Assert.Equal(0, failedState.ResultCount);
        Assert.Equal("Источник поиска завершился с ошибкой.", failedState.Message);
        Assert.DoesNotContain("secret", failedState.Message);

        var limitedState = response.Sources.Single(source => source.SourceId == "limited");
        Assert.Equal(ModSearchSourceStatus.RateLimited, limitedState.Status);
        Assert.Equal(0, limitedState.ResultCount);
        Assert.Equal("Лимит источника.", limitedState.Message);
        Assert.Equal(retryAt, limitedState.RetryAfterAt);

        var timeoutState = response.Sources.Single(source => source.SourceId == "slow");
        Assert.Equal(ModSearchSourceStatus.TimedOut, timeoutState.Status);
        Assert.Equal(0, timeoutState.ResultCount);
        Assert.Equal("Источник поиска не ответил вовремя.", timeoutState.Message);

        Assert.Equal(1, response.Sources.Single(source => source.SourceId == "github").ResultCount);
        Assert.Equal(1, response.Sources.Single(source => source.SourceId == ModSearchSourceIds.LocalCatalog).ResultCount);
    }

    [Fact]
    public async Task SearchAsync_InvalidProviderResultsAreReportedWithoutBreakingOtherSources()
    {
        var nullResult = new FakeModSearchProvider("null-result", "Null result", (_, _) =>
            Task.FromResult<ModSearchProviderResult>(null!));
        var unknownStatus = new FakeModSearchProvider("unknown-status", "Unknown status", (_, _) =>
            Task.FromResult(new ModSearchProviderResult([], (ModSearchSourceStatus)999)));
        var nullCandidates = new FakeModSearchProvider("null-candidates", "Null candidates", (_, _) =>
            Task.FromResult(new ModSearchProviderResult(null!, ModSearchSourceStatus.Succeeded)));
        var failedWithCandidates = new FakeModSearchProvider("failed-with-candidates", "Failed", (_, _) =>
            Task.FromResult(new ModSearchProviderResult(
                [Candidate("bad", "Hades DualSense Mod")],
                ModSearchSourceStatus.Failed)));
        var valid = new FakeModSearchProvider("github", "GitHub", (_, _) =>
            Task.FromResult(new ModSearchProviderResult(
            [
                Candidate("github:1", "Hades DualSense Mod", sourceUrl: "https://github.com/owner/valid")
            ])));
        var service = new ModSearchService(
            new FakeCompatibilityRepository(),
            [nullResult, unknownStatus, nullCandidates, failedWithCandidates, valid]);

        var response = await service.SearchAsync(new ModSearchRequest("Hades", null));

        var result = Assert.Single(response.Results);
        Assert.Equal("github", result.SourceId);
        Assert.Equal(CompatibilityTrustStatus.Unverified, result.TrustStatus);
        Assert.True(response.HasSourceFailures);

        var nullResultState = response.Sources.Single(source => source.SourceId == "null-result");
        Assert.Equal(ModSearchSourceStatus.Failed, nullResultState.Status);
        Assert.Equal("Источник поиска вернул пустой ответ.", nullResultState.Message);

        var unknownStatusState = response.Sources.Single(source => source.SourceId == "unknown-status");
        Assert.Equal(ModSearchSourceStatus.InvalidResponse, unknownStatusState.Status);
        Assert.Equal("Источник поиска вернул неизвестное состояние.", unknownStatusState.Message);

        var nullCandidatesState = response.Sources.Single(source => source.SourceId == "null-candidates");
        Assert.Equal(ModSearchSourceStatus.InvalidResponse, nullCandidatesState.Status);
        Assert.Equal("Источник поиска вернул некорректные данные.", nullCandidatesState.Message);

        var failedState = response.Sources.Single(source => source.SourceId == "failed-with-candidates");
        Assert.Equal(ModSearchSourceStatus.Failed, failedState.Status);
        Assert.Equal(0, failedState.ResultCount);
        Assert.Equal("Источник поиска завершился с ошибкой.", failedState.Message);
    }

    [Fact]
    public async Task SearchAsync_DropsInvalidCandidatesAndReportsSkippedCount()
    {
        var provider = new FakeModSearchProvider("github", "GitHub", (_, _) => Task.FromResult(new ModSearchProviderResult(
            [
                null!,
                Candidate("invalid-url", "Hades DualSense Mod", sourceUrl: "javascript:alert(1)"),
                Candidate("invalid-download", "Hades DualSense Mod", downloadUrl: "file:///C:/mod.zip"),
                Candidate("invalid-title", "   "),
                Candidate("invalid-title-control", "Hades\u0001DualSense"),
                Candidate("invalid-category", "Hades DualSense Mod", category: (CompatibilityCategory)999),
                Candidate(" invalid-id-control ", "Hades DualSense Mod", category: null) with
                {
                    StableId = "bad\u0001id"
                },
                Candidate(
                    " valid ",
                    "  Hades DualSense Mod  ",
                    "  Adaptive triggers  ",
                    sourceUrl: " https://github.com/owner/valid ",
                    downloadUrl: "",
                    author: "  Author  ",
                    version: "  1.2  ",
                    category: CompatibilityCategory.AdaptiveTriggers,
                    tags: ["  tag  ", "TAG", ""])
            ])));
        var service = new ModSearchService(new FakeCompatibilityRepository(), [provider]);

        var response = await service.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.False(response.HasSourceFailures);
        var result = Assert.Single(response.Results);
        Assert.Equal("valid", result.StableId);
        Assert.Equal("Hades DualSense Mod", result.Title);
        Assert.Equal("Adaptive triggers", result.Description);
        Assert.Equal("https://github.com/owner/valid", result.SourceUrl);
        Assert.Null(result.DownloadUrl);
        Assert.Equal("Author", result.Author);
        Assert.Equal("1.2", result.Version);
        Assert.Equal(CompatibilityCategory.AdaptiveTriggers, result.Category);
        Assert.Equal(CompatibilityTrustStatus.Unverified, result.TrustStatus);
        Assert.Equal(80d, result.RelevanceScore);

        var state = Assert.Single(response.Sources, source => source.SourceId == "github");
        Assert.Equal(ModSearchSourceStatus.Succeeded, state.Status);
        Assert.Equal(1, state.ResultCount);
        Assert.Equal("Пропущено результатов с некорректными данными: 7.", state.Message);
    }

    [Fact]
    public async Task SearchAsync_AppliesPerSourceLimitAfterFilteringAndDeduplication()
    {
        var repository = new FakeCompatibilityRepository
        {
            ByAppIdHandler = (_, _) => Task.FromResult<IReadOnlyList<CompatibilityEntry>>(
            [
                Entry(
                    "Hades",
                    CatalogMod("local-1", "Hades DualSense local one"),
                    CatalogMod("local-2", "Hades DualSense local two"),
                    CatalogMod("local-3", "Hades DualSense local three"))
            ])
        };
        var provider = new FakeModSearchProvider("github", "GitHub", (_, _) => Task.FromResult(new ModSearchProviderResult(
            [
                Candidate("g1", "Hades DualSense one", sourceUrl: "https://github.com/o/r1"),
                Candidate("g2", "Hades DualSense two", sourceUrl: "https://github.com/o/r2"),
                Candidate("g3", "Hades DualSense three", sourceUrl: "https://github.com/o/r3"),
                Candidate("g4", "Hades DualSense four", sourceUrl: "https://github.com/o/r4")
            ])));
        var service = new ModSearchService(repository, [provider]);

        var response = await service.SearchAsync(
            new ModSearchRequest("Hades", 42, maxResultsPerSource: 2));

        Assert.Equal(4, response.Results.Count);
        Assert.Equal(2, response.Results.Count(result => result.SourceId == ModSearchSourceIds.LocalCatalog));
        Assert.Equal(2, response.Results.Count(result => result.SourceId == "github"));
        Assert.Equal(
            2,
            response.Sources.Single(source => source.SourceId == ModSearchSourceIds.LocalCatalog).ResultCount);
        Assert.Equal(2, response.Sources.Single(source => source.SourceId == "github").ResultCount);
        Assert.Equal(2, provider.LastRequest?.MaxResultsPerSource);
        Assert.False(response.HasSourceFailures);
    }

    [Fact]
    public async Task SearchAsync_PropagatesCallerCancellation()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new FakeModSearchProvider("github", "GitHub", async (_, cancellationToken) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new ModSearchProviderResult([]);
        });
        var service = new ModSearchService(new FakeCompatibilityRepository(), [provider]);

        using var preCanceled = new CancellationTokenSource();
        preCanceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.SearchAsync(new ModSearchRequest("Hades", null), preCanceled.Token));
        Assert.Equal(0, provider.CallCount);

        using var cancellation = new CancellationTokenSource();
        var searchTask = service.SearchAsync(new ModSearchRequest("Hades", null), cancellation.Token);
        await started.Task;
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => searchTask);
        Assert.Equal(1, provider.CallCount);
    }

    [Fact]
    public async Task SearchAsync_RejectsGameNameSplitIntoUnrelatedWords()
    {
        var provider = new FakeModSearchProvider("github", "GitHub", (_, _) => Task.FromResult(new ModSearchProviderResult(
            [
                Candidate("false-positive", "DualSense Profile Library", "A helper that takes two controller profiles"),
                Candidate("exact", "It Takes Two DualSense Mod", "Adds haptic feedback")
            ])));
        var service = new ModSearchService(new FakeCompatibilityRepository(), [provider]);

        var response = await service.SearchAsync(new ModSearchRequest("It Takes Two", null));

        var result = Assert.Single(response.Results);
        Assert.Equal("exact", result.StableId);
        Assert.Equal(new[] { "dualsense", "haptic feedback" }, result.MatchedTerms);
        Assert.Equal(CompatibilityTrustStatus.Unverified, result.TrustStatus);
    }

    [Fact]
    public async Task SearchAsync_GyroidDoesNotMatchGyroTerm()
    {
        var provider = new FakeModSearchProvider("github", "GitHub", (_, _) => Task.FromResult(new ModSearchProviderResult(
            [
                Candidate("gyroid", "Hades Gyroid Mod"),
                Candidate("gyro", "Hades Gyro Mod")
            ])));
        var service = new ModSearchService(new FakeCompatibilityRepository(), [provider]);

        var response = await service.SearchAsync(new ModSearchRequest("Hades", null));

        var result = Assert.Single(response.Results);
        Assert.Equal("gyro", result.StableId);
        Assert.Equal(new[] { "gyroscope" }, result.MatchedTerms);
        Assert.Equal(60d, result.RelevanceScore);
    }

    [Fact]
    public async Task SearchAsync_MatchesDualSenseXAndDualSenseModAliasesWithoutPrefixMatching()
    {
        var provider = new FakeModSearchProvider("github", "GitHub", (_, _) => Task.FromResult(new ModSearchProviderResult(
        [
            Candidate(
                "dualsensex",
                "Hades-DualSenseX",
                "Hades mod for DualSenseX",
                sourceUrl: "https://github.com/Owner/Hades-DualSenseX"),
            Candidate(
                "dualsensemod",
                "Hades-DualSenseMod",
                sourceUrl: "https://github.com/Owner/Hades-DualSenseMod"),
            Candidate("prefix-x", "Hades-DualSenseExtra Mod"),
            Candidate("prefix-mod", "Hades-DualSenseMods Mod"),
            Candidate("prefix-controller", "Hades-DualSenseController Mod")
        ])));
        var service = new ModSearchService(new FakeCompatibilityRepository(), [provider]);

        var response = await service.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(
            new[] { "dualsensemod", "dualsensex" },
            response.Results.Select(result => result.StableId));
        Assert.All(response.Results, result =>
        {
            Assert.Equal(70d, result.RelevanceScore);
            Assert.Equal(new[] { "dualsense" }, result.MatchedTerms);
            Assert.Equal(CompatibilityTrustStatus.Unverified, result.TrustStatus);
        });
    }

    [Fact]
    public async Task SearchAsync_MatchesSpecificPlaystationAliasesAndRejectsGenericButtonIcons()
    {
        var positiveTitles = new (string Id, string Title)[]
        {
            ("ps4-icons", "Hades PS4 Icons"),
            ("ps4-icon", "Hades PS4 Icon"),
            ("ps4-button-icons", "Hades PS4 Button Icons"),
            ("ps4-button-icon", "Hades PS4 Button Icon"),
            ("ps5-icons", "Hades PS5 Icons"),
            ("ps5-button-icons", "Hades PS5 Button Icons"),
            ("ps-icons", "Hades PS Icons"),
            ("ps-button-icons", "Hades PS Button Icons"),
            ("playstation-icons", "Hades PlayStation Icons"),
            ("playstation-prompts", "Hades PlayStation Prompts"),
            ("playstation-prompt", "Hades PlayStation Prompt"),
            ("playstation-button-prompts", "Hades PlayStation Button Prompts"),
            ("playstation-button-prompt", "Hades PlayStation Button Prompt"),
            ("ps-prompts", "Hades PS Prompts"),
            ("ps-prompt", "Hades PS Prompt"),
            ("ps4-prompts", "Hades PS4 Prompts"),
            ("ps5-prompts", "Hades PS5 Prompts")
        };
        var negativeTitles = new (string Id, string Title)[]
        {
            ("xbox-button-icons", "Hades Xbox Button Icons"),
            ("xbox-button-icon", "Hades Xbox Button Icon"),
            ("switch-button-icons", "Hades Nintendo Switch Button Icons"),
            ("switch-button-icon", "Hades Nintendo Switch Button Icon"),
            ("generic-button-icons", "Hades Button Icons Pack"),
            ("xbox-icons", "Hades Xbox Icons"),
            ("switch-icons", "Hades Switch Icons")
        };
        var candidates = positiveTitles
            .Concat(negativeTitles)
            .Select(item => Candidate(item.Id, item.Title))
            .ToArray();
        var provider = new FakeModSearchProvider("github", "GitHub", (_, _) =>
            Task.FromResult(new ModSearchProviderResult(candidates)));
        var service = new ModSearchService(new FakeCompatibilityRepository(), [provider]);

        var response = await service.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(
            positiveTitles.Select(item => item.Id).OrderBy(id => id, StringComparer.Ordinal),
            response.Results.Select(result => result.StableId).OrderBy(id => id, StringComparer.Ordinal));
        Assert.All(response.Results, result =>
        {
            Assert.Equal(new[] { "playstation icons" }, result.MatchedTerms);
            Assert.Equal(60d, result.RelevanceScore);
            Assert.Equal(CompatibilityTrustStatus.Unverified, result.TrustStatus);
        });
    }

    [Fact]
    public async Task SearchAsync_WithIconsKeywordDoesNotMarkXboxOrSwitchModsAsPlaystationIcons()
    {
        var provider = new FakeModSearchProvider("github", "GitHub", (_, _) => Task.FromResult(new ModSearchProviderResult(
        [
            Candidate("xbox", "Hades Xbox Button Icons"),
            Candidate("switch", "Hades Nintendo Switch Button Icons"),
            Candidate("generic", "Hades Button Icons Pack"),
            Candidate("ps4", "Hades PS4 Button Icons")
        ])));
        var service = new ModSearchService(new FakeCompatibilityRepository(), [provider]);

        var response = await service.SearchAsync(new ModSearchRequest("Hades", null, ["icons"]));

        Assert.Equal(4, response.Results.Count);
        foreach (var id in new[] { "xbox", "switch", "generic" })
        {
            var result = Assert.Single(response.Results, item => item.StableId == id);
            Assert.Equal(new[] { "icons" }, result.MatchedTerms);
            Assert.DoesNotContain("playstation icons", result.MatchedTerms, StringComparer.OrdinalIgnoreCase);
            Assert.Equal(56d, result.RelevanceScore);
        }

        var ps4 = Assert.Single(response.Results, item => item.StableId == "ps4");
        Assert.Equal(new[] { "playstation icons", "icons" }, ps4.MatchedTerms);
        Assert.Equal(66d, ps4.RelevanceScore);
    }

    [Fact]
    public async Task SearchAsync_NewerRepositoryActivityDoesNotOutrankLocalModDateAtEqualScore()
    {
        var localUpdatedAt = new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);
        var repositoryActivityAt = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        var repository = new FakeCompatibilityRepository
        {
            ByAppIdHandler = (_, _) => Task.FromResult<IReadOnlyList<CompatibilityEntry>>(
            [
                Entry(
                    "Hades",
                    CatalogMod(
                        "local-1",
                        "Hades DualSense Mod",
                        sourceUrl: "https://example.com/mods/local-1",
                        description: "adaptive triggers",
                        updatedAt: localUpdatedAt,
                        trustStatus: CompatibilityTrustStatus.Verified))
            ])
        };
        var provider = new FakeModSearchProvider("github", "GitHub", (_, _) => Task.FromResult(new ModSearchProviderResult(
            [
                Candidate(
                    "github:1",
                    "Hades DualSense",
                    "Adaptive triggers",
                    sourceUrl: "https://github.com/Owner/Repo",
                    repositoryActivityAt: repositoryActivityAt)
            ])));
        var service = new ModSearchService(repository, [provider]);

        var response = await service.SearchAsync(new ModSearchRequest("Hades", 1145360));

        Assert.False(response.HasSourceFailures);
        Assert.Equal(2, response.Results.Count);

        var localResult = response.Results[0];
        Assert.Equal(ModSearchSourceIds.LocalCatalog, localResult.SourceId);
        Assert.Equal("catalog:local-1", localResult.StableId);
        Assert.Equal(80d, localResult.RelevanceScore);
        Assert.Equal(localUpdatedAt, localResult.UpdatedAt);
        Assert.Null(localResult.RepositoryActivityAt);
        Assert.Equal(CompatibilityTrustStatus.Verified, localResult.TrustStatus);

        var githubResult = response.Results[1];
        Assert.Equal("github", githubResult.SourceId);
        Assert.Equal("github:1", githubResult.StableId);
        Assert.Equal(80d, githubResult.RelevanceScore);
        Assert.Null(githubResult.UpdatedAt);
        Assert.Equal(repositoryActivityAt, githubResult.RepositoryActivityAt);
        Assert.Equal(CompatibilityTrustStatus.Unverified, githubResult.TrustStatus);

        Assert.Equal(1, response.Sources.Single(source => source.SourceId == ModSearchSourceIds.LocalCatalog).ResultCount);
        Assert.Equal(1, response.Sources.Single(source => source.SourceId == "github").ResultCount);
    }

    [Fact]
    public async Task SearchAsync_LocalnessOutranksRepositoryActivityWhenModDatesAreUnknown()
    {
        var repository = new FakeCompatibilityRepository
        {
            ByAppIdHandler = (_, _) => Task.FromResult<IReadOnlyList<CompatibilityEntry>>(
            [
                Entry(
                    "Hades",
                    CatalogMod(
                        "local-1",
                        "Hades DualSense Mod",
                        sourceUrl: "https://example.com/mods/local-1",
                        description: "adaptive triggers",
                        trustStatus: CompatibilityTrustStatus.Verified))
            ])
        };
        var provider = new FakeModSearchProvider("github", "GitHub", (_, _) => Task.FromResult(new ModSearchProviderResult(
            [
                Candidate(
                    "github:1",
                    "Hades DualSense",
                    "Adaptive triggers",
                    sourceUrl: "https://github.com/Owner/Repo",
                    repositoryActivityAt: new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero))
            ])));
        var service = new ModSearchService(repository, [provider]);

        var response = await service.SearchAsync(new ModSearchRequest("Hades", 1145360));

        Assert.Equal(
            new[] { ModSearchSourceIds.LocalCatalog, "github" },
            response.Results.Select(result => result.SourceId));
        Assert.All(response.Results, result => Assert.Equal(80d, result.RelevanceScore));
    }

    [Fact]
    public async Task SearchAsync_ExternalTieBreaksByRepositoryActivityWhenModDatesAreUnknown()
    {
        var provider = new FakeModSearchProvider("github", "GitHub", (_, _) => Task.FromResult(new ModSearchProviderResult(
            [
                Candidate(
                    "older",
                    "Hades DualSense Alpha",
                    "Adaptive triggers",
                    repositoryActivityAt: new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.Zero)),
                Candidate(
                    "newer",
                    "Hades DualSense Zeta",
                    "Adaptive triggers",
                    repositoryActivityAt: new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero))
            ])));
        var service = new ModSearchService(new FakeCompatibilityRepository(), [provider]);

        var response = await service.SearchAsync(new ModSearchRequest("Hades", null));

        Assert.Equal(new[] { "newer", "older" }, response.Results.Select(result => result.StableId));
        Assert.All(response.Results, result => Assert.Equal(80d, result.RelevanceScore));
    }

    [Fact]
    public async Task SearchAsync_ExposesRepositoryActivitySeparateFromModDate()
    {
        var activity = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        var provider = new FakeModSearchProvider("github", "GitHub", (_, _) => Task.FromResult(new ModSearchProviderResult(
            [
                Candidate("github:1", "Hades DualSense Mod", repositoryActivityAt: activity)
            ])));
        var service = new ModSearchService(new FakeCompatibilityRepository(), [provider]);

        var response = await service.SearchAsync(new ModSearchRequest("Hades", null));

        var result = Assert.Single(response.Results);
        Assert.Null(result.UpdatedAt);
        Assert.Equal(activity, result.RepositoryActivityAt);
        Assert.Equal(CompatibilityTrustStatus.Unverified, result.TrustStatus);
        Assert.Empty(result.Features);
        Assert.Null(result.Limitations);
        Assert.Null(result.KnownConflicts);
    }

    [Theory]
    [InlineData(CompatibilityTrustStatus.Verified)]
    [InlineData(CompatibilityTrustStatus.Known)]
    [InlineData(CompatibilityTrustStatus.Unverified)]
    public async Task SearchAsync_PreservesEachLocalTrustStatus(CompatibilityTrustStatus trustStatus)
    {
        var repository = new FakeCompatibilityRepository
        {
            ByAppIdHandler = (_, _) => Task.FromResult<IReadOnlyList<CompatibilityEntry>>(
            [
                Entry("Hades", CatalogMod("local", "Hades DualSense Mod", trustStatus: trustStatus))
            ])
        };
        var service = new ModSearchService(repository, []);

        var response = await service.SearchAsync(new ModSearchRequest("Hades", 1145360));

        var result = Assert.Single(response.Results);
        Assert.Equal(trustStatus, result.TrustStatus);
    }

    [Fact]
    public void Constructor_ValidatesRepositoryAndProviderRegistrations()
    {
        var repository = new FakeCompatibilityRepository();
        var github = new FakeModSearchProvider("github", "GitHub", (_, _) =>
            Task.FromResult(new ModSearchProviderResult([])));

        Assert.Throws<ArgumentNullException>(() => new ModSearchService(null!, []));
        Assert.Throws<ArgumentNullException>(() => new ModSearchService(repository, null!));
        Assert.Throws<ArgumentException>(() => new ModSearchService(repository, [null!]));
        Assert.Throws<ArgumentException>(() => new ModSearchService(repository, [github, new FakeModSearchProvider("GitHub", "Other", (_, _) => Task.FromResult(new ModSearchProviderResult([])))]));
        Assert.Throws<ArgumentException>(() => new ModSearchService(repository, [new FakeModSearchProvider(ModSearchSourceIds.LocalCatalog, "Local", (_, _) => Task.FromResult(new ModSearchProviderResult([])))]));
        Assert.Throws<ArgumentException>(() => new ModSearchService(repository, [new FakeModSearchProvider(" ", "GitHub", (_, _) => Task.FromResult(new ModSearchProviderResult([])))]));
        Assert.Throws<ArgumentException>(() => new ModSearchService(repository, [new FakeModSearchProvider("github", " ", (_, _) => Task.FromResult(new ModSearchProviderResult([])))]));
    }

    private static CompatibilityEntry Entry(string gameName, params Mod[] mods)
    {
        return new CompatibilityEntry
        {
            GameName = gameName,
            SteamAppId = 1,
            Mods = [.. mods]
        };
    }

    private static Mod CatalogMod(
        string id,
        string name,
        string? sourceUrl = null,
        string? description = null,
        string? downloadUrl = null,
        string? author = "CatalogAuthor",
        string? version = "1.0",
        DateTimeOffset? updatedAt = null,
        CompatibilityCategory category = CompatibilityCategory.NativeMod,
        CompatibilityTrustStatus trustStatus = CompatibilityTrustStatus.Verified,
        IReadOnlyList<ModFeature>? features = null,
        string? limitations = null,
        string? knownConflicts = null)
    {
        return new Mod
        {
            Id = id,
            Name = name,
            SourceUrl = sourceUrl ?? $"https://example.com/mods/{id}",
            Description = description,
            DownloadUrl = downloadUrl,
            Author = author,
            Version = version ?? "1.0",
            UpdatedAt = updatedAt,
            Category = category,
            TrustStatus = trustStatus,
            Features = features?.ToList() ?? [],
            Limitations = limitations,
            KnownConflicts = knownConflicts
        };
    }

    private static ModSearchCandidate Candidate(
        string stableId,
        string title,
        string? description = null,
        string? sourceUrl = null,
        string? downloadUrl = null,
        string? author = "Author",
        string? version = "1.0",
        DateTimeOffset? updatedAt = null,
        CompatibilityCategory? category = null,
        IReadOnlyList<string>? tags = null,
        DateTimeOffset? repositoryActivityAt = null)
    {
        return new ModSearchCandidate
        {
            StableId = stableId,
            Title = title,
            Description = description,
            SourceUrl = sourceUrl ?? $"https://github.com/example/{Uri.EscapeDataString(stableId)}",
            DownloadUrl = downloadUrl,
            Author = author,
            Version = version,
            UpdatedAt = updatedAt,
            RepositoryActivityAt = repositoryActivityAt,
            Category = category,
            Tags = tags ?? []
        };
    }
}
