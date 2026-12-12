using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.Data.Sqlite;
using RadioTray.Core.Entities;

namespace RadioTray.Persistence
{
    /// <summary>
    /// Первые операции чтения и записи локальной библиотеки.
    /// Каждый публичный метод открывает короткое отдельное соединение.
    /// </summary>
    public sealed class RadioLibraryRepository
    {
        private readonly RadioTrayDatabase _database;

        public RadioLibraryRepository(RadioTrayDatabase database)
        {
            _database = database ?? throw new ArgumentNullException(nameof(database));
        }

        public void SaveProfile(ListenerProfile profile)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));

            using (var connection = _database.OpenConnection())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = @"
INSERT INTO listener_profiles(id, name, created_at_utc, last_used_at_utc)
VALUES ($id, $name, $created, $lastUsed)
ON CONFLICT(id) DO UPDATE SET
    name = excluded.name,
    last_used_at_utc = excluded.last_used_at_utc;";
                Add(command, "$id", Id(profile.Id));
                Add(command, "$name", profile.Name);
                Add(command, "$created", Utc(profile.CreatedAtUtc));
                Add(command, "$lastUsed", profile.LastUsedAtUtc.HasValue ? Utc(profile.LastUsedAtUtc.Value) : null);
                command.ExecuteNonQuery();
            }
        }

        public void SaveBroadcaster(Broadcaster broadcaster)
        {
            if (broadcaster == null) throw new ArgumentNullException(nameof(broadcaster));

            using (var connection = _database.OpenConnection())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = @"
INSERT INTO broadcasters(id, name, description, website_url, logo_url)
VALUES ($id, $name, $description, $website, $logo)
ON CONFLICT(id) DO UPDATE SET
    name = excluded.name,
    description = excluded.description,
    website_url = excluded.website_url,
    logo_url = excluded.logo_url;";
                Add(command, "$id", Id(broadcaster.Id));
                Add(command, "$name", broadcaster.Name);
                Add(command, "$description", broadcaster.Description);
                Add(command, "$website", broadcaster.WebsiteUrl);
                Add(command, "$logo", broadcaster.LogoUrl);
                command.ExecuteNonQuery();
            }
        }

        public Broadcaster? FindBroadcasterByName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return null;

            using (var connection = _database.OpenConnection())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT id, name, description, website_url, logo_url FROM broadcasters WHERE name = $name COLLATE NOCASE LIMIT 1;";
                Add(command, "$name", name.Trim());

                using (var reader = command.ExecuteReader())
                {
                    if (!reader.Read())
                        return null;

                    return new Broadcaster
                    {
                        Id = Guid.Parse(reader.GetString(0)),
                        Name = reader.GetString(1),
                        Description = NullableString(reader, 2),
                        WebsiteUrl = NullableString(reader, 3),
                        LogoUrl = NullableString(reader, 4)
                    };
                }
            }
        }

        public void SaveGenre(Genre genre)
        {
            if (genre == null) throw new ArgumentNullException(nameof(genre));

            using (var connection = _database.OpenConnection())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = @"
INSERT INTO genres(id, name, parent_genre_id, is_system_genre)
VALUES ($id, $name, $parent, $system)
ON CONFLICT(id) DO UPDATE SET
    name = excluded.name,
    parent_genre_id = excluded.parent_genre_id,
    is_system_genre = excluded.is_system_genre;";
                Add(command, "$id", Id(genre.Id));
                Add(command, "$name", genre.Name);
                Add(command, "$parent", genre.ParentGenreId.HasValue ? Id(genre.ParentGenreId.Value) : null);
                Add(command, "$system", genre.IsSystemGenre ? 1 : 0);
                command.ExecuteNonQuery();
            }
        }

        /// <summary>
        /// Сохраняет станцию и её потоки, жанры, альтернативные названия и источники одной транзакцией.
        /// Вещатель и жанры должны быть сохранены до станции.
        /// </summary>
        public void SaveStation(Station station)
        {
            if (station == null) throw new ArgumentNullException(nameof(station));

            using (var connection = _database.OpenConnection())
            using (var transaction = connection.BeginTransaction())
            {
                try
                {
                    using (var command = connection.CreateCommand())
                    {
                        command.Transaction = transaction;
                        command.CommandText = @"
INSERT INTO stations(id, broadcaster_id, name, description, country_code, language_code, website_url, logo_url)
VALUES ($id, $broadcaster, $name, $description, $country, $language, $website, $logo)
ON CONFLICT(id) DO UPDATE SET
    broadcaster_id = excluded.broadcaster_id,
    name = excluded.name,
    description = excluded.description,
    country_code = excluded.country_code,
    language_code = excluded.language_code,
    website_url = excluded.website_url,
    logo_url = excluded.logo_url;";
                        Add(command, "$id", Id(station.Id));
                        Add(command, "$broadcaster", station.BroadcasterId.HasValue ? Id(station.BroadcasterId.Value) : null);
                        Add(command, "$name", station.Name);
                        Add(command, "$description", station.Description);
                        Add(command, "$country", station.CountryCode);
                        Add(command, "$language", station.LanguageCode);
                        Add(command, "$website", station.WebsiteUrl);
                        Add(command, "$logo", station.LogoUrl);
                        command.ExecuteNonQuery();
                    }

                    // Состав жанров и альтернативных названий синхронизируется с объектом станции.
                    Execute(connection, transaction, "DELETE FROM station_genres WHERE station_id = $id;", "$id", Id(station.Id));
                    foreach (var genreId in station.GenreIds)
                    {
                        using (var command = connection.CreateCommand())
                        {
                            command.Transaction = transaction;
                            command.CommandText = "INSERT INTO station_genres(station_id, genre_id) VALUES ($station, $genre);";
                            Add(command, "$station", Id(station.Id));
                            Add(command, "$genre", Id(genreId));
                            command.ExecuteNonQuery();
                        }
                    }

                    Execute(connection, transaction, "DELETE FROM station_alternate_names WHERE station_id = $id;", "$id", Id(station.Id));
                    foreach (var name in station.AlternateNames)
                    {
                        using (var command = connection.CreateCommand())
                        {
                            command.Transaction = transaction;
                            command.CommandText = "INSERT INTO station_alternate_names(station_id, name) VALUES ($station, $name);";
                            Add(command, "$station", Id(station.Id));
                            Add(command, "$name", name);
                            command.ExecuteNonQuery();
                        }
                    }

                    foreach (var stream in station.Streams)
                        SaveStream(connection, transaction, stream, station.Id);

                    foreach (var source in station.Sources)
                    {
                        using (var command = connection.CreateCommand())
                        {
                            command.Transaction = transaction;
                            command.CommandText = @"
INSERT INTO station_sources(id, station_id, page_url, discovery_method, discovered_at_utc)
VALUES ($id, $station, $url, $method, $date)
ON CONFLICT(station_id, page_url) DO NOTHING;";
                            Add(command, "$id", Id(source.Id));
                            Add(command, "$station", Id(station.Id));
                            Add(command, "$url", source.PageUrl);
                            Add(command, "$method", (int)source.Method);
                            Add(command, "$date", Utc(source.DiscoveredAtUtc));
                            command.ExecuteNonQuery();
                        }
                    }

                    transaction.Commit();
                }
                catch
                {
                    transaction.Rollback();
                    throw;
                }
            }
        }

        // Совместимость со старым UI: избранным становится предпочтительный или первый поток станции.
        /// <summary>????????? ??????? ???????? ?? ?? ???????.</summary>
        public void SetFavorite(Guid profileId, Guid stationId, bool isFavorite)
        {
            using (var connection = _database.OpenConnection())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = @"
INSERT INTO profile_station_preferences(profile_id, station_id, is_favorite)
VALUES ($profile, $station, $favorite)
ON CONFLICT(profile_id, station_id) DO UPDATE SET is_favorite = excluded.is_favorite;";
                Add(command, "$profile", Id(profileId));
                Add(command, "$station", Id(stationId));
                Add(command, "$favorite", isFavorite ? 1 : 0);
                command.ExecuteNonQuery();
            }
        }

        public void SetStreamFavorite(Guid profileId, Guid streamId, bool isFavorite)
        {
            using (var connection = _database.OpenConnection())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = isFavorite
                    ? "INSERT OR IGNORE INTO profile_stream_favorites(profile_id, stream_id, added_at_utc, sort_order) VALUES ($profile, $stream, $added, COALESCE((SELECT MAX(sort_order) + 1 FROM profile_stream_favorites WHERE profile_id = $profile), 0));"
                    : "DELETE FROM profile_stream_favorites WHERE profile_id = $profile AND stream_id = $stream;";
                Add(command, "$profile", Id(profileId));
                Add(command, "$stream", Id(streamId));
                if (isFavorite) Add(command, "$added", Utc(DateTime.UtcNow));
                command.ExecuteNonQuery();
            }
        }

        public IList<StreamEndpoint> GetFavoriteStreams(Guid profileId)
        {
            var streams = new List<StreamEndpoint>();
            using (var connection = _database.OpenConnection())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = @"SELECT st.id, st.station_id, st.url, st.display_name, st.source_name, st.content_type,
st.format, st.role, st.last_check_status, st.mime_type, st.codec, st.bitrate_kbps, st.sample_rate_hz,
st.channel_count, st.last_checked_utc, st.last_check_message
FROM profile_stream_favorites f JOIN streams st ON st.id = f.stream_id
WHERE f.profile_id = $profile ORDER BY f.sort_order, f.added_at_utc;";
                Add(command, "$profile", Id(profileId));
                using (var reader = command.ExecuteReader())
                    while (reader.Read()) streams.Add(ReadStream(reader));
            }
            return streams;
        }

        public void SaveSite(Site site)
        {
            if (site == null) throw new ArgumentNullException(nameof(site));
            if (string.IsNullOrWhiteSpace(site.Name))
                throw new ArgumentException("Укажите название сайта.", nameof(site));
            var canonicalUrl = CanonicalSiteUrl(site.CanonicalUrl);
            if (canonicalUrl == null)
                throw new ArgumentException("Укажите корректный адрес сайта HTTP или HTTPS.", nameof(site));
            using (var connection = _database.OpenConnection())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = @"INSERT INTO sites(id, name, canonical_url, created_at_utc)
VALUES ($id, $name, $url, $created)
ON CONFLICT(canonical_url) DO UPDATE SET name = excluded.name;";
                Add(command, "$id", SiteId(site.Id));
                Add(command, "$name", site.Name.Trim());
                Add(command, "$url", canonicalUrl);
                Add(command, "$created", Utc(site.CreatedAtUtc));
                command.ExecuteNonQuery();
            }
        }

        public void SetSiteFavorite(Guid profileId, Guid siteId, bool isFavorite)
        {
            using (var connection = _database.OpenConnection())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = isFavorite
                    ? "INSERT OR IGNORE INTO profile_site_favorites(profile_id, site_id, added_at_utc, sort_order) VALUES ($profile, $site, $added, COALESCE((SELECT MAX(sort_order) + 1 FROM profile_site_favorites WHERE profile_id = $profile), 0));"
                    : "DELETE FROM profile_site_favorites WHERE profile_id = $profile AND site_id = $site;";
                Add(command, "$profile", Id(profileId));
                Add(command, "$site", SiteId(siteId));
                if (isFavorite) Add(command, "$added", Utc(DateTime.UtcNow));
                command.ExecuteNonQuery();
            }
        }

        public bool IsSiteFavorite(Guid profileId, Guid siteId)
        {
            using (var connection = _database.OpenConnection())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT EXISTS(SELECT 1 FROM profile_site_favorites WHERE profile_id = $profile AND site_id = $site);";
                Add(command, "$profile", Id(profileId));
                Add(command, "$site", SiteId(siteId));
                return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture) != 0;
            }
        }

        public IList<Site> GetFavoriteSites(Guid profileId)
        {
            var sites = new List<Site>();
            using (var connection = _database.OpenConnection())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = @"SELECT s.id, s.name, s.canonical_url, s.created_at_utc
FROM profile_site_favorites f JOIN sites s ON s.id = f.site_id
WHERE f.profile_id = $profile ORDER BY f.sort_order, f.added_at_utc;";
                Add(command, "$profile", Id(profileId));
                using (var reader = command.ExecuteReader())
                    while (reader.Read()) sites.Add(new Site { Id = Guid.Parse(reader.GetString(0)), Name = reader.GetString(1), CanonicalUrl = reader.GetString(2), CreatedAtUtc = ParseUtc(reader.GetString(3)) });
            }
            return sites;
        }

        public void DeleteSite(Guid siteId)
        {
            using (var connection = _database.OpenConnection())
            using (var transaction = connection.BeginTransaction())
            {
                try
                {
                    // Убираем только принадлежность к сайту; станции, потоки и избранное остаются.
                    using (var command = connection.CreateCommand())
                    {
                        command.Transaction = transaction;
                        command.CommandText = "DELETE FROM site_stations WHERE site_id = $id;";
                        Add(command, "$id", SiteId(siteId));
                        command.ExecuteNonQuery();
                    }
                    using (var command = connection.CreateCommand())
                    {
                        command.Transaction = transaction;
                        command.CommandText = "DELETE FROM sites WHERE id = $id;";
                        Add(command, "$id", SiteId(siteId));
                        command.ExecuteNonQuery();
                    }
                    transaction.Commit();
                }
                catch
                {
                    transaction.Rollback();
                    throw;
                }
            }
        }

        public void DeleteStation(Guid stationId)
        {
            using (var connection = _database.OpenConnection())
            using (var transaction = connection.BeginTransaction())
            {
                try
                {
                    using (var command = connection.CreateCommand())
                    {
                        command.Transaction = transaction;
                        command.CommandText = "UPDATE profile_station_preferences SET preferred_stream_id = NULL WHERE station_id = $station;";
                        Add(command, "$station", Id(stationId));
                        command.ExecuteNonQuery();
                    }
                    using (var command = connection.CreateCommand())
                    {
                        command.Transaction = transaction;
                        command.CommandText = "DELETE FROM stations WHERE id = $station;";
                        Add(command, "$station", Id(stationId));
                        command.ExecuteNonQuery();
                    }
                    transaction.Commit();
                }
                catch
                {
                    transaction.Rollback();
                    throw;
                }
            }
        }
        public IList<Site> GetSites()
        {
            var sites = new List<Site>();
            using (var connection = _database.OpenConnection())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT id, name, canonical_url, created_at_utc FROM sites ORDER BY name COLLATE NOCASE;";
                using (var reader = command.ExecuteReader())
                    while (reader.Read()) sites.Add(new Site { Id = Guid.Parse(reader.GetString(0)), Name = reader.GetString(1), CanonicalUrl = reader.GetString(2), CreatedAtUtc = ParseUtc(reader.GetString(3)) });
            }
            return sites;
        }

        public void LinkStationToSite(Guid siteId, Guid stationId, string sourcePageUrl)
        {
            using (var connection = _database.OpenConnection())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = @"
INSERT INTO site_stations(site_id, station_id, source_page_url)
VALUES ($site, $station, $source)
ON CONFLICT(site_id, station_id) DO UPDATE SET
    source_page_url = COALESCE(excluded.source_page_url, site_stations.source_page_url);";
                Add(command, "$site", SiteId(siteId));
                Add(command, "$station", Id(stationId));
                Add(command, "$source", string.IsNullOrWhiteSpace(sourcePageUrl) ? null : sourcePageUrl);
                command.ExecuteNonQuery();
            }
        }

        public IList<Station> GetStationsForSite(Guid siteId)
        {
            // Старые версии сохраняли URL страницы в station_sources, но не заполняли site_stations.
            // Однократно восстанавливаем связь по точному домену источника, не по официальному сайту станции.
            var site = GetSites().FirstOrDefault(item => item.Id == siteId);
            if (site != null && Uri.TryCreate(site.CanonicalUrl, UriKind.Absolute, out var siteUri))
            {
                var siteHost = siteUri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase)
                    ? siteUri.Host.Substring(4)
                    : siteUri.Host;

                foreach (var station in GetAllStations())
                {
                    var matchingSource = station.Sources.FirstOrDefault(source =>
                    {
                        if (!Uri.TryCreate(source.PageUrl, UriKind.Absolute, out var sourceUri))
                            return false;
                        var sourceHost = sourceUri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase)
                            ? sourceUri.Host.Substring(4)
                            : sourceUri.Host;
                        return string.Equals(siteHost, sourceHost, StringComparison.OrdinalIgnoreCase);
                    });

                    if (matchingSource != null)
                        LinkStationToSite(siteId, station.Id, matchingSource.PageUrl);
                }
            }

            var stations = new List<Station>();
            using (var connection = _database.OpenConnection())
            {
                using (var command = connection.CreateCommand())
                {
                    command.CommandText = @"
SELECT s.id, s.broadcaster_id, s.name, s.description, s.country_code,
       s.language_code, s.website_url, s.logo_url
FROM site_stations ss
JOIN stations s ON s.id = ss.station_id
WHERE ss.site_id = $site
ORDER BY s.name COLLATE NOCASE;";
                    Add(command, "$site", SiteId(siteId));
                    using (var reader = command.ExecuteReader())
                        while (reader.Read())
                            stations.Add(ReadStation(reader));
                }

                foreach (var station in stations)
                    LoadStationDetails(connection, station);
            }

            return stations;
        }

        public void SaveStationPreference(ProfileStationPreference preference)
        {
            if (preference == null) throw new ArgumentNullException(nameof(preference));

            using (var connection = _database.OpenConnection())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = @"
INSERT INTO profile_station_preferences(
    profile_id, station_id, is_favorite, is_hidden, rating, notes, preferred_stream_id)
VALUES ($profile, $station, $favorite, $hidden, $rating, $notes, $stream)
ON CONFLICT(profile_id, station_id) DO UPDATE SET
    is_favorite = excluded.is_favorite,
    is_hidden = excluded.is_hidden,
    rating = excluded.rating,
    notes = excluded.notes,
    preferred_stream_id = excluded.preferred_stream_id;";
                Add(command, "$profile", Id(preference.ProfileId));
                Add(command, "$station", Id(preference.StationId));
                Add(command, "$favorite", preference.IsFavorite ? 1 : 0);
                Add(command, "$hidden", preference.IsHidden ? 1 : 0);
                Add(command, "$rating", preference.Rating);
                Add(command, "$notes", preference.Notes);
                Add(command, "$stream", preference.PreferredStreamId.HasValue ? Id(preference.PreferredStreamId.Value) : null);
                command.ExecuteNonQuery();
            }
        }

        public IList<ListenerProfile> GetProfiles()
        {
            var profiles = new List<ListenerProfile>();
            using (var connection = _database.OpenConnection())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT id, name, created_at_utc, last_used_at_utc FROM listener_profiles ORDER BY name COLLATE NOCASE;";
                using (var reader = command.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        profiles.Add(new ListenerProfile
                        {
                            Id = Guid.Parse(reader.GetString(0)),
                            Name = reader.GetString(1),
                            CreatedAtUtc = ParseUtc(reader.GetString(2)),
                            LastUsedAtUtc = reader.IsDBNull(3) ? (DateTime?)null : ParseUtc(reader.GetString(3))
                        });
                    }
                }
            }

            return profiles;
        }

        public IList<Genre> GetGenres()
        {
            var genres = new List<Genre>();
            using (var connection = _database.OpenConnection())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT id, name, parent_genre_id, is_system_genre FROM genres ORDER BY name COLLATE NOCASE;";
                using (var reader = command.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        genres.Add(new Genre
                        {
                            Id = Guid.Parse(reader.GetString(0)),
                            Name = reader.GetString(1),
                            ParentGenreId = reader.IsDBNull(2) ? (Guid?)null : Guid.Parse(reader.GetString(2)),
                            IsSystemGenre = reader.GetInt32(3) != 0
                        });
                    }
                }
            }

            return genres;
        }

        public Genre? FindGenreByName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return null;

            using (var connection = _database.OpenConnection())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT id, name, parent_genre_id, is_system_genre FROM genres WHERE name = $name COLLATE NOCASE LIMIT 1;";
                Add(command, "$name", name.Trim());

                using (var reader = command.ExecuteReader())
                {
                    if (!reader.Read())
                        return null;

                    return new Genre
                    {
                        Id = Guid.Parse(reader.GetString(0)),
                        Name = reader.GetString(1),
                        ParentGenreId = reader.IsDBNull(2) ? (Guid?)null : Guid.Parse(reader.GetString(2)),
                        IsSystemGenre = reader.GetInt32(3) != 0
                    };
                }
            }
        }

        public Station? FindStationByStreamUrl(string streamUrl)
        {
            if (string.IsNullOrWhiteSpace(streamUrl))
                return null;

            using (var connection = _database.OpenConnection())
            {
                Station? station = null;
                using (var command = connection.CreateCommand())
                {
                    command.CommandText = @"
SELECT s.id, s.broadcaster_id, s.name, s.description, s.country_code,
       s.language_code, s.website_url, s.logo_url
FROM stations AS s
INNER JOIN streams AS st ON st.station_id = s.id
WHERE st.url = $url
LIMIT 1;";
                    Add(command, "$url", streamUrl.Trim());
                    using (var reader = command.ExecuteReader())
                    {
                        if (reader.Read())
                            station = ReadStation(reader);
                    }
                }

                if (station != null)
                    LoadStationDetails(connection, station);

                return station;
            }
        }

        public IList<Station> GetAllStations()
        {
            return GetStationsInternal(null, false, true);
        }

        public IList<Station> GetStations(Guid profileId, bool favoritesOnly, bool includeHidden = false)
        {
            return GetStationsInternal(profileId, favoritesOnly, includeHidden);
        }

        public ProfileStationPreference? GetStationPreference(Guid profileId, Guid stationId)
        {
            using (var connection = _database.OpenConnection())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = @"
SELECT is_favorite, is_hidden, rating, notes, preferred_stream_id
FROM profile_station_preferences
WHERE profile_id = $profile AND station_id = $station;";
                Add(command, "$profile", Id(profileId));
                Add(command, "$station", Id(stationId));

                using (var reader = command.ExecuteReader())
                {
                    if (!reader.Read())
                        return null;

                    return new ProfileStationPreference
                    {
                        ProfileId = profileId,
                        StationId = stationId,
                        IsFavorite = reader.GetInt32(0) != 0,
                        IsHidden = reader.GetInt32(1) != 0,
                        Rating = reader.IsDBNull(2) ? (int?)null : reader.GetInt32(2),
                        Notes = NullableString(reader, 3),
                        PreferredStreamId = reader.IsDBNull(4) ? (Guid?)null : Guid.Parse(reader.GetString(4))
                    };
                }
            }
        }

        private IList<Station> GetStationsInternal(Guid? profileId, bool favoritesOnly, bool includeHidden)
        {
            var stations = new List<Station>();

            using (var connection = _database.OpenConnection())
            {
                using (var command = connection.CreateCommand())
                {
                    command.CommandText = @"
SELECT s.id, s.broadcaster_id, s.name, s.description, s.country_code,
       s.language_code, s.website_url, s.logo_url
FROM stations AS s
LEFT JOIN profile_station_preferences AS p
    ON p.station_id = s.id AND p.profile_id = $profile
WHERE ($includeHidden = 1 OR p.is_hidden IS NULL OR p.is_hidden = 0)
  AND ($favoritesOnly = 0 OR p.is_favorite = 1 )
ORDER BY s.name COLLATE NOCASE;";
                    Add(command, "$profile", profileId.HasValue ? Id(profileId.Value) : null);
                    Add(command, "$favoritesOnly", favoritesOnly ? 1 : 0);
                    Add(command, "$includeHidden", includeHidden ? 1 : 0);

                    using (var reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                            stations.Add(ReadStation(reader));
                    }
                }

                foreach (var station in stations)
                    LoadStationDetails(connection, station);
            }

            return stations;
        }

        public IList<Station> GetFavoriteStations(Guid profileId)
        {
            return GetStations(profileId, true);
        }

        /// <summary>Удаляет поток и предварительно снимает его как предпочтительный во всех профилях.</summary>
        public void RemoveStream(Guid stationId, Guid streamId)
        {
            using (var connection = _database.OpenConnection())
            using (var transaction = connection.BeginTransaction())
            {
                try
                {
                    using (var command = connection.CreateCommand())
                    {
                        command.Transaction = transaction;
                        command.CommandText = @"
UPDATE profile_station_preferences
SET preferred_stream_id = NULL
WHERE station_id = $station AND preferred_stream_id = $stream;";
                        Add(command, "$station", Id(stationId));
                        Add(command, "$stream", Id(streamId));
                        command.ExecuteNonQuery();
                    }

                    using (var command = connection.CreateCommand())
                    {
                        command.Transaction = transaction;
                        command.CommandText = "DELETE FROM streams WHERE id = $stream AND station_id = $station;";
                        Add(command, "$station", Id(stationId));
                        Add(command, "$stream", Id(streamId));
                        command.ExecuteNonQuery();
                    }

                    transaction.Commit();
                }
                catch
                {
                    transaction.Rollback();
                    throw;
                }
            }
        }

        private static void SaveStream(SqliteConnection connection, SqliteTransaction transaction, StreamEndpoint stream, Guid stationId)
        {
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = @"
INSERT INTO streams(
    id, station_id, url, display_name, source_name, content_type, format, role, last_check_status, mime_type, codec,
    bitrate_kbps, sample_rate_hz, channel_count, last_checked_utc, last_check_message)
VALUES (
    $id, $station, $url, $displayName, $sourceName, $contentType, $format, $role, $status, $mime, $codec,
    $bitrate, $sampleRate, $channels, $checked, $message)
ON CONFLICT(id) DO UPDATE SET
    station_id = excluded.station_id,
    url = excluded.url,
    display_name = excluded.display_name,
    source_name = excluded.source_name,
    content_type = excluded.content_type,
    format = excluded.format,
    role = excluded.role,
    last_check_status = excluded.last_check_status,
    mime_type = excluded.mime_type,
    codec = excluded.codec,
    bitrate_kbps = excluded.bitrate_kbps,
    sample_rate_hz = excluded.sample_rate_hz,
    channel_count = excluded.channel_count,
    last_checked_utc = excluded.last_checked_utc,
    last_check_message = excluded.last_check_message;";
                Add(command, "$id", Id(stream.Id));
                Add(command, "$station", Id(stationId));
                Add(command, "$url", stream.Url);
                Add(command, "$displayName", string.IsNullOrWhiteSpace(stream.DisplayName) ? null : stream.DisplayName);
                Add(command, "$sourceName", stream.SourceName);
                Add(command, "$contentType", (int)stream.ContentType);
                Add(command, "$format", (int)stream.Format);
                Add(command, "$role", (int)stream.Role);
                Add(command, "$status", (int)stream.LastCheckStatus);
                Add(command, "$mime", stream.MimeType);
                Add(command, "$codec", stream.Codec);
                Add(command, "$bitrate", stream.BitrateKbps);
                Add(command, "$sampleRate", stream.SampleRateHz);
                Add(command, "$channels", stream.ChannelCount);
                Add(command, "$checked", stream.LastCheckedUtc.HasValue ? Utc(stream.LastCheckedUtc.Value) : null);
                Add(command, "$message", stream.LastCheckMessage);
                command.ExecuteNonQuery();
            }

            Execute(connection, transaction, "DELETE FROM stream_genres WHERE stream_id = $id;", "$id", Id(stream.Id));
            foreach (var genreId in stream.GenreIds)
            {
                using (var command = connection.CreateCommand())
                {
                    command.Transaction = transaction;
                    command.CommandText = "INSERT INTO stream_genres(stream_id, genre_id) VALUES ($stream, $genre);";
                    Add(command, "$stream", Id(stream.Id));
                    Add(command, "$genre", Id(genreId));
                    command.ExecuteNonQuery();
                }
            }
        }

        private static StreamEndpoint ReadStream(SqliteDataReader reader)
        {
            return new StreamEndpoint
            {
                Id = Guid.Parse(reader.GetString(0)), StationId = Guid.Parse(reader.GetString(1)), Url = reader.GetString(2),
                DisplayName = NullableString(reader, 3) ?? string.Empty, SourceName = NullableString(reader, 4),
                ContentType = (StreamContentType)reader.GetInt32(5), Format = (StreamFormat)reader.GetInt32(6),
                Role = (StreamRole)reader.GetInt32(7), LastCheckStatus = (StreamCheckStatus)reader.GetInt32(8),
                MimeType = NullableString(reader, 9), Codec = NullableString(reader, 10),
                BitrateKbps = reader.IsDBNull(11) ? (int?)null : reader.GetInt32(11),
                SampleRateHz = reader.IsDBNull(12) ? (int?)null : reader.GetInt32(12),
                ChannelCount = reader.IsDBNull(13) ? (int?)null : reader.GetInt32(13),
                LastCheckedUtc = reader.IsDBNull(14) ? (DateTime?)null : ParseUtc(reader.GetString(14)),
                LastCheckMessage = NullableString(reader, 15)
            };
        }

        private static Station ReadStation(SqliteDataReader reader)
        {
            return new Station
            {
                Id = Guid.Parse(reader.GetString(0)),
                BroadcasterId = reader.IsDBNull(1) ? (Guid?)null : Guid.Parse(reader.GetString(1)),
                Name = reader.GetString(2),
                Description = NullableString(reader, 3),
                CountryCode = NullableString(reader, 4),
                LanguageCode = NullableString(reader, 5),
                WebsiteUrl = NullableString(reader, 6),
                LogoUrl = NullableString(reader, 7)
            };
        }

        private static void LoadStationDetails(SqliteConnection connection, Station station)
        {
            using (var command = connection.CreateCommand())
            {
                command.CommandText = @"
SELECT id, station_id, url, display_name, source_name, content_type, format, role, last_check_status, mime_type, codec,
       bitrate_kbps, sample_rate_hz, channel_count, last_checked_utc, last_check_message
FROM streams WHERE station_id = $station ORDER BY role, bitrate_kbps;";
                Add(command, "$station", Id(station.Id));

                using (var reader = command.ExecuteReader())
                {
                    while (reader.Read())
                        station.AddStream(ReadStream(reader));
                }
            }

            foreach (var stream in station.Streams)
            {
                using (var command = connection.CreateCommand())
                {
                    command.CommandText = "SELECT genre_id FROM stream_genres WHERE stream_id = $stream;";
                    Add(command, "$stream", Id(stream.Id));
                    using (var reader = command.ExecuteReader())
                        while (reader.Read()) stream.GenreIds.Add(Guid.Parse(reader.GetString(0)));
                }
            }

            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT genre_id FROM station_genres WHERE station_id = $station;";
                Add(command, "$station", Id(station.Id));
                using (var reader = command.ExecuteReader())
                    while (reader.Read()) station.GenreIds.Add(Guid.Parse(reader.GetString(0)));
            }

            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT name FROM station_alternate_names WHERE station_id = $station ORDER BY name;";
                Add(command, "$station", Id(station.Id));
                using (var reader = command.ExecuteReader())
                    while (reader.Read()) station.AlternateNames.Add(reader.GetString(0));
            }

            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT id, page_url, discovery_method, discovered_at_utc FROM station_sources WHERE station_id = $station ORDER BY discovered_at_utc;";
                Add(command, "$station", Id(station.Id));
                using (var reader = command.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        station.AddSource(new StationSource
                        {
                            Id = Guid.Parse(reader.GetString(0)),
                            PageUrl = reader.GetString(1),
                            Method = (DiscoveryMethod)reader.GetInt32(2),
                            DiscoveredAtUtc = ParseUtc(reader.GetString(3))
                        });
                    }
                }
            }
        }

        private static string? CanonicalSiteUrl(string? value)
        {
            var candidate = value == null ? string.Empty : value.Trim();
            if (candidate.Length == 0 || !Uri.TryCreate(candidate, UriKind.Absolute, out var uri) || uri == null)
                return null;
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                return null;
            return uri.GetLeftPart(UriPartial.Authority).TrimEnd('/') + "/";
        }

        private static void Execute(SqliteConnection connection, SqliteTransaction transaction, string sql, string parameter, object value)
        {
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = sql;
                Add(command, parameter, value);
                command.ExecuteNonQuery();
            }
        }

        private static void Add(SqliteCommand command, string name, object? value)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        private static string Id(Guid id) => id.ToString("D");
        // В таблице sites исторически используется GUID без дефисов.
        private static string SiteId(Guid id) => id.ToString("N");
        private static string Utc(DateTime value) => value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        private static DateTime ParseUtc(string value) => DateTime.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        private static string? NullableString(SqliteDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
    }
}