# Markt

**Markt is a small Windows app that watches what you play in PotPlayer, works out which movie or episode it is, and keeps your
Trakt.tv watch history up to date.** It runs only while PotPlayer runs, has no service, no startup entry, no backend of its own
and no telemetry. Every user creates their own free Trakt app, so nothing is shared with the author.

This file is the handbook for the whole project: what it does, how it works, every external address and rule it depends on, how to
build and deliver changes, what was tried and rejected, and what is still to do. It is written so that a person (or an AI assistant in a
new chat) can pick the project up without breaking it. Read **section 2** first.

- Status: working end to end (identify, confirm, scrobble, history, pictures, in-app Trakt sign-in, tray icon, popup notifications).
  The launcher that starts Markt together with PotPlayer exists (v0.12.0, needs the user's verification). Not yet built: the installer, updates.
- Target: Windows 11, PotPlayer 64-bit (verified on build 1.7.23165), .NET 8, WinUI 3 (Windows App SDK 2.7.0).
- Name: Markt. Not a fork of "potrakt" (that project is GPL-3.0; Markt is clean-room, nothing copied).

---------------------------------------------------------------------------------------------------------------------------------

## 1. Quick start

Requirements: .NET 8 SDK; for the window also Visual Studio 2022 with the "WinUI application development" workload.

```powershell
cd <repo root>
dotnet test                       # builds and tests every library (~286 tests). The window is NOT part of this solution.
```

Run the window: open `studio\Markt.Studio.sln` in Visual Studio, set the platform to **x64**, set **Markt.App** as startup project, F5.
(`studio\Markt.Studio.sln` contains every project, because Visual Studio can only restore the app's project references if they are in
the opened solution. The repo root holds only `Markt.sln`, so `dotnet test` has exactly one solution to pick.)

First run in the window: the **Connection** page opens by itself. Create your Trakt app (section 9), paste its Client ID, press
**Connect**, enter the shown code at trakt.tv/activate. Then start PotPlayer and play something.

Console alternatives (same engine, no window): `tools\Markt.TraktTool` (login, search, diagnostics) and `tools\Markt.Run` (runs the
whole thing in a console). See section 15.

---------------------------------------------------------------------------------------------------------------------------------

## 2. Working agreement and workflow (READ FIRST if you are continuing this project)

**How changes are made.** The author of the code (an AI assistant working in a sandbox) can NOT compile .NET or run Windows code: no
.NET SDK, no network, no PotPlayer. Everything is written blind, checked by reading and by well-formedness checks of XAML, then
delivered as a zip of changed files. The user extracts it over the repo, runs the tests and the real program, and pastes the output
back. Treat every new change as unverified until the user has run it. Never claim something works that has not been run.

**Delivery rules**
- Deliver only changed files in a zip with repo-relative paths, named `Markt-vX.Y.Z-topic.zip`. Stamp the zip entries with a date well
  in the FUTURE (later than the user's clock) so incremental builds notice the files changed. (A zip stamped older than the user's last
  build caused a stale build once: "Markt.Trakt succeeded (0.1s)" and missing-member errors.)
- Tell the user the exact steps: extract (replace), `dotnet clean`, `dotnet test`, F5, what to try, and what to send back on failure
  (the full Error List text, or the Activity page text).
- Windows quirk: `dotnet clean` / `dotnet test` use `Markt.sln`, which does NOT include `src\Markt.App`. After XAML-structure changes,
  Visual Studio can compile stale generated code and report errors about names that no longer exist (`NavPanel`, `NavList`, ...).
  Fix: close VS, `Remove-Item -Recurse -Force src\Markt.App\obj, src\Markt.App\bin`, reopen, Rebuild Solution.
- Keep `Markt.sln` free of the app; keep one solution file in the repo root.
- **More than one assistant may work on this repo.** The user's copy can be newer than the one you have (for example `PopupWindow.cs` was fixed
  by another assistant, see `docs/POPUP-EDGE-FIX.md`). Ship only the files you changed and list them; never ship a file you did not need to
  touch, and if you must change one that may have been edited elsewhere, ask the user for their current copy first. When the user attaches
  an updated README or note, build on that copy.

**Test discipline.** All logic that can be tested without Windows UI lives in the libraries and has xunit tests (the UI project has
none). Libraries compile with `TreatWarningsAsErrors=true` (see `Directory.Build.props`); the app project does not. Add tests with every
behaviour change. Latest known result: all tests passing on `dotnet test`.

**Collaboration style the user prefers**
- Plain language, short explanations, numbered steps to run, honest statement of what is unverified.
- Few moving parts for the end user: no extra accounts or API keys beyond a Trakt app (a TMDB key was tried and rejected, section 19).
- Visual taste: Windows 11 Settings look (acrylic window, left navigation that turns into icons when narrow, rounded translucent
  cards), subtle animation, readable text above all.
- Put the result of any action where it cannot be missed (a bar at the top of the page), not in small grey text.

**Known environment (the user's dev machine).** Windows 11, PotPlayer 1.7.23165 x64, Visual Studio 2022 17.14, .NET SDK 8 and 9
installed (libraries target net8.0-windows; tests run on net8). The user's network cuts TLS handshakes to some sites by name (section 11).

---------------------------------------------------------------------------------------------------------------------------------

## 3. Repository layout

```
Markt.sln                     libraries + tests + console tools (NOT the window). Used by `dotnet test`.
studio/Markt.Studio.sln       everything including the window; open this in Visual Studio.
Directory.Build.props         net8.0-windows, nullable, implicit usings, TreatWarningsAsErrors=true
docs/                         ARCHITECTURE.md (early research), TRAKT-SETUP.md, RELAY.md, relay/cloudflare-worker.js,
                              POPUP-EDGE-FIX.md (how the popup outline was found and fixed; read before touching popup windows)
src/Markt.PotPlayer           talks to PotPlayer: window messages, state machine, remembered-files registry reader
src/Markt.Identification      file name parsing, title normalising, match scoring, filters, next-episode memory
src/Markt.Trakt               Trakt client: device login, token store, API calls, network workaround
src/Markt.Core                the engine: identification service, scrobbling, pending queue, status logic, host, pictures, history
src/Markt.App                 the WinUI 3 window (unpackaged, self-contained)
src/Markt.Launcher            MarktLauncher.exe: starts PotPlayer with its arguments, makes sure Markt runs (hidden), exits (section 24).
tools/Markt.TraktTool         console: setup, login, whoami, profile, picture, refresh, identify, logout, diagnose, probe, set-*
tools/Markt.Run               console runner of the whole engine (flags in section 15)
tools/Markt.Probe             prints what PotPlayer reports (for checking a PotPlayer build)
tests/*                       xunit tests per library
```

Key files: `src/Markt.Core/MarktHost.cs` (wires everything), `MarktEngine.cs` (poll loop), `IdentificationService.cs`,
`ScrobbleCoordinator.cs` (Trakt rules), `StatusPresenter.cs` (what to tell the user), `Artwork.cs` + `ImageCache.cs` (pictures),
`Connection.cs` (sign-in/test logic for the Connection page), `HistoryStore.cs`; `src/Markt.App/MainWindow.xaml(.cs)`.

---------------------------------------------------------------------------------------------------------------------------------

## 4. How it works (data flow)

```
PotPlayer window ──(WM_USER polling every 1 s playing / 2 s otherwise)──► PotPlayerClient ──► PlaybackMonitor (state machine)
        │                                                                            │ snapshots/events: opened, playing, paused, seeked, closed
        └─ file name from window title; full path from registry RememberFiles        ▼
                                                                             MarktEngine
   IdentificationService:  TrackingPolicy (should we look at this at all?) → FilenameParser → Trakt search → MatchEngine scoring
        → auto-accept / ask the user (IPrompt) / remember (identities.json) → MediaIdentity
   ScrobbleCoordinator:  identity + real position → Trakt scrobble start/pause/stop, offline queue (pending.json)
   StatusPresenter:  pure logic → DashboardState, tray state, notifications (the window shows them)
   MarktHost:  builds all of the above, owns HistoryStore, ArtworkService, settings; MainWindow only displays and edits settings
```

`MarktHost.StartAsync(settings, prompt, ct)` returns `HostStartup(Host?, Problem?)`; it fails with a plain-language problem if Trakt is not
set up or signed in. The window can stop and recreate the host at any time (after sign-in, after changing the connection method).
`RunAsync` ends when PotPlayer has closed (or the wait for it ran out, 10 minutes), or when cancelled; on cancel it finalises the current
video and tries to deliver the pending queue for up to ~30 s. When PotPlayer closes the window app exits ~1.5 s later.

---------------------------------------------------------------------------------------------------------------------------------

## 5. PotPlayer integration (undocumented, verified on 1.7.23165 x64)

- PotPlayer has no official API. The interface is a private Win32 protocol: `SendMessageTimeout(hwnd, WM_USER = 0x0400, code, 0)` to the
  PotPlayer window (class name `PotPlayer64`; the 32-bit build uses `PotPlayer`). Codes: `0x5002` total time (ms), `0x5004` current time (ms),
  `0x5006` play status (`-1` stopped, `1` paused, `2` running). Position comes from the player, so it is exact and seeks are visible.
- No message returns the file path. The window title has the file name only. The full path comes from PotPlayer's registry list
  `HKCU\Software\Daum\PotPlayerMini64\RememberFiles` (also `...\PotPlayerMini\RememberFiles`), values `positionMs=path`, matched by file
  name; streams appear there as URLs (stream tokens are stripped from memory keys). A launcher that starts PotPlayer itself would know
  the path exactly (not integrated yet).
- "PotPlayer not answering" (buffering, loading a stream, seeking) is treated as **Busy**, not as closed.
- Never use handle enumeration or injection; only the documented-by-observation messages above, always guarded.
- Poll result states: `Closed`, `Busy`, `Ok`. `PlaybackMonitor` is a pure state machine tested with synthetic snapshots (seek tolerance 3 s,
  completion epsilon 2 s).

---------------------------------------------------------------------------------------------------------------------------------

## 6. Identification

1. **TrackingPolicy** decides whether to look at a video at all: minimum length (default 15 min), allowed extensions (per-extension toggles),
   optional watched folders, online streams (default off), and the "ignore this file" memory. Short clips, trailers, recordings are ignored
   silently (no notification).
2. **FilenameParser** (clean-room, guessit-like) extracts title, year, season/episode, etc. `TitleNormalizer` normalises titles.
   Names with no usable title (for example `1803668.mp4`) always ask the user.
3. **Search**: Trakt `search/movie,show?query=...&extended=full&limit=10` (public, no account token; only the title leaves the PC).
4. **MatchEngine** scores candidates by weighted evidence (title similarity, year, episode runtime vs the file's length, ...). Missing
   evidence is not penalised; runtime alone never identifies; unrelated folder names are ignored (not penalised); for episode files the
   runtime is compared with the EPISODE's Trakt runtime (this fixed repeated prompts for one show). Thresholds: **auto-accept 90**, **ask 70**,
   **margin 10** points over the runner-up. A show without an episode number always asks.
5. **Confirmation** (`IPrompt`, implemented by `IdentifyCoordinator`): "Which video is this?" in a small corner popup (or a notification and
   a later answer, see section 8) with a poster beside every choice, season/episode boxes for shows, "Not a movie/series" (remembered as ignore),
   "Not now", and a search box that searches Trakt as you type (350 ms after typing stops). The old full-window `DialogPrompt` was removed.
6. **Memory**: `identities.json` maps a file (by a stable key) to the chosen Trakt item (or ignore). `SequenceMemory` suggests the next
   episode when the next unidentified file is in the same folder (suggestion only, never auto-accepted).
7. Possible later, off by default: file-hash lookup (OpenSubtitles-style: only a 64-bit hash and size leave the PC), embedded title from
   MediaInfo, subtitle analysis, OCR, local AI. Audio is never uploaded. Audio-fingerprint services were rejected (music-oriented).

---------------------------------------------------------------------------------------------------------------------------------

## 7. Scrobbling rules (all learned from Trakt's behaviour; keep them)

Implemented in `ScrobbleCoordinator`. Constants: `TraktWatchedPercent = 80`, `TraktMinSavedPercent = 1`, seek settle 3 s,
`MinPlayedFraction` default 0.5.

- Progress is PotPlayer's real position. After a seek, wait for it to settle (3 s) and send the corrected progress with the next call.
- Trakt marks something **watched when a stop arrives at >= 80%**; below 80% it stores paused playback. Not configurable.
- **Skip guard**: at least 50% of the video must really have been played (resume credit counts), so seeking to the end does not mark it
  watched; progress is capped at 79.9% if the guard fails. The user can change the percentage (Tracking page; 0 switches it off).
- **Never send pause/stop below 1% progress**: Trakt answers HTTP 422 and ignores it. `start` is allowed at any progress.
- A rejected live update (404/422) only disables further live updates; the final stop is still tried.
- HTTP **409** (duplicate scrobble) counts as success.
- Items that cannot be sent (offline, Trakt down) are saved in `pending.json` and delivered later: first `GET sync/history/{type}/{id}?start_at&end_at`
  (+-12 h) to see whether it is already there, then `POST sync/history` with the ORIGINAL `watched_at`.
- Closing the program mid-video closes the session out (final stop, or saved as pending).
- Sync can be paused from the Dashboard (Markt keeps identifying, sends nothing).

---------------------------------------------------------------------------------------------------------------------------------

## 8. Status, tray icon and popup notifications

One notification per video combining "Successfully identified" and "Trakt synchronization active" (an episode shows the show title and
`S01E03 - title`). Failure: "Unknown video / No matching movie or episode found. / Nothing was sent to your Trakt watch history."
Outage: "Identified successfully / Trakt connection unavailable", announced once per outage. Nothing for pause/resume or ignored
content. Display time 4 s. Tray states: Gray (idle/ignored), Yellow (needs confirmation), Green (identified and syncing), Red (sync problem).
`NotificationKind`: Identified, SyncProblem, NotIdentified, SignInRequired, Watched, NotMarkedWatched, Rejected, Info.

UI (`src/Markt.App`):
- **`TrayIcon.cs`** draws the round coloured icon in code (no package) and handles Shell_NotifyIcon through a hidden message-only window.
  Left click opens the window; right click menu: Open Markt, current media, **Identify this video...** (lit only while a question waits),
  Pause/Resume synchronization, Exit Markt. The icon is re-added when Explorer restarts.
- **`PopupWindow.cs`** is what both corner popups share: borderless, topmost, no taskbar button, bottom-right of the work area, shown with
  `SW_SHOWNOACTIVATE` so showing never takes focus from PotPlayer, even full screen. Windows 11 does NOT round borderless windows, so the shape is
  cut with `SetWindowRgn(CreateRoundRectRgn)` (the DWM corner preference is also requested). **`AlwaysActiveAcrylic`** (`Backdrops.cs`) is a custom
  `SystemBackdrop` that keeps the acrylic "active", because the standard one turns flat grey when its window is not focused (always true here).
- **`ToastWindow`** (the notification): Markt's glass look (acrylic, rounded 14 DIP, light edge, theme brushes), never activated
  (`WS_EX_NOACTIVATE`), fades/slides in, stays `DisplaySeconds` (4), fades out, a click dismisses it. It shows the item's **poster** only if it
  is ready within 1.5 s (`UserNotification.Identity` + `ArtworkService.GetListPosterAsync`, usually already saved); otherwise it shows at once with a
  status icon and no empty frame.
- **Quick identify**: when a video needs the person, `IdentifyCoordinator` (the `IPrompt`) either shows **`QuickIdentifyWindow`** (a corner popup
  hosting `IdentifyPanel`: file name, search-as-you-type with posters, season/episode, Use selection / Not a movie/series / Not now; clickable and
  typeable but not activated by showing; Esc = Not now) or, in "notify" mode, only sends a notification ("A video needs your help") and waits;
  the question is then opened from the tray menu or the Dashboard's "Identify this video" button (`OpenPending`). The video keeps playing either
  way; the question disappears if the engine cancels it (the video ended or changed). `MarktSettings.IdentifyMode`: `popup` (default) | `notify`.
- Settings (Notifications page): popup notifications on/off, the identify mode, "Keep running when the window is closed" (`CloseToTray`, default
  on: the X hides the window, Exit is in the tray menu), a Test button. If the tray cannot be created the app still runs and closing the window quits.
  The popups use APIs that cannot be tested here; they are verified only by the user's runs.

---------------------------------------------------------------------------------------------------------------------------------

## 9. Trakt: account, API and rules

- API base `https://api.trakt.tv/`. Headers on every request: `trakt-api-version: 2`, `trakt-api-key: <Client ID>`, `User-Agent: Markt/0.3`,
  `Authorization: Bearer <token>` where an account is needed. JSON bodies, snake_case.
- **Markt ships its own Trakt Client ID** (AppInfo.DefaultClientId; users may still enter their own) at https://trakt.tv/oauth/applications (developer portal:
  https://developer.trakt.tv). Redirect URI: `urn:ietf:wg:oauth:2.0:oob` (device login never uses it). Since **2026-10-01 Trakt no longer
  issues a client secret to new apps**; Markt needs only the Client ID. Apps made in the developer portal can only be authorised by their
  OWNER (or accounts on the app's allow list): create the app with the same account you sign in with.
- **Login = device-code flow** (`oauth/device/code`, then poll `oauth/device/token`; user enters the code at https://trakt.tv/activate).
  Refresh via `oauth/token`; sign-out via `oauth/revoke`. `TraktTokenManager` refreshes before expiry and retries a 401 once.
- Calls used: `search/{movie,show}`, `shows/{id}/seasons/{n}/episodes/{e}` (runtime), `shows/{id}/seasons` (season ids for pictures),
  `movies|shows/{id}` (ids), `users/settings` (name, avatar, user id), `scrobble/{start|pause|stop}`, `sync/history[/{type}/{id}]`.
  Public lookups are sent WITHOUT any token.
- Never log or store the Client ID/secret in git; tokens are stored with Windows DPAPI (`trakt-token.bin`).
- Trakt provides NO images through the API any more (see section 12 for how pictures are obtained).

---------------------------------------------------------------------------------------------------------------------------------

## 10. Connection page and sign-in (in the window)

`src/Markt.Core/Connection.cs` + `MainWindow` Connection page. Rows: Trakt account (Connect / Disconnect), Client ID box (+ link to create a
Trakt app), Connection method, Proxy address, Test and Apply. Every result appears in an InfoBar at the top of the page and in the Activity
log. Rules in `ConnectionRules`: the Client ID is only rejected if empty, under 16 chars or containing spaces (Trakt's id format changed
before: a strict hex check once blocked every button). Apply saves `settings.json`, then the host is recreated. Test: in Automatic mode it
tries a normal connection, then the split handshake, and says which works. Disconnect revokes the token and deletes the local copy;
history and settings are untouched. Connect shows the device code in a dialog (Open page, Copy code, Cancel).

---------------------------------------------------------------------------------------------------------------------------------

## 11. Network workaround (the user's connection cuts TLS handshakes to some sites by name)

Diagnosis: DNS is correct, TCP connects, a normal TLS handshake is reset, a handshake sent in pieces works, a VPN works, Trakt itself is
not refusing. Fix: `SniSplittingStream` (in `Markt.Trakt`) splits the first TLS ClientHello write after the 5-byte header and in the middle of
the host name (15 ms gap, NoDelay), plugged in via `SocketsHttpHandler.ConnectCallback`. Modes (`NetworkMode`): **Automatic** (`AutoSplitHandler`
tries normal, falls back to splitting on handshake/reset errors, remembers the host for the run; recommended default for new setups),
**AlwaysSplit** (`BypassSni`, the default stored by older versions), **Off**, **Proxy** (a proxy replaces splitting; they cannot be combined).
An optional own relay (Cloudflare Worker, `docs/RELAY.md`, `docs/relay/cloudflare-worker.js`) is a connection method (v0.18.0) and the last try in Automatic.
Console: `TraktTool set-bypass on|off|auto`, `set-proxy`, `set-relay`, `diagnose`. All picture downloads use the same network path.

---------------------------------------------------------------------------------------------------------------------------------

## 12. Pictures (posters, backdrops, profile picture)

Trakt's own apps build picture addresses from Trakt ids (used by Trakt's open-source clients; unofficial, so every use has a fallback):

```
https://media.trakt.tv/{type}/{id}/{size}/{slot}.webp        type: movies | shows | seasons | users
                                                               size: thumb | medium | large      slot: poster | fanart
https://media.trakt.tv/users/{userId}/avatar.webp            profile picture
```

- A **season's own poster** is addressed by the season's Trakt id (`GET shows/{id}/seasons`, cached in `cache\season-index.json`); if absent,
  the show's poster is used. Movies use the movie id directly.
- **Servers answer HTTP 403 to requests without a User-Agent.** `ImageCache` sends `User-Agent: Markt/0.8.1` and an image `Accept`, and retries
  a 403/401 once with `Referer: https://trakt.tv/`. (`TraktTool picture` tests this with five header variants.)
- Files are WebP; Windows 11 shows them. If pictures stay blank, install "WebP Image Extensions" from the Microsoft Store.
- `ImageCache`: HTTPS only, cached 30 days under `cache\images`, an older copy is used if a refresh fails, misses (404) are remembered 6 h,
  one download per picture at a time, pruned at start. Problems are reported once per reason to the Activity log.
- `ArtworkService`: hero picture = soft `thumb` first, then `large` (fallback `medium`) crossfades in; list posters use `thumb`; the History
  pop-up uses `large`. Setting "Dashboard picture": Poster (default) or Wide backdrop (`fanart`, falls back to the poster).
- The profile picture uses the user id from `users/settings` (`ids.trakt`) or the address the API gives (the current API gives
  `https://media.trakt.tv/users/<id>/avatar.webp?v=...`).
- Privacy: only picture addresses made of Trakt ids are requested; always on since v0.15.0.

---------------------------------------------------------------------------------------------------------------------------------

## 13. The window (WinUI 3)

- Stack: WinUI 3, Windows App SDK **2.7.0**, `net8.0-windows10.0.19041.0`, x64, **unpackaged and self-contained** (`WindowsPackageType=None`,
  `SelfContained`, `WindowsAppSDKSelfContained`): a plain exe, no MSIX, no certificate. Size is large; slimming is a later task.
- Look: `DesktopAcrylicBackdrop`; custom title bar; `NavigationView` (PaneDisplayMode Auto: expanded above 900 px, icons only below,
  never the hamburger; transparent pane/content brushes); rounded translucent cards (`SettingRow` control); theme brushes in `App.xaml`
  (`GlassCardBrush`, `GlassHeroBrush`, `GlassFrostBrush` in-app acrylic for cards over a poster, `HeroScrimBrush`).
- Pages: **Dashboard** (status card fills the page height, status at top, controls at bottom, poster behind everything; dark readability
  layers and frosted cards exist only while a poster shows), **History** (poster, title, time, how identified, status; click a poster for a big
  light-dismiss pop-up), **Activity** (log), **Tracking** (min length, streams, played %, file types, watched folders), **Connection**,
  **Notifications**, **Privacy** (with the picture cache), **About**. (v0.15.0: the Artwork page is gone; posters and the profile picture are always on, the
"Dashboard picture" choice is on Notifications, and "Last successful synchronization" moved from the Dashboard to the top of Activity.)
- Profile picture + name overlay the top of the navigation pane (a pane header is hidden when the pane is compact); an invisible first
  navigation item reserves the space. When the window narrows the picture shrinks (52 -> 40 px), glides to the middle of the icon column and
  the name fades (implicit transitions).
- `MinSizeHook` keeps the window at least 760 x 560 DIP (answers WM_GETMINMAXINFO). `SettingRow` moves its control under the text in narrow
  windows (AdaptiveTrigger) and limits text to 3 lines. Page content uses one star column (no max width) so it adapts to any screen.
- The window starts the engine on a pool thread (`Task.Run(host.RunAsync)`) and marshals events through the DispatcherQueue. It exits when
  PotPlayer closes.

- Hover feedback like Windows Settings: a soft box around the name, a thin ring around the picture.
- About page: version (from `Directory.Build.props`, read by `AppInfo`), an "Open on GitHub" button (disabled until `AppInfo.RepositoryUrl` is set when
  the project is published) and a note about updates.
- Profile overlay is clickable: the picture opens a big light-dismiss pop-up, the name (or "Not connected") opens the Connection page.
- First run: if Markt cannot start because Trakt is not set up/signed in, the window opens on **Connection** and a `TeachingTip` points at the
  Client ID box (step 1), then at Connect (step 2, once an ID of 32+ characters is typed). Signed in: the window opens on the Dashboard.
- At start the name/picture come from `profile.json` at once; then Trakt is asked up to 6 times (0, 3, 6, 12, 24, 48 s apart) because a slow
  or filtered network (auto handshake, VPN) can time out the first try.

**UI lessons (do not repeat)**
- Popup shape: the round corners are cut with `SetWindowRgn` over the CLIENT area, and Windows is told `DWMWCP_DONOTROUND` so
  there is only one owner of the shape. Never let both DWM and the region round the same window (see `docs/POPUP-EDGE-FIX.md`).
  A GDI region cannot be anti-aliased, so these corners are slightly stepped; that is a technique limit, not a bug.
- The standard acrylic backdrop turns flat grey when its window is inactive: popups use `AlwaysActiveAcrylic`.
- A popup that must not steal focus: `SW_SHOWNOACTIVATE` (+ `WS_EX_NOACTIVATE` when it should never be activated at all). One that must be
  typeable only uses `SW_SHOWNOACTIVATE`, so the first click activates it.
- `NumberBox` with `SpinButtonPlacementMode="Compact"` has tiny arrows that are not clickable and a flyout that stays open: use `Inline`.
- Running the helper from the build folder locks `MarktLauncher.exe`: `dotnet clean`/rebuild then deletes the `.runtimeconfig.json` but not the locked exe, and the
  next start shows "You must install .NET Desktop Runtime". Not a real missing runtime. End `MarktLauncher` in Task Manager (or pick another start mode) before cleaning;
  an installer/updater must stop the helper before replacing files.
- The thin white outline round a popup was TWO outlines, and that is why the first two fixes failed. Ours was a 1px glass edge
  (`GlassPanelBorderBrush`, removed in v0.12.0). Windows' was its window line drawn in the leftover NON-CLIENT frame band: a region
  can never hide it, because the region is clipped to the window, not to the chrome. Removing the frame style bits **and** calling
  `SetWindowPos(... SWP_FRAMECHANGED)` fixed it; `DWMWA_BORDER_COLOR` alone did nothing. Full write-up: `docs/POPUP-EDGE-FIX.md`.
- NavigationView centres the icon for the full compact pane width: giving the items a side margin in compact mode pushes the icon off
  the middle of its selection pill. Side margins only in expanded mode (done in `Nav_DisplayModeChanged`).
- Do not put `MaxWidth` on a StackPanel inside a ScrollViewer (content got pushed off the right edge when maximised).
- Do not use a custom ListView as navigation (compact mode looked wrong: off-centre, rectangular selection); use NavigationView.
- A NavigationView pane header is not shown in compact mode.
- Never rely on a small grey status line for results of buttons: use the InfoBar.
- Page result text, validation and exceptions of async-void handlers must always be caught and shown.

---------------------------------------------------------------------------------------------------------------------------------

## 14. Local data (per user, nothing leaves the PC except what sections 9 and 12 describe)

`%LOCALAPPDATA%\Markt\`
- `settings.json` Trakt settings (Client ID, proxy, relay, BypassSni/BypassAuto)
- `trakt-token.bin` sign-in token (DPAPI, this Windows user only); `relay-key.bin` (DPAPI) if a relay is used
- `app-settings.json` window/engine settings (`MarktSettings`: MinimumMinutes 15, TrackStreams, MinPlayedFraction 0.5, Extensions,
  WatchedFolders, ShowNotifications, CloseToTray, IdentifyMode, ShowArtwork, HeroPicture)
- `identities.json` remembered file -> Trakt item (and ignored files)
- `pending.json` finished items not yet delivered
- `offline-watches.json` videos watched without a connection, waiting for the person to confirm (file names; never sent)
- `history.json` what was recognised (last 500; titles and ids, never paths)
- `playlinks.json` where each History item was last played from (full path or stream address, for the Play button; local only, newest 500)
- `profile.json` last known Trakt name and picture address (shown instantly at start; refreshed from Trakt with retries)
- `cache\images\*` pictures (30 days), `cache\season-index.json`

---------------------------------------------------------------------------------------------------------------------------------

## 15. Tools

`dotnet run --project tools\Markt.TraktTool -- <command>`: `setup`, `login`, `whoami`, `profile` (user id and picture address), `picture [url]`
(header test), `refresh`, `identify "<file name or stream URL>" [--minutes N]`, `logout`, `diagnose` (network analysis), `probe`,
`set-proxy`, `set-relay`, `set-bypass on|off|auto`.
`dotnet run --project tools\Markt.Run -- [--streams] [--min-minutes N] [--min-played P] [--folder PATH]... [--wait-seconds N] [--save]`.
`dotnet run --project tools\Markt.Probe` prints what PotPlayer reports.

---------------------------------------------------------------------------------------------------------------------------------

## 16. Privacy rules (keep)

- Searches send only a title. Playback updates send only a Trakt id and progress. File names, folders, paths, links, subtitles and audio are
  never sent. Pictures are requested by Trakt id only. No analytics, no crash upload, no Markt server.
- Stream tokens are stripped from remembered keys; the history file stores titles/ids only.
- The Client ID is not a secret but must not be shared as if it were the user's login; tokens are DPAPI-protected.

---------------------------------------------------------------------------------------------------------------------------------

## 17. Key addresses

| What | Address |
|---|---|
| Trakt API | https://api.trakt.tv/ (docs: https://trakt.docs.apiary.io, https://developer.trakt.tv) |
| Create / manage a Trakt app | https://trakt.tv/oauth/applications |
| Device sign-in page | https://trakt.tv/activate |
| Trakt picture servers | https://media.trakt.tv/ |
| PotPlayer | https://potplayer.daum.net (registry vendor key `Daum`) |
| Optional relay (unused) | Cloudflare Workers, see docs/RELAY.md |

---------------------------------------------------------------------------------------------------------------------------------

## 18. Version history (zips delivered)

v0.2 playback + identification foundations, v0.3 Trakt client, v0.3.1 core engine, v0.4.x console runner, network diagnosis and the
handshake-splitting fix, scrobble rules, v0.5.x pending queue, status presenter, host, v0.6.0 first window, v0.7.0 glass window + TMDB
artwork (replaced), v0.8.0 Trakt-id pictures + history store + History page, v0.8.1 picture User-Agent fix and diagnostics, v0.9.0 Connection
page, v0.9.1 Settings-style layout and Connection fixes, v0.9.2 profile overlay, poster pop-up, live search, this handbook, v0.15.2 lock window size, .gitignore, CHANGELOG, v0.15.1 History watched/unwatch per item, offline review window, v0.15.0 short looks, offline watches, History "Mark as watched", glass cards, new start size, silent default start mode, fast re-open fix, v0.14.0 radio-button start mode, automatic "Open with" with PotPlayer's own icons, first-run recommendation, `build/publish.ps1`, v0.13.0 start modes (shortcut / background helper / always on), v0.12.0 launcher, single instance, tray start, Integration page, spin-button and popup-outline fixes, history poster hover ring, v0.11.0 quick identify popup / notify mode, glass notification with poster, profile hover, About page, v0.10.0 tray icon + popup notifications, first-run guide, profile
picture pop-up, saved profile with retries, navigation icon centring.

---------------------------------------------------------------------------------------------------------------------------------

## 19. Decisions and things rejected

- **No resident service / startup entry / admin tricks.** Lifecycle = a wrapper launcher registered per user (shortcut / file association in
  HKCU); IFEO debugger hijack and scheduler event triggers were rejected (admin, antivirus, fragility).
- **Clean-room**, not a fork of the GPL-3.0 "potrakt".
- **Own Trakt app per user**, no shipped Client ID/secret; device flow with Client ID only.
- **TMDB for posters was tried and removed**: it needs another account/key (hard to obtain), and low-quality tiny images were stretched.
  Trakt's own picture addresses replaced it. Some leftover `TmdbId` fields remain in records (harmless, unused).
- **Audio-sample identification rejected**; hash-based lookup is the planned optional fallback.
- **Two floating glass panels** (from a design mock-up) were built and then reverted to the Windows Settings layout; "more glass" ideas can
  return as a "Window material" option (acrylic / thinner acrylic / Mica / solid). Acrylic turns grey when the window is not focused.
- **A strict Client ID pattern** was an own goal: all buttons silently stopped. Validate minimally.
- **Self-contained unpackaged exe** chosen to avoid installing the Windows App Runtime; MSIX needs certificates.

---------------------------------------------------------------------------------------------------------------------------------

## 20. Known limitations

- Not compiled/run by the author of the code; everything is verified only by the user's runs (tests: libraries only).
- `media.trakt.tv` picture addresses are unofficial and may change. PotPlayer's WM_USER protocol is undocumented and may change per build.
- Only the 64-bit PotPlayer registry list is verified for paths; streams give URLs.
- Slow connections can stall polling while a Trakt call runs (a background send queue would fix it).
- No tray icon or popup notifications yet (logic exists); no launcher integration; no installer.

---------------------------------------------------------------------------------------------------------------------------------

## 21. Roadmap (in the order the user has been approving)

1. (done in v0.10.0 / v0.11.0, needs the user's verification) tray icon, glass popup with poster, quick identify popup / notify mode.
2. (done in v0.12.0, needs the user's verification) **Launcher integration**, see section 24. Still to do: a self-contained single-file publish of the launcher,
   an installer (no service, no startup entry, no admin) and a licence review for GitHub.
3. Installer + in-app updates (see section 23). `build/publish.ps1` makes a portable, self-contained folder + zip (unverified until the user runs it); an installer and a
   GitHub release page come next. Before the first push: a `.gitignore` (bin, obj, .vs, artifacts, *.user) and a licence file. Settings pages: identity-memory editor, data deletion, "Window material" option.
4. Optional, off by default: file-hash lookup, MediaInfo embedded title, subtitle analysis, OCR, local AI.
5. Background send queue; slimmer self-contained size; verify Windows App SDK 2.x unpackaged behaviour on other machines.

---------------------------------------------------------------------------------------------------------------------------------

## 22. Glossary and a prompt to resume in a new chat

- **Scrobble**: tell Trakt "started / paused / stopped watching X at N%".
- **Client ID**: public identifier of the user's own Trakt app. **Device code**: short code entered at trakt.tv/activate to authorise.
- **SNI**: the site name sent in clear in the TLS handshake, which some networks use to block; "splitting" sends it in two pieces.
- **Identity**: the resolved Trakt target (movie, or episode with show id, season, episode) plus titles.
- **Hero**: the big status card on the Dashboard.

Prompt for a new chat: *"This is the Markt project (PotPlayer -> Trakt, C#/.NET 8, WinUI 3). Read docs/DEVELOPMENT.md in full first, especially sections
2, 7, 9, 12, 13 and 19. You cannot compile; deliver changed files as a future-dated zip and tell me the exact steps to run. Here is my latest
`dotnet test` output / error list: ..."*

---------------------------------------------------------------------------------------------------------------------------------

## 24. Launcher and integration (v0.12.0)

Goal: Markt runs ONLY while PotPlayer runs, with no service and no startup entry. So Markt is started by whatever starts PotPlayer.

- **`MarktLauncher.exe`** (`src/Markt.Launcher`, a tiny WinExe, no window): finds PotPlayer (`PotPlayerLocator` in `Markt.PotPlayer`: the path chosen in
  `app-settings.json` > `PotPlayerPath`, a running PotPlayer, the registry `App Paths` entry, the usual install folders), starts it with the
  arguments it was given (the video), then starts `Markt.App.exe --tray` unless Markt already runs, and exits. If it cannot find something it says
  so in a plain message box. It reads only `PotPlayerPath` from `app-settings.json` (no dependency on Markt.Core).
- **Single instance**: Markt holds the named mutex `Local\Markt.App` for its whole life (that is how the launcher knows it runs). A second copy sets the
  named event `Local\Markt.App.Show` (the first copy then shows its window) and quits. (`SingleInstance.cs`.)
- **`--tray`**: Markt starts hidden (tray icon only; engine running). If Trakt is not set up/signed in, the window shows itself (setup needs the person).
  Markt exits by itself when PotPlayer closes (`ExitApp`), which is also how the "runs only while PotPlayer runs" rule is kept.
- Finding Markt from the launcher: `Markt.App.exe` next to `MarktLauncher.exe` (installed), else the path Markt wrote to `%LOCALAPPDATA%\Markt\app-path.txt`
  at its last start (development). The Integration page finds the launcher the other way round (next to Markt, else `src\Markt.Launcher\bin\...`).
- **Integration page** (window): the start mode (three radio buttons, section below), PotPlayer location (Browse / Automatic), launcher location, and, only in the
  "Open with / shortcut" mode, a **Create** button for the shortcut "PotPlayer (with Markt)" (desktop and Start menu, via WScript.Shell, icon = PotPlayer's) and a
  link to Windows' default apps. **"Open with" is automatic**: in the shortcut mode Markt registers it (and refreshes it at every start and when the file types or
  the PotPlayer path change: `SyncOpenWith`), in the other modes it removes it. Windows does NOT let a program make itself the default for a file type (the UserChoice
  hash), so the person chooses "Open with > Always" once; leaving the shortcut mode after that makes Windows ask again, and the page says so.
- **"Open with" registration** (`LauncherRegistration`, HKCU only): `Applications\MarktLauncher.exe` (FriendlyAppName "PotPlayer (with Markt)") plus one program id per
  video type, `Markt.PotPlayer.<ext>`, because only a program id carries a per-type icon; each is listed through `HKCU\Software\Classes\.<ext>\OpenWithProgids` (an empty
  REG_NONE value). The **icon of each type is PotPlayer's own**: `PotPlayerIcons` reads the `DefaultIcon` of PotPlayer's program id for that type (the one Windows opens it with, the
  class default, the OpenWithProgids entries, the usual `PotPlayerMini64.<ext>` name, `Applications\PotPlayerMini64.exe`), skipping Markt's own ids (their icon is only a copy),
  and falls back to PotPlayer's program icon. Because it is read from the registry at every sync, a new PotPlayer version's icons are picked up without a Markt update. Explorer is
  told (`SHChangeNotify`) only when something actually changed.
- Limits: Markt only tracks PotPlayer sessions that were started through the launcher (shortcut / Open with) or while Markt is already running. PotPlayer
  started directly is not noticed (a resident watcher was deliberately rejected). A second launch within ~2 s of PotPlayer closing can meet a Markt that
  is just exiting (rare). The launcher is a framework-dependent .NET 8 program: end users without the .NET 8 runtime need a self-contained, single-file
  publish of it (an installer task).

**Start modes (v0.13.0)**: `MarktSettings.StartMode` (`StartModes`), chosen on the Integration page.
- `launcher` (default): everything above. Nothing runs in the background.
- `watch` ("Automatically when PotPlayer starts"): HKCU `Software\Microsoft\Windows\CurrentVersion\Run` value `Markt` = `"MarktLauncher.exe" --watch`.
  The launcher then runs as a tiny helper (`Watcher.cs`): the named mutex `Local\Markt.Watcher` keeps it to one copy; every 3 s it checks
  `PotPlayerLocator.IsRunning() && !MarktStarter.IsRunning()` and starts `Markt.App.exe --tray` (pausing 60 s after a failed start); it quits
  when the window sets `Local\Markt.Watcher.Stop`. The window starts it immediately when the mode is chosen. Markt still exits with PotPlayer,
  and the helper starts it again the next time PotPlayer appears (it keeps looking, so there is no race with a Markt that is just exiting).
- `always`: the Run value is `"Markt.App.exe" --tray`. Markt does not exit when PotPlayer closes: `RunHostAsync` waits for PotPlayer with a
  10-year timeout and, when it closes, queues a fresh `ConnectHostAsync` (queued, not awaited: the restart waits for the task that queues it).
- In `watch` and `always` the Shortcut and "Open with" rows are disabled (Markt starts by itself). Windows lists the entry under
  Settings > Apps > Startup, where the person can also switch it off (the mode shown in Markt does not notice that: known gap).
- The start mode is chosen with **radio buttons, not a drop-down**: a focused ComboBox changes its selection when the mouse wheel turns over it, which silently switched the mode while
  scrolling. (The Notifications page's "When a video needs your help" uses radio buttons for the same reason. The Connection method and Dashboard picture drop-downs still are ComboBoxes.)
- **Default (changed in v0.15.0)**: `watch` is the default and is switched on **silently** the first time Markt runs while `StartModeChosen` is false (the user decided: the other
  modes need set-up, so they should not be the default). The recommendation bar was removed. Markt also starts the helper itself (`EnsureHelper`) whenever it is opened in `watch`
  mode and the helper is not running (it was ended in Task Manager).
- **Why not a .bat file** (asked by the user): a batch file can start both programs, but it cannot WAIT for PotPlayer to start, because Windows has
  no per-user "when program X starts" hook. The mechanisms that react to a process starting (Image File Execution Options, a Task Scheduler event
  trigger on process creation, which also needs process-creation auditing, a permanent WMI event subscription) all need administrator rights and
  are fragile; the rest need a resident process. So `watch` uses the smallest resident process possible (a poll every 3 s, no window, no
  work in between) and `launcher` uses none. The helper's memory use has not been measured.

---------------------------------------------------------------------------------------------------------------------------------

## 25. v0.15.0 (all unverified until the user runs it; the libraries' tests were run by the author in a Linux sandbox, the window cannot be)

- **Window size**: `SetStartSize` in `MainWindow`: 1000 x 940 DIP (was 1160 x 800), scaled by the display's DPI, at most 96% of the work area, centred. The navigation pane keeps its width, so the page
  is narrower and taller (closer to a poster's shape). Nothing about the posters changed.
- **Glass cards**: `GlassCards.cs` (from another assistant's older version, unchanged) puts a magnified `CompositionBackdropBrush` behind a card. `SettingRow` has an empty `GlassLayer` (behind the
  text, because the visual goes on top of the element it is given) plus a thin tint (`GlassOverPictureBrush`); used by "Trakt synchronization" and "Status" while a picture shows. Whether the backdrop
  brush really samples the poster (and not only the desktop) can only be seen by running it; `%LOCALAPPDATA%\Markt\glass-diag.txt` records each attempt. The older version's Win2D reference and
  `lens-map.png` were NOT taken over (this file does not use them).
- **History "Mark as watched"**: `HistoryRow` button; `ManualWatchService` posts `sync/history` with "now" and sets exactly that entry to "Marked as watched" (`HistoryStatus`). Entries already
  watched show a disabled "Watched" button.
- **Short looks** (Tracking page): `IgnoreShortLooks` (**off by default since v0.15.1**) + `ShortLookMinutes` (5; minimum 1, enforced in the UI and in `ToScrobble`). `ScrobbleCoordinator` holds every start/pause/stop back from Trakt until the video has been *played*
  (not seeked) for that long (at most a quarter of a short video). Everything the person sees is unchanged: the coordinator still raises "syncing" and the toast. Closing earlier sends nothing, so
  nothing reaches "continue watching".
- **Offline watches** (Notifications page toggle `TrackOffline`, on): identification no longer gives up after 8 tries; it retries every 30 s until the video ends (a connection that returns mid-video
  is picked up). A video that ends unidentified *because Trakt was unreachable*, with >= 80% reached and the played-fraction guard met, is noted in `offline-watches.json` (file name, never sent
  anywhere except as a search title later). When Trakt can be reached, `OfflineReconciler` (a loop in `MarktHost.RunAsync`, paused while a video is being identified) runs each note through
  `IdentificationService.IdentifyAsync(..., remember:false)`; what Markt found by itself (auto/remembered) is shown in `OfflineConfirmWindow` ("Mark as watched" / "Decline"); a pick the person made in the
  search popup needs no second question. Confirmed: remembered, added to `pending.json`, delivered with the ORIGINAL time (duplicate check as for any pending item), shown in History at that time.
  Declined: dropped. Closed three times without an answer: dropped. Notes older than 60 days are dropped.
- **Re-opening quickly** (Open with / shortcut mode): when PotPlayer closes Markt waits up to 2 s and, if PotPlayer is running again, restarts its engine instead of quitting; when it does quit it releases the
  single-instance mutex first so a launcher can start a new copy at once (`SingleInstance.Release`).
- **Connection page**: the Trakt account row shows the profile picture instead of the icon (`SettingRow.SetPicture`).
- **Network**: pooled HTTP connections live at most 2 minutes, so a connection that died while the network was off is never reused. A Test that stays "dead" after the network returned has not been
  diagnosed (the launcher does no networking); if it happens again, send the Activity page text.

---------------------------------------------------------------------------------------------------------------------------------

## 23. Updates and installer (NOT built; design notes so the next step does not start from zero)

Wanted: an "Update" button on the About page that downloads the new version inside the app (no browser, no GitHub page) and applies it by
simply restarting Markt, with no installer wizard. Why it is not built yet: there is no published repository or release process, no install
layout (the app currently runs from Visual Studio), and the launcher is not integrated. Building an updater before those exist would be dead code.

Design to follow once the repository is public:
1. Releases on GitHub: one zip per version (self-contained win-x64 build) plus its SHA-256. The app asks `GET https://api.github.com/repos/<owner>/Markt/releases/latest`
   (unauthenticated, rate limited) over the same network path as Trakt (handshake workaround/proxy), compares with `AppInfo.Version`.
2. Download into `%LOCALAPPDATA%\Markt\updates\<version>\`, verify the SHA-256, never run anything that was not verified.
3. A running exe cannot replace itself: install into versioned folders (`...\Markt\app-<version>\`) and let the launcher start the newest one,
   or stage the update and swap on the next start. "Restart to update" then needs no wizard and no admin rights (per-user install).
4. Candidate to evaluate instead of hand-rolling: **Velopack** (open-source installer + updater for .NET apps, GitHub Releases source, per-user,
   delta updates). Unverified for a self-contained unpackaged WinUI 3 app; try it on a throw-away build first.
5. Set `AppInfo.RepositoryUrl` (About page button) when the repository exists.

## 26. v0.15.1 (user feedback on v0.15.0; unverified WinUI parts as before)
- **Window size**: first size is now 1100 x 850 DIP (v0.15.0's 1000 x 940 was too big), never more than 90% x 88% of the work area. `SetStartSize()`.
- **History "Watched" is per item.** `HistoryStore.SetStatus(entry, ...)` changes *every* entry of the same Trakt item; `RecordIdentified` gives a new entry the status Watched
  if any earlier entry of that item is Watched; `HistoryStore.IsWatched(entry)`. The History page uses it, so a replayed episode keeps its "Watched" button.
- **The Watched button is pressable.** Pressing "✓ Watched" calls `ManualWatchService.MarkNotWatchedAsync` -> `ITraktHistory.RemoveLatestAsync` ->
  `TraktApiClient.RemoveLatestFromHistoryAsync`: it reads the newest play (`GET sync/history/{type}/{id}?limit=1`), removes that one play by its history id
  (`POST sync/history/remove {"ids":[..]}`) and asks again whether any older plays remain (`UnwatchResult.StillWatched`; then the item stays Watched). Only the newest
  play is removed on purpose, so someone who watched a film twice keeps the first watch.
- **Activity**: "Last successful synchronization" is a compact bordered row (not a `SettingRow`, whose minimum height left empty space).
- **Short looks**: off by default; minimum 1 minute (an "on" with 0 would mean "off", so the box cannot go below 1).
- **"Counts as watched after"** is *really played* time: 1% of a 170-minute film is about 1.7 minutes of actual playing; jumping ahead does not count. When a video watched
  offline is not noted, the Activity log now says why (`OfflineRules.WhyNotKept`). The earlier test "didn't work" is most likely this (not enough real playing time); not proven.
- **Offline review window** (replaces the corner popup): `OfflineConfirmWindow` is centred on screen (corner = other notifications), titled "Confirm what you watched offline",
  with one `OfflineCard` per video: when, the file name in its own box, then either "Markt thinks this was: ..." with **Confirm / Decline**, or the search question
  (`IdentifyPanel(offline: true)`: search box, live results with posters, Confirm / Decline / Ask me later). `OfflineReconciler.RunOnceAsync` now processes all notes
  **concurrently** (delivery to Trakt is serialised) so all cards appear together. `IOfflineConfirm.PromptFor(watch)` routes the search question to the card instead of
  the live popup (`IdentificationService.IdentifyAsync(..., promptOverride)`); `Declined` drops the note without ignoring the file. "Ask me later" cancels the open questions,
  the notes stay. `_episodeCache` is a `ConcurrentDictionary` for this.
- Not done: no "search instead" button on a Confirm card (Decline it; the note is dropped). The `Window material` option is still open.

## 27. v0.15.2
- **Lock window size** (Notifications page): `MarktSettings.LockWindowSize` + `LockedWindowWidth/Height` (pixels). Turning it on stores the window's current size (restoring it first if
  maximised); `ApplyWindowLock()` sets `OverlappedPresenter.IsResizable/IsMaximizable = false` and, at start, resizes to the stored size (never larger than the work area). It overrides `SetStartSize()`.
- Added `.gitignore` (bin, obj, artifacts, .vs, *.user, settings/token files) and `CHANGELOG.md`. Still open before the first push: a licence (the owner must choose), `AppInfo.RepositoryUrl`.

## 28. v0.15.3
- Nav item/page "Notifications" -> "General and notifications" (tag is still `notifications`); the page has a "General" section (keep running, lock window size, dashboard picture) and a "Notifications" section.
- Defaults: `MinPlayedFraction` 0.8, `TrackStreams` true (people who already have `app-settings.json` keep their saved values). Default start size 1146 x 871 DIP (the owner's locked size in pixels, assumed 100% scaling).

## 29. v0.15.4
- **History buttons ask Trakt first.** `ManualWatchService.RefreshWatchedAsync` asks Trakt (`GET sync/history/{type}/{id}?limit=1`, `ITraktHistory.IsWatchedAsync`) about every item in the list (newest first,
  max 40 per pass, one at a time, each item once per session: `IsChecked`). Items already watched on any device become "Watched". Until answered, the button shows "Checking Trakt..." (disabled);
  an item Trakt could not be asked about counts as checked. Marking/unmarking also counts as checked. UI: `CheckWatchedOnTraktAsync` in `MainWindow`.
- **Default window size** is 912 x 696 DIP (= 1140 x 870 px at 125% scaling, the owner's choice), so it looks the same at every scaling. The width is just above `ExpandedModeThresholdWidth` (900), where the navigation pane would shrink.
  The locked size (`LockedWindowWidth/Height`) is in pixels and only used while "Lock window size" is on.



## 30. v0.16.0 (publishing)
- The old README moved here (`docs/DEVELOPMENT.md`); `README.md` is now the public project page. `LICENSE` is MIT, copyright 2026 x2Boy.
- **Built-in Trakt app**: `AppInfo.DefaultClientId` (the DEVELOPMENT app: author + up to 16 invited people; replace with the PRODUCTION Client ID after Trakt approves "Production access" and before any public release). The Connection page no longer asks for a Client ID: `AppInfo.EffectiveClientId(typed)` uses what the person typed (advanced, optional) or the built-in one. Markt needs no client secret (device-code sign-in).
- **About page**: repository link (`AppInfo.RepositoryUrl` = https://github.com/x2Boy/Markt), "Give it a star" with a star burst (`StarBurst()`, opens the repository), the independent-project notice, and "Support Markt" with copy buttons (`DonationAddresses`; all addresses were checked offline for format and checksum: EVM EIP-55, Solana, TON, Tron, Stellar, Bitcoin bech32; the NEAR name was not checked).
- Still to do: installer + in-app update (Velopack planned), Production access request, first public release.
- **QR codes** (v0.16.1): `Markt.Core/QrCode.cs` is a self-written QR encoder (byte mode, level M, versions 1-10, up to 213 bytes). Checked by decoding its output with OpenCV for URLs, wallet addresses and 150/200-character strings (all decoded correctly). `Markt.App/QrImage.cs` draws it. The sign-in dialog shows a QR of `verification_url` (plain, not with the code appended, because prefilled-code URLs were not verified); the About page has a "QR" button on each support address.
- **v0.16.2**: the support addresses are inside one `Expander` ("Support Markt") with a coin icon per address (`CoinIcon.cs`: simplified discs in each coin's colour, EVM = three overlapping discs; not official logos). The star effect is `StarField.cs`: on `PointerEntered` stars drift and dance over the whole window (transparent `StarLayer` canvas over the root grid), on click they burst away and vanish, on `PointerExited` they fade. **App icon plumbing**: put `Markt.ico` (multi-size) and `Markt.png` in `src/Markt.App/Assets/`; `Markt.App.csproj` and `Markt.Launcher.csproj` use it as `ApplicationIcon` when it exists, `MainWindow.ApplyAppIcon()` sets the window/taskbar icon and the title-bar logo. The tray icon is still the drawn coloured circle.
- Trakt note: a Development app can be authorised only by its owner and up to 16 invited testers ("Members" tab); everyone else gets "This app is still in development". Request Production access before a public release.

- **v0.16.3**: icons. `src/Markt.App/Assets/`: `Markt.ico` (from "main logo", 16-256), `markt-symbol-white.png`/`-black.png` (title bar, picked in `ApplyThemedPictures` by theme), `github-white.png`/`-black.png` (About row via `SettingRow.SetIconImage`), `Coins/*.png` (128 px discs, all shown at the same size by `CoinIcon`, EVM = eth/base/bnb overlapped). `src/Markt.Launcher/Launcher.ico` is the launcher icon. `TrayIcon.cs` paints the symbol's 32x32 shape (`SymbolShape`, base64 alpha) in the status colour. All `Assets\**\*.png` are copied to the output folder.

- **v0.16.4**: `trakt-white/black.png` for the Trakt row; `Launcher.ico` replaced; tray icon = the black symbol (`Symbol`, RGBA 32x32) plus a status dot (none for gray); `FitMiddle` in MainWindow shortens donation addresses to `start...end` to fit the width.

- **v0.16.5**: `PlayedLedger.cs` (`IPlayedLedger`, `InMemoryPlayedLedger`, `JsonPlayedLedger` -> `played.json`). `ScrobbleCoordinator` takes an optional ledger: played time = earlier really-played seconds of that item + this session's forward progress; PotPlayer's resume position no longer counts when a ledger is given (without one the old resume credit is kept, for the old tests). Cleared when the item is recorded as watched. Files starting from a resume position with no ledger entry get no credit.

- **v0.17.0**: Velopack. `Program.cs` is the entry point (`DISABLE_XAML_GENERATED_MAIN`, `StartupObject`), it calls `VelopackApp.Build().Run()` first. `Updater.cs` wraps `UpdateManager` + `GithubSource(AppInfo.RepositoryUrl)`; the About "Updates" row and `AutoCheckForUpdatesAsync` (45 s after start, then every 12 h, setting `CheckForUpdates`) are in `MainWindow.xaml.cs`. Install update: stop the `--watch` helper, release the single-instance mutex, dispose the tray icon, `ApplyUpdatesAndRestart`. Pack id `MarktApp` (installs to `%LOCALAPPDATA%\MarktApp`, separate from the data folder `%LOCALAPPDATA%\Markt`). Not compiled in the sandbox (WinUI/NuGet unavailable): first build on Windows may need small fixes. See `docs/RELEASING.md`.

- **v0.17.1**: `AppInfo.DefaultClientId` is the PRODUCTION Client ID (granted 2026-12-11). `RetiredClientIds` lists the two old Development IDs; a saved one is ignored (`AppInfo.IsBuiltIn`), so testers fall back to the built-in ID. Tokens from the old app do not refresh under the new ID: the person presses Connect again.

- **v0.18.0**: Connection routing. `Markt.Trakt`: `ProxyEndpoint` (type + host + port, `Build`/`TryParse`/`Validate`), `ProxyDetector` (Windows proxy, then real SOCKS5/HTTP handshakes on common local ports), `TraktRoute`/`RouteCache` (`%LOCALAPPDATA%\Markt\route.json`, fresh for 3 h and the same Windows boot), `RouteProbe`/`RouteService` (normal, split, relay probed at once, first in that order wins), `RelayMediaHandler` (posters through the relay `/media/`). The launcher helper (`Watcher`) spawns `MarktLauncher.exe --probe` (`ProbeRunner`) 20 s after it starts and every 3 h, so the helper stays small and nothing runs per video. `MarktHost.StartAsync` reads the cache (probes inline only when stale); Always-on mode refreshes in-process. `ImageCache` no longer remembers failures (only 404/410 for 10 min) and retries; `ArtworkService.LoadHeroAsync` retries in the background. `TrayRules.HideOnClose` decides tray vs quit on close.

- **v0.19.0**: History page. Play button (`HistoryRow.PlayClicked` -> `MarktHost.Play` -> `PotPlayerPlayer.Play`): the location comes from `PlayLinkStore` (`playlinks.json`, written when `Identified.Location` is reported; falls back to a file or stream in `identities.json` for older items). `PotPlayerPlayer` accepts only a drive/UNC path that exists or a stream address with an allowed scheme, and starts PotPlayer with one argument and no shell. Setting `UniqueHistory` (General page): `HistoryStore.Items(entries, unique)` collapses the list at display time only (latest play per item, with the play count); nothing is deleted. `Clear history` also clears `playlinks.json` (`MarktHost.ClearHistory`).
