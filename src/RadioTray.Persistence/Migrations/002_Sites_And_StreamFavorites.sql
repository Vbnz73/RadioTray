-- RadioTray schema version 2.
-- Introduces the explicit Site -> Station -> Stream catalog and stream-level favorites.

CREATE TABLE sites (
    id TEXT NOT NULL PRIMARY KEY,
    name TEXT NOT NULL COLLATE NOCASE,
    canonical_url TEXT NOT NULL,
    created_at_utc TEXT NOT NULL,
    CHECK (length(trim(name)) > 0),
    CHECK (length(trim(canonical_url)) > 0)
);
CREATE UNIQUE INDEX ux_sites_canonical_url ON sites(canonical_url COLLATE NOCASE);

CREATE TABLE site_stations (
    site_id TEXT NOT NULL,
    station_id TEXT NOT NULL,
    source_page_url TEXT NULL,
    PRIMARY KEY (site_id, station_id),
    FOREIGN KEY (site_id) REFERENCES sites(id) ON DELETE CASCADE,
    FOREIGN KEY (station_id) REFERENCES stations(id) ON DELETE CASCADE
);

ALTER TABLE streams ADD COLUMN display_name TEXT NULL;
ALTER TABLE streams ADD COLUMN source_name TEXT NULL;
ALTER TABLE streams ADD COLUMN content_type INTEGER NOT NULL DEFAULT 0;

CREATE TABLE stream_genres (
    stream_id TEXT NOT NULL,
    genre_id TEXT NOT NULL,
    PRIMARY KEY (stream_id, genre_id),
    FOREIGN KEY (stream_id) REFERENCES streams(id) ON DELETE CASCADE,
    FOREIGN KEY (genre_id) REFERENCES genres(id) ON DELETE CASCADE
);

CREATE TABLE profile_stream_favorites (
    profile_id TEXT NOT NULL,
    stream_id TEXT NOT NULL,
    added_at_utc TEXT NOT NULL,
    sort_order INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY (profile_id, stream_id),
    FOREIGN KEY (profile_id) REFERENCES listener_profiles(id) ON DELETE CASCADE,
    FOREIGN KEY (stream_id) REFERENCES streams(id) ON DELETE CASCADE
);
CREATE INDEX ix_profile_stream_favorites_order ON profile_stream_favorites(profile_id, sort_order, added_at_utc);

-- Convert each known source page into a site, keeping all existing station/source records.
INSERT OR IGNORE INTO sites(id, name, canonical_url, created_at_utc)
SELECT lower(hex(randomblob(16))),
       COALESCE(NULLIF(trim(s.website_url), ''), ssrc.page_url),
       COALESCE(NULLIF(trim(s.website_url), ''), ssrc.page_url),
       ssrc.discovered_at_utc
FROM station_sources ssrc
JOIN stations s ON s.id = ssrc.station_id;

INSERT OR IGNORE INTO site_stations(site_id, station_id, source_page_url)
SELECT si.id, ss.station_id, ss.page_url
FROM station_sources ss
JOIN stations s ON s.id = ss.station_id
JOIN sites si ON si.canonical_url = COALESCE(NULLIF(trim(s.website_url), ''), ss.page_url) COLLATE NOCASE;

-- Old station-level favorites become favorites of the preferred stream, or the first available stream.
INSERT OR IGNORE INTO profile_stream_favorites(profile_id, stream_id, added_at_utc, sort_order)
SELECT psp.profile_id,
       COALESCE(psp.preferred_stream_id,
                (SELECT st.id FROM streams st WHERE st.station_id = psp.station_id ORDER BY st.rowid LIMIT 1)),
       strftime('%Y-%m-%dT%H:%M:%fZ','now'),
       0
FROM profile_station_preferences psp
WHERE psp.is_favorite = 1
  AND EXISTS (SELECT 1 FROM streams st WHERE st.station_id = psp.station_id);

-- Preserve existing station genre choices as initial stream genre choices.
INSERT OR IGNORE INTO stream_genres(stream_id, genre_id)
SELECT st.id, sg.genre_id
FROM streams st
JOIN station_genres sg ON sg.station_id = st.station_id;
