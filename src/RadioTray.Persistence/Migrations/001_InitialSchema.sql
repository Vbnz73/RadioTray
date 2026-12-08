-- RadioTray schema version 1.
-- All timestamps are stored as UTC ISO-8601 strings.
-- Foreign keys are enabled on every connection by RadioTrayDatabase.

CREATE TABLE listener_profiles (
    id TEXT NOT NULL PRIMARY KEY,
    name TEXT NOT NULL COLLATE NOCASE,
    created_at_utc TEXT NOT NULL,
    last_used_at_utc TEXT NULL,
    CHECK (length(trim(name)) > 0)
);

CREATE TABLE broadcasters (
    id TEXT NOT NULL PRIMARY KEY,
    name TEXT NOT NULL COLLATE NOCASE,
    description TEXT NULL,
    website_url TEXT NULL,
    logo_url TEXT NULL,
    CHECK (length(trim(name)) > 0)
);

CREATE TABLE genres (
    id TEXT NOT NULL PRIMARY KEY,
    name TEXT NOT NULL COLLATE NOCASE UNIQUE,
    parent_genre_id TEXT NULL,
    is_system_genre INTEGER NOT NULL DEFAULT 0 CHECK (is_system_genre IN (0, 1)),
    FOREIGN KEY (parent_genre_id) REFERENCES genres(id) ON DELETE SET NULL,
    CHECK (length(trim(name)) > 0)
);

CREATE TABLE stations (
    id TEXT NOT NULL PRIMARY KEY,
    broadcaster_id TEXT NULL,
    name TEXT NOT NULL COLLATE NOCASE,
    description TEXT NULL,
    country_code TEXT NULL,
    language_code TEXT NULL,
    website_url TEXT NULL,
    logo_url TEXT NULL,
    FOREIGN KEY (broadcaster_id) REFERENCES broadcasters(id) ON DELETE SET NULL,
    CHECK (length(trim(name)) > 0)
);

CREATE TABLE station_alternate_names (
    station_id TEXT NOT NULL,
    name TEXT NOT NULL COLLATE NOCASE,
    PRIMARY KEY (station_id, name),
    FOREIGN KEY (station_id) REFERENCES stations(id) ON DELETE CASCADE,
    CHECK (length(trim(name)) > 0)
);

CREATE TABLE streams (
    id TEXT NOT NULL PRIMARY KEY,
    station_id TEXT NOT NULL,
    url TEXT NOT NULL,
    format INTEGER NOT NULL DEFAULT 0,
    role INTEGER NOT NULL DEFAULT 0,
    last_check_status INTEGER NOT NULL DEFAULT 0,
    mime_type TEXT NULL,
    codec TEXT NULL,
    bitrate_kbps INTEGER NULL CHECK (bitrate_kbps IS NULL OR bitrate_kbps > 0),
    sample_rate_hz INTEGER NULL CHECK (sample_rate_hz IS NULL OR sample_rate_hz > 0),
    channel_count INTEGER NULL CHECK (channel_count IS NULL OR channel_count > 0),
    last_checked_utc TEXT NULL,
    last_check_message TEXT NULL,
    FOREIGN KEY (station_id) REFERENCES stations(id) ON DELETE CASCADE,
    UNIQUE (id, station_id),
    UNIQUE (station_id, url),
    CHECK (length(trim(url)) > 0)
);

CREATE TABLE station_genres (
    station_id TEXT NOT NULL,
    genre_id TEXT NOT NULL,
    PRIMARY KEY (station_id, genre_id),
    FOREIGN KEY (station_id) REFERENCES stations(id) ON DELETE CASCADE,
    FOREIGN KEY (genre_id) REFERENCES genres(id) ON DELETE CASCADE
);

CREATE TABLE station_sources (
    id TEXT NOT NULL PRIMARY KEY,
    station_id TEXT NOT NULL,
    page_url TEXT NOT NULL,
    discovery_method INTEGER NOT NULL DEFAULT 0,
    discovered_at_utc TEXT NOT NULL,
    FOREIGN KEY (station_id) REFERENCES stations(id) ON DELETE CASCADE,
    UNIQUE (station_id, page_url),
    CHECK (length(trim(page_url)) > 0)
);

CREATE TABLE profile_station_preferences (
    profile_id TEXT NOT NULL,
    station_id TEXT NOT NULL,
    is_favorite INTEGER NOT NULL DEFAULT 0 CHECK (is_favorite IN (0, 1)),
    is_hidden INTEGER NOT NULL DEFAULT 0 CHECK (is_hidden IN (0, 1)),
    rating INTEGER NULL CHECK (rating IS NULL OR rating BETWEEN 1 AND 5),
    notes TEXT NULL,
    preferred_stream_id TEXT NULL,
    PRIMARY KEY (profile_id, station_id),
    FOREIGN KEY (profile_id) REFERENCES listener_profiles(id) ON DELETE CASCADE,
    FOREIGN KEY (station_id) REFERENCES stations(id) ON DELETE CASCADE,
    -- Deleting a stream selected as preferred must first clear that preference.
    FOREIGN KEY (preferred_stream_id, station_id)
        REFERENCES streams(id, station_id) ON DELETE NO ACTION
);

CREATE TABLE profile_genre_preferences (
    profile_id TEXT NOT NULL,
    genre_id TEXT NOT NULL,
    preference_level INTEGER NOT NULL DEFAULT 0 CHECK (preference_level IN (0, 1, 2)),
    sort_order INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY (profile_id, genre_id),
    FOREIGN KEY (profile_id) REFERENCES listener_profiles(id) ON DELETE CASCADE,
    FOREIGN KEY (genre_id) REFERENCES genres(id) ON DELETE CASCADE
);

CREATE TABLE profile_tags (
    id TEXT NOT NULL PRIMARY KEY,
    profile_id TEXT NOT NULL,
    name TEXT NOT NULL COLLATE NOCASE,
    FOREIGN KEY (profile_id) REFERENCES listener_profiles(id) ON DELETE CASCADE,
    UNIQUE (profile_id, name),
    UNIQUE (id, profile_id),
    CHECK (length(trim(name)) > 0)
);

CREATE TABLE profile_station_tags (
    profile_id TEXT NOT NULL,
    station_id TEXT NOT NULL,
    tag_id TEXT NOT NULL,
    PRIMARY KEY (profile_id, station_id, tag_id),
    FOREIGN KEY (profile_id, station_id)
        REFERENCES profile_station_preferences(profile_id, station_id) ON DELETE CASCADE,
    FOREIGN KEY (tag_id, profile_id)
        REFERENCES profile_tags(id, profile_id) ON DELETE CASCADE
);

CREATE INDEX ix_stations_name ON stations(name COLLATE NOCASE);
CREATE INDEX ix_stations_broadcaster ON stations(broadcaster_id);
CREATE INDEX ix_streams_station ON streams(station_id);
CREATE INDEX ix_streams_url ON streams(url);
CREATE INDEX ix_streams_check_status ON streams(last_check_status);
CREATE INDEX ix_station_genres_genre ON station_genres(genre_id);
CREATE INDEX ix_station_sources_station ON station_sources(station_id);
CREATE INDEX ix_profile_station_favorites ON profile_station_preferences(profile_id, is_favorite)
    WHERE is_favorite = 1;
CREATE INDEX ix_profile_genre_sort ON profile_genre_preferences(profile_id, sort_order);
