using System;
using System.Collections.Generic;
using System.Linq;
using RadioTray.Core.Discovery;
using RadioTray.Core.Entities;
using RadioTray.Persistence;

namespace RadioTray.Application
{
    /// <summary>
    /// Прикладные операции библиотеки. UI не создаёт SQL и не преобразует результаты поиска в записи БД самостоятельно.
    /// </summary>
    public sealed class RadioLibraryService
    {
        private readonly RadioLibraryRepository _repository;

        public RadioLibraryService(RadioLibraryRepository repository)
        {
            _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        }

        public IList<ListenerProfile> GetProfiles() => _repository.GetProfiles();
        public IList<Genre> GetGenres() => _repository.GetGenres();
        public IList<Site> GetSites() => _repository.GetSites();
        public IList<Station> GetStationsForSite(Guid siteId) => _repository.GetStationsForSite(siteId);
        public void LinkStationToSite(Guid siteId, Guid stationId, string sourcePageUrl) =>
            _repository.LinkStationToSite(siteId, stationId, sourcePageUrl);
        public void SaveSite(Site site) => _repository.SaveSite(site);
        public void DeleteSite(Guid siteId) => _repository.DeleteSite(siteId);
        public void DeleteStation(Guid stationId) => _repository.DeleteStation(stationId);
        public void SetSiteFavorite(Guid profileId, Guid siteId, bool isFavorite) => _repository.SetSiteFavorite(profileId, siteId, isFavorite);
        public bool IsSiteFavorite(Guid profileId, Guid siteId) => _repository.IsSiteFavorite(profileId, siteId);
        public IList<Site> GetFavoriteSites(Guid profileId) => _repository.GetFavoriteSites(profileId);
        public IList<StreamEndpoint> GetFavoriteStreams(Guid profileId) => _repository.GetFavoriteStreams(profileId);
        public void SetStreamFavorite(Guid profileId, Guid streamId, bool isFavorite) =>
            _repository.SetStreamFavorite(profileId, streamId, isFavorite);
        public IList<Station> GetAllStations() => _repository.GetAllStations();
        public IList<Station> GetStations(Guid profileId, bool favoritesOnly, bool includeHidden = false) => _repository.GetStations(profileId, favoritesOnly, includeHidden);
        public ProfileStationPreference? GetStationPreference(Guid profileId, Guid stationId) => _repository.GetStationPreference(profileId, stationId);
        public IList<Station> GetFavoriteStations(Guid profileId) => _repository.GetFavoriteStations(profileId);

        public ListenerProfile GetOrCreateDefaultProfile()
        {
            var profiles = _repository.GetProfiles();
            var profile = profiles
                .OrderByDescending(item => item.LastUsedAtUtc ?? DateTime.MinValue)
                .FirstOrDefault();

            if (profile == null)
            {
                profile = new ListenerProfile { Name = "Основной" };
            }

            profile.LastUsedAtUtc = DateTime.UtcNow;
            _repository.SaveProfile(profile);
            return profile;
        }

        public ListenerProfile CreateProfile(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("Укажите название профиля.", nameof(name));

            var profile = new ListenerProfile
            {
                Name = name.Trim(),
                LastUsedAtUtc = DateTime.UtcNow
            };
            _repository.SaveProfile(profile);
            return profile;
        }

        public void ActivateProfile(ListenerProfile profile)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            profile.LastUsedAtUtc = DateTime.UtcNow;
            _repository.SaveProfile(profile);
        }

        /// <summary>
        /// Сохраняет выбранный результат поиска. Повторно найденный поток дополняет существующую станцию,
        /// а не создаёт вторую запись библиотеки.
        /// </summary>
        public Station AddDiscoveredCandidate(Guid profileId, StationCandidate candidate, bool addToFavorites)
        {
            if (candidate == null) throw new ArgumentNullException(nameof(candidate));
            if (candidate.Streams.Count == 0)
                throw new ArgumentException("У кандидата нет потоков для сохранения.", nameof(candidate));

            var profileExists = _repository.GetProfiles().Any(profile => profile.Id == profileId);
            if (!profileExists)
                throw new InvalidOperationException("Профиль слушателя не найден.");

            Station? station = null;
            foreach (var stream in candidate.Streams)
            {
                station = _repository.FindStationByStreamUrl(stream.Url);
                if (station != null)
                    break;
            }

            if (station == null)
            {
                station = new Station
                {
                    Name = candidate.Name,
                    Description = candidate.Description,
                    CountryCode = candidate.CountryCode,
                    LanguageCode = candidate.LanguageCode,
                    WebsiteUrl = candidate.WebsiteUrl,
                    LogoUrl = candidate.LogoUrl
                };
            }
            else
            {
                // Новые сведения дополняют карточку, но не стирают уже заполненные поля.
                if (string.IsNullOrWhiteSpace(station.Description)) station.Description = candidate.Description;
                if (string.IsNullOrWhiteSpace(station.WebsiteUrl)) station.WebsiteUrl = candidate.WebsiteUrl;
                if (string.IsNullOrWhiteSpace(station.LogoUrl)) station.LogoUrl = candidate.LogoUrl;
                if (!string.IsNullOrWhiteSpace(candidate.Name) &&
                    !string.Equals(station.Name, candidate.Name, StringComparison.OrdinalIgnoreCase) &&
                    !station.AlternateNames.Contains(candidate.Name))
                    station.AlternateNames.Add(candidate.Name);
            }

            if (station.BroadcasterId == null && !string.IsNullOrWhiteSpace(candidate.SuggestedBroadcasterName))
            {
                var broadcaster = _repository.FindBroadcasterByName(candidate.SuggestedBroadcasterName!);
                if (broadcaster == null)
                {
                    broadcaster = new Broadcaster { Name = candidate.SuggestedBroadcasterName!.Trim() };
                    _repository.SaveBroadcaster(broadcaster);
                }
                station.BroadcasterId = broadcaster.Id;
            }

            foreach (var genreName in candidate.GenreNames.Where(name => !string.IsNullOrWhiteSpace(name)))
            {
                var genre = _repository.FindGenreByName(genreName);
                if (genre == null)
                {
                    genre = new Genre { Name = genreName!.Trim() };
                    _repository.SaveGenre(genre);
                }
                station.GenreIds.Add(genre.Id);
            }

            foreach (var streamCandidate in candidate.Streams)
            {
                var stream = station.Streams.FirstOrDefault(item =>
                    string.Equals(item.Url, streamCandidate.Url, StringComparison.Ordinal));
                var discoveredName = string.IsNullOrWhiteSpace(streamCandidate.Label)
                    ? null
                    : streamCandidate.Label.Trim();

                if (stream == null)
                {
                    stream = new StreamEndpoint
                    {
                        Url = streamCandidate.Url,
                        SourceName = discoveredName,
                        DisplayName = discoveredName ?? string.Empty,
                        Format = streamCandidate.Format,
                        Role = station.Streams.Count == 0 ? StreamRole.Primary : StreamRole.Alternate,
                        LastCheckStatus = streamCandidate.CheckStatus,
                        MimeType = streamCandidate.MimeType,
                        Codec = streamCandidate.Codec,
                        BitrateKbps = streamCandidate.BitrateKbps
                    };
                    station.AddStream(stream);
                }
                else
                {
                    // Повторный поиск дополняет пустые имена, но не перезаписывает пользовательское название.
                    if (string.IsNullOrWhiteSpace(stream.SourceName) && discoveredName != null)
                        stream.SourceName = discoveredName;
                    if (string.IsNullOrWhiteSpace(stream.DisplayName) && discoveredName != null)
                        stream.DisplayName = discoveredName;
                }

                // Жанр относится к конкретному потоку. Не переносим его в GenreIds станции.
                foreach (var genreName in streamCandidate.GenreNames.Where(name => !string.IsNullOrWhiteSpace(name)))
                {
                    var genre = _repository.FindGenreByName(genreName);
                    if (genre == null)
                    {
                        genre = new Genre { Name = genreName.Trim() };
                        _repository.SaveGenre(genre);
                    }
                    stream.GenreIds.Add(genre.Id);
                }
            }

            foreach (var evidence in candidate.Evidence)
            {
                if (string.IsNullOrWhiteSpace(evidence.SourceUrl) ||
                    station.Sources.Any(source => string.Equals(source.PageUrl, evidence.SourceUrl, StringComparison.Ordinal)))
                    continue;

                station.AddSource(new StationSource
                {
                    PageUrl = evidence.SourceUrl!,
                    Method = evidence.Method,
                    DiscoveredAtUtc = DateTime.UtcNow
                });
            }

            if (candidate.Evidence.Count == 0)
            {
                foreach (var streamCandidate in candidate.Streams)
                {
                    if (string.IsNullOrWhiteSpace(streamCandidate.FoundOnPageUrl) ||
                        station.Sources.Any(source => string.Equals(source.PageUrl, streamCandidate.FoundOnPageUrl, StringComparison.Ordinal)))
                        continue;

                    station.AddSource(new StationSource
                    {
                        PageUrl = streamCandidate.FoundOnPageUrl!,
                        Method = streamCandidate.Method,
                        DiscoveredAtUtc = DateTime.UtcNow
                    });
                }
            }

            _repository.SaveStation(station);

            if (addToFavorites)
                _repository.SetFavorite(profileId, station.Id, true);

            return station;
        }

        /// <summary>Сохраняет адрес аудиопотока в библиотеке и добавляет поток в избранное.</summary>
        public Station SaveManualStream(Guid profileId, string streamUrl, string stationName)
        {
            if (!Uri.TryCreate(streamUrl?.Trim(), UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                throw new ArgumentException("Укажите корректный адрес потока HTTP или HTTPS.", nameof(streamUrl));
            if (!_repository.GetProfiles().Any(profile => profile.Id == profileId))
                throw new InvalidOperationException("Профиль слушателя не найден.");
            var url = uri.AbsoluteUri;
            var station = _repository.FindStationByStreamUrl(url);
            if (station == null)
            {
                if (string.IsNullOrWhiteSpace(stationName))
                    throw new ArgumentException("Укажите название станции.", nameof(stationName));
                station = new Station { Name = stationName.Trim(), WebsiteUrl = uri.GetLeftPart(UriPartial.Authority) };
            }
            var stream = station.Streams.FirstOrDefault(item => string.Equals(item.Url, url, StringComparison.OrdinalIgnoreCase));
            if (stream == null)
            {
                stream = new StreamEndpoint
                {
                    Url = url, DisplayName = string.IsNullOrWhiteSpace(stationName) ? station.Name : stationName.Trim(),
                    Role = station.Streams.Count == 0 ? StreamRole.Primary : StreamRole.Alternate,
                    Format = StreamFormat.Unknown
                };
                station.AddStream(stream);
                _repository.SaveStation(station);
            }
            _repository.SetStreamFavorite(profileId, stream.Id, true);
            return station;
        }

        public void AddGenreToStation(Guid stationId, string genreName)
        {
            if (string.IsNullOrWhiteSpace(genreName))
                throw new ArgumentException("Укажите название жанра.", nameof(genreName));

            var station = _repository.GetAllStations().FirstOrDefault(item => item.Id == stationId);
            if (station == null)
                throw new InvalidOperationException("Станция не найдена.");

            var genre = _repository.FindGenreByName(genreName);
            if (genre == null)
            {
                genre = new Genre { Name = genreName.Trim() };
                _repository.SaveGenre(genre);
            }

            station.GenreIds.Add(genre.Id);
            _repository.SaveStation(station);
        }

        public void AddGenreToStream(Guid streamId, string genreName)
        {
            if (string.IsNullOrWhiteSpace(genreName))
                throw new ArgumentException("Укажите название жанра.", nameof(genreName));

            var station = _repository.GetAllStations()
                .FirstOrDefault(item => item.Streams.Any(stream => stream.Id == streamId));
            if (station == null)
                throw new InvalidOperationException("Поток не найден.");

            var stream = station.Streams.First(item => item.Id == streamId);
            var genre = _repository.FindGenreByName(genreName);
            if (genre == null)
            {
                genre = new Genre { Name = genreName.Trim() };
                _repository.SaveGenre(genre);
            }

            stream.GenreIds.Add(genre.Id);
            _repository.SaveStation(station);
        }

        public void SetFavorite(Guid profileId, Guid stationId, bool isFavorite)
        {
            _repository.SetFavorite(profileId, stationId, isFavorite);
        }

        public void SetRating(Guid profileId, Guid stationId, int? rating)
        {
            var preference = _repository.GetStationPreference(profileId, stationId) ??
                new ProfileStationPreference { ProfileId = profileId, StationId = stationId };
            preference.Rating = rating;
            _repository.SaveStationPreference(preference);
        }

        public void SetHidden(Guid profileId, Guid stationId, bool isHidden)
        {
            var preference = _repository.GetStationPreference(profileId, stationId) ??
                new ProfileStationPreference { ProfileId = profileId, StationId = stationId };
            preference.IsHidden = isHidden;
            _repository.SaveStationPreference(preference);
        }
    }
}