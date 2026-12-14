# Now Playing metadata pipeline

RadioTray uses one display model for the main window and the tray popup. Metadata sources are resolved in this order:

1. Native stream metadata delivered by LibVLC (ICY and demuxer metadata, including HLS metadata when exposed by LibVLC).
2. A provider adapter when the stream does not expose usable metadata.
3. The known station name as a truthful fallback; never fabricate a track title.

## Current implementation

- LibVLC media metadata changes are read from `NowPlaying`, `Title`, and `Artist`. Received values are written to the `Metadata/LibVLC` log category.
- Kuzbass FM adapter reads the official current-air block at `https://kuzbassfm.ru/includes/_air.php`, selects only `li.now`, and refreshes every 15 seconds while that stream is active.
- Provider responses are tied to the active stream generation. A late response from a previous station is discarded.
- The same `UpdateNowPlaying` method updates the main window and compact popup.

## Known gaps

- Radio Record's previously tried `/radioapi/stations/` endpoint returns HTTP 404 in the tested environment. It must not be treated as a working adapter until a live endpoint is verified.
- 101.ru currently has confirmed track/author pages from manual testing, but its live station-to-current-item lookup has not yet been implemented.
- Streams without ICY/HLS metadata and without a public provider feed cannot expose a reliable song/program title. RadioTray should show the station/stream name rather than invent one.

## Next implementation targets

1. Verify native LibVLC metadata events against real ICY and HLS streams, using the new log category.
2. Add and test the 101.ru current-item adapter against channel 448.
3. Re-discover the current Radio Record website data endpoint from its live player; do not reuse the 404 route.
4. Add provider adapters only after their response has been verified against a live current item.
