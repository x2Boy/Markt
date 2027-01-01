# Changelog

## 0.19.1
- Fix: Markt could get stuck in a loop on the History page and fill the RAM (several GB). When Trakt's answer for an item could not be read (an error page, a dropped connection and similar), the page asked again at once, forever, rebuilding the whole list with posters every time. Each item is now asked about once; a failing item counts as asked, the check makes a few passes at most, and the list is rebuilt afterwards without starting another check. Rebuilds are also merged into one and are not started while Markt is closing.
- Fix: the Play button of a stream was greyed out. (1) The page rebuilt itself a moment before the address was saved; the address is now saved first. (2) Streams with a common name (master.m3u8, index.m3u8...) match several addresses in PotPlayer's list, and Markt then saved none; it now saves the most recent one for the Play button only (never used to identify). (3) Markt now also reads PotPlayer's .ini list and its saved playlist (not only the registry) to find a stream's address. (4) The button is no longer greyed out: when no address was saved a short popup says so, and the log says so.

## 0.19.0
- History: a Play button beside "Mark as watched" opens the item in PotPlayer again, a stream as a stream (with its full address as it was last played). PotPlayer carries on from where you left it, if its "remember playback position" is on. The button is greyed out for older items until they have been played once more.
- General: "Show each episode or movie once in History". On, every item is listed once with its latest play and moves to the top when played again (with how many times it was played); off, every play is listed as before. Nothing is deleted, so you can switch back.

## 0.18.0
- Cloudflare relay as a connection option (Connection > Connection method > "Use my Cloudflare relay"), with a "Generate key" button and a tutorial button that opens the step-by-step guide (docs/RELAY.md). Posters also go through the relay, and the Worker caches them.
- Automatic mode now tries: normal, then the split handshake, then your relay (only if you set one up). The check is NOT done when a video starts: the launcher helper starts a short `--probe` process after Windows starts and about every 3 hours, and Markt reads the saved result (`route.json`). Always-on mode re-checks by itself.
- Proxy: choose the type (Auto-detect, HTTP, HTTPS, SOCKS5, SOCKS4) and type the address and port in separate boxes (127.0.0.1 and 1080 by default). Auto-detect finds the active Windows proxy or a local one. The proxy and relay you typed are remembered when you switch to another method and back.
- Fix: posters that failed once on the dashboard were never retried (a failed download was remembered for 6 hours). Failures are no longer remembered, downloads retry, and the dashboard poster keeps trying in the background. Popups wait up to 4 seconds for their poster.
- Fix: Markt opened by hand with nothing playing stayed in the tray after closing. It now quits unless Always-on mode is chosen or PotPlayer is running.

## 0.17.1
- Trakt granted Production access: Markt now connects with its own Production Client ID, so anyone with a Trakt account can sign in. Press Connect once more after updating (the old test sign-in belongs to the old app).
- About and Privacy pages carry Trakt's required notice and mention the GitHub update check. The Trakt logo is no longer used.
- Theme: General > Theme lets you follow Windows, or always use Light or Dark. All Markt windows and popups follow it, including the title-bar buttons.

## 0.17.0
- Installer and automatic updates (Velopack, GitHub Releases): About > Updates shows when a new version is available and "Update and restart" installs it. "Check for updates" on the General page switches the background check off.
- New `Program.cs` entry point (needed by the updater), `build/release.ps1`, `docs/RELEASING.md`.

## 0.16.5
- Fix: jumping to the end of a movie and closing PotPlayer could still mark it watched the next time (PotPlayer reopens at the end, and that position counted as "already played"). Markt now keeps a small record of the time really played per item (`played.json`) and only that counts toward "Counts as watched after".

## 0.16.4
- New launcher icon, Trakt icon on "Follow me on Trakt", the tray icon is black with a coloured state dot.
- About page: the version and "Independent project" rows moved to the bottom; the donation rows are equal height and long addresses are shortened in the middle; the EVM logos overlap less.

## 0.16.3
- The real Markt icons: app icon, launcher icon, title-bar symbol (white or black by theme) and a tray icon in the status colours.
- Official coin logos for the support addresses, all the same size; Ethereum, Base and BNB overlap as the EVM group.
- About page: GitHub mark on the project row, "Follow me on Trakt".

## 0.16.2
- Support addresses in one collapsible box with coin icons; stars dance on hover and burst on click; app icon support.

## 0.16.1
- A QR code in the sign-in window (scan with a phone to open trakt.tv/activate) and on each support address.

## 0.16.0
- Markt connects with its own Trakt app: no Client ID to create (advanced option kept).
- About page: project link, "Give it a star", independent-project notice, optional support addresses.
- MIT licence, public README; the developer notes moved to docs/DEVELOPMENT.md.

## 0.15.4
- History: the "Mark as watched" buttons first ask Trakt, so items watched on any device show "Watched" ("Checking Trakt..." until answered).
- Default window size 912 x 696 (1140 x 870 at 125% scaling), just above the width where the navigation shrinks.

## 0.15.3
- The Notifications page is now "General and notifications", with a General section (keep running, lock window size, dashboard picture) and a Notifications section.
- New defaults: "Counts as watched after" 80%, "Online streams" on (existing saved settings are kept).
- Default window size 1146 x 871.

## 0.15.2
- "Lock window size" (Notifications page).
- `.gitignore` and this file, for publishing the project.

## 0.15.1
- History: "Watched" belongs to the item (every play of it), and pressing it again takes the latest watch off Trakt.
- "Confirm what you watched offline": one window in the middle of the screen with a card per video (confirm, search, decline).
- Short looks off by default (minimum 1 minute); the Activity log says why an offline watch was not noted.
- Activity: compact "Last successful synchronization" row.

## 0.15.0
- Ignore short looks, videos watched without a connection, History "Mark as watched", glass cards, silent default start mode, faster re-open.

Older versions are described in README.md section 22 (version history).
