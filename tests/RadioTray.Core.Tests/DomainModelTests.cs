using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using RadioTray.Core.Discovery;
using RadioTray.Core.Entities;

namespace RadioTray.Core.Tests
{
    [TestClass]
    public sealed class DomainModelTests
    {
        [TestMethod]
        public void OneStationCanHaveSeveralStreamsAndGenres()
        {
            var station = new Station { Name = "Deep Radio" };
            var house = new Genre { Name = "House" };
            var deepHouse = new Genre { Name = "Deep House" };

            station.GenreIds.Add(house.Id);
            station.GenreIds.Add(deepHouse.Id);
            station.AddStream(new StreamEndpoint
            {
                Url = "https://example.test/deep-128.mp3",
                BitrateKbps = 128,
                Role = StreamRole.Primary
            });
            station.AddStream(new StreamEndpoint
            {
                Url = "https://example.test/deep-320.mp3",
                BitrateKbps = 320,
                Role = StreamRole.Alternate
            });

            Assert.AreEqual(2, station.GenreIds.Count);
            Assert.AreEqual(2, station.Streams.Count);
            Assert.AreEqual(128, station.Streams[0].BitrateKbps);
            Assert.AreEqual(320, station.Streams[1].BitrateKbps);
            Assert.AreEqual(station.Id, station.Streams[0].StationId);
            Assert.AreEqual(station.Id, station.Streams[1].StationId);
        }

        [TestMethod]
        public void SameStationCanHaveIndependentPreferencesInDifferentProfiles()
        {
            var station = new Station { Name = "Classic Rock Radio" };
            var firstProfile = new ListenerProfile { Name = "Слушатель 1" };
            var secondProfile = new ListenerProfile { Name = "Слушатель 2" };

            var firstPreference = new ProfileStationPreference
            {
                ProfileId = firstProfile.Id,
                StationId = station.Id,
                IsFavorite = true,
                Rating = 5,
                Notes = "Любимый эфир"
            };
            var secondPreference = new ProfileStationPreference
            {
                ProfileId = secondProfile.Id,
                StationId = station.Id,
                IsFavorite = false,
                Rating = 3,
                Notes = "Иногда слушаю"
            };

            Assert.AreNotEqual(firstPreference.ProfileId, secondPreference.ProfileId);
            Assert.AreEqual(firstPreference.StationId, secondPreference.StationId);
            Assert.IsTrue(firstPreference.IsFavorite);
            Assert.IsFalse(secondPreference.IsFavorite);
            Assert.AreEqual(5, firstPreference.Rating);
            Assert.AreEqual(3, secondPreference.Rating);
        }

        [TestMethod]
        public void GenrePreferencesAreIndependentForEachProfile()
        {
            var genre = new Genre { Name = "Classic Rock" };
            var firstProfile = new ListenerProfile { Name = "Слушатель 1" };
            var secondProfile = new ListenerProfile { Name = "Слушатель 2" };

            var firstPreference = new ProfileGenrePreference
            {
                ProfileId = firstProfile.Id,
                GenreId = genre.Id,
                PreferenceLevel = GenrePreferenceLevel.Preferred
            };
            var secondPreference = new ProfileGenrePreference
            {
                ProfileId = secondProfile.Id,
                GenreId = genre.Id,
                PreferenceLevel = GenrePreferenceLevel.Hidden
            };

            Assert.AreEqual(firstPreference.GenreId, secondPreference.GenreId);
            Assert.AreNotEqual(firstPreference.ProfileId, secondPreference.ProfileId);
            Assert.AreEqual(GenrePreferenceLevel.Preferred, firstPreference.PreferenceLevel);
            Assert.AreEqual(GenrePreferenceLevel.Hidden, secondPreference.PreferenceLevel);
        }

        [TestMethod]
        public void RatingMustBeBetweenOneAndFive()
        {
            var preference = new ProfileStationPreference { Rating = 1 };
            preference.Rating = 5;
            Assert.AreEqual(5, preference.Rating);

            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => preference.Rating = 0);
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => preference.Rating = 6);

            preference.Rating = null;
            Assert.IsNull(preference.Rating);
        }

        [TestMethod]
        public void BroadcasterCanGroupDistinctStations()
        {
            var broadcaster = new Broadcaster { Name = "DeepNova" };
            var deep = new Station { Name = "DeepNova", BroadcasterId = broadcaster.Id };
            var afro = new Station { Name = "AfroNova", BroadcasterId = broadcaster.Id };

            Assert.AreNotEqual(deep.Id, afro.Id);
            Assert.AreEqual(deep.BroadcasterId, afro.BroadcasterId);
        }

        [TestMethod]
        public void DiscoveryCandidatesKeepTheirSourceEvidence()
        {
            var session = new DiscoverySession
            {
                InputUrl = "https://example.test/radio"
            };
            var candidate = new StationCandidate { Name = "Found Radio" };
            candidate.Streams.Add(new StreamCandidate
            {
                Url = "https://stream.example.test/live.mp3",
                FoundOnPageUrl = session.InputUrl,
                Method = DiscoveryMethod.HtmlAudioElement
            });
            session.Candidates.Add(candidate);

            Assert.AreEqual(1, session.Candidates.Count);
            Assert.AreEqual(session.InputUrl, session.Candidates[0].Streams[0].FoundOnPageUrl);
            Assert.AreEqual(DiscoveryMethod.HtmlAudioElement, session.Candidates[0].Streams[0].Method);
        }
    }
}