using System;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using RadioTray.Application;
using RadioTray.Core.Discovery;
using RadioTray.Core.Entities;
using RadioTray.Persistence;

namespace RadioTray.Application.Tests
{
    [TestClass]
    public sealed class RadioLibraryServiceTests
    {
        [TestMethod]
        public void GetOrCreateDefaultProfileCreatesOneAndReusesIt()
        {
            using (var database = new TemporaryDatabase())
            {
                database.Instance.Initialize();
                var service = new RadioLibraryService(new RadioLibraryRepository(database.Instance));

                var first = service.GetOrCreateDefaultProfile();
                var second = service.GetOrCreateDefaultProfile();

                Assert.AreEqual("Основной", first.Name);
                Assert.AreEqual(first.Id, second.Id);
                Assert.AreEqual(1, service.GetProfiles().Count);
            }
        }

        [TestMethod]
        public void AddDiscoveredCandidateSavesStationStreamsGenresAndFavorite()
        {
            using (var database = new TemporaryDatabase())
            {
                database.Instance.Initialize();
                var repository = new RadioLibraryRepository(database.Instance);
                var service = new RadioLibraryService(repository);
                var profile = service.GetOrCreateDefaultProfile();
                var candidate = CreateCandidate("DeepNova - Best Deep House", "https://cdn.example.test/deep.mp3");
                candidate.SuggestedBroadcasterName = "DeepNova";
                candidate.GenreNames.Add("Deep House");
                candidate.Streams.Add(new StreamCandidate
                {
                    Url = "https://cdn.example.test/deep-320.mp3",
                    Format = StreamFormat.DirectAudio,
                    CheckStatus = StreamCheckStatus.Unknown,
                    Method = DiscoveryMethod.HtmlLink,
                    FoundOnPageUrl = "https://deepnovaradio.com/"
                });

                var saved = service.AddDiscoveredCandidate(profile.Id, candidate, true);
                var favorites = service.GetFavoriteStations(profile.Id);

                Assert.AreEqual(1, favorites.Count);
                Assert.AreEqual(saved.Id, favorites[0].Id);
                Assert.AreEqual(2, saved.Streams.Count);
                Assert.AreEqual(1, saved.GenreIds.Count);
                Assert.IsNotNull(saved.BroadcasterId);
                Assert.AreEqual(1, saved.Sources.Count);
                Assert.AreEqual("Deep House", service.GetGenres()[0].Name);
            }
        }

        [TestMethod]
        public void DiscoveredStreamNameIsSavedAndDoesNotOverwriteExistingDisplayName()
        {
            using (var database = new TemporaryDatabase())
            {
                database.Instance.Initialize();
                var service = new RadioLibraryService(new RadioLibraryRepository(database.Instance));
                var profile = service.GetOrCreateDefaultProfile();
                var candidate = CreateCandidate("Kuzbass FM", "https://cdn.example.test/live.mp3");
                candidate.Streams[0].Label = "Прямой эфир";

                var saved = service.AddDiscoveredCandidate(profile.Id, candidate, false);
                var savedStream = saved.Streams.Single();

                Assert.AreEqual("Прямой эфир", savedStream.SourceName);
                Assert.AreEqual("Прямой эфир", savedStream.DisplayName);

                savedStream.DisplayName = "Моё название";
                new RadioLibraryRepository(database.Instance).SaveStation(saved);

                var rediscovered = CreateCandidate("Kuzbass FM", "https://cdn.example.test/live.mp3");
                rediscovered.Streams[0].Label = "Live stream";
                var updated = service.AddDiscoveredCandidate(profile.Id, rediscovered, false);
                var updatedStream = updated.Streams.Single();

                Assert.AreEqual("Моё название", updatedStream.DisplayName);
                Assert.AreEqual("Прямой эфир", updatedStream.SourceName);
            }
        }

        [TestMethod]
        public void CandidateWithSharedStreamMergesIntoExistingStation()
        {
            using (var database = new TemporaryDatabase())
            {
                database.Instance.Initialize();
                var repository = new RadioLibraryRepository(database.Instance);
                var service = new RadioLibraryService(repository);
                var profile = service.GetOrCreateDefaultProfile();

                var first = CreateCandidate("DeepNova", "https://cdn.example.test/deep.mp3");
                var original = service.AddDiscoveredCandidate(profile.Id, first, false);

                var second = CreateCandidate("DeepNova — High Quality", "https://cdn.example.test/deep.mp3");
                second.Streams.Add(new StreamCandidate
                {
                    Url = "https://cdn.example.test/deep-320.mp3",
                    Format = StreamFormat.DirectAudio,
                    Method = DiscoveryMethod.Playlist
                });
                var merged = service.AddDiscoveredCandidate(profile.Id, second, false);

                Assert.AreEqual(original.Id, merged.Id);
                Assert.AreEqual(1, service.GetAllStations().Count);
                Assert.AreEqual(2, service.GetAllStations()[0].Streams.Count);
                Assert.IsTrue(service.GetAllStations()[0].AlternateNames.Contains("DeepNova — High Quality"));
            }
        }

        [TestMethod]
        public void SaveManualStreamAddsOneStationAndFavoritesTheStreamWithoutDuplicates()
        {
            using (var database = new TemporaryDatabase())
            {
                database.Instance.Initialize();
                var service = new RadioLibraryService(new RadioLibraryRepository(database.Instance));
                var profile = service.GetOrCreateDefaultProfile();
                const string url = "https://manual.example.test/live.mp3";

                var first = service.SaveManualStream(profile.Id, url, "Manual Radio");
                var firstStream = first.Streams.Single();
                var second = service.SaveManualStream(profile.Id, url, "Another label");

                Assert.AreEqual(first.Id, second.Id);
                Assert.AreEqual(1, service.GetAllStations().Count);
                Assert.AreEqual(1, service.GetAllStations().Single().Streams.Count);
                Assert.AreEqual(firstStream.Id, service.GetFavoriteStreams(profile.Id).Single().Id);
            }
        }

        [TestMethod]
        public void DeleteStationRemovesItsStreamsAndFavoritesSafely()
        {
            using (var database = new TemporaryDatabase())
            {
                database.Instance.Initialize();
                var service = new RadioLibraryService(new RadioLibraryRepository(database.Instance));
                var profile = service.GetOrCreateDefaultProfile();
                var station = service.AddDiscoveredCandidate(profile.Id,
                    CreateCandidate("Delete Me FM", "https://delete.example.test/live.mp3"), true);
                service.SetStreamFavorite(profile.Id, station.Streams.Single().Id, true);
                service.DeleteStation(station.Id);

                Assert.AreEqual(0, service.GetAllStations().Count);
                Assert.AreEqual(0, service.GetFavoriteStations(profile.Id).Count);
                Assert.AreEqual(0, service.GetFavoriteStreams(profile.Id).Count);
            }
        }
        [TestMethod]
        public void FavoritesAreIndependentBetweenProfiles()
        {
            using (var database = new TemporaryDatabase())
            {
                database.Instance.Initialize();
                var service = new RadioLibraryService(new RadioLibraryRepository(database.Instance));
                var firstProfile = service.GetOrCreateDefaultProfile();
                var secondProfile = service.CreateProfile("Для брата");
                var station = service.AddDiscoveredCandidate(firstProfile.Id,
                    CreateCandidate("Classic Rock", "https://cdn.example.test/rock.mp3"), true);

                service.SetFavorite(secondProfile.Id, station.Id, false);

                Assert.AreEqual(1, service.GetFavoriteStations(firstProfile.Id).Count);
                Assert.AreEqual(0, service.GetFavoriteStations(secondProfile.Id).Count);
            }
        }

        [TestMethod]
        public void RatingAndHiddenStateAreSavedPerProfile()
        {
            using (var database = new TemporaryDatabase())
            {
                database.Instance.Initialize();
                var service = new RadioLibraryService(new RadioLibraryRepository(database.Instance));
                var profile = service.GetOrCreateDefaultProfile();
                var station = service.AddDiscoveredCandidate(profile.Id,
                    CreateCandidate("Radio One", "https://cdn.example.test/one.mp3"), false);

                service.SetRating(profile.Id, station.Id, 5);
                service.SetHidden(profile.Id, station.Id, true);

                Assert.AreEqual(0, service.GetFavoriteStations(profile.Id).Count);
                var preference = new RadioLibraryRepository(database.Instance).GetStationPreference(profile.Id, station.Id);
                Assert.IsNotNull(preference);
                Assert.AreEqual(5, preference!.Rating);
                Assert.IsTrue(preference.IsHidden);
            }
        }

        [TestMethod]
        public void AddGenreToStationCreatesGenreAndDoesNotDuplicateIt()
        {
            using (var database = new TemporaryDatabase())
            {
                database.Instance.Initialize();
                var service = new RadioLibraryService(new RadioLibraryRepository(database.Instance));
                var profile = service.GetOrCreateDefaultProfile();
                var station = service.AddDiscoveredCandidate(profile.Id,
                    CreateCandidate("Deep Radio", "https://cdn.example.test/deep.mp3"), false);

                service.AddGenreToStation(station.Id, "Deep House");
                service.AddGenreToStation(station.Id, "deep house");

                var saved = service.GetAllStations().Single();
                Assert.AreEqual(1, service.GetGenres().Count);
                Assert.AreEqual(1, saved.GenreIds.Count);
            }
        }

        [TestMethod]
        public void StreamGenresAreSavedIndependentlyAndSiteResultsCanBeReloaded()
        {
            using (var database = new TemporaryDatabase())
            {
                database.Instance.Initialize();
                var service = new RadioLibraryService(new RadioLibraryRepository(database.Instance));
                var profile = service.GetOrCreateDefaultProfile();
                var site = new Site { Name = "Example Radio", CanonicalUrl = "https://example.test/" };
                service.SaveSite(site);

                var candidate = CreateCandidate("Example Radio", "https://cdn.example.test/main.mp3");
                candidate.Streams.Add(new StreamCandidate
                {
                    Url = "https://cdn.example.test/dance.mp3",
                    Format = StreamFormat.DirectAudio,
                    CheckStatus = StreamCheckStatus.Unknown,
                    Method = DiscoveryMethod.HtmlAudioElement,
                    FoundOnPageUrl = "https://example.test/channels"
                });

                var station = service.AddDiscoveredCandidate(profile.Id, candidate, false);
                var firstStreamId = station.Streams[0].Id;
                service.AddGenreToStream(firstStreamId, "Dance");

                var reloaded = service.GetStationsForSite(site.Id).Single();
                Assert.AreEqual(station.Id, reloaded.Id);
                Assert.AreEqual(2, reloaded.Streams.Count);
                Assert.AreEqual(1, reloaded.Streams.Single(stream => stream.Id == firstStreamId).GenreIds.Count);
                Assert.AreEqual(0, reloaded.Streams.Single(stream => stream.Id != firstStreamId).GenreIds.Count);
            }
        }

        [TestMethod]
        public void AddDiscoveredCandidateStoresGenresOnEachStreamNotOnStation()
        {
            using (var database = new TemporaryDatabase())
            {
                database.Instance.Initialize();
                var service = new RadioLibraryService(new RadioLibraryRepository(database.Instance));
                var profile = service.GetOrCreateDefaultProfile();
                var candidate = new StationCandidate { Name = "DI.FM test channel" };
                var first = new StreamCandidate
                {
                    Url = "https://listen.example.test/ambient.pls",
                    Label = "Ambient",
                    Format = StreamFormat.PLS
                };
                first.GenreNames.Add("Ambient");
                var second = new StreamCandidate
                {
                    Url = "https://listen.example.test/trance.pls",
                    Label = "Trance",
                    Format = StreamFormat.PLS
                };
                second.GenreNames.Add("Trance");
                candidate.Streams.Add(first);
                candidate.Streams.Add(second);

                var saved = service.AddDiscoveredCandidate(profile.Id, candidate, false);

                Assert.AreEqual(0, saved.GenreIds.Count, "Жанры каналов не должны становиться жанрами станции.");
                Assert.AreEqual("Ambient", service.GetGenres().Single(g => saved.Streams[0].GenreIds.Contains(g.Id)).Name);
                Assert.AreEqual("Trance", service.GetGenres().Single(g => saved.Streams[1].GenreIds.Contains(g.Id)).Name);

                var reloaded = service.GetAllStations().Single();
                Assert.AreEqual(0, reloaded.GenreIds.Count);
                Assert.AreEqual(1, reloaded.Streams[0].GenreIds.Count);
                Assert.AreEqual(1, reloaded.Streams[1].GenreIds.Count);
            }
        }

        [TestMethod]
        public void CandidateWithoutStreamsCannotBeSaved()
        {
            using (var database = new TemporaryDatabase())
            {
                database.Instance.Initialize();
                var service = new RadioLibraryService(new RadioLibraryRepository(database.Instance));
                var profile = service.GetOrCreateDefaultProfile();
                var candidate = new StationCandidate { Name = "Empty station" };

                Assert.ThrowsExactly<ArgumentException>(() =>
                    service.AddDiscoveredCandidate(profile.Id, candidate, false));
            }
        }

        private static StationCandidate CreateCandidate(string name, string streamUrl)
        {
            var candidate = new StationCandidate { Name = name };
            candidate.Streams.Add(new StreamCandidate
            {
                Url = streamUrl,
                Format = StreamFormat.DirectAudio,
                CheckStatus = StreamCheckStatus.Unknown,
                Method = DiscoveryMethod.HtmlAudioElement,
                FoundOnPageUrl = "https://example.test/"
            });
            candidate.Evidence.Add(new DiscoveryEvidence
            {
                SourceUrl = "https://example.test/",
                Method = DiscoveryMethod.HtmlAudioElement,
                Explanation = "HTML audio source"
            });
            return candidate;
        }

        private sealed class TemporaryDatabase : IDisposable
        {
            private readonly string _directory;

            public TemporaryDatabase()
            {
                _directory = Path.Combine(Path.GetTempPath(), "RadioTray.Application.Tests", Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(_directory);
                Instance = new RadioTrayDatabase(Path.Combine(_directory, "test.db"));
            }

            public RadioTrayDatabase Instance { get; }

            public void Dispose()
            {
                SqliteConnection.ClearAllPools();
                if (Directory.Exists(_directory))
                    Directory.Delete(_directory, true);
            }
        }
    }
}