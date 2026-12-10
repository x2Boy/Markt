# Markt: Architecture & Research Notes (draft v0.1)

## Research findings
1. **PotPlayer has no official API.** The practical interface is a private Win32 protocol:
   `SendMessage(hwnd /*class PotPlayer64*/, WM_USER=0x400, code, 0)` with codes
   0x5002 total ms, 0x5004 current ms, 0x5006 status (-1 stopped / 1 paused / 2 running).
   Confirmed by three independent sources (AHK library, ld3l/PotPlayerControl, HijasT/potrakt).
   Position IS available from the player, so wall-clock estimation is unnecessary. Caveat:
   undocumented, so it must be verified per PotPlayer build and guarded with fallbacks.
2. **No message returns the file path.** The window title carries the file name only. Full path
   must come from another source. Candidates (to prototype in Phase 1b, ranked by robustness):
   a) PotPlayer's own settings/recent-file list (INI/registry) cross-referenced with the title;
   b) UI Automation on the playlist/info panel; c) launcher-supplied path (when our launcher
   starts PotPlayer with the file as argument we know it exactly).
   Never use handle enumeration/injection (violates your fragility rule).
3. **HijasT/potrakt** (Python, GPL-3.0): same WM_USER polling, guessit parsing, Trakt PKCE,
   per-user client ID. Useful reference only; GPL-3.0 means copying its code would force our
   license to GPL-3.0. Plan: clean-room, no code reuse.
4. **Trakt scrobble semantics**: start / pause / stop; stop with progress >= 80% marks watched,
   below 80% is stored as paused playback. 80% is server-enforced and not configurable.
   Seeking: send corrected progress with the next start/pause (never accumulate).
5. **Trakt auth**: PKCE needs only a Client ID. A shipped public Client ID is acceptable
   (no secret). Needs your decision (Q3 below).

## Lifecycle design (must run only while PotPlayer runs)
There is no OS facility to start a process on another process's launch without a resident
watcher or admin-level tricks (IFEO debugger hijack, process-audit event triggers). Options:
- **A. Wrapper launcher (recommended)**: MarktLauncher.exe, registered per-user via
  HKCU as the shortcut and video file-association handler. Starts PotPlayer with the original
  args, hosts the companion, exits when PotPlayer exits. No admin, no service, no autorun.
  Limitation: launching PotPlayer.exe directly (bypassing our shortcut/association) won't start it.
- **B. IFEO Debugger key** transparently intercepts every launch, but needs admin, is flagged
  by AV, and breaks if the key is misconfigured. Not recommended.
- **C. Task Scheduler event trigger** needs process-creation auditing (admin + policy). Rejected.
Single instance via named mutex; attach-if-already-running; exits when PotPlayer window gone.

## Layers
Playback (this commit) -> Identification -> Trakt -> UI/DB. Each a separate project; PlaybackMonitor
is a pure state machine tested with synthetic snapshots.

## Decisions since v0.1
- Name: Markt. Separate project, clean-room (no Potrakt code; it is GPL-3.0).
- Markt ships its own Trakt Client ID (a public identifier); users may enter their own. Secrets go to Windows Credential Manager.
- Full file path: from our launcher when it opens the file, else PotPlayer's registry list
  (HKCU\Software\Daum\PotPlayerMini64\RememberFiles, values "positionMs=path"), verified on 1.7.23165.
- Noise control: ignore videos under a minimum length (default 15 min), per-extension toggles, optional watched
  folders, online streams never tracked. Unidentified files ask once; the answer is remembered per file, and the
  next unidentified file in the same folder is pre-suggested as the next episode (never auto-accepted).
- Sample-based identification: audio-to-movie recognition services are music-oriented, so no honest 99% claim
  can be made. Optional lookup by file hash (OpenSubtitles-style: only a 64-bit hash + size leave the PC) is the
  planned online fallback, off by default; accuracy only for known releases. To be verified in Phase 5.

## Status
Phase 1 code written but NOT compiled or run (no .NET SDK in the authoring sandbox).
Build: `dotnet new sln -n Markt && dotnet sln add src/**/*.csproj tests/**/*.csproj && dotnet test`
