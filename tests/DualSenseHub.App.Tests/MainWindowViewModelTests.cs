using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Runtime.ExceptionServices;
using DualSenseHub.App.Services;
using DualSenseHub.App.ViewModels;
using DualSenseHub.Core.Abstractions;
using DualSenseHub.Core.Models;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace DualSenseHub.App.Tests;

public sealed class MainWindowViewModelTests
{
    private const string InitialCompatibilityPrompt =
        "Выберите игру в списке, чтобы посмотреть сведения о совместимости.";

    [Fact]
    public void LoadAsync_ShowsOnlyInstalledGamesAndKeepsSearchAndCounterConsistent()
    {
        RunOnSta(() =>
        {
            var repository = new FakeGameRepository(
            [
                CreateGame(1, "Alpha Game", isInstalled: true),
                CreateGame(2, "Beta Game", isInstalled: true),
                CreateGame(3, "Removed Game", isInstalled: false)
            ]);
            using var logger = new LoggerConfiguration().CreateLogger();
            var viewModel = CreateViewModel(
                new FakeScanner([]),
                repository,
                new FakeCompatibilityRepository(),
                logger);

            viewModel.LoadAsync().GetAwaiter().GetResult();

            Assert.Equal(2, viewModel.Games.Count);
            Assert.Equal(2, viewModel.GamesView.Cast<Game>().Count());
            Assert.All(viewModel.Games, game => Assert.True(game.IsInstalled));
            Assert.Contains("2", viewModel.Status);
            Assert.Equal(3, repository.StoredGames.Count);

            viewModel.SearchText = "Alpha";

            var visibleGame = Assert.Single(viewModel.GamesView.Cast<Game>());
            Assert.Equal(1, visibleGame.SteamAppId);
        });
    }

    [Fact]
    public void ScanCommand_RefreshesListWithOnlyInstalledGames()
    {
        RunOnSta(() =>
        {
            var repository = new FakeGameRepository([CreateGame(1, "Removed Game", isInstalled: false)]);
            var scanner = new FakeScanner([CreateGame(2, "New Game", isInstalled: true)]);
            using var logger = new LoggerConfiguration().CreateLogger();
            var viewModel = CreateViewModel(
                scanner,
                repository,
                new FakeCompatibilityRepository(),
                logger);

            viewModel.ScanCommand.Execute(null);

            var visibleGame = Assert.Single(viewModel.Games);
            Assert.Equal(2, visibleGame.SteamAppId);
            Assert.True(visibleGame.IsInstalled);
            Assert.Single(viewModel.GamesView.Cast<Game>());
            Assert.Equal(2, repository.StoredGames.Count);
            Assert.False(repository.StoredGames.Single(game => game.SteamAppId == 1).IsInstalled);
        });
    }

    [Fact]
    public void NoSelectedGame_ShowsFallbackTitleAppIdAndPrompt()
    {
        RunOnSta(() =>
        {
            using var logger = new LoggerConfiguration().CreateLogger();
            var viewModel = CreateViewModel(
                new FakeScanner([]),
                new FakeGameRepository([]),
                new FakeCompatibilityRepository(),
                logger);
            var changedProperties = new List<string?>();
            viewModel.PropertyChanged += (_, args) => changedProperties.Add(args.PropertyName);

            Assert.Null(viewModel.SelectedGame);
            Assert.Equal("Игра не выбрана", viewModel.SelectedGameTitle);
            Assert.Equal("—", viewModel.SelectedGameAppIdText);
            Assert.Equal(InitialCompatibilityPrompt, viewModel.CompatibilityMessage);

            var game = CreateGame(100, "Selected Game", isInstalled: true);
            viewModel.SelectedGame = game;
            viewModel.CompatibilityLoadTask.GetAwaiter().GetResult();

            Assert.Equal("Selected Game", viewModel.SelectedGameTitle);
            Assert.Equal("100", viewModel.SelectedGameAppIdText);
            Assert.Contains(nameof(MainWindowViewModel.SelectedGameTitle), changedProperties);
            Assert.Contains(nameof(MainWindowViewModel.SelectedGameAppIdText), changedProperties);

            viewModel.SelectedGame = null;

            Assert.Null(viewModel.SelectedGame);
            Assert.Equal("Игра не выбрана", viewModel.SelectedGameTitle);
            Assert.Equal("—", viewModel.SelectedGameAppIdText);
        });
    }

    [Fact]
    public void SelectedGame_LoadsCompatibilityEntriesForSelectedAppId()
    {
        RunOnSta(() =>
        {
            var firstGame = CreateGame(100, "First Game", isInstalled: true);
            var secondGame = CreateGame(200, "Second Game", isInstalled: true);
            var compatibilityRepository = new FakeCompatibilityRepository(new Dictionary<int, IReadOnlyList<CompatibilityEntry>>
            {
                [100] = [CreateEntry(100, CompatibilityCategory.Native)],
                [200] = [CreateEntry(200, CompatibilityCategory.SteamInput)]
            });
            using var logger = new LoggerConfiguration().CreateLogger();
            var viewModel = CreateViewModel(
                new FakeScanner([]),
                new FakeGameRepository([firstGame, secondGame]),
                compatibilityRepository,
                logger);

            viewModel.SelectedGame = firstGame;
            viewModel.CompatibilityLoadTask.GetAwaiter().GetResult();

            Assert.Equal([100], compatibilityRepository.RequestedAppIds);
            var firstEntry = Assert.Single(viewModel.CompatibilityEntries);
            Assert.Equal(CompatibilityCategory.Native, firstEntry.Category);
            Assert.False(viewModel.IsCompatibilityEmpty);
            Assert.False(viewModel.CompatibilityHasError);

            viewModel.SelectedGame = secondGame;
            viewModel.CompatibilityLoadTask.GetAwaiter().GetResult();

            Assert.Equal([100, 200], compatibilityRepository.RequestedAppIds);
            var secondEntry = Assert.Single(viewModel.CompatibilityEntries);
            Assert.Equal(CompatibilityCategory.SteamInput, secondEntry.Category);
        });
    }

    [Fact]
    public void SelectedGame_WithNoCatalogEntriesShowsUnknownDataState()
    {
        RunOnSta(() =>
        {
            var game = CreateGame(100, "Unknown Game", isInstalled: true);
            using var logger = new LoggerConfiguration().CreateLogger();
            var viewModel = CreateViewModel(
                new FakeScanner([]),
                new FakeGameRepository([game]),
                new FakeCompatibilityRepository(),
                logger);

            viewModel.SelectedGame = game;
            viewModel.CompatibilityLoadTask.GetAwaiter().GetResult();

            Assert.Empty(viewModel.CompatibilityEntries);
            Assert.True(viewModel.IsCompatibilityEmpty);
            Assert.False(viewModel.CompatibilityHasError);
            Assert.False(viewModel.IsCompatibilityLoading);
            Assert.Contains("нет достоверных данных", viewModel.CompatibilityMessage, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("не поддерживается", viewModel.CompatibilityMessage, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public void SelectedGame_KeepsUnknownFeatureDistinctFromUnsupportedFeature()
    {
        RunOnSta(() =>
        {
            var game = CreateGame(100, "Feature Game", isInstalled: true);
            var entry = CreateEntry(
                100,
                CompatibilityCategory.Native,
                features:
                [
                    new CompatibilityFeature
                    {
                        Feature = DualSenseFeature.PlayStationIcons,
                        Value = false
                    },
                    new CompatibilityFeature
                    {
                        Feature = DualSenseFeature.AdaptiveTriggers,
                        Value = null
                    }
                ]);
            var compatibilityRepository = new FakeCompatibilityRepository(new Dictionary<int, IReadOnlyList<CompatibilityEntry>>
            {
                [100] = [entry]
            });
            using var logger = new LoggerConfiguration().CreateLogger();
            var viewModel = CreateViewModel(
                new FakeScanner([]),
                new FakeGameRepository([game]),
                compatibilityRepository,
                logger);

            viewModel.SelectedGame = game;
            viewModel.CompatibilityLoadTask.GetAwaiter().GetResult();

            var displayed = Assert.Single(viewModel.CompatibilityEntries);
            Assert.Equal(Enum.GetValues<DualSenseFeature>().Length, displayed.Features.Count);

            var unsupported = Assert.Single(
                displayed.Features,
                feature => feature.Feature == DualSenseFeature.PlayStationIcons);
            Assert.False(unsupported.Value);
            Assert.True(unsupported.IsNotSupported);
            Assert.False(unsupported.IsUnknown);
            Assert.Equal("Не поддерживается", unsupported.ValueLabel);

            var unknown = Assert.Single(
                displayed.Features,
                feature => feature.Feature == DualSenseFeature.AdaptiveTriggers);
            Assert.Null(unknown.Value);
            Assert.True(unknown.IsUnknown);
            Assert.False(unknown.IsNotSupported);
            Assert.Equal("Неизвестно", unknown.ValueLabel);
            Assert.NotEqual(unsupported.ValueLabel, unknown.ValueLabel);

            var absent = Assert.Single(
                displayed.Features,
                feature => feature.Feature == DualSenseFeature.Gyroscope);
            Assert.Null(absent.Value);
            Assert.True(absent.IsUnknown);
        });
    }

    [Fact]
    public void SelectedGame_DisplaysMultipleSolutionsTypesSourcesAndModsWithFeaturesAndConflicts()
    {
        RunOnSta(() =>
        {
            var game = CreateGame(100, "Multi Game", isInstalled: true);
            var nativeEntry = CreateEntry(
                100,
                CompatibilityCategory.Native,
                CompatibilitySupportStatus.FullySupported,
                CompatibilityTrustStatus.Verified,
                limitations: "Нативное ограничение.");
            var modificationEntry = CreateEntry(
                100,
                CompatibilityCategory.NativeMod,
                CompatibilitySupportStatus.PartiallySupported,
                CompatibilityTrustStatus.Known,
                limitations: "Ограничение модификации.",
                sources:
                [
                    new SourceEvidence
                    {
                        Source = "Mod page",
                        Url = "https://example.test/mod",
                        RetrievedAt = new DateTimeOffset(2026, 12, 23, 9, 30, 0, TimeSpan.Zero)
                    }
                ],
                mods:
                [
                    new Mod
                    {
                        Id = "game-one-mod",
                        Name = "DualSense Mod",
                        Category = CompatibilityCategory.NativeMod,
                        SourceUrl = "https://example.test/mod-source",
                        Version = "1.2.0",
                        SupportedGameVersions = "1.0-1.2",
                        Limitations = "No multiplayer.",
                        KnownConflicts = "Other input mods.",
                        TrustStatus = CompatibilityTrustStatus.Verified,
                        Features =
                        [
                            new ModFeature
                            {
                                ModId = "game-one-mod",
                                Feature = DualSenseFeature.PlayStationIcons,
                                Value = true
                            },
                            new ModFeature
                            {
                                ModId = "game-one-mod",
                                Feature = DualSenseFeature.HapticFeedback,
                                Value = false
                            },
                            new ModFeature
                            {
                                ModId = "game-one-mod",
                                Feature = DualSenseFeature.Gyroscope,
                                Value = null
                            }
                        ]
                    }
                ]);
            var emulationEntry = CreateEntry(
                100,
                CompatibilityCategory.SteamInput,
                CompatibilitySupportStatus.Unknown,
                CompatibilityTrustStatus.Unverified,
                limitations: null,
                sources:
                [
                    new SourceEvidence
                    {
                        Source = "Community note",
                        Identifier = "note-1"
                    }
                ]);
            var compatibilityRepository = new FakeCompatibilityRepository(new Dictionary<int, IReadOnlyList<CompatibilityEntry>>
            {
                [100] = [nativeEntry, modificationEntry, emulationEntry]
            });
            using var logger = new LoggerConfiguration().CreateLogger();
            var viewModel = CreateViewModel(
                new FakeScanner([]),
                new FakeGameRepository([game]),
                compatibilityRepository,
                logger);

            viewModel.SelectedGame = game;
            viewModel.CompatibilityLoadTask.GetAwaiter().GetResult();

            Assert.Equal(3, viewModel.CompatibilityEntries.Count);
            Assert.Equal(3, viewModel.CompatibilityEntries.Select(entry => entry.SolutionKind).Distinct().Count());

            var native = Assert.Single(
                viewModel.CompatibilityEntries,
                entry => entry.SolutionKind == CompatibilitySolutionKind.Native);
            Assert.Equal("Нативная поддержка", native.SolutionKindLabel);
            Assert.Equal(CompatibilityCategory.Native, native.Category);
            Assert.Contains("Полностью поддерживается", native.SupportStatusLine);
            Assert.Contains("Verified", native.TrustStatusLine);

            var modification = Assert.Single(
                viewModel.CompatibilityEntries,
                entry => entry.SolutionKind == CompatibilitySolutionKind.Modification);
            Assert.Equal("Модификация", modification.SolutionKindLabel);
            Assert.Equal(CompatibilityCategory.NativeMod, modification.Category);
            Assert.Equal("Ограничение модификации.", modification.LimitationsText);
            var source = Assert.Single(modification.Sources);
            Assert.Equal("Mod page", source.Source);
            Assert.Equal("https://example.test/mod", source.Reference);
            Assert.Contains("2026-12-23", source.RetrievedAtText);
            var mod = Assert.Single(modification.Mods);
            Assert.Equal("DualSense Mod", mod.Name);
            Assert.Equal("1.2.0", mod.Version);
            Assert.Equal("https://example.test/mod-source", mod.SourceUrl);
            Assert.Equal("Версия: 1.2.0", mod.VersionLine);
            Assert.Equal("Источник: https://example.test/mod-source", mod.SourceUrlLine);
            Assert.Contains("1.0-1.2", mod.SupportedGameVersionsLine);
            Assert.Contains("No multiplayer.", mod.LimitationsLine);
            Assert.Equal("Other input mods.", mod.KnownConflicts);
            Assert.Equal("Известные конфликты: Other input mods.", mod.KnownConflictsLine);

            Assert.Equal(Enum.GetValues<DualSenseFeature>().Length, mod.Features.Count);
            var modSupported = Assert.Single(
                mod.Features,
                feature => feature.Feature == DualSenseFeature.PlayStationIcons);
            Assert.True(modSupported.IsSupported);
            Assert.Equal("Поддерживается", modSupported.ValueLabel);
            var modUnsupported = Assert.Single(
                mod.Features,
                feature => feature.Feature == DualSenseFeature.HapticFeedback);
            Assert.True(modUnsupported.IsNotSupported);
            Assert.Equal("Не поддерживается", modUnsupported.ValueLabel);
            var modUnknown = Assert.Single(
                mod.Features,
                feature => feature.Feature == DualSenseFeature.Gyroscope);
            Assert.True(modUnknown.IsUnknown);
            Assert.Equal("Неизвестно", modUnknown.ValueLabel);
            var modAbsent = Assert.Single(
                mod.Features,
                feature => feature.Feature == DualSenseFeature.AdaptiveTriggers);
            Assert.Null(modAbsent.Value);
            Assert.True(modAbsent.IsUnknown);

            var emulation = Assert.Single(
                viewModel.CompatibilityEntries,
                entry => entry.SolutionKind == CompatibilitySolutionKind.Emulation);
            Assert.Equal("Эмуляция", emulation.SolutionKindLabel);
            Assert.Equal(CompatibilityCategory.SteamInput, emulation.Category);
            Assert.Contains("Нет достоверной информации", emulation.SupportStatusLine);
            Assert.Contains("Unverified", emulation.TrustStatusLine);
            Assert.Equal("Не указаны", emulation.LimitationsText);
            var identifierSource = Assert.Single(emulation.Sources);
            Assert.Equal("Идентификатор: note-1", identifierSource.Reference);
            Assert.Empty(emulation.Mods);
            Assert.True(emulation.HasNoMods);
        });
    }

    [Fact]
    public void SelectedGame_CompatibilityLoadFailureShowsGenericErrorAndLogsExceptionDetails()
    {
        RunOnSta(() =>
        {
            var game = CreateGame(100, "Broken Game", isInstalled: true);
            var exception = new InvalidOperationException("секретная техническая причина SQLITE_BUSY");
            var compatibilityRepository = new FakeCompatibilityRepository(exception: exception);
            var logSink = new CapturedLogSink();
            using var logger = new LoggerConfiguration().WriteTo.Sink(logSink).CreateLogger();
            var viewModel = CreateViewModel(
                new FakeScanner([]),
                new FakeGameRepository([game]),
                compatibilityRepository,
                logger);

            viewModel.SelectedGame = game;
            var thrown = Record.Exception(
                () => viewModel.CompatibilityLoadTask.GetAwaiter().GetResult());

            Assert.Null(thrown);
            Assert.Empty(viewModel.CompatibilityEntries);
            Assert.True(viewModel.CompatibilityHasError);
            Assert.False(viewModel.IsCompatibilityEmpty);
            Assert.False(viewModel.IsCompatibilityLoading);
            Assert.Equal(
                "Не удалось загрузить сведения о совместимости для «Broken Game». Подробности записаны в журнал.",
                viewModel.CompatibilityMessage);
            Assert.DoesNotContain(exception.Message, viewModel.CompatibilityMessage, StringComparison.Ordinal);
            var errorLog = Assert.Single(logSink.Events, logEvent => logEvent.Level == LogEventLevel.Error);
            Assert.Same(exception, errorLog.Exception);
            Assert.Contains("Broken Game", errorLog.RenderMessage());
            Assert.Contains("100", errorLog.RenderMessage());
        });
    }

    [Fact]
    public void SelectedGame_UnfinishedLoadReturnsImmediatelyRunsOffCallerThreadAndShowsLoadingState()
    {
        RunOnSta(() =>
        {
            var game = CreateGame(100, "Unfinished Game", isInstalled: true);
            var compatibilityRepository = new FakeCompatibilityRepository(deferResponses: true);
            using var logger = new LoggerConfiguration().CreateLogger();
            var viewModel = CreateViewModel(
                new FakeScanner([]),
                new FakeGameRepository([game]),
                compatibilityRepository,
                logger);
            var callerThreadId = Environment.CurrentManagedThreadId;

            viewModel.SelectedGame = game;

            Assert.False(viewModel.CompatibilityLoadTask.IsCompleted);
            Assert.True(viewModel.IsCompatibilityLoading);
            Assert.False(viewModel.CompatibilityHasError);
            Assert.False(viewModel.IsCompatibilityEmpty);
            Assert.Contains("Загрузка сведений о совместимости", viewModel.CompatibilityMessage);
            Assert.Equal("Unfinished Game", viewModel.SelectedGameTitle);
            Assert.Equal("100", viewModel.SelectedGameAppIdText);

            var request = compatibilityRepository.WaitForRequestAsync(0).GetAwaiter().GetResult();
            Assert.Equal(100, request.SteamAppId);
            Assert.NotEqual(callerThreadId, request.ThreadId);
            Assert.False(viewModel.CompatibilityLoadTask.IsCompleted);

            request.Succeed(CreateEntry(100, CompatibilityCategory.Native));
            viewModel.CompatibilityLoadTask.GetAwaiter().GetResult();

            Assert.False(viewModel.IsCompatibilityLoading);
            Assert.Equal(CompatibilityCategory.Native, Assert.Single(viewModel.CompatibilityEntries).Category);
        });
    }

    [Fact]
    public void SelectedGame_SynchronouslyBlockingRepositoryDoesNotBlockSetter()
    {
        var game = CreateGame(100, "Blocking Game", isInstalled: true);
        using var releaseRepository = new ManualResetEventSlim(false);
        var compatibilityRepository = new FakeCompatibilityRepository(
            new Dictionary<int, IReadOnlyList<CompatibilityEntry>>
            {
                [100] = [CreateEntry(100, CompatibilityCategory.Native)]
            },
            blockingGate: releaseRepository);
        using var logger = new LoggerConfiguration().CreateLogger();
        var viewModel = CreateViewModel(
            new FakeScanner([]),
            new FakeGameRepository([game]),
            compatibilityRepository,
            logger);

        Exception? setterFailure = null;
        using var setterCompleted = new ManualResetEventSlim(false);
        var setterThread = new Thread(() =>
        {
            try
            {
                viewModel.SelectedGame = game;
            }
            catch (Exception exception)
            {
                setterFailure = exception;
            }
            finally
            {
                setterCompleted.Set();
            }
        })
        {
            IsBackground = true
        };
        setterThread.SetApartmentState(ApartmentState.STA);
        setterThread.Start();

        try
        {
            Assert.True(
                setterCompleted.Wait(TimeSpan.FromSeconds(5)),
                "SelectedGame setter blocked while the compatibility repository was synchronously busy.");
            Assert.Null(setterFailure);
            AssertCompletesWithin(
                compatibilityRepository.BlockingRequestStarted,
                TimeSpan.FromSeconds(5),
                "Compatibility repository call did not start on a worker thread.");
            Assert.NotEqual(setterThread.ManagedThreadId, compatibilityRepository.BlockingRequestThreadId);
            Assert.True(viewModel.IsCompatibilityLoading);
            Assert.False(viewModel.CompatibilityLoadTask.IsCompleted);
            Assert.Contains("Загрузка сведений о совместимости", viewModel.CompatibilityMessage);
            Assert.Equal("Blocking Game", viewModel.SelectedGameTitle);
            Assert.Equal("100", viewModel.SelectedGameAppIdText);
        }
        finally
        {
            releaseRepository.Set();
        }

        AssertCompletesWithin(
            viewModel.CompatibilityLoadTask,
            TimeSpan.FromSeconds(10),
            "Compatibility load did not finish after releasing the repository.");
        Assert.True(setterThread.Join(TimeSpan.FromSeconds(5)));
        Assert.False(viewModel.IsCompatibilityLoading);
        Assert.False(viewModel.CompatibilityHasError);
        Assert.Equal(CompatibilityCategory.Native, Assert.Single(viewModel.CompatibilityEntries).Category);
    }

    [Fact]
    public void ScanCommand_WhenScanFailsShowsGenericStatusAndLogsExceptionDetails()
    {
        RunOnSta(() =>
        {
            var exception = new InvalidOperationException("секретная техническая причина сканирования");
            var logSink = new CapturedLogSink();
            using var logger = new LoggerConfiguration().WriteTo.Sink(logSink).CreateLogger();
            var viewModel = CreateViewModel(
                new FakeScanner([], exception: exception),
                new FakeGameRepository([]),
                new FakeCompatibilityRepository(),
                logger);

            viewModel.ScanCommand.Execute(null);

            Assert.Equal(
                "Ошибка сканирования или сохранения. Подробности записаны в журнал.",
                viewModel.Status);
            Assert.DoesNotContain(exception.Message, viewModel.Status, StringComparison.Ordinal);
            var errorLog = Assert.Single(logSink.Events, logEvent => logEvent.Level == LogEventLevel.Error);
            Assert.Same(exception, errorLog.Exception);
            Assert.False(viewModel.IsBusy);
        });
    }

    [Fact]
    public void SelectedGame_OutOfOrderResponsesKeepOnlyLatestSelection()
    {
        RunOnSta(() =>
        {
            var firstGame = CreateGame(100, "First Game", isInstalled: true);
            var secondGame = CreateGame(200, "Second Game", isInstalled: true);
            var compatibilityRepository = new FakeCompatibilityRepository(deferResponses: true);
            using var logger = new LoggerConfiguration().CreateLogger();
            var viewModel = CreateViewModel(
                new FakeScanner([]),
                new FakeGameRepository([firstGame, secondGame]),
                compatibilityRepository,
                logger);

            viewModel.SelectedGame = firstGame;
            var firstRequest = compatibilityRepository.WaitForRequestAsync(0).GetAwaiter().GetResult();
            var firstLoad = viewModel.CompatibilityLoadTask;

            viewModel.SelectedGame = secondGame;
            var secondRequest = compatibilityRepository.WaitForRequestAsync(1).GetAwaiter().GetResult();
            var secondLoad = viewModel.CompatibilityLoadTask;

            Assert.True(firstRequest.CancellationToken.IsCancellationRequested);
            Assert.False(secondRequest.CancellationToken.IsCancellationRequested);

            secondRequest.Succeed(CreateEntry(200, CompatibilityCategory.SteamInput));
            secondLoad.GetAwaiter().GetResult();

            var latestEntry = Assert.Single(viewModel.CompatibilityEntries);
            Assert.Equal(CompatibilityCategory.SteamInput, latestEntry.Category);
            Assert.False(viewModel.CompatibilityHasError);
            Assert.False(viewModel.IsCompatibilityLoading);

            firstRequest.Succeed(CreateEntry(100, CompatibilityCategory.Native));
            firstLoad.GetAwaiter().GetResult();

            var stillLatestEntry = Assert.Single(viewModel.CompatibilityEntries);
            Assert.Equal(CompatibilityCategory.SteamInput, stillLatestEntry.Category);
            Assert.False(viewModel.CompatibilityHasError);
            Assert.False(viewModel.IsCompatibilityEmpty);
            Assert.False(viewModel.IsCompatibilityLoading);
            Assert.Equal([100, 200], compatibilityRepository.RequestedAppIds);
        });
    }

    [Fact]
    public void SelectedGame_LateErrorFromSupersededLoadIsIgnoredAndLoggedAsWarning()
    {
        RunOnSta(() =>
        {
            var firstGame = CreateGame(100, "First Game", isInstalled: true);
            var secondGame = CreateGame(200, "Second Game", isInstalled: true);
            var compatibilityRepository = new FakeCompatibilityRepository(deferResponses: true);
            var logSink = new CapturedLogSink();
            using var logger = new LoggerConfiguration().WriteTo.Sink(logSink).CreateLogger();
            var viewModel = CreateViewModel(
                new FakeScanner([]),
                new FakeGameRepository([firstGame, secondGame]),
                compatibilityRepository,
                logger);

            viewModel.SelectedGame = firstGame;
            var firstRequest = compatibilityRepository.WaitForRequestAsync(0).GetAwaiter().GetResult();
            var firstLoad = viewModel.CompatibilityLoadTask;

            viewModel.SelectedGame = secondGame;
            var secondRequest = compatibilityRepository.WaitForRequestAsync(1).GetAwaiter().GetResult();
            var secondLoad = viewModel.CompatibilityLoadTask;

            secondRequest.Succeed(CreateEntry(200, CompatibilityCategory.SteamInput));
            secondLoad.GetAwaiter().GetResult();
            var messageBeforeLateError = viewModel.CompatibilityMessage;

            var lateException = new InvalidOperationException("late failure from first game");
            firstRequest.Fail(lateException);
            var thrown = Record.Exception(() => firstLoad.GetAwaiter().GetResult());

            Assert.Null(thrown);
            var stillLatestEntry = Assert.Single(viewModel.CompatibilityEntries);
            Assert.Equal(CompatibilityCategory.SteamInput, stillLatestEntry.Category);
            Assert.False(viewModel.CompatibilityHasError);
            Assert.False(viewModel.IsCompatibilityEmpty);
            Assert.False(viewModel.IsCompatibilityLoading);
            Assert.Equal(messageBeforeLateError, viewModel.CompatibilityMessage);
            var warningLog = Assert.Single(logSink.Events, logEvent => logEvent.Level == LogEventLevel.Warning);
            Assert.Same(lateException, warningLog.Exception);
        });
    }

    [Fact]
    public void SelectedGame_ClearingSelectionCancelsLoadAndIgnoresLateResponse()
    {
        RunOnSta(() =>
        {
            var game = CreateGame(100, "Selected Game", isInstalled: true);
            var compatibilityRepository = new FakeCompatibilityRepository(deferResponses: true);
            using var logger = new LoggerConfiguration().CreateLogger();
            var viewModel = CreateViewModel(
                new FakeScanner([]),
                new FakeGameRepository([game]),
                compatibilityRepository,
                logger);

            viewModel.SelectedGame = game;
            var request = compatibilityRepository.WaitForRequestAsync(0).GetAwaiter().GetResult();
            var firstLoad = viewModel.CompatibilityLoadTask;

            viewModel.SelectedGame = null;

            Assert.True(request.CancellationToken.IsCancellationRequested);
            Assert.Null(viewModel.SelectedGame);
            Assert.Equal("Игра не выбрана", viewModel.SelectedGameTitle);
            Assert.Equal("—", viewModel.SelectedGameAppIdText);
            Assert.Empty(viewModel.CompatibilityEntries);
            Assert.False(viewModel.IsCompatibilityLoading);
            Assert.False(viewModel.CompatibilityHasError);
            Assert.False(viewModel.IsCompatibilityEmpty);
            Assert.Equal(InitialCompatibilityPrompt, viewModel.CompatibilityMessage);
            Assert.True(viewModel.CompatibilityLoadTask.IsCompleted);

            request.Succeed(CreateEntry(100, CompatibilityCategory.Native));
            firstLoad.GetAwaiter().GetResult();

            Assert.Empty(viewModel.CompatibilityEntries);
            Assert.False(viewModel.IsCompatibilityLoading);
            Assert.False(viewModel.CompatibilityHasError);
            Assert.False(viewModel.IsCompatibilityEmpty);
            Assert.Equal(InitialCompatibilityPrompt, viewModel.CompatibilityMessage);
        });
    }

    [Fact]
    public void Rescan_KeepsSelectedGameAndRefreshesCompatibilityForNewGameInstance()
    {
        RunOnSta(() =>
        {
            var gameRepository = new FakeGameRepository(
            [
                CreateGame(100, "Alpha Game", isInstalled: true),
                CreateGame(200, "Beta Game", isInstalled: true)
            ]);
            var scanner = new FakeScanner(
                [
                    CreateGame(100, "Alpha Game Renamed", isInstalled: true),
                    CreateGame(200, "Beta Game", isInstalled: true)
                ],
                [@"C:\Games"]);
            var compatibilityRepository = new FakeCompatibilityRepository(new Dictionary<int, IReadOnlyList<CompatibilityEntry>>
            {
                [100] = [CreateEntry(100, CompatibilityCategory.Native)],
                [200] = [CreateEntry(200, CompatibilityCategory.SteamInput)]
            });
            using var logger = new LoggerConfiguration().CreateLogger();
            var viewModel = CreateViewModel(scanner, gameRepository, compatibilityRepository, logger);

            viewModel.LoadAsync().GetAwaiter().GetResult();
            var originalSelected = Assert.Single(viewModel.Games, game => game.SteamAppId == 100);
            viewModel.SelectedGame = originalSelected;
            viewModel.CompatibilityLoadTask.GetAwaiter().GetResult();

            // Simulate WPF writing SelectedItem = null while Collection.Clear resets the bound DataGrid.
            viewModel.Games.CollectionChanged += (_, args) =>
            {
                if (args.Action == NotifyCollectionChangedAction.Reset)
                {
                    viewModel.SelectedGame = null;
                }
            };

            viewModel.ScanCommand.Execute(null);
            viewModel.CompatibilityLoadTask.GetAwaiter().GetResult();

            Assert.NotNull(viewModel.SelectedGame);
            Assert.Equal(100, viewModel.SelectedGame.SteamAppId);
            Assert.Equal("Alpha Game Renamed", viewModel.SelectedGame.Name);
            Assert.Equal("Alpha Game Renamed", viewModel.SelectedGameTitle);
            Assert.Equal("100", viewModel.SelectedGameAppIdText);
            var currentSelected = Assert.Single(viewModel.Games, game => game.SteamAppId == 100);
            Assert.Same(currentSelected, viewModel.SelectedGame);
            Assert.NotSame(originalSelected, viewModel.SelectedGame);
            var compatibilityEntry = Assert.Single(viewModel.CompatibilityEntries);
            Assert.Equal(CompatibilityCategory.Native, compatibilityEntry.Category);
            Assert.Equal([100, 100], compatibilityRepository.RequestedAppIds);
        });
    }

    [Fact]
    public void Rescan_ResetsSelectionWhenSelectedGameIsNoLongerInstalled()
    {
        RunOnSta(() =>
        {
            var gameRepository = new FakeGameRepository(
            [
                CreateGame(100, "Removed Game", isInstalled: true),
                CreateGame(200, "Remaining Game", isInstalled: true)
            ]);
            var scanner = new FakeScanner(
                [CreateGame(200, "Remaining Game", isInstalled: true)],
                [@"C:\Games"]);
            var compatibilityRepository = new FakeCompatibilityRepository(new Dictionary<int, IReadOnlyList<CompatibilityEntry>>
            {
                [100] = [CreateEntry(100, CompatibilityCategory.Native)],
                [200] = [CreateEntry(200, CompatibilityCategory.SteamInput)]
            });
            using var logger = new LoggerConfiguration().CreateLogger();
            var viewModel = CreateViewModel(scanner, gameRepository, compatibilityRepository, logger);

            viewModel.LoadAsync().GetAwaiter().GetResult();
            var selected = Assert.Single(viewModel.Games, game => game.SteamAppId == 100);
            viewModel.SelectedGame = selected;
            viewModel.CompatibilityLoadTask.GetAwaiter().GetResult();
            Assert.Single(viewModel.CompatibilityEntries);

            viewModel.Games.CollectionChanged += (_, args) =>
            {
                if (args.Action == NotifyCollectionChangedAction.Reset)
                {
                    viewModel.SelectedGame = null;
                }
            };

            viewModel.ScanCommand.Execute(null);
            viewModel.CompatibilityLoadTask.GetAwaiter().GetResult();

            Assert.Null(viewModel.SelectedGame);
            Assert.Equal("Игра не выбрана", viewModel.SelectedGameTitle);
            Assert.Equal("—", viewModel.SelectedGameAppIdText);
            Assert.Equal(200, Assert.Single(viewModel.Games).SteamAppId);
            Assert.Empty(viewModel.CompatibilityEntries);
            Assert.False(viewModel.IsCompatibilityLoading);
            Assert.False(viewModel.CompatibilityHasError);
            Assert.False(viewModel.IsCompatibilityEmpty);
            Assert.Equal(InitialCompatibilityPrompt, viewModel.CompatibilityMessage);
        });
    }

    [Fact]
    public void ImportCatalog_ImportsLocalJsonAndRefreshesSelectedGameCompatibility()
    {
        RunOnSta(() =>
        {
            var tempFile = CreateTemporaryFile();
            try
            {
                var game = CreateGame(100, "Import Game", isInstalled: true);
                var compatibilityRepository = new FakeCompatibilityRepository();
                var importer = new FakeCatalogImporter
                {
                    Handler = _ =>
                    {
                        compatibilityRepository.SetEntries(
                            100,
                            [CreateEntry(100, CompatibilityCategory.Native)]);
                        return Task.FromResult(new CompatibilityImportResult(true, "2.0.0", 1, []));
                    }
                };
                var picker = new FakeFilePicker(tempFile);
                using var logger = new LoggerConfiguration().CreateLogger();
                var viewModel = CreateViewModel(
                    new FakeScanner([]),
                    new FakeGameRepository([game]),
                    compatibilityRepository,
                    logger,
                    importer,
                    picker);
                viewModel.SelectedGame = game;
                viewModel.CompatibilityLoadTask.GetAwaiter().GetResult();
                Assert.True(viewModel.IsCompatibilityEmpty);

                viewModel.ImportCatalogCommand.Execute(null);
                viewModel.ImportTask.GetAwaiter().GetResult();

                Assert.Equal(1, picker.CallCount);
                Assert.Equal("{\"schema_version\":1}", Assert.Single(importer.ImportedJson));
                Assert.Contains("Импорт завершён", viewModel.ImportStatus);
                Assert.Contains("2.0.0", viewModel.ImportStatus);
                Assert.Contains("записей: 1", viewModel.ImportStatus);
                Assert.Contains("выбранной игре обновлены", viewModel.ImportStatus);
                var entry = Assert.Single(viewModel.CompatibilityEntries);
                Assert.Equal(CompatibilityCategory.Native, entry.Category);
                Assert.False(viewModel.IsCompatibilityEmpty);
                Assert.False(viewModel.CompatibilityHasError);
                Assert.False(viewModel.IsImporting);
                Assert.True(viewModel.ImportCatalogCommand.CanExecute(null));
                Assert.True(viewModel.ScanCommand.CanExecute(null));
            }
            finally
            {
                File.Delete(tempFile);
            }
        });
    }

    [Fact]
    public void ImportCatalog_SuccessAfterSearchClearsStaleLocalVerifiedResultAndResetsSearchState()
    {
        RunOnSta(() =>
        {
            var tempFile = CreateTemporaryFile();
            try
            {
                var game = CreateGame(100, "Import Search Game", isInstalled: true);
                var compatibilityRepository = new FakeCompatibilityRepository(new Dictionary<int, IReadOnlyList<CompatibilityEntry>>
                {
                    [100] = [CreateEntry(100, CompatibilityCategory.NativeMod)]
                });
                var search = new FakeModSearchService(new ModSearchResponse(
                    [
                        new ModSearchResult
                        {
                            StableId = "catalog:game-100-mod",
                            SourceId = ModSearchSourceIds.LocalCatalog,
                            Title = "Verified Local Mod",
                            SourceUrl = "https://example.test/local-mod",
                            TrustStatus = CompatibilityTrustStatus.Verified
                        }
                    ],
                    [
                        new ModSearchSourceState(
                            ModSearchSourceIds.LocalCatalog,
                            "Локальный каталог",
                            ModSearchSourceStatus.Succeeded,
                            1)
                    ]));
                var importer = new FakeCatalogImporter
                {
                    Handler = _ =>
                    {
                        compatibilityRepository.SetEntries(100, []);
                        return Task.FromResult(new CompatibilityImportResult(true, "2.0.0", 0, []));
                    }
                };
                using var logger = new LoggerConfiguration().CreateLogger();
                var viewModel = CreateViewModel(
                    new FakeScanner([]),
                    new FakeGameRepository([game]),
                    compatibilityRepository,
                    logger,
                    importer,
                    new FakeFilePicker(tempFile),
                    search);
                viewModel.SelectedGame = game;
                viewModel.CompatibilityLoadTask.GetAwaiter().GetResult();

                viewModel.SearchCommand.Execute(null);
                viewModel.SearchTask.GetAwaiter().GetResult();

                var found = Assert.Single(viewModel.SearchResults);
                Assert.Equal(CompatibilityTrustStatus.Verified, found.TrustStatus);
                Assert.Single(viewModel.SearchSources);
                Assert.False(viewModel.IsSearchEmpty);
                Assert.Equal(1, search.CallCount);

                viewModel.ImportCatalogCommand.Execute(null);
                viewModel.ImportTask.GetAwaiter().GetResult();

                Assert.Empty(viewModel.SearchResults);
                Assert.Empty(viewModel.SearchSources);
                Assert.False(viewModel.IsSearching);
                Assert.False(viewModel.SearchHasError);
                Assert.False(viewModel.IsSearchPartial);
                Assert.False(viewModel.IsSearchEmpty);
                Assert.True(viewModel.SearchTask.IsCompleted);
                Assert.Equal(
                    "Нажмите «Найти модификации», чтобы искать решения для выбранной игры.",
                    viewModel.SearchStatus);
                Assert.Contains("Импорт завершён", viewModel.ImportStatus);
                Assert.Contains("записей: 0", viewModel.ImportStatus);
                Assert.Empty(viewModel.CompatibilityEntries);
                Assert.True(viewModel.IsCompatibilityEmpty);
                Assert.Equal(1, search.CallCount);
            }
            finally
            {
                File.Delete(tempFile);
            }
        });
    }

    [Fact]
    public void ImportCatalog_ValidationFailureShowsClearResultAndKeepsCurrentPanel()
    {
        RunOnSta(() =>
        {
            var tempFile = CreateTemporaryFile();
            try
            {
                var game = CreateGame(100, "Import Game", isInstalled: true);
                var compatibilityRepository = new FakeCompatibilityRepository(new Dictionary<int, IReadOnlyList<CompatibilityEntry>>
                {
                    [100] = [CreateEntry(100, CompatibilityCategory.Native)]
                });
                var importer = new FakeCatalogImporter
                {
                    Handler = _ => Task.FromResult(new CompatibilityImportResult(
                        false,
                        null,
                        0,
                        [new CompatibilityValidationIssue("$.schema_version", "Неподдерживаемая версия схемы")]))
                };
                using var logger = new LoggerConfiguration().CreateLogger();
                var viewModel = CreateViewModel(
                    new FakeScanner([]),
                    new FakeGameRepository([game]),
                    compatibilityRepository,
                    logger,
                    importer,
                    new FakeFilePicker(tempFile));
                viewModel.SelectedGame = game;
                viewModel.CompatibilityLoadTask.GetAwaiter().GetResult();
                var messageBeforeImport = viewModel.CompatibilityMessage;

                viewModel.ImportCatalogCommand.Execute(null);
                viewModel.ImportTask.GetAwaiter().GetResult();

                Assert.Contains("Импорт не выполнен", viewModel.ImportStatus);
                Assert.Contains("$.schema_version", viewModel.ImportStatus);
                Assert.Contains("Неподдерживаемая версия схемы", viewModel.ImportStatus);
                var entry = Assert.Single(viewModel.CompatibilityEntries);
                Assert.Equal(CompatibilityCategory.Native, entry.Category);
                Assert.Equal(messageBeforeImport, viewModel.CompatibilityMessage);
                Assert.False(viewModel.CompatibilityHasError);
                Assert.False(viewModel.IsImporting);
            }
            finally
            {
                File.Delete(tempFile);
            }
        });
    }

    [Fact]
    public void ImportCatalog_WhenFilePickerIsCancelledDoesNotImport()
    {
        RunOnSta(() =>
        {
            var importer = new FakeCatalogImporter();
            using var logger = new LoggerConfiguration().CreateLogger();
            var viewModel = CreateViewModel(
                new FakeScanner([]),
                new FakeGameRepository([]),
                new FakeCompatibilityRepository(),
                logger,
                importer,
                new FakeFilePicker(null));

            viewModel.ImportCatalogCommand.Execute(null);
            viewModel.ImportTask.GetAwaiter().GetResult();

            Assert.Empty(importer.ImportedJson);
            Assert.Contains("файл не выбран", viewModel.ImportStatus, StringComparison.OrdinalIgnoreCase);
            Assert.False(viewModel.IsImporting);
        });
    }

    [Fact]
    public void ImportCatalog_ExceptionShowsGenericStatusAndLogsDetails()
    {
        RunOnSta(() =>
        {
            var tempFile = CreateTemporaryFile();
            try
            {
                var exception = new InvalidOperationException("секретная ошибка SQLite при импорте");
                var importer = new FakeCatalogImporter
                {
                    Handler = _ => Task.FromException<CompatibilityImportResult>(exception)
                };
                var logSink = new CapturedLogSink();
                using var logger = new LoggerConfiguration().WriteTo.Sink(logSink).CreateLogger();
                var viewModel = CreateViewModel(
                    new FakeScanner([]),
                    new FakeGameRepository([]),
                    new FakeCompatibilityRepository(),
                    logger,
                    importer,
                    new FakeFilePicker(tempFile));

                viewModel.ImportCatalogCommand.Execute(null);
                viewModel.ImportTask.GetAwaiter().GetResult();

                Assert.Equal(
                    "Не удалось импортировать каталог. Подробности записаны в журнал.",
                    viewModel.ImportStatus);
                Assert.DoesNotContain(exception.Message, viewModel.ImportStatus, StringComparison.Ordinal);
                var errorLog = Assert.Single(logSink.Events, logEvent => logEvent.Level == LogEventLevel.Error);
                Assert.Same(exception, errorLog.Exception);
                Assert.Contains(tempFile, errorLog.RenderMessage());
                Assert.False(viewModel.IsImporting);
            }
            finally
            {
                File.Delete(tempFile);
            }
        });
    }

    [Fact]
    public void ImportCatalog_RejectsOversizedFileBeforeReadingContentAndDoesNotCallImporter()
    {
        RunOnSta(() =>
        {
            var tempFile = Path.Combine(
                Path.GetTempPath(),
                $"dualsensehub-ui-test-{Guid.NewGuid():N}.json");
            try
            {
                using (var stream = File.Create(tempFile))
                {
                    stream.SetLength(CompatibilityCatalogContract.MaxImportDocumentBytes + 1);
                }

                var importer = new FakeCatalogImporter();
                var logSink = new CapturedLogSink();
                using var logger = new LoggerConfiguration().WriteTo.Sink(logSink).CreateLogger();
                var viewModel = CreateViewModel(
                    new FakeScanner([]),
                    new FakeGameRepository([]),
                    new FakeCompatibilityRepository(),
                    logger,
                    importer,
                    new FakeFilePicker(tempFile));

                viewModel.ImportCatalogCommand.Execute(null);
                viewModel.ImportTask.GetAwaiter().GetResult();

                Assert.Empty(importer.ImportedJson);
                Assert.Contains("Импорт не выполнен", viewModel.ImportStatus);
                Assert.Contains("$ —", viewModel.ImportStatus);
                Assert.Contains("16 МиБ", viewModel.ImportStatus);
                Assert.Contains(
                    CompatibilityCatalogContract.MaxImportDocumentBytes.ToString(),
                    viewModel.ImportStatus,
                    StringComparison.Ordinal);
                Assert.True(viewModel.ImportCatalogCommand.CanExecute(null));
                Assert.Contains(
                    logSink.Events,
                    logEvent => logEvent.Level == LogEventLevel.Warning
                        && logEvent.RenderMessage().Contains(tempFile, StringComparison.Ordinal));
            }
            finally
            {
                File.Delete(tempFile);
            }
        });
    }

    [Fact]
    public void ImportCatalog_OperationalFailureWithLockedDatabaseShowsGenericStatusAndLogsTechnicalReason()
    {
        RunOnSta(() =>
        {
            var tempFile = CreateTemporaryFile();
            try
            {
                var game = CreateGame(100, "Locked Database Game", isInstalled: true);
                var compatibilityRepository = new FakeCompatibilityRepository(new Dictionary<int, IReadOnlyList<CompatibilityEntry>>
                {
                    [100] = [CreateEntry(100, CompatibilityCategory.Native)]
                });
                const string technicalDetails =
                    "Microsoft.Data.Sqlite.SqliteException (0x80004005): SQLite Error 5: 'database is locked'.";
                var importer = new FakeCatalogImporter
                {
                    Handler = _ => Task.FromResult(new CompatibilityImportResult(
                        false,
                        null,
                        0,
                        [new CompatibilityValidationIssue("$", "Не удалось сохранить каталог.", technicalDetails)]))
                };
                var logSink = new CapturedLogSink();
                using var logger = new LoggerConfiguration().WriteTo.Sink(logSink).CreateLogger();
                var viewModel = CreateViewModel(
                    new FakeScanner([]),
                    new FakeGameRepository([game]),
                    compatibilityRepository,
                    logger,
                    importer,
                    new FakeFilePicker(tempFile));
                viewModel.SelectedGame = game;
                viewModel.CompatibilityLoadTask.GetAwaiter().GetResult();
                var messageBeforeImport = viewModel.CompatibilityMessage;

                viewModel.ImportCatalogCommand.Execute(null);
                viewModel.ImportTask.GetAwaiter().GetResult();

                Assert.Equal(
                    "Не удалось импортировать каталог. Подробности записаны в журнал.",
                    viewModel.ImportStatus);
                Assert.DoesNotContain("SQLite", viewModel.ImportStatus, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("Error 5", viewModel.ImportStatus, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("locked", viewModel.ImportStatus, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("Не удалось сохранить каталог", viewModel.ImportStatus, StringComparison.Ordinal);
                Assert.Equal(messageBeforeImport, viewModel.CompatibilityMessage);
                var entry = Assert.Single(viewModel.CompatibilityEntries);
                Assert.Equal(CompatibilityCategory.Native, entry.Category);
                Assert.False(viewModel.CompatibilityHasError);
                Assert.Equal([100], compatibilityRepository.RequestedAppIds);
                Assert.False(viewModel.IsImporting);

                var errorLog = Assert.Single(logSink.Events, logEvent => logEvent.Level == LogEventLevel.Error);
                var renderedLog = errorLog.RenderMessage();
                Assert.Contains(tempFile, renderedLog);
                Assert.Contains("SQLite Error 5", renderedLog);
                Assert.Contains("database is locked", renderedLog);
                Assert.Contains("Не удалось сохранить каталог", renderedLog);
            }
            finally
            {
                File.Delete(tempFile);
            }
        });
    }

    [Fact]
    public void ImportCatalog_ReloadFailureAfterSuccessfulImportReportsPartialFailure()
    {
        RunOnSta(() =>
        {
            var tempFile = CreateTemporaryFile();
            try
            {
                var game = CreateGame(100, "Reload Failure Game", isInstalled: true);
                var compatibilityRepository = new FakeCompatibilityRepository();
                var logSink = new CapturedLogSink();
                using var capturingLogger = new LoggerConfiguration().WriteTo.Sink(logSink).CreateLogger();
                var importer = new FakeCatalogImporter
                {
                    Handler = _ => Task.FromResult(new CompatibilityImportResult(true, "2.0.0", 1, []))
                };
                var viewModel = CreateViewModel(
                    new FakeScanner([]),
                    new FakeGameRepository([game]),
                    compatibilityRepository,
                    capturingLogger,
                    importer,
                    new FakeFilePicker(tempFile));
                viewModel.SelectedGame = game;
                viewModel.CompatibilityLoadTask.GetAwaiter().GetResult();
                Assert.True(viewModel.IsCompatibilityEmpty);

                var reloadException = new IOException("секретная ошибка перезагрузки панели");
                compatibilityRepository.SetFailure(reloadException);

                viewModel.ImportCatalogCommand.Execute(null);
                viewModel.ImportTask.GetAwaiter().GetResult();

                Assert.Contains("Импорт завершён", viewModel.ImportStatus);
                Assert.Contains("2.0.0", viewModel.ImportStatus);
                Assert.Contains("записей: 1", viewModel.ImportStatus);
                Assert.Contains("Не удалось обновить сведения о выбранной игре", viewModel.ImportStatus);
                Assert.DoesNotContain("Сведения о выбранной игре обновлены.", viewModel.ImportStatus);
                Assert.DoesNotContain(reloadException.Message, viewModel.ImportStatus, StringComparison.Ordinal);
                Assert.True(viewModel.CompatibilityHasError);
                Assert.False(viewModel.IsCompatibilityLoading);
                Assert.Empty(viewModel.CompatibilityEntries);
                Assert.Contains("Не удалось загрузить сведения о совместимости", viewModel.CompatibilityMessage);
                Assert.DoesNotContain(reloadException.Message, viewModel.CompatibilityMessage, StringComparison.Ordinal);
                Assert.Equal([100, 100], compatibilityRepository.RequestedAppIds);
                Assert.False(viewModel.IsImporting);

                var errorLog = Assert.Single(logSink.Events, logEvent => logEvent.Level == LogEventLevel.Error);
                Assert.Same(reloadException, errorLog.Exception);
                Assert.Contains("Reload Failure Game", errorLog.RenderMessage());
                Assert.Contains("100", errorLog.RenderMessage());
                Assert.Contains(logSink.Events, logEvent =>
                    logEvent.Level == LogEventLevel.Information
                    && logEvent.RenderMessage().Contains("2.0.0", StringComparison.Ordinal));
            }
            finally
            {
                File.Delete(tempFile);
            }
        });
    }

    [Fact]
    public void ImportCatalog_DisablesCommandsAndReportsProgressWhileRunning()
    {
        RunOnSta(() =>
        {
            var tempFile = CreateTemporaryFile();
            try
            {
                var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var completion = new TaskCompletionSource<CompatibilityImportResult>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                var importer = new FakeCatalogImporter
                {
                    Handler = _ =>
                    {
                        started.TrySetResult();
                        return completion.Task;
                    }
                };
                using var logger = new LoggerConfiguration().CreateLogger();
                var viewModel = CreateViewModel(
                    new FakeScanner([]),
                    new FakeGameRepository([]),
                    new FakeCompatibilityRepository(),
                    logger,
                    importer,
                    new FakeFilePicker(tempFile));

                viewModel.ImportCatalogCommand.Execute(null);
                started.Task.GetAwaiter().GetResult();

                Assert.True(viewModel.IsImporting);
                Assert.Contains("Импорт локального каталога", viewModel.ImportStatus);
                Assert.False(viewModel.ImportCatalogCommand.CanExecute(null));
                Assert.False(viewModel.ScanCommand.CanExecute(null));

                completion.SetResult(new CompatibilityImportResult(true, "2.0.0", 0, []));
                viewModel.ImportTask.GetAwaiter().GetResult();

                Assert.False(viewModel.IsImporting);
                Assert.True(viewModel.ImportCatalogCommand.CanExecute(null));
                Assert.True(viewModel.ScanCommand.CanExecute(null));
                Assert.Contains("Импорт завершён", viewModel.ImportStatus);
                Assert.Contains("Выберите игру", viewModel.ImportStatus);
            }
            finally
            {
                File.Delete(tempFile);
            }
        });
    }

    private static MainWindowViewModel CreateViewModel(
        IGameScanner scanner,
        IGameRepository repository,
        ICompatibilityRepository compatibilityRepository,
        ILogger logger,
        ICompatibilityCatalogImporter? importer = null,
        ICompatibilityFilePicker? filePicker = null,
        IModSearchService? modSearchService = null,
        IExternalLinkLauncher? linkLauncher = null)
    {
        return new MainWindowViewModel(
            scanner,
            repository,
            compatibilityRepository,
            importer ?? new FakeCatalogImporter(),
            filePicker ?? new FakeFilePicker(null),
            modSearchService ?? new UnusedModSearchService(),
            linkLauncher ?? new UnusedExternalLinkLauncher(),
            logger);
    }

    private static string CreateTemporaryFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"dualsensehub-ui-test-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, "{\"schema_version\":1}");
        return path;
    }

    private static CompatibilityEntry CreateEntry(
        int appId,
        CompatibilityCategory category,
        CompatibilitySupportStatus supportStatus = CompatibilitySupportStatus.FullySupported,
        CompatibilityTrustStatus trustStatus = CompatibilityTrustStatus.Verified,
        string? limitations = "Ограничение.",
        IReadOnlyList<CompatibilityFeature>? features = null,
        IReadOnlyList<SourceEvidence>? sources = null,
        IReadOnlyList<Mod>? mods = null) => new()
    {
        SteamAppId = appId,
        GameName = $"Game {appId}",
        Category = category,
        SupportStatus = supportStatus,
        TrustStatus = trustStatus,
        Limitations = limitations,
        Features = features?.ToList() ?? [],
        Sources = sources?.ToList() ??
        [
            new SourceEvidence
            {
                Source = "Официальный источник",
                Url = "https://example.test/source"
            }
        ],
        Mods = mods?.ToList() ?? []
    };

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

    private static void AssertCompletesWithin(Task task, TimeSpan timeout, string message)
    {
        var completed = Task.WhenAny(task, Task.Delay(timeout)).GetAwaiter().GetResult();
        Assert.True(ReferenceEquals(completed, task), message);
    }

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

    private sealed class FakeScanner(
        IReadOnlyList<Game> games,
        IReadOnlyList<string>? fullyScannedLibraryPaths = null,
        Exception? exception = null) : IGameScanner
    {
        public Task<GameScanResult> ScanAsync(CancellationToken cancellationToken = default)
        {
            if (exception is not null)
            {
                return Task.FromException<GameScanResult>(exception);
            }

            return Task.FromResult(new GameScanResult(
                games,
                [],
                DateTimeOffset.UtcNow,
                fullyScannedLibraryPaths ?? [@"C:\Steam"]));
        }
    }

    private sealed class FakeGameRepository : IGameRepository
    {
        private readonly object _gate = new();
        private readonly List<Game> _games;

        public FakeGameRepository(IEnumerable<Game> games)
        {
            _games = games.ToList();
        }

        public IReadOnlyList<Game> StoredGames => _games;

        public Task<IReadOnlyList<Game>> GetAllAsync(CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                return Task.FromResult<IReadOnlyList<Game>>(_games.Select(CloneGame).ToArray());
            }
        }

        public Task UpsertAsync(IEnumerable<Game> games, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                foreach (var game in games)
                {
                    ApplyScannedGame(game);
                }
            }

            return Task.CompletedTask;
        }

        public Task ApplyScanResultAsync(GameScanResult scanResult, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                foreach (var game in scanResult.Games)
                {
                    ApplyScannedGame(game);
                }

                var fullyScanned = scanResult.FullyScannedLibraryPaths ?? [];
                foreach (var existing in _games.Where(game => game.IsInstalled))
                {
                    if (!scanResult.Games.Any(scanned => scanned.SteamAppId == existing.SteamAppId)
                        && fullyScanned.Any(library => existing.InstallPath.StartsWith(library, StringComparison.OrdinalIgnoreCase)))
                    {
                        existing.IsInstalled = false;
                    }
                }
            }

            return Task.CompletedTask;
        }

        private static Game CloneGame(Game game) => new()
        {
            Id = game.Id,
            SteamAppId = game.SteamAppId,
            Name = game.Name,
            InstallPath = game.InstallPath,
            InstalledVersion = game.InstalledVersion,
            DiscoverySource = game.DiscoverySource,
            LastScannedAt = game.LastScannedAt,
            IsInstalled = game.IsInstalled
        };

        private void ApplyScannedGame(Game game)
        {
            var existing = _games.FirstOrDefault(candidate => candidate.SteamAppId == game.SteamAppId);
            if (existing is null)
            {
                _games.Add(game);
            }
            else
            {
                existing.Name = game.Name;
                existing.InstallPath = game.InstallPath;
                existing.InstalledVersion = game.InstalledVersion;
                existing.DiscoverySource = game.DiscoverySource;
                existing.LastScannedAt = game.LastScannedAt;
                existing.IsInstalled = game.IsInstalled;
            }
        }
    }

    private sealed class FakeCompatibilityRepository : ICompatibilityRepository
    {
        private readonly object _gate = new();
        private readonly Dictionary<int, IReadOnlyList<CompatibilityEntry>> _entries;
        private Exception? _immediateException;
        private readonly bool _deferResponses;
        private readonly ManualResetEventSlim? _blockingGate;
        private readonly List<int> _requestedAppIds = [];
        private readonly List<DeferredCompatibilityRequest> _requests = [];
        private readonly TaskCompletionSource _blockingRequestStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource _requestAdded = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public FakeCompatibilityRepository(
            IReadOnlyDictionary<int, IReadOnlyList<CompatibilityEntry>>? entries = null,
            Exception? exception = null,
            bool deferResponses = false,
            ManualResetEventSlim? blockingGate = null)
        {
            _entries = entries is null
                ? new Dictionary<int, IReadOnlyList<CompatibilityEntry>>()
                : entries.ToDictionary(pair => pair.Key, pair => pair.Value);
            _immediateException = exception;
            _deferResponses = deferResponses;
            _blockingGate = blockingGate;
        }

        public Task BlockingRequestStarted => _blockingRequestStarted.Task;
        public int? BlockingRequestThreadId { get; private set; }

        public IReadOnlyList<int> RequestedAppIds
        {
            get
            {
                lock (_gate)
                {
                    return _requestedAppIds.ToArray();
                }
            }
        }

        public void SetFailure(Exception? exception)
        {
            Volatile.Write(ref _immediateException, exception);
        }

        public void SetEntries(int steamAppId, IReadOnlyList<CompatibilityEntry> entries)
        {
            lock (_gate)
            {
                _entries[steamAppId] = entries;
            }
        }

        public Task<IReadOnlyList<CompatibilityEntry>> GetEntriesBySteamAppIdAsync(
            int steamAppId,
            CancellationToken cancellationToken = default)
        {
            if (_blockingGate is not null)
            {
                BlockingRequestThreadId = Environment.CurrentManagedThreadId;
                lock (_gate)
                {
                    _requestedAppIds.Add(steamAppId);
                }

                _blockingRequestStarted.TrySetResult();
                _blockingGate.Wait();
                cancellationToken.ThrowIfCancellationRequested();
                lock (_gate)
                {
                    return Task.FromResult<IReadOnlyList<CompatibilityEntry>>(
                        _entries.TryGetValue(steamAppId, out var blockedEntries)
                            ? blockedEntries
                            : Array.Empty<CompatibilityEntry>());
                }
            }

            if (_deferResponses)
            {
                DeferredCompatibilityRequest request;
                TaskCompletionSource signal;
                lock (_gate)
                {
                    _requestedAppIds.Add(steamAppId);
                    request = new DeferredCompatibilityRequest(
                        steamAppId,
                        cancellationToken,
                        Environment.CurrentManagedThreadId);
                    _requests.Add(request);
                    signal = _requestAdded;
                    _requestAdded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                }

                signal.TrySetResult();
                return request.Completion.Task;
            }

            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                _requestedAppIds.Add(steamAppId);
                var failure = Volatile.Read(ref _immediateException);
                if (failure is not null)
                {
                    return Task.FromException<IReadOnlyList<CompatibilityEntry>>(failure);
                }

                return Task.FromResult<IReadOnlyList<CompatibilityEntry>>(
                    _entries.TryGetValue(steamAppId, out var entries)
                        ? entries
                        : Array.Empty<CompatibilityEntry>());
            }
        }

        public Task<IReadOnlyList<CompatibilityEntry>> GetAllAsync(
            CancellationToken cancellationToken = default)
        {
            var failure = Volatile.Read(ref _immediateException);
            if (failure is not null)
            {
                return Task.FromException<IReadOnlyList<CompatibilityEntry>>(failure);
            }

            lock (_gate)
            {
                return Task.FromResult<IReadOnlyList<CompatibilityEntry>>(
                    _entries.Values.SelectMany(entries => entries).ToArray());
            }
        }

        public Task<CompatibilityCatalogState?> GetCatalogStateAsync(
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult<CompatibilityCatalogState?>(null);
        }

        public async Task<DeferredCompatibilityRequest> WaitForRequestAsync(int index)
        {
            while (true)
            {
                Task waitTask;
                lock (_gate)
                {
                    if (_requests.Count > index)
                    {
                        return _requests[index];
                    }

                    waitTask = _requestAdded.Task;
                }

                await waitTask;
            }
        }
    }

    private sealed class DeferredCompatibilityRequest(
        int steamAppId,
        CancellationToken cancellationToken,
        int threadId)
    {
        public int SteamAppId { get; } = steamAppId;
        public CancellationToken CancellationToken { get; } = cancellationToken;
        public int ThreadId { get; } = threadId;
        public TaskCompletionSource<IReadOnlyList<CompatibilityEntry>> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Succeed(params CompatibilityEntry[] entries)
        {
            Completion.TrySetResult(entries);
        }

        public void Fail(Exception exception)
        {
            Completion.TrySetException(exception);
        }
    }

    private sealed class FakeCatalogImporter : ICompatibilityCatalogImporter
    {
        private readonly object _gate = new();
        private readonly List<string> _importedJson = [];

        public Func<string, Task<CompatibilityImportResult>> Handler { get; set; } =
            _ => Task.FromResult(new CompatibilityImportResult(true, "1.0.0", 0, []));

        public IReadOnlyList<string> ImportedJson
        {
            get
            {
                lock (_gate)
                {
                    return _importedJson.ToArray();
                }
            }
        }

        public Task<CompatibilityImportResult> ImportAsync(
            string json,
            CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                _importedJson.Add(json);
            }

            cancellationToken.ThrowIfCancellationRequested();
            return Handler(json);
        }

        public Task<CompatibilityImportResult> RollbackToPreviousVersionAsync(
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }
    }

    private sealed class FakeModSearchService(ModSearchResponse response) : IModSearchService
    {
        public int CallCount { get; private set; }

        public Task<ModSearchResponse> SearchAsync(
            ModSearchRequest request,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult(response);
        }
    }

    private sealed class UnusedModSearchService : IModSearchService
    {
        public Task<ModSearchResponse> SearchAsync(
            ModSearchRequest request,
            CancellationToken cancellationToken = default)
        {
            throw new InvalidOperationException("Mod search is not expected in this test.");
        }
    }

    private sealed class UnusedExternalLinkLauncher : IExternalLinkLauncher
    {
        public bool TryOpen(string url)
        {
            throw new InvalidOperationException("Opening links is not expected in this test.");
        }
    }

    private sealed class FakeFilePicker(string? path, Exception? exception = null) : ICompatibilityFilePicker
    {
        public int CallCount { get; private set; }

        public string? PickJsonFile()
        {
            CallCount++;
            if (exception is not null)
            {
                throw exception;
            }

            return path;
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
