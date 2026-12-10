using System;
using System.IO;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using RadioTray.Persistence;

namespace RadioTray.Persistence.Tests
{
    [TestClass]
    public sealed class DatabaseMigrationTests
    {
        [TestMethod]
        public void InitializeCreatesSchemaAndSetsVersion()
        {
            using (var database = new TemporaryDatabase())
            {
                database.Instance.Initialize();

                using (var connection = database.Instance.OpenConnection())
                using (var command = connection.CreateCommand())
                {
                    command.CommandText = "PRAGMA user_version;";
                    Assert.AreEqual(2L, Convert.ToInt64(command.ExecuteScalar()));

                    command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%';";
                    Assert.AreEqual(16L, Convert.ToInt64(command.ExecuteScalar()));

                    command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name IN ('sites', 'site_stations', 'stream_genres', 'profile_stream_favorites');";
                    Assert.AreEqual(4L, Convert.ToInt64(command.ExecuteScalar()));
                }
            }
        }

        [TestMethod]
        public void InitializeIsIdempotentAndDoesNotDeleteExistingData()
        {
            using (var database = new TemporaryDatabase())
            {
                database.Instance.Initialize();
                var profileId = Guid.NewGuid().ToString("D");

                using (var connection = database.Instance.OpenConnection())
                using (var command = connection.CreateCommand())
                {
                    command.CommandText = "INSERT INTO listener_profiles(id, name, created_at_utc) VALUES ($id, $name, $created);";
                    command.Parameters.AddWithValue("$id", profileId);
                    command.Parameters.AddWithValue("$name", "Основной");
                    command.Parameters.AddWithValue("$created", DateTime.UtcNow.ToString("O"));
                    command.ExecuteNonQuery();
                }

                database.Instance.Initialize();

                using (var connection = database.Instance.OpenConnection())
                using (var command = connection.CreateCommand())
                {
                    command.CommandText = "SELECT name FROM listener_profiles WHERE id = $id;";
                    command.Parameters.AddWithValue("$id", profileId);
                    Assert.AreEqual("Основной", command.ExecuteScalar());
                }
            }
        }

        [TestMethod]
        public void ForeignKeysRejectOrphanStreamsAndCascadeStationDeletion()
        {
            using (var database = new TemporaryDatabase())
            {
                database.Instance.Initialize();
                var stationId = Guid.NewGuid().ToString("D");
                var profileId = Guid.NewGuid().ToString("D");
                var streamId = Guid.NewGuid().ToString("D");

                using (var connection = database.Instance.OpenConnection())
                {
                    Assert.ThrowsExactly<SqliteException>(() =>
                    {
                        using (var command = connection.CreateCommand())
                        {
                            command.CommandText = "INSERT INTO streams(id, station_id, url) VALUES ($id, $station, $url);";
                            command.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("D"));
                            command.Parameters.AddWithValue("$station", stationId);
                            command.Parameters.AddWithValue("$url", "https://example.test/orphan");
                            command.ExecuteNonQuery();
                        }
                    });

                    InsertProfile(connection, profileId);
                    InsertStation(connection, stationId, "Test Radio");
                    InsertStream(connection, streamId, stationId, "https://example.test/live");

                    using (var command = connection.CreateCommand())
                    {
                        command.CommandText = "INSERT INTO profile_station_preferences(profile_id, station_id, is_favorite, preferred_stream_id) VALUES ($profile, $station, 1, $stream);";
                        command.Parameters.AddWithValue("$profile", profileId);
                        command.Parameters.AddWithValue("$station", stationId);
                        command.Parameters.AddWithValue("$stream", streamId);
                        command.ExecuteNonQuery();
                    }

                    using (var command = connection.CreateCommand())
                    {
                        command.CommandText = "DELETE FROM stations WHERE id = $id;";
                        command.Parameters.AddWithValue("$id", stationId);
                        command.ExecuteNonQuery();
                    }

                    using (var command = connection.CreateCommand())
                    {
                        command.CommandText = "SELECT COUNT(*) FROM streams WHERE station_id = $id;";
                        command.Parameters.AddWithValue("$id", stationId);
                        Assert.AreEqual(0L, Convert.ToInt64(command.ExecuteScalar()));
                    }

                    using (var command = connection.CreateCommand())
                    {
                        command.CommandText = "SELECT COUNT(*) FROM profile_station_preferences WHERE station_id = $id;";
                        command.Parameters.AddWithValue("$id", stationId);
                        Assert.AreEqual(0L, Convert.ToInt64(command.ExecuteScalar()));
                    }
                }
            }
        }

        [TestMethod]
        public void RatingConstraintRejectsValuesOutsideOneToFive()
        {
            using (var database = new TemporaryDatabase())
            {
                database.Instance.Initialize();
                var profileId = Guid.NewGuid().ToString("D");
                var stationId = Guid.NewGuid().ToString("D");

                using (var connection = database.Instance.OpenConnection())
                {
                    InsertProfile(connection, profileId);
                    InsertStation(connection, stationId, "Test Radio");

                    using (var command = connection.CreateCommand())
                    {
                        command.CommandText = "INSERT INTO profile_station_preferences(profile_id, station_id, rating) VALUES ($profile, $station, 6);";
                        command.Parameters.AddWithValue("$profile", profileId);
                        command.Parameters.AddWithValue("$station", stationId);
                        Assert.ThrowsExactly<SqliteException>(() => command.ExecuteNonQuery());
                    }
                }
            }
        }

        [TestMethod]
        public void PreferredStreamMustBelongToTheSameStation()
        {
            using (var database = new TemporaryDatabase())
            {
                database.Instance.Initialize();
                var profileId = Guid.NewGuid().ToString("D");
                var firstStationId = Guid.NewGuid().ToString("D");
                var secondStationId = Guid.NewGuid().ToString("D");
                var streamId = Guid.NewGuid().ToString("D");

                using (var connection = database.Instance.OpenConnection())
                {
                    InsertProfile(connection, profileId);
                    InsertStation(connection, firstStationId, "Station One");
                    InsertStation(connection, secondStationId, "Station Two");
                    InsertStream(connection, streamId, firstStationId, "https://example.test/one");

                    using (var command = connection.CreateCommand())
                    {
                        command.CommandText = "INSERT INTO profile_station_preferences(profile_id, station_id, preferred_stream_id) VALUES ($profile, $station, $stream);";
                        command.Parameters.AddWithValue("$profile", profileId);
                        command.Parameters.AddWithValue("$station", secondStationId);
                        command.Parameters.AddWithValue("$stream", streamId);
                        Assert.ThrowsExactly<SqliteException>(() => command.ExecuteNonQuery());
                    }
                }
            }
        }

        [TestMethod]
        public void RepositoryRoundTripsStationAndProfileFavorite()
        {
            using (var database = new TemporaryDatabase())
            {
                database.Instance.Initialize();
                var repository = new RadioLibraryRepository(database.Instance);
                var profile = new RadioTray.Core.Entities.ListenerProfile { Name = "Основной" };
                var genre = new RadioTray.Core.Entities.Genre { Name = "Deep House" };
                var broadcaster = new RadioTray.Core.Entities.Broadcaster { Name = "Deep Network" };
                var station = new RadioTray.Core.Entities.Station
                {
                    Name = "Deep Radio",
                    BroadcasterId = broadcaster.Id,
                    WebsiteUrl = "https://radio.example.test"
                };

                repository.SaveProfile(profile);
                repository.SaveGenre(genre);
                repository.SaveBroadcaster(broadcaster);

                station.GenreIds.Add(genre.Id);
                station.AlternateNames.Add("Deep FM");
                station.AddStream(new RadioTray.Core.Entities.StreamEndpoint
                {
                    Url = "https://stream.example.test/deep-128",
                    Format = RadioTray.Core.Entities.StreamFormat.DirectAudio,
                    Role = RadioTray.Core.Entities.StreamRole.Primary,
                    BitrateKbps = 128
                });
                station.AddStream(new RadioTray.Core.Entities.StreamEndpoint
                {
                    Url = "https://stream.example.test/deep-320",
                    Format = RadioTray.Core.Entities.StreamFormat.DirectAudio,
                    Role = RadioTray.Core.Entities.StreamRole.Alternate,
                    BitrateKbps = 320
                });
                station.AddSource(new RadioTray.Core.Entities.StationSource
                {
                    PageUrl = "https://radio.example.test",
                    Method = RadioTray.Core.Entities.DiscoveryMethod.HtmlAudioElement
                });

                repository.SaveStation(station);
                repository.SetFavorite(profile.Id, station.Id, true);

                var favorites = repository.GetFavoriteStations(profile.Id);

                Assert.AreEqual(1, favorites.Count);
                Assert.AreEqual("Deep Radio", favorites[0].Name);
                Assert.AreEqual(broadcaster.Id, favorites[0].BroadcasterId);
                Assert.AreEqual(2, favorites[0].Streams.Count);
                Assert.AreEqual(128, favorites[0].Streams[0].BitrateKbps);
                Assert.AreEqual(320, favorites[0].Streams[1].BitrateKbps);
                Assert.IsTrue(favorites[0].GenreIds.Contains(genre.Id));
                Assert.AreEqual("Deep FM", favorites[0].AlternateNames[0]);
                Assert.AreEqual("https://radio.example.test", favorites[0].Sources[0].PageUrl);
            }
        }

        [TestMethod]
        public void RemovingPreferredStreamClearsPreferenceBeforeDelete()
        {
            using (var database = new TemporaryDatabase())
            {
                database.Instance.Initialize();
                var repository = new RadioLibraryRepository(database.Instance);
                var profile = new RadioTray.Core.Entities.ListenerProfile { Name = "Основной" };
                var station = new RadioTray.Core.Entities.Station { Name = "Test Radio" };
                var stream = new RadioTray.Core.Entities.StreamEndpoint
                {
                    Url = "https://stream.example.test/live",
                    Role = RadioTray.Core.Entities.StreamRole.Primary
                };
                station.AddStream(stream);

                repository.SaveProfile(profile);
                repository.SaveStation(station);
                repository.SaveStationPreference(new RadioTray.Core.Entities.ProfileStationPreference
                {
                    ProfileId = profile.Id,
                    StationId = station.Id,
                    IsFavorite = true,
                    PreferredStreamId = stream.Id
                });

                repository.RemoveStream(station.Id, stream.Id);

                using (var connection = database.Instance.OpenConnection())
                using (var command = connection.CreateCommand())
                {
                    command.CommandText = "SELECT preferred_stream_id FROM profile_station_preferences WHERE profile_id = $profile AND station_id = $station;";
                    command.Parameters.AddWithValue("$profile", profile.Id.ToString("D"));
                    command.Parameters.AddWithValue("$station", station.Id.ToString("D"));
                    Assert.IsTrue(command.ExecuteScalar() == DBNull.Value);
                }

                Assert.AreEqual(0, repository.GetFavoriteStations(profile.Id)[0].Streams.Count);
            }
        }

        [TestMethod]
        public void RepositoryListsProfilesGenresStationsAndProfileSpecificFavorites()
        {
            using (var database = new TemporaryDatabase())
            {
                database.Instance.Initialize();
                var repository = new RadioLibraryRepository(database.Instance);
                var firstProfile = new RadioTray.Core.Entities.ListenerProfile { Name = "Слушатель A" };
                var secondProfile = new RadioTray.Core.Entities.ListenerProfile { Name = "Слушатель B" };
                var deepGenre = new RadioTray.Core.Entities.Genre { Name = "Deep House" };
                var rockGenre = new RadioTray.Core.Entities.Genre { Name = "Classic Rock" };
                var deepStation = new RadioTray.Core.Entities.Station { Name = "Deep Station" };
                var rockStation = new RadioTray.Core.Entities.Station { Name = "Rock Station" };

                repository.SaveProfile(firstProfile);
                repository.SaveProfile(secondProfile);
                repository.SaveGenre(deepGenre);
                repository.SaveGenre(rockGenre);

                deepStation.GenreIds.Add(deepGenre.Id);
                deepStation.AddStream(new RadioTray.Core.Entities.StreamEndpoint
                {
                    Url = "https://example.test/deep.mp3",
                    Role = RadioTray.Core.Entities.StreamRole.Primary
                });
                rockStation.GenreIds.Add(rockGenre.Id);
                rockStation.AddStream(new RadioTray.Core.Entities.StreamEndpoint
                {
                    Url = "https://example.test/rock.mp3",
                    Role = RadioTray.Core.Entities.StreamRole.Primary
                });

                repository.SaveStation(deepStation);
                repository.SaveStation(rockStation);

                repository.SetFavorite(firstProfile.Id, deepStation.Id, true);
                repository.SaveStationPreference(new RadioTray.Core.Entities.ProfileStationPreference
                {
                    ProfileId = firstProfile.Id,
                    StationId = rockStation.Id,
                    IsFavorite = true,
                    IsHidden = true,
                    Rating = 4
                });
                repository.SetFavorite(secondProfile.Id, rockStation.Id, true);

                Assert.AreEqual(2, repository.GetProfiles().Count);
                Assert.AreEqual(2, repository.GetGenres().Count);
                Assert.AreEqual(deepGenre.Id, repository.FindGenreByName("deep house")?.Id);
                Assert.AreEqual(2, repository.GetAllStations().Count);
                Assert.AreEqual(1, repository.GetStations(firstProfile.Id, false).Count);
                Assert.AreEqual(2, repository.GetStations(firstProfile.Id, false, true).Count);
                Assert.AreEqual(1, repository.GetStations(firstProfile.Id, true).Count);
                Assert.AreEqual("Deep Station", repository.GetStations(firstProfile.Id, true)[0].Name);
                Assert.AreEqual(1, repository.GetFavoriteStations(secondProfile.Id).Count);
                Assert.AreEqual("Rock Station", repository.GetFavoriteStations(secondProfile.Id)[0].Name);

                var hiddenPreference = repository.GetStationPreference(firstProfile.Id, rockStation.Id);
                Assert.IsNotNull(hiddenPreference);
                Assert.IsTrue(hiddenPreference!.IsHidden);
                Assert.IsTrue(hiddenPreference.IsFavorite);
                Assert.AreEqual(4, hiddenPreference.Rating);
            }
        }

        [TestMethod]
        public void RepositoryPersistsSiteAndIndividualStreamFavorites()
        {
            using (var database = new TemporaryDatabase())
            {
                database.Instance.Initialize();
                var repository = new RadioLibraryRepository(database.Instance);
                var profile = new RadioTray.Core.Entities.ListenerProfile { Name = "Main" };
                var genre = new RadioTray.Core.Entities.Genre { Name = "Deep House" };
                var station = new RadioTray.Core.Entities.Station
                {
                    Name = "Example Radio",
                    WebsiteUrl = "https://radio.example.test/live"
                };
                var first = new RadioTray.Core.Entities.StreamEndpoint
                {
                    Url = "https://stream.example.test/live",
                    DisplayName = "Прямой эфир",
                    SourceName = "Example Live",
                    ContentType = RadioTray.Core.Entities.StreamContentType.Live
                };
                var second = new RadioTray.Core.Entities.StreamEndpoint
                {
                    Url = "https://stream.example.test/archive",
                    DisplayName = "Архив передач",
                    ContentType = RadioTray.Core.Entities.StreamContentType.RecordedProgram
                };
                second.GenreIds.Add(genre.Id);
                station.AddStream(first);
                station.AddStream(second);

                repository.SaveProfile(profile);
                repository.SaveGenre(genre);
                repository.SaveSite(new RadioTray.Core.Entities.Site
                {
                    Name = "radio.example.test",
                    CanonicalUrl = "https://radio.example.test/live"
                });
                repository.SaveStation(station);
                repository.SetStreamFavorite(profile.Id, second.Id, true);

                var sites = repository.GetSites();
                var favorites = repository.GetFavoriteStreams(profile.Id);
                var loadedStation = repository.GetAllStations()[0];

                Assert.AreEqual(1, sites.Count);
                Assert.AreEqual("radio.example.test", sites[0].Name);
                Assert.AreEqual("https://radio.example.test/", sites[0].CanonicalUrl);
                Assert.AreEqual(1, favorites.Count);
                Assert.AreEqual(second.Id, favorites[0].Id);
                Assert.AreEqual("Архив передач", favorites[0].DisplayName);
                Assert.AreEqual(RadioTray.Core.Entities.StreamContentType.RecordedProgram, favorites[0].ContentType);
                Assert.IsTrue(loadedStation.Streams[1].GenreIds.Contains(genre.Id));

                repository.SetStreamFavorite(profile.Id, second.Id, false);
                Assert.AreEqual(0, repository.GetFavoriteStreams(profile.Id).Count);
                Assert.AreEqual(2, repository.GetAllStations()[0].Streams.Count);

                var siteId = sites[0].Id;
                repository.DeleteSite(siteId);
                Assert.AreEqual(0, repository.GetSites().Count);
                // Повторное сохранение станции не должно воскрешать удалённый сайт.
                repository.SaveStation(loadedStation);
                Assert.AreEqual(0, repository.GetSites().Count);
                Assert.AreEqual(1, repository.GetAllStations().Count);
                Assert.AreEqual(2, repository.GetAllStations()[0].Streams.Count);
            }
        }

        private static void InsertProfile(SqliteConnection connection, string id)
        {
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "INSERT INTO listener_profiles(id, name, created_at_utc) VALUES ($id, 'Test', $created);";
                command.Parameters.AddWithValue("$id", id);
                command.Parameters.AddWithValue("$created", DateTime.UtcNow.ToString("O"));
                command.ExecuteNonQuery();
            }
        }

        private static void InsertStation(SqliteConnection connection, string id, string name)
        {
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "INSERT INTO stations(id, name) VALUES ($id, $name);";
                command.Parameters.AddWithValue("$id", id);
                command.Parameters.AddWithValue("$name", name);
                command.ExecuteNonQuery();
            }
        }

        private static void InsertStream(SqliteConnection connection, string id, string stationId, string url)
        {
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "INSERT INTO streams(id, station_id, url) VALUES ($id, $station, $url);";
                command.Parameters.AddWithValue("$id", id);
                command.Parameters.AddWithValue("$station", stationId);
                command.Parameters.AddWithValue("$url", url);
                command.ExecuteNonQuery();
            }
        }

        private sealed class TemporaryDatabase : IDisposable
        {
            private readonly string _directory;

            public TemporaryDatabase()
            {
                _directory = Path.Combine(Path.GetTempPath(), "RadioTray.Tests", Guid.NewGuid().ToString("N"));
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