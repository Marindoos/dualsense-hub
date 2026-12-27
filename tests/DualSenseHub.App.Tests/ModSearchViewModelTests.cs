using System.IO;
using System.Runtime.ExceptionServices;
using DualSenseHub.App.Services;
using DualSenseHub.App.ViewModels;
using DualSenseHub.Core.Abstractions;
using DualSenseHub.Core.Models;
using DualSenseHub.ModSearch;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace DualSenseHub.App.Tests;

public sealed class ModSearchViewModelTests
{
    [Fact]
    public void SearchCommand_WithoutSelectedGameIsDisabledAndShowsPrompt()
    {
        RunOnSta(() =>
        {
            using var logger = new LoggerConfiguration().CreateLogger();
            var search = new FakeModSearchService();
            var viewModel = CreateViewModel(logger, searchService: search);

            Assert.Null(viewModel.SelectedGame);
            Assert.False(viewModel.SearchCommand.CanExecute(null));
            Assert.Equal("Выберите игру, чтобы искать модификации.", viewModel.SearchStatus);
            Assert.False(viewModel.IsSearching);
            Assert.False(viewModel.SearchHasError);
            Assert.False(viewModel.IsSearchPartial);
            Assert.False(viewModel.IsSearchEmpty);
            Assert.Empty(viewModel.SearchResults);
            Assert.Empty(viewModel.SearchSources);

            viewModel.SearchCommand.Execute(null);
            Assert.Equal(0, search.CallCount);
        });
    }

    [Fact]
    public void SelectingGame_ResetsSearchToReadyStateAndKeepsCompatibilityPanel()
    {
        RunOnSta(() =>
        {
            var game = CreateGame(100, "Hades", isInstalled: true);
            var compatibility = new FakeCompatibilityRepository(new Dictionary<int, IReadOnlyList<CompatibilityEntry>>
            {
                [100] = [CreateEntry(100)]
            });
            using var logger = new LoggerConfiguration().CreateLogger();
            var viewModel = CreateViewModel(logger, compatibilityRepository: compatibility);

            viewModel.SelectedGame = game;
            viewModel.CompatibilityLoadTask.GetAwaiter().GetResult();

            Assert.True(viewModel.SearchCommand.CanExecute(null));
            Assert.Contains("Нажмите «Найти модификации»", viewModel.SearchStatus);
            Assert.Single(viewModel.CompatibilityEntries);
            Assert.Equal("Известных решений: 1.", viewModel.CompatibilityMessage);
            Assert.False(viewModel.IsCompatibilityLoading);
            Assert.False(viewModel.CompatibilityHasError);
            Assert.False(viewModel.IsCompatibilityEmpty);
        });
    }

    [Theory]
    [InlineData("a,b,c,d,e,f,g,h,i")]
    [InlineData("один,два,три,четыре,пять,шесть,семь,восемь,девять")]
    public void SearchCommand_WithMoreThanEightKeywordsShowsValidationErrorWithoutServiceCall(string input)
    {
        RunOnSta(() =>
        {
            var search = new FakeModSearchService();
            using var logger = new LoggerConfiguration().CreateLogger();
            var viewModel = CreateViewModel(logger, searchService: search);
            viewModel.SelectedGame = CreateGame(100, "Hades", isInstalled: true);
            viewModel.CompatibilityLoadTask.GetAwaiter().GetResult();
            viewModel.SearchKeywordsText = input;

            viewModel.SearchCommand.Execute(null);

            Assert.Equal(0, search.CallCount);
            Assert.False(viewModel.IsSearching);
            Assert.True(viewModel.SearchHasError);
            Assert.False(viewModel.IsSearchPartial);
            Assert.False(viewModel.IsSearchEmpty);
            Assert.Contains("не более 8", viewModel.SearchStatus);
            Assert.Empty(viewModel.SearchResults);
        });
    }

    [Fact]
    public void SearchCommand_WithTooLongKeywordShowsValidationErrorWithoutServiceCall()
    {
        RunOnSta(() =>
        {
            var search = new FakeModSearchService();
            using var logger = new LoggerConfiguration().CreateLogger();
            var viewModel = CreateViewModel(logger, searchService: search);
            viewModel.SelectedGame = CreateGame(100, "Hades", isInstalled: true);
            viewModel.CompatibilityLoadTask.GetAwaiter().GetResult();
            viewModel.SearchKeywordsText = new string('x', ModSearchRequest.MaxKeywordLength + 1);

            viewModel.SearchCommand.Execute(null);

            Assert.Equal(0, search.CallCount);
            Assert.True(viewModel.SearchHasError);
            Assert.Contains(ModSearchRequest.MaxKeywordLength.ToString(), viewModel.SearchStatus);
        });
    }

    [Fact]
    public void SearchCommand_SendsSelectedGameAppIdNameAndParsedKeywords()
    {
        RunOnSta(() =>
        {
            var game = CreateGame(1145360, "Hades", isInstalled: true);
            var search = new FakeModSearchService();
            using var logger = new LoggerConfiguration().CreateLogger();
            var viewModel = CreateViewModel(logger, searchService: search);
            viewModel.SelectedGame = game;
            viewModel.CompatibilityLoadTask.GetAwaiter().GetResult();
            viewModel.SearchKeywordsText = "  gyro , HUD; gyro ; icons\r\n";

            viewModel.SearchCommand.Execute(null);
            viewModel.SearchTask.GetAwaiter().GetResult();

            var request = Assert.Single(search.Requests);
            Assert.Equal("Hades", request.GameName);
            Assert.Equal(1145360, request.SteamAppId);
            Assert.Equal(new[] { "gyro", "HUD", "icons" }, request.Keywords);
            Assert.Equal(ModSearchRequest.DefaultMaxResultsPerSource, request.MaxResultsPerSource);
            Assert.False(viewModel.IsSearching);
        });
    }

    [Fact]
    public void SearchCommand_ReturnsImmediatelyAndRunsServiceOffUiThread()
    {
        RunOnSta(() =>
        {
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var release = new ManualResetEventSlim(false);
            var workerThreadId = 0;
            var search = new FakeModSearchService
            {
                Handler = (_, _) =>
                {
                    Volatile.Write(ref workerThreadId, Environment.CurrentManagedThreadId);
                    started.TrySetResult();
                    release.Wait();
                    return Task.FromResult(EmptySuccessResponse());
                }
            };
            using var logger = new LoggerConfiguration().CreateLogger();
            var viewModel = CreateViewModel(logger, searchService: search);
            viewModel.SelectedGame = CreateGame(100, "Hades", isInstalled: true);
            viewModel.CompatibilityLoadTask.GetAwaiter().GetResult();
            var uiThreadId = Environment.CurrentManagedThreadId;

            try
            {
                viewModel.SearchCommand.Execute(null);

                Assert.True(viewModel.IsSearching);
                Assert.Contains("Поиск модификаций", viewModel.SearchStatus);
                Assert.True(started.Task.Wait(TimeSpan.FromSeconds(5)));
                Assert.NotEqual(uiThreadId, Volatile.Read(ref workerThreadId));
                Assert.False(viewModel.SearchTask.IsCompleted);
                Assert.False(viewModel.SearchCommand.CanExecute(null));
            }
            finally
            {
                release.Set();
            }

            viewModel.SearchTask.GetAwaiter().GetResult();
            Assert.False(viewModel.IsSearching);
            Assert.True(viewModel.IsSearchEmpty);
        });
    }

    [Fact]
    public void SearchCommand_DisablesScanImportAndSearchWhileSearchingAndRestoresAfterCompletion()
    {
        RunOnSta(() =>
        {
            var completion = new TaskCompletionSource<ModSearchResponse>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var search = new FakeModSearchService
            {
                Handler = (_, _) =>
                {
                    started.TrySetResult();
                    return completion.Task;
                }
            };
            using var logger = new LoggerConfiguration().CreateLogger();
            var viewModel = CreateViewModel(logger, searchService: search);
            viewModel.SelectedGame = CreateGame(100, "Hades", isInstalled: true);
            viewModel.CompatibilityLoadTask.GetAwaiter().GetResult();

            viewModel.SearchCommand.Execute(null);
            started.Task.GetAwaiter().GetResult();

            Assert.True(viewModel.IsSearching);
            Assert.False(viewModel.SearchCommand.CanExecute(null));
            Assert.False(viewModel.ScanCommand.CanExecute(null));
            Assert.False(viewModel.ImportCatalogCommand.CanExecute(null));

            completion.SetResult(EmptySuccessResponse());
            viewModel.SearchTask.GetAwaiter().GetResult();

            Assert.False(viewModel.IsSearching);
            Assert.True(viewModel.SearchCommand.CanExecute(null));
            Assert.True(viewModel.ScanCommand.CanExecute(null));
            Assert.True(viewModel.ImportCatalogCommand.CanExecute(null));
        });
    }

    [Fact]
    public void SearchCommand_ShowsResultCardsWithSourceMetadataDatesTrustAndOriginalLink()
    {
        RunOnSta(() =>
        {
            var updatedAt = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
            var activityAt = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
            var response = new ModSearchResponse(
                [
                    new ModSearchResult
                    {
                        StableId = "nexusmods:215",
                        SourceId = "nexusmods",
                        Title = "DualSense - PS5 Icons",
                        Description = "Change Xbox icons.\r\nUseful for DualSense owners.",
                        SourceUrl = "https://www.nexusmods.com/hades/mods/215",
                        DownloadUrl = "https://example.test/should-not-be-offered.zip",
                        Author = "EASKATER",
                        Version = "1.4",
                        UpdatedAt = updatedAt,
                        RepositoryActivityAt = activityAt,
                        Category = CompatibilityCategory.IconMod,
                        MatchedTerms = ["dualsense", "playstation icons"],
                        RelevanceScore = 80,
                        TrustStatus = CompatibilityTrustStatus.Unverified
                    }
                ],
                [
                    new ModSearchSourceState(
                        ModSearchSourceIds.LocalCatalog,
                        "Локальный каталог",
                        ModSearchSourceStatus.Succeeded,
                        0),
                    new ModSearchSourceState(
                        "nexusmods",
                        "Nexus Mods",
                        ModSearchSourceStatus.Succeeded,
                        1)
                ]);
            var search = new FakeModSearchService { Response = response };
            using var logger = new LoggerConfiguration().CreateLogger();
            var viewModel = CreateViewModel(logger, searchService: search);
            viewModel.SelectedGame = CreateGame(1145360, "Hades", isInstalled: true);
            viewModel.CompatibilityLoadTask.GetAwaiter().GetResult();

            viewModel.SearchCommand.Execute(null);
            viewModel.SearchTask.GetAwaiter().GetResult();

            var result = Assert.Single(viewModel.SearchResults);
            Assert.Equal("DualSense - PS5 Icons", result.Title);
            Assert.Equal("Источник: Nexus Mods", result.SourceText);
            Assert.Equal(
                "https://www.nexusmods.com/hades/mods/215",
                result.SourceUrl);
            Assert.Equal("Change Xbox icons.\r\nUseful for DualSense owners.", result.DescriptionText);
            Assert.Equal("Автор: EASKATER", result.AuthorText);
            Assert.Equal("Версия: 1.4", result.VersionText);
            Assert.Equal("Дата модификации: 2026-12-01", result.UpdatedAtText);
            Assert.True(result.HasRepositoryActivity);
            Assert.Contains("2026-12-20", result.RepositoryActivityText);
            Assert.Contains("не дата модификации", result.RepositoryActivityText);
            Assert.Contains("Замена иконок", result.CategoryText);
            Assert.Contains("dualsense", result.MatchedTermsText);
            Assert.Equal(CompatibilityTrustStatus.Unverified, result.TrustStatus);
            Assert.True(result.IsUnverified);
            Assert.Contains("Unverified", result.TrustStatusLine);
            Assert.Contains("не доказывает совместимость", result.TrustNote);
            Assert.Contains("не подтверждена", result.TrustNote);

            var source = Assert.Single(viewModel.SearchSources, item => item.SourceId == "nexusmods");
            Assert.Equal("Nexus Mods", source.DisplayName);
            Assert.Equal("Успешно", source.StatusLabel);
            Assert.Equal("Результатов: 1", source.ResultCountText);
            Assert.True(source.IsSucceeded);
            Assert.False(viewModel.SearchHasError);
            Assert.False(viewModel.IsSearchPartial);
            Assert.False(viewModel.IsSearchEmpty);
            Assert.Contains("найдено результатов: 1", viewModel.SearchStatus);
        });
    }

    [Fact]
    public void SearchCommand_ShowsLocalModFeaturesLimitationsAndConflictsOnResultCard()
    {
        RunOnSta(() =>
        {
            var response = new ModSearchResponse(
                [
                    new ModSearchResult
                    {
                        StableId = "catalog:local-mod",
                        SourceId = ModSearchSourceIds.LocalCatalog,
                        Title = "Hades Local DualSense Mod",
                        Description = "Adds adaptive triggers.",
                        SourceUrl = "https://example.test/mods/local-mod",
                        Author = "LocalAuthor",
                        Version = "2.1",
                        Category = CompatibilityCategory.AdaptiveTriggers,
                        Features =
                        [
                            new ModSearchFeature(DualSenseFeature.PlayStationIcons, true),
                            new ModSearchFeature(DualSenseFeature.HapticFeedback, false),
                            new ModSearchFeature(DualSenseFeature.Gyroscope, null)
                        ],
                        Limitations = "Не работает в кооперативе.",
                        KnownConflicts = "Конфликтует с HUD-модами.",
                        TrustStatus = CompatibilityTrustStatus.Verified
                    }
                ],
                [
                    new ModSearchSourceState(
                        ModSearchSourceIds.LocalCatalog,
                        "Локальный каталог",
                        ModSearchSourceStatus.Succeeded,
                        1)
                ]);
            var search = new FakeModSearchService { Response = response };
            using var logger = new LoggerConfiguration().CreateLogger();
            var viewModel = CreateViewModel(logger, searchService: search);
            viewModel.SelectedGame = CreateGame(100, "Hades", isInstalled: true);
            viewModel.CompatibilityLoadTask.GetAwaiter().GetResult();

            viewModel.SearchCommand.Execute(null);
            viewModel.SearchTask.GetAwaiter().GetResult();

            var result = Assert.Single(viewModel.SearchResults);
            Assert.Equal("Источник: Локальный каталог", result.SourceText);
            Assert.Equal("Версия: 2.1", result.VersionText);
            Assert.Contains("Verified", result.TrustStatusLine);
            Assert.False(result.IsUnverified);

            Assert.True(result.HasFeatures);
            Assert.False(result.HasNoFeatures);
            Assert.Equal(Enum.GetValues<DualSenseFeature>().Length, result.Features.Count);
            var icons = Assert.Single(
                result.Features,
                feature => feature.Feature == DualSenseFeature.PlayStationIcons);
            Assert.True(icons.IsSupported);
            Assert.Equal("Поддерживается", icons.ValueLabel);
            var haptics = Assert.Single(
                result.Features,
                feature => feature.Feature == DualSenseFeature.HapticFeedback);
            Assert.True(haptics.IsNotSupported);
            Assert.Equal("Не поддерживается", haptics.ValueLabel);
            var gyro = Assert.Single(
                result.Features,
                feature => feature.Feature == DualSenseFeature.Gyroscope);
            Assert.True(gyro.IsUnknown);
            Assert.Equal("Неизвестно", gyro.ValueLabel);

            var specified = new HashSet<DualSenseFeature>
            {
                DualSenseFeature.PlayStationIcons,
                DualSenseFeature.HapticFeedback,
                DualSenseFeature.Gyroscope
            };
            Assert.All(
                result.Features.Where(feature => !specified.Contains(feature.Feature)),
                feature =>
                {
                    Assert.Null(feature.Value);
                    Assert.True(feature.IsUnknown);
                    Assert.False(feature.IsNotSupported);
                    Assert.Equal("Неизвестно", feature.ValueLabel);
                });

            Assert.Equal("Не работает в кооперативе.", result.Limitations);
            Assert.Equal("Ограничения: Не работает в кооперативе.", result.LimitationsText);
            Assert.Equal("Конфликтует с HUD-модами.", result.KnownConflicts);
            Assert.Equal(
                "Известные конфликты: Конфликтует с HUD-модами.",
                result.KnownConflictsText);
        });
    }

    [Fact]
    public void SearchCommand_RealServiceTransfersLocalModDetailsToCardAndShowsExternalMissingFieldsAsNotSpecified()
    {
        RunOnSta(() =>
        {
            var game = CreateGame(100, "Hades", isInstalled: true);
            var entry = CreateEntry(100);
            entry.Mods.Add(new Mod
            {
                Id = "local-mod",
                Name = "Hades Local DualSense Mod",
                Description = "Local mod description.",
                Category = CompatibilityCategory.NativeMod,
                SourceUrl = "https://example.test/mods/local-mod",
                Version = "3.0",
                TrustStatus = CompatibilityTrustStatus.Verified,
                Limitations = "Не работает в кооперативе.",
                KnownConflicts = "Конфликтует с HUD-модами.",
                Features =
                [
                    new ModFeature
                    {
                        ModId = "local-mod",
                        Feature = DualSenseFeature.PlayStationIcons,
                        Value = true
                    },
                    new ModFeature
                    {
                        ModId = "local-mod",
                        Feature = DualSenseFeature.HapticFeedback,
                        Value = false
                    },
                    new ModFeature
                    {
                        ModId = "local-mod",
                        Feature = DualSenseFeature.Gyroscope,
                        Value = null
                    }
                ]
            });
            var compatibility = new FakeCompatibilityRepository(
                new Dictionary<int, IReadOnlyList<CompatibilityEntry>>
                {
                    [100] = [entry]
                });
            var provider = new FakeModSearchProvider(
                "github",
                "GitHub",
                new ModSearchCandidate
                {
                    StableId = "github:1",
                    Title = "Hades DualSense External Mod",
                    Description = "adaptive triggers",
                    SourceUrl = "https://github.com/owner/repo"
                });
            var searchService = new ModSearchService(compatibility, [provider]);
            using var logger = new LoggerConfiguration().CreateLogger();
            var viewModel = CreateViewModel(
                logger,
                searchService: searchService,
                compatibilityRepository: compatibility);
            viewModel.SelectedGame = game;
            viewModel.CompatibilityLoadTask.GetAwaiter().GetResult();

            viewModel.SearchCommand.Execute(null);
            viewModel.SearchTask.GetAwaiter().GetResult();

            Assert.Equal(2, viewModel.SearchResults.Count);

            var local = Assert.Single(
                viewModel.SearchResults,
                result => result.SourceId == ModSearchSourceIds.LocalCatalog);
            Assert.Equal("Версия: 3.0", local.VersionText);
            Assert.Contains("Verified", local.TrustStatusLine);
            Assert.True(local.HasFeatures);
            var icons = Assert.Single(
                local.Features,
                feature => feature.Feature == DualSenseFeature.PlayStationIcons);
            Assert.True(icons.IsSupported);
            var haptics = Assert.Single(
                local.Features,
                feature => feature.Feature == DualSenseFeature.HapticFeedback);
            Assert.True(haptics.IsNotSupported);
            var gyro = Assert.Single(
                local.Features,
                feature => feature.Feature == DualSenseFeature.Gyroscope);
            Assert.True(gyro.IsUnknown);
            var absent = Assert.Single(
                local.Features,
                feature => feature.Feature == DualSenseFeature.AdaptiveTriggers);
            Assert.True(absent.IsUnknown);
            Assert.False(absent.IsNotSupported);
            Assert.Equal("Ограничения: Не работает в кооперативе.", local.LimitationsText);
            Assert.Equal(
                "Известные конфликты: Конфликтует с HUD-модами.",
                local.KnownConflictsText);

            var external = Assert.Single(
                viewModel.SearchResults,
                result => result.SourceId == "github");
            Assert.True(external.IsUnverified);
            Assert.False(external.HasFeatures);
            Assert.True(external.HasNoFeatures);
            Assert.Empty(external.Features);
            Assert.Equal("Не указано.", external.FeaturesText);
            Assert.Equal("Ограничения: не указано", external.LimitationsText);
            Assert.Equal("Известные конфликты: не указано", external.KnownConflictsText);
        });
    }

    [Fact]
    public void SearchCommand_ShowsUnknownOptionalFieldsAsNotSpecifiedAndSeparatesRepositoryActivity()
    {
        RunOnSta(() =>
        {
            var activityAt = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
            var response = new ModSearchResponse(
                [
                    new ModSearchResult
                    {
                        StableId = "github:1",
                        SourceId = "github",
                        Title = "Hades DualSense",
                        SourceUrl = "https://github.com/owner/repo",
                        RepositoryActivityAt = activityAt,
                        TrustStatus = CompatibilityTrustStatus.Unverified
                    }
                ],
                [
                    new ModSearchSourceState(
                        "github",
                        "GitHub",
                        ModSearchSourceStatus.Succeeded,
                        1)
                ]);
            var search = new FakeModSearchService { Response = response };
            using var logger = new LoggerConfiguration().CreateLogger();
            var viewModel = CreateViewModel(logger, searchService: search);
            viewModel.SelectedGame = CreateGame(100, "Hades", isInstalled: true);
            viewModel.CompatibilityLoadTask.GetAwaiter().GetResult();

            viewModel.SearchCommand.Execute(null);
            viewModel.SearchTask.GetAwaiter().GetResult();

            var result = Assert.Single(viewModel.SearchResults);
            Assert.Equal("Описание не указано.", result.DescriptionText);
            Assert.Equal("Автор: не указан", result.AuthorText);
            Assert.Equal("Версия: не указана", result.VersionText);
            Assert.Equal("Дата модификации: не указана", result.UpdatedAtText);
            Assert.Equal("Категория: не указана", result.CategoryText);
            Assert.Null(result.MatchedTermsText);
            Assert.False(result.HasFeatures);
            Assert.True(result.HasNoFeatures);
            Assert.Empty(result.Features);
            Assert.Equal("Не указано.", result.FeaturesText);
            Assert.Null(result.Limitations);
            Assert.Equal("Ограничения: не указано", result.LimitationsText);
            Assert.Null(result.KnownConflicts);
            Assert.Equal("Известные конфликты: не указано", result.KnownConflictsText);
            Assert.True(result.IsUnverified);
            Assert.DoesNotContain("Не поддерживается", result.FeaturesText);
            Assert.True(result.HasRepositoryActivity);
            Assert.Contains("Активность репозитория: 2026-12-20", result.RepositoryActivityText);
            Assert.Contains("не дата модификации", result.RepositoryActivityText);
        });
    }

    [Fact]
    public void OpenSourcePageCommand_OpensOriginalPageWithoutDownloadingOrChangingResults()
    {
        RunOnSta(() =>
        {
            var launcher = new FakeExternalLinkLauncher();
            var search = new FakeModSearchService
            {
                Response = ResponseWithSingleResult("https://www.nexusmods.com/hades/mods/215")
            };
            using var logger = new LoggerConfiguration().CreateLogger();
            var viewModel = CreateViewModel(logger, searchService: search, linkLauncher: launcher);
            viewModel.SelectedGame = CreateGame(100, "Hades", isInstalled: true);
            viewModel.CompatibilityLoadTask.GetAwaiter().GetResult();

            viewModel.SearchCommand.Execute(null);
            viewModel.SearchTask.GetAwaiter().GetResult();
            var result = Assert.Single(viewModel.SearchResults);

            result.OpenSourcePageCommand.Execute(null);

            Assert.Equal(
                ["https://www.nexusmods.com/hades/mods/215"],
                launcher.OpenedUrls);
            Assert.Single(viewModel.SearchResults);
            Assert.Equal("https://www.nexusmods.com/hades/mods/215", result.SourceUrl);
            Assert.Equal("Поиск завершён: найдено результатов: 1.", viewModel.SearchStatus);
        });
    }

    [Fact]
    public void OpenSourcePageCommand_WhenLauncherThrowsShowsGenericErrorAndLogsException()
    {
        RunOnSta(() =>
        {
            var sink = new CapturedLogSink();
            using var logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
            var launcher = new FakeExternalLinkLauncher
            {
                Exception = new InvalidOperationException("sensitive browser failure")
            };
            var search = new FakeModSearchService { Response = ResponseWithSingleResult() };
            var viewModel = CreateViewModel(logger, searchService: search, linkLauncher: launcher);
            viewModel.SelectedGame = CreateGame(100, "Hades", isInstalled: true);
            viewModel.CompatibilityLoadTask.GetAwaiter().GetResult();
            viewModel.SearchCommand.Execute(null);
            viewModel.SearchTask.GetAwaiter().GetResult();
            var result = Assert.Single(viewModel.SearchResults);

            result.OpenSourcePageCommand.Execute(null);

            Assert.Contains("Не удалось открыть оригинальную страницу", viewModel.SearchStatus);
            Assert.DoesNotContain("sensitive", viewModel.SearchStatus, StringComparison.Ordinal);
            var error = Assert.Single(sink.Events, item => item.Level == LogEventLevel.Error);
            Assert.IsType<InvalidOperationException>(error.Exception);
            Assert.Single(viewModel.SearchResults);
        });
    }

    [Fact]
    public void OpenSourcePageCommand_WhenLauncherRejectsUrlShowsGenericError()
    {
        RunOnSta(() =>
        {
            var sink = new CapturedLogSink();
            using var logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
            var launcher = new FakeExternalLinkLauncher { Handler = _ => false };
            var search = new FakeModSearchService { Response = ResponseWithSingleResult() };
            var viewModel = CreateViewModel(logger, searchService: search, linkLauncher: launcher);
            viewModel.SelectedGame = CreateGame(100, "Hades", isInstalled: true);
            viewModel.CompatibilityLoadTask.GetAwaiter().GetResult();
            viewModel.SearchCommand.Execute(null);
            viewModel.SearchTask.GetAwaiter().GetResult();

            Assert.Single(viewModel.SearchResults).OpenSourcePageCommand.Execute(null);

            Assert.Contains("Не удалось открыть оригинальную страницу", viewModel.SearchStatus);
            Assert.Contains(sink.Events, item => item.Level == LogEventLevel.Warning);
        });
    }

    [Fact]
    public void SearchCommand_PerSourceStatesPreserveOtherResultsWhenOneSourceFailsAndOneIsPartial()
    {
        RunOnSta(() =>
        {
            var retryAt = new DateTimeOffset(2026, 12, 26, 11, 0, 0, TimeSpan.Zero);
            var response = new ModSearchResponse(
                [
                    new ModSearchResult
                    {
                        StableId = "catalog:local",
                        SourceId = ModSearchSourceIds.LocalCatalog,
                        Title = "Hades Local Mod",
                        SourceUrl = "https://example.test/mods/local",
                        TrustStatus = CompatibilityTrustStatus.Verified
                    },
                    new ModSearchResult
                    {
                        StableId = "nexusmods:215",
                        SourceId = "nexusmods",
                        Title = "DualSense - PS5 Icons",
                        SourceUrl = "https://www.nexusmods.com/hades/mods/215",
                        TrustStatus = CompatibilityTrustStatus.Unverified
                    }
                ],
                [
                    new ModSearchSourceState(
                        ModSearchSourceIds.LocalCatalog,
                        "Локальный каталог",
                        ModSearchSourceStatus.Succeeded,
                        1),
                    new ModSearchSourceState(
                        "github",
                        "GitHub",
                        ModSearchSourceStatus.Failed,
                        0,
                        "GitHub завершился с ошибкой."),
                    new ModSearchSourceState(
                        "nexusmods",
                        "Nexus Mods",
                        ModSearchSourceStatus.PartialSuccess,
                        1,
                        "Nexus Mods: часть поисковых запросов не выполнена.",
                        retryAt)
                ]);
            var search = new FakeModSearchService { Response = response };
            using var logger = new LoggerConfiguration().CreateLogger();
            var viewModel = CreateViewModel(logger, searchService: search);
            viewModel.SelectedGame = CreateGame(100, "Hades", isInstalled: true);
            viewModel.CompatibilityLoadTask.GetAwaiter().GetResult();

            viewModel.SearchCommand.Execute(null);
            viewModel.SearchTask.GetAwaiter().GetResult();

            Assert.False(viewModel.SearchHasError);
            Assert.True(viewModel.IsSearchPartial);
            Assert.False(viewModel.IsSearchEmpty);
            Assert.Contains("частично", viewModel.SearchStatus, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("найдено результатов: 2", viewModel.SearchStatus);
            Assert.Equal(2, viewModel.SearchResults.Count);
            Assert.Equal(CompatibilityTrustStatus.Verified, viewModel.SearchResults[0].TrustStatus);
            Assert.Equal(CompatibilityTrustStatus.Unverified, viewModel.SearchResults[1].TrustStatus);

            Assert.Equal(3, viewModel.SearchSources.Count);
            var local = viewModel.SearchSources.Single(item => item.SourceId == ModSearchSourceIds.LocalCatalog);
            Assert.True(local.IsSucceeded);
            Assert.Equal("Успешно", local.StatusLabel);
            var github = viewModel.SearchSources.Single(item => item.SourceId == "github");
            Assert.True(github.HasError);
            Assert.False(github.IsPartialSuccess);
            Assert.Equal("Ошибка", github.StatusLabel);
            Assert.Equal("Результатов: 0", github.ResultCountText);
            Assert.Equal("GitHub завершился с ошибкой.", github.MessageText);
            var nexus = viewModel.SearchSources.Single(item => item.SourceId == "nexusmods");
            Assert.True(nexus.IsPartialSuccess);
            Assert.False(nexus.HasError);
            Assert.Equal("Частичный результат", nexus.StatusLabel);
            Assert.Equal(retryAt, nexus.RetryAfterAt);
            Assert.True(nexus.HasRetryAfter);
            Assert.Contains("2026-12-26 11:00", nexus.RetryAfterText);
            Assert.Equal("Nexus Mods: часть поисковых запросов не выполнена.", nexus.MessageText);
        });
    }

    [Fact]
    public void SearchCommand_AllSourcesFailedShowsErrorStateNotEmpty()
    {
        RunOnSta(() =>
        {
            var response = new ModSearchResponse(
                [],
                [
                    new ModSearchSourceState(
                        ModSearchSourceIds.LocalCatalog,
                        "Локальный каталог",
                        ModSearchSourceStatus.Failed,
                        0,
                        "Не удалось прочитать локальный каталог совместимости."),
                    new ModSearchSourceState(
                        "github",
                        "GitHub",
                        ModSearchSourceStatus.TimedOut,
                        0,
                        "GitHub не ответил вовремя."),
                    new ModSearchSourceState(
                        "nexusmods",
                        "Nexus Mods",
                        ModSearchSourceStatus.RateLimited,
                        0,
                        "Nexus Mods ограничил частоту запросов.")
                ]);
            var search = new FakeModSearchService { Response = response };
            using var logger = new LoggerConfiguration().CreateLogger();
            var viewModel = CreateViewModel(logger, searchService: search);
            viewModel.SelectedGame = CreateGame(100, "Hades", isInstalled: true);
            viewModel.CompatibilityLoadTask.GetAwaiter().GetResult();

            viewModel.SearchCommand.Execute(null);
            viewModel.SearchTask.GetAwaiter().GetResult();

            Assert.True(viewModel.SearchHasError);
            Assert.False(viewModel.IsSearchPartial);
            Assert.False(viewModel.IsSearchEmpty);
            Assert.Contains("Не удалось выполнить поиск", viewModel.SearchStatus);
            Assert.Equal(3, viewModel.SearchSources.Count);
            Assert.Equal("Таймаут", viewModel.SearchSources.Single(item => item.SourceId == "github").StatusLabel);
            Assert.Equal("Лимит запросов", viewModel.SearchSources.Single(item => item.SourceId == "nexusmods").StatusLabel);
            Assert.Empty(viewModel.SearchResults);
        });
    }

    [Fact]
    public void SearchCommand_PartialSuccessWithoutResultsIsNotShownAsTotalEmptiness()
    {
        RunOnSta(() =>
        {
            var response = new ModSearchResponse(
                [],
                [
                    new ModSearchSourceState(
                        ModSearchSourceIds.LocalCatalog,
                        "Локальный каталог",
                        ModSearchSourceStatus.Succeeded,
                        0),
                    new ModSearchSourceState(
                        "nexusmods",
                        "Nexus Mods",
                        ModSearchSourceStatus.PartialSuccess,
                        0,
                        "Nexus Mods: часть поисковых запросов не выполнена; показаны результаты успешно завершённых запросов.")
                ]);
            var search = new FakeModSearchService { Response = response };
            using var logger = new LoggerConfiguration().CreateLogger();
            var viewModel = CreateViewModel(logger, searchService: search);
            viewModel.SelectedGame = CreateGame(100, "Hades", isInstalled: true);
            viewModel.CompatibilityLoadTask.GetAwaiter().GetResult();

            viewModel.SearchCommand.Execute(null);
            viewModel.SearchTask.GetAwaiter().GetResult();

            Assert.False(viewModel.SearchHasError);
            Assert.True(viewModel.IsSearchPartial);
            Assert.False(viewModel.IsSearchEmpty);
            Assert.Contains("частично", viewModel.SearchStatus, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("модификаций не найдено", viewModel.SearchStatus, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(viewModel.SearchResults);
            var partial = viewModel.SearchSources.Single(item => item.SourceId == "nexusmods");
            Assert.True(partial.IsPartialSuccess);
            Assert.Equal("Частичный результат", partial.StatusLabel);
            Assert.Contains("часть поисковых запросов не выполнена", partial.MessageText);
        });
    }

    [Fact]
    public void SearchCommand_CleanEmptyResponseShowsEmptyStateAndNoFakeResults()
    {
        RunOnSta(() =>
        {
            var search = new FakeModSearchService { Response = EmptySuccessResponse() };
            using var logger = new LoggerConfiguration().CreateLogger();
            var viewModel = CreateViewModel(logger, searchService: search);
            viewModel.SelectedGame = CreateGame(100, "Hades", isInstalled: true);
            viewModel.CompatibilityLoadTask.GetAwaiter().GetResult();

            viewModel.SearchCommand.Execute(null);
            viewModel.SearchTask.GetAwaiter().GetResult();

            Assert.False(viewModel.SearchHasError);
            Assert.False(viewModel.IsSearchPartial);
            Assert.True(viewModel.IsSearchEmpty);
            Assert.Contains("не найдено", viewModel.SearchStatus, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(viewModel.SearchResults);
            Assert.All(viewModel.SearchSources, source =>
            {
                Assert.Equal("Успешно", source.StatusLabel);
                Assert.Equal("Подходящих результатов нет.", source.MessageText);
            });
        });
    }

    [Fact]
    public void SearchCommand_WhenServiceThrowsShowsGenericErrorLogsExceptionAndDoesNotExposeDetails()
    {
        RunOnSta(() =>
        {
            var sink = new CapturedLogSink();
            using var logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
            var exception = new InvalidOperationException("sensitive technical failure");
            var search = new FakeModSearchService
            {
                Handler = (_, _) => Task.FromException<ModSearchResponse>(exception)
            };
            var viewModel = CreateViewModel(logger, searchService: search);
            viewModel.SelectedGame = CreateGame(100, "Hades", isInstalled: true);
            viewModel.CompatibilityLoadTask.GetAwaiter().GetResult();

            viewModel.SearchCommand.Execute(null);
            viewModel.SearchTask.GetAwaiter().GetResult();

            Assert.False(viewModel.IsSearching);
            Assert.True(viewModel.SearchHasError);
            Assert.False(viewModel.IsSearchPartial);
            Assert.False(viewModel.IsSearchEmpty);
            Assert.Contains("Не удалось выполнить поиск", viewModel.SearchStatus);
            Assert.DoesNotContain("sensitive", viewModel.SearchStatus, StringComparison.Ordinal);
            Assert.Empty(viewModel.SearchResults);
            var error = Assert.Single(sink.Events, item => item.Level == LogEventLevel.Error);
            Assert.Same(exception, error.Exception);
            Assert.Contains("Hades", error.RenderMessage());
            Assert.Contains("100", error.RenderMessage());
        });
    }

    [Fact]
    public void ChangingSelection_CancelsActiveSearchAndIgnoresLateResponse()
    {
        RunOnSta(() =>
        {
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var completion = new TaskCompletionSource<ModSearchResponse>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken observedToken = default;
            var search = new FakeModSearchService
            {
                Handler = (_, cancellationToken) =>
                {
                    observedToken = cancellationToken;
                    started.TrySetResult();
                    return completion.Task;
                }
            };
            using var logger = new LoggerConfiguration().CreateLogger();
            var viewModel = CreateViewModel(logger, searchService: search);
            viewModel.SelectedGame = CreateGame(100, "First Game", isInstalled: true);
            viewModel.CompatibilityLoadTask.GetAwaiter().GetResult();
            viewModel.SearchCommand.Execute(null);
            started.Task.GetAwaiter().GetResult();
            var oldSearchTask = viewModel.SearchTask;
            Assert.True(viewModel.IsSearching);

            viewModel.SelectedGame = CreateGame(200, "Second Game", isInstalled: true);
            viewModel.CompatibilityLoadTask.GetAwaiter().GetResult();

            Assert.False(viewModel.IsSearching);
            Assert.True(observedToken.IsCancellationRequested);
            Assert.Empty(viewModel.SearchResults);
            Assert.Empty(viewModel.SearchSources);
            Assert.False(viewModel.SearchHasError);
            Assert.Contains("Нажмите «Найти модификации»", viewModel.SearchStatus);

            completion.SetResult(ResponseWithSingleResult());
            oldSearchTask.GetAwaiter().GetResult();

            Assert.False(viewModel.IsSearching);
            Assert.Empty(viewModel.SearchResults);
            Assert.Empty(viewModel.SearchSources);
            Assert.False(viewModel.SearchHasError);
            Assert.Contains("Нажмите «Найти модификации»", viewModel.SearchStatus);
        });
    }

    [Fact]
    public void SelectionCleared_CancelsActiveSearchAndIgnoresLateFailureWithWarningLog()
    {
        RunOnSta(() =>
        {
            var sink = new CapturedLogSink();
            using var logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var completion = new TaskCompletionSource<ModSearchResponse>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var search = new FakeModSearchService
            {
                Handler = (_, _) =>
                {
                    started.TrySetResult();
                    return completion.Task;
                }
            };
            var viewModel = CreateViewModel(logger, searchService: search);
            viewModel.SelectedGame = CreateGame(100, "First Game", isInstalled: true);
            viewModel.CompatibilityLoadTask.GetAwaiter().GetResult();
            viewModel.SearchCommand.Execute(null);
            started.Task.GetAwaiter().GetResult();
            var oldSearchTask = viewModel.SearchTask;

            viewModel.SelectedGame = null;
            completion.SetException(new InvalidOperationException("stale failure"));
            oldSearchTask.GetAwaiter().GetResult();

            Assert.False(viewModel.IsSearching);
            Assert.False(viewModel.SearchHasError);
            Assert.False(viewModel.IsSearchPartial);
            Assert.False(viewModel.IsSearchEmpty);
            Assert.Empty(viewModel.SearchResults);
            Assert.Contains("Выберите игру", viewModel.SearchStatus);
            var warning = Assert.Single(sink.Events, item => item.Level == LogEventLevel.Warning);
            Assert.Contains("Discarded stale mod search failure", warning.RenderMessage());
            Assert.DoesNotContain(sink.Events, item => item.Level == LogEventLevel.Error);
        });
    }

    [Fact]
    public void SearchCommand_DoesNotDownloadOrInstallAndKeepsCompatibilityPanelAfterResults()
    {
        RunOnSta(() =>
        {
            var compatibility = new FakeCompatibilityRepository(new Dictionary<int, IReadOnlyList<CompatibilityEntry>>
            {
                [100] = [CreateEntry(100)]
            });
            var search = new FakeModSearchService
            {
                Response = ResponseWithSingleResult(
                    "https://www.nexusmods.com/hades/mods/215",
                    downloadUrl: "https://example.test/download.zip")
            };
            using var logger = new LoggerConfiguration().CreateLogger();
            var viewModel = CreateViewModel(
                logger,
                searchService: search,
                compatibilityRepository: compatibility);
            viewModel.SelectedGame = CreateGame(100, "Hades", isInstalled: true);
            viewModel.CompatibilityLoadTask.GetAwaiter().GetResult();
            Assert.Single(viewModel.CompatibilityEntries);

            viewModel.SearchCommand.Execute(null);
            viewModel.SearchTask.GetAwaiter().GetResult();

            Assert.Single(viewModel.CompatibilityEntries);
            Assert.Equal("Известных решений: 1.", viewModel.CompatibilityMessage);
            Assert.False(viewModel.CompatibilityHasError);
            var result = Assert.Single(viewModel.SearchResults);
            Assert.DoesNotContain(
                result.GetType().GetProperties(),
                property => property.Name.Contains("Install", StringComparison.OrdinalIgnoreCase)
                    || property.Name.Contains("Download", StringComparison.OrdinalIgnoreCase));
        });
    }

    private static ModSearchResponse ResponseWithSingleResult(
        string sourceUrl = "https://www.nexusmods.com/hades/mods/215",
        string? downloadUrl = null)
    {
        return new ModSearchResponse(
            [
                new ModSearchResult
                {
                    StableId = "nexusmods:215",
                    SourceId = "nexusmods",
                    Title = "DualSense - PS5 Icons",
                    SourceUrl = sourceUrl,
                    DownloadUrl = downloadUrl,
                    TrustStatus = CompatibilityTrustStatus.Unverified
                }
            ],
            [
                new ModSearchSourceState(
                    "nexusmods",
                    "Nexus Mods",
                    ModSearchSourceStatus.Succeeded,
                    1)
            ]);
    }

    private static ModSearchResponse EmptySuccessResponse()
    {
        return new ModSearchResponse(
            [],
            [
                new ModSearchSourceState(
                    ModSearchSourceIds.LocalCatalog,
                    "Локальный каталог",
                    ModSearchSourceStatus.Succeeded,
                    0),
                new ModSearchSourceState(
                    "github",
                    "GitHub",
                    ModSearchSourceStatus.Succeeded,
                    0),
                new ModSearchSourceState(
                    "nexusmods",
                    "Nexus Mods",
                    ModSearchSourceStatus.Succeeded,
                    0)
            ]);
    }

    private static MainWindowViewModel CreateViewModel(
        ILogger logger,
        IModSearchService? searchService = null,
        FakeExternalLinkLauncher? linkLauncher = null,
        ICompatibilityRepository? compatibilityRepository = null)
    {
        return new MainWindowViewModel(
            new FakeScanner(),
            new FakeGameRepository(),
            compatibilityRepository ?? new FakeCompatibilityRepository(),
            new FakeCatalogImporter(),
            new FakeFilePicker(),
            searchService ?? new FakeModSearchService(),
            linkLauncher ?? new FakeExternalLinkLauncher(),
            logger);
    }

    private static Game CreateGame(int appId, string name, bool isInstalled) => new()
    {
        SteamAppId = appId,
        Name = name,
        InstallPath = $@"C:\Games\{name}",
        InstalledVersion = "1",
        DiscoverySource = "Steam",
        LastScannedAt = DateTimeOffset.UtcNow,
        IsInstalled = isInstalled
    };

    private static CompatibilityEntry CreateEntry(int appId) => new()
    {
        SteamAppId = appId,
        GameName = "Hades",
        Category = CompatibilityCategory.Native,
        SupportStatus = CompatibilitySupportStatus.FullySupported,
        TrustStatus = CompatibilityTrustStatus.Verified,
        Limitations = "Ограничение.",
        Features = [],
        Sources =
        [
            new SourceEvidence
            {
                Source = "Официальный источник",
                Url = "https://example.test/source"
            }
        ],
        Mods = []
    };

    private static void RunOnSta(Action action)
    {
        ExceptionDispatchInfo? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                captured = ExceptionDispatchInfo.Capture(exception);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        captured?.Throw();
    }

    private sealed class FakeScanner : IGameScanner
    {
        public Task<GameScanResult> ScanAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new GameScanResult([], [], DateTimeOffset.UtcNow, []));
        }
    }

    private sealed class FakeGameRepository : IGameRepository
    {
        public Task<IReadOnlyList<Game>> GetAllAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<Game>>([]);
        }

        public Task UpsertAsync(IEnumerable<Game> games, CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }

        public Task ApplyScanResultAsync(GameScanResult scanResult, CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }
    }

    private sealed class FakeCompatibilityRepository(
        IReadOnlyDictionary<int, IReadOnlyList<CompatibilityEntry>>? entries = null) : ICompatibilityRepository
    {
        private readonly IReadOnlyDictionary<int, IReadOnlyList<CompatibilityEntry>> _entries =
            entries ?? new Dictionary<int, IReadOnlyList<CompatibilityEntry>>();

        public Task<IReadOnlyList<CompatibilityEntry>> GetEntriesBySteamAppIdAsync(
            int steamAppId,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<CompatibilityEntry>>(
                _entries.TryGetValue(steamAppId, out var value) ? value : []);
        }

        public Task<IReadOnlyList<CompatibilityEntry>> GetAllAsync(
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<CompatibilityEntry>>(
                _entries.Values.SelectMany(list => list).ToArray());
        }

        public Task<CompatibilityCatalogState?> GetCatalogStateAsync(
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult<CompatibilityCatalogState?>(null);
        }
    }

    private sealed class FakeCatalogImporter : ICompatibilityCatalogImporter
    {
        public Task<CompatibilityImportResult> ImportAsync(
            string json,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new CompatibilityImportResult(true, "1.0.0", 0, []));
        }

        public Task<CompatibilityImportResult> RollbackToPreviousVersionAsync(
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new CompatibilityImportResult(true, "1.0.0", 0, []));
        }
    }

    private sealed class FakeFilePicker : ICompatibilityFilePicker
    {
        public string? PickJsonFile() => null;
    }

    private sealed class FakeModSearchProvider(
        string sourceId,
        string displayName,
        ModSearchCandidate candidate) : IModSearchProvider
    {
        public string SourceId { get; } = sourceId;
        public string DisplayName { get; } = displayName;

        public Task<ModSearchProviderResult> SearchAsync(
            ModSearchRequest request,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new ModSearchProviderResult([candidate]));
        }
    }

    private sealed class FakeModSearchService : IModSearchService
    {
        private readonly List<ModSearchRequest> _requests = [];

        public Func<ModSearchRequest, CancellationToken, Task<ModSearchResponse>>? Handler { get; set; }

        public ModSearchResponse? Response { get; set; } = EmptySuccessResponse();

        public int CallCount { get; private set; }

        public IReadOnlyList<ModSearchRequest> Requests => _requests.ToArray();

        public Task<ModSearchResponse> SearchAsync(
            ModSearchRequest request,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            _requests.Add(request);
            if (Handler is not null)
            {
                return Handler(request, cancellationToken);
            }

            return Task.FromResult(Response!);
        }
    }

    private sealed class FakeExternalLinkLauncher : IExternalLinkLauncher
    {
        private readonly List<string> _openedUrls = [];

        public Func<string, bool>? Handler { get; set; }

        public Exception? Exception { get; set; }

        public IReadOnlyList<string> OpenedUrls => _openedUrls.ToArray();

        public bool TryOpen(string url)
        {
            if (Exception is not null)
            {
                throw Exception;
            }

            if (Handler is not null && !Handler(url))
            {
                return false;
            }

            _openedUrls.Add(url);
            return true;
        }
    }

    private sealed class CapturedLogSink : ILogEventSink
    {
        private readonly object _gate = new();
        private readonly List<LogEvent> _events = [];

        public IReadOnlyList<LogEvent> Events
        {
            get
            {
                lock (_gate)
                {
                    return _events.ToArray();
                }
            }
        }

        public void Emit(LogEvent logEvent)
        {
            lock (_gate)
            {
                _events.Add(logEvent);
            }
        }
    }
}
