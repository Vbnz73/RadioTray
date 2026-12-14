# DI.FM integration — engineering notes

## Verified service access model

The official DI.FM support page distinguishes website playback from software-player playback:
- Website listening offers new users a one-hour access period; registration is requested for listening/reporting.
- External software players (VLC, Winamp, iTunes) require a DI.FM subscription.

The old `listen.di.fm/public3/*.pls` URL is therefore not a reliable implementation route for free website playback. RadioTray must not try to bypass subscription restrictions or extract protected media URLs from the website.

## First user-facing integration slice

RadioTray now opens the official DI.FM website in an embedded Microsoft Edge WebView2 window:
- DI.FM itself handles channel selection, login, free access eligibility, and playback.
- WebView2 keeps its own persistent profile under `%LOCALAPPDATA%\RadioTray\WebView2\DI.FM`, so website cookies remain local to the user's Windows account.
- RadioTray does not read, export, log, or persist website cookies, passwords, session tokens, or signed audio URLs.
- This is website playback, not native LibVLC playback. The DI.FM website owns its player controls and access rules.

## Native API work already present

`RadioTray.Discovery/DiFmApiClient.cs` contains:
- AudioAddict channel and channel-filter DTOs.
- API calls for the default channel catalogue and genre filters.
- Per-channel genre mapping using the filter's `channel_ids`.
- Session-authenticated channel routine retrieval.
- Track metadata parsing and HTTPS validation for temporary signed CDN URLs.
- Explicit invalid-session handling.

This API slice is not yet a complete native external-player integration. External-player access remains subject to DI.FM's subscription terms. Do not claim that the API client alone enables free playback.

## License and security constraints

- `arkady-emelyanov/di.fm` has no detected license; do not copy its source.
- `AlwynW/di-fm-player-unofficial` declares MIT in package metadata but has no LICENSE file; use only as behavioral reference.
- Do not persist signed CDN URLs or secrets in the RadioTray database or logs.
