<#
  Makes the installer and the update files for a release (Velopack).

  Run from the repo root:   powershell -ExecutionPolicy Bypass -File build\release.ps1
  Result in artifacts\release\:
      MarktApp-win-Setup.exe         the installer people download (no administrator rights needed)
      MarktApp-<version>-full.nupkg  what the updater downloads
      releases.win.json              the list of versions the updater reads
  Upload ALL of these files to one GitHub release whose tag is v<version> (see docs\RELEASING.md).

  One-time:  dotnet tool install -g vpk --version 1.2.161     (the same version as the Velopack package in Markt.App.csproj)
  Optional:  -Upload   also uploads to GitHub for you. Needs the environment variable GITHUB_TOKEN (a token with "Contents: write").
#>
param([switch]$Upload)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot

$props = Get-Content (Join-Path $root "Directory.Build.props") -Raw
$version = if ($props -match "<Version>([^<]+)</Version>") { $Matches[1] } else { throw "No <Version> in Directory.Build.props." }

if (-not (Get-Command vpk -ErrorAction SilentlyContinue)) {
    throw "vpk is not installed. Run:  dotnet tool install -g vpk --version 1.2.161"
}

$artifacts = Join-Path $root "artifacts"
$publish = Join-Path $artifacts "publish"
$release = Join-Path $artifacts "release"
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
New-Item -ItemType Directory -Path $publish | Out-Null
New-Item -ItemType Directory -Force -Path $release | Out-Null

Write-Host "Publishing Markt $version (the window)..."
# "dotnet build" rather than "dotnet publish": for this unpackaged WinUI app, publish leaves out the app's own interface resources
# (the .pri file), and the program then crashes on start. The build output is complete and is the same layout that runs from Visual Studio.
dotnet build (Join-Path $root "src\Markt.App\Markt.App.csproj") -c Release -p:Platform=x64 -o $publish
if ($LASTEXITCODE -ne 0) { throw "Building Markt.App failed." }
if (-not (Get-ChildItem $publish -Filter "*.pri" | Where-Object { $_.Name -like "Markt.App*" -or $_.Name -eq "resources.pri" })) {
    throw "The app's own .pri file is missing from the output, so the program would crash on start. Do not release this build."
}


Write-Host "Publishing the launcher..."
dotnet publish (Join-Path $root "src\Markt.Launcher\Markt.Launcher.csproj") -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o $publish
if ($LASTEXITCODE -ne 0) { throw "Publishing Markt.Launcher failed." }

# Earlier versions let Velopack build small "delta" updates; the first release has none to download and that is fine.
if ($Upload -and $env:GITHUB_TOKEN) {
    Write-Host "Fetching the previous release (for small updates)..."
    vpk download github --repoUrl https://github.com/x2Boy/Markt --token $env:GITHUB_TOKEN -o $release
}

Write-Host "Building the installer..."
vpk pack --packId MarktApp --packVersion $version --packDir $publish --mainExe Markt.App.exe `
    --runtime win-x64 --packTitle "Markt" --packAuthors "x2Boy" --icon (Join-Path $root "src\Markt.App\Assets\Markt.ico") --outputDir $release
if ($LASTEXITCODE -ne 0) { throw "vpk pack failed." }

if ($Upload) {
    if (-not $env:GITHUB_TOKEN) { throw "Set GITHUB_TOKEN first (a token with Contents: write for x2Boy/Markt)." }
    vpk upload github --repoUrl https://github.com/x2Boy/Markt --token $env:GITHUB_TOKEN --outputDir $release `
        --publish --releaseName "Markt $version" --tag "v$version"
    if ($LASTEXITCODE -ne 0) { throw "vpk upload failed." }
    Write-Host "Uploaded as the GitHub release v$version."
} else {
    Write-Host ""
    Write-Host "Done. Files are in: $release"
    Write-Host "Next: create a GitHub release with the tag v$version and upload every file from that folder (docs\RELEASING.md)."
}
