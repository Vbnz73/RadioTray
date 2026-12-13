# DI.FM integration — engineering notes

## License review

- `arkady-emelyanov/di.fm`: public repository has no LICENSE file and GitHub reports no detected license. Treat its source as all-rights-reserved; do not copy or port its implementation.
- `AlwynW/di-fm-player-unofficial`: `package.json` declares MIT, but the repository has no LICENSE file and GitHub reports no detected license. The project is used only as a behavioral/API reference; no source files are copied.
- RadioTray implementation is being written independently from observed HTTP/JSON behavior and protocol testing.

## First implementation slice

`RadioTray.Discovery/DiFmApiClient.cs` currently contains:
- AudioAddict channel and channel-filter DTOs.
- API calls for the default channel catalogue and genre filters.
- Per-channel genre mapping using the filter's `channel_ids` (genres are not assigned to a station as a whole).
- Session-authenticated channel routine retrieval.
- Track metadata parsing and HTTPS validation for temporary signed CDN URLs.
- Explicit invalid-session handling.

Session material is currently supplied in memory. Persistent credential storage and the login flow are intentionally not implemented in this slice; secrets must not be written to logs or the ordinary RadioTray database.

## Important limits

- AudioAddict API endpoints are undocumented/internal and may change.
- This slice does not yet authenticate a member, persist credentials, queue tracks, or play them through LibVLC.
- Signed CDN URLs are ephemeral and must not be persisted as station stream URLs.
