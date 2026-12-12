<p align="center">
  <img src="docs/images/logo.png" width="150" alt="Markt logo" />
</p>

<h1 align="center">Markt</h1>

<p align="center">
  Markt watches what you play in <b>PotPlayer</b>, works out which movie or episode it is,<br />
  and keeps your <b>Trakt</b> history up to date, with no clicking.
</p>

> **Markt uses Trakt but is not endorsed or certified by Trakt.** Markt is an independent project, not made by or affiliated with Trakt or PotPlayer. Those names belong to their owners. Markt is not the Trakt app.


https://github.com/user-attachments/assets/5a07aea4-cbdb-4bf9-9322-64580751a8a4


## What it does
- Identifies the movie or episode from the file name and what PotPlayer reports, and shows a small notification with the poster.
- Tells Trakt what you are watching, and marks it watched when you pass 80%, following Trakt's own rules.
- Asks you only when it is unsure (a small search popup with posters), and remembers your answer.
- Keeps a History page where you can mark something as watched, or undo it.
- Notes videos you watched while Trakt could not be reached, and asks you afterwards whether to record them.
- Ignores short looks, tiny clips and videos you only skipped through, if you choose.
- Runs only while PotPlayer runs. No account of ours, no server, no tracking: it talks to Trakt, and to GitHub to look for a new version (you can switch that off).

## Screenshots
<p align="center">
  <img src="docs/images/dashboard.png" width="49%" alt="Dashboard showing what is playing and the sync status" />
  <img src="docs/images/history.png" width="49%" alt="History page with posters and Watched buttons" />
</p>
<p align="center">
  <img src="docs/images/notification.png" width="49%" alt="The notification shown over the video when it is identified" />
  <img src="docs/images/identify.png" width="49%" alt="The popup that asks which video this is, shown over the video" />
</p>
<p align="center">
  <img src="docs/images/general-dark.png" width="49%" alt="General settings in the dark theme" />
  <img src="docs/images/general-light.png" width="49%" alt="General settings in the light theme" />
</p>
<p align="center">
  <img src="docs/images/offline.png" width="49%" alt="Confirming videos watched while Trakt could not be reached" />
  <img src="docs/images/tracking.png" width="49%" alt="Tracking settings" />
</p>
<p align="center">
  <img src="docs/images/profile-popup.png" width="49%" alt="Your Trakt profile picture, enlarged" />
  <img src="docs/images/poster-popup.png" width="49%" alt="A poster, enlarged" />
</p>
<p align="center">
  <img src="docs/images/about.png" width="49%" alt="About page with the update button" />
</p>

## Install
Windows 10 (1809 or later) or Windows 11, 64-bit.
1. Download the latest installer from the Releases page.
2. Run it (no administrator rights needed), open Markt and press **Connect**. Enter the short code at trakt.tv/activate.
3. Play something in PotPlayer. Updates arrive inside Markt: press the update button when it appears.

## Privacy
Markt runs on your PC and has no server of its own. It sends Trakt only a title to search for and a Trakt id with a progress percentage, never file names or paths, and it asks GitHub for new versions (you can switch that off). Details: [docs/PRIVACY.md](docs/PRIVACY.md).

## Roadmap
- More players than PotPlayer.
- More platforms and more services than Windows and Trakt.

## For developers
C# / .NET 8 / WinUI 3. Notes, architecture and history: [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md). Run `dotnet test` in the repository root.

## Support
Markt is free and stays free. If you want to give something, the addresses are on the About page inside the app.

## Licence
[MIT](LICENSE). You may use, change and share Markt, including in your own projects, as long as you keep the copyright and licence notice (credit to x2Boy).
