# Making a release

Markt is installed and updated with [Velopack](https://velopack.io). The installer puts it in `%LOCALAPPDATA%\MarktApp` (no administrator rights),
adds a Start menu entry, and the program updates itself from GitHub Releases (About page > Updates).

## One-time setup
1. `dotnet tool install -g vpk --version 1.2.161` (keep it equal to the `Velopack` package version in `src\Markt.App\Markt.App.csproj`).
2. The repository must be **public** for people to download the installer and for updates to work (a private repository needs a token).

## Each release
1. Change `<Version>` in `Directory.Build.props` (for example `0.17.1`), add the entry to `CHANGELOG.md`, run `dotnet test`, commit and push.
2. `powershell -ExecutionPolicy Bypass -File build\release.ps1`
3. On GitHub: Releases > Draft a new release. Tag `v0.17.1` (create it), title `Markt 0.17.1`, paste the CHANGELOG entry.
4. Drag in **every file** from `artifacts\release\` (the `...Setup.exe`, the `.nupkg` files and `releases.win.json`), then Publish.
   (Or run the script with `-Upload` and a `GITHUB_TOKEN` environment variable, and it does steps 3 and 4.)
5. Install the new Setup.exe on a clean PC (or a clean user) and check the About page > Updates says the newest version.

## Notes
- Updating tests: install version A, publish version B as a release, open Markt A > About > Check for updates > Update and restart.
- The program is not code-signed, so Windows SmartScreen shows "Windows protected your PC" on the first run of Setup.exe: More info > Run anyway.
  A signing certificate removes that; it costs money and is optional.
- A copy that was not installed by the installer (zip, Visual Studio) cannot update itself; the About page says so.
- The settings and history stay in `%LOCALAPPDATA%\Markt`; uninstalling Markt does not delete them.
