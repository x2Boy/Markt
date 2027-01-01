# Privacy

Markt is a Windows program that runs on your own PC. It has no server and no account of its own. This page says what it does with your data.
The same information is on the Privacy page inside the app.

**Markt uses Trakt but is not endorsed or certified by Trakt.**

## What Markt reads
- What PotPlayer reports about the video that is playing: the file name or stream address, the position, the length and whether it is playing.
  This is used to work out which movie or episode it is.

## What Markt sends, and to whom
- **To Trakt (api.trakt.tv), only after you press Connect and sign in:**
  - a title to search for (when Markt needs to identify a video),
  - a Trakt id and a progress percentage (playback updates, and marking something as watched),
  - the removal of a play, when you press the Watched button again on the History page.
  File names, folders, paths, stream addresses, subtitles and audio are never sent.
- **From Trakt's picture servers (media.trakt.tv):** posters and your profile picture are downloaded by Trakt id. No file name is sent.
- **Only if you set it up: a proxy or your own Cloudflare relay.** A proxy you name carries Markt's Trakt traffic. A relay is a program in your own Cloudflare account (see docs/RELAY.md); it can see what Markt sends to Trakt, including the sign-in token, and the posters. The relay key is stored encrypted for your Windows user.
- **A connection check:** after Windows starts and about every 3 hours, Markt tests whether api.trakt.tv can be reached (and your relay, if any) and saves the result in `route.json` in `%LOCALAPPDATA%\Markt`. Nothing about your files or account is sent.
- **To GitHub (github.com):** Markt asks for the list of releases to see whether a new version exists, and downloads the update when you press
  the update button. Nothing about you or your videos is sent. You can switch the check off on the General page.
- Nothing else. No analytics, no tracking, no advertising and no crash-report upload.

## What Markt keeps on your PC
In the folder `%LOCALAPPDATA%\Markt`: your settings, remembered identifications (a video and the Trakt item you chose for it), a history list of what
was identified, where each of those was last played from (the file path or stream address, only so the History page's Play button can open it again), short notes about videos you watched while Trakt could not be reached, saved pictures (kept for 30 days), and your Trakt sign-in,
which is encrypted with Windows data protection and can only be read by your Windows user. Markt's own files stay on your PC; the author never receives them.

## Your Trakt account
Markt signs in with Trakt's device-code flow: you enter a short code at trakt.tv/activate. Markt never sees your Trakt password.
It asks Trakt for permission to read your profile and to add and remove watch history.

## Disconnecting and deleting your data
- **Disconnect:** press Disconnect on the Connection page, or remove Markt under Settings > Connected apps in your Trakt account
  (https://trakt.tv/oauth/authorized_applications). Markt then stops accessing your account.
- **Delete what Markt keeps:** uninstall Markt, then delete the folder `%LOCALAPPDATA%\Markt` (the Privacy page has an "Open folder" button).
- **Your Trakt data** (history, ratings) belongs to your Trakt account. Delete it on trakt.tv. Trakt's privacy policy covers it, not this page.

## Contact
Questions or requests: open an issue at https://github.com/x2Boy/Markt/issues.
