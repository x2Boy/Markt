<#
  Builds a portable Markt: one folder (and a zip of it) that runs on a Windows 11 PC with nothing installed first.
  Both programs are self-contained, so the other PC needs no .NET.

  Run from the repo root:   powershell -ExecutionPolicy Bypass -File build\publish.ps1
  Result:                   artifacts\Markt-<version>-win-x64\   and   artifacts\Markt-<version>-win-x64.zip
#>
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot

$props = Get-Content (Join-Path $root "Directory.Build.props") -Raw
$version = if ($props -match "<Version>([^<]+)</Version>") { $Matches[1] } else { "0.0.0" }

$artifacts = Join-Path $root "artifacts"
$out = Join-Path $artifacts "Markt-$version-win-x64"
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory -Path $out | Out-Null

Write-Host "Publishing Markt (the window)..."
# "dotnet build" rather than "dotnet publish": for this unpackaged WinUI app, publish leaves out the app's own interface resources
# (the .pri file), and the program then crashes on start. The build output is complete and is the same layout that runs from Visual Studio.
dotnet build (Join-Path $root "src\Markt.App\Markt.App.csproj") -c Release -p:Platform=x64 -o $out
if ($LASTEXITCODE -ne 0) { throw "Building Markt.App failed." }
if (-not (Get-ChildItem $out -Filter "*.pri" | Where-Object { $_.Name -like "Markt.App*" -or $_.Name -eq "resources.pri" })) {
    throw "The app's own .pri file is missing from the output, so the program would crash on start. Do not release this build."
}


Write-Host "Publishing the launcher (one self-contained file)..."
dotnet publish (Join-Path $root "src\Markt.Launcher\Markt.Launcher.csproj") -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o $out
if ($LASTEXITCODE -ne 0) { throw "Publishing Markt.Launcher failed." }

$zip = Join-Path $artifacts "Markt-$version-win-x64.zip"
if (Test-Path $zip) { Remove-Item $zip }
Compress-Archive -Path (Join-Path $out "*") -DestinationPath $zip

$megabytes = [math]::Round((Get-ChildItem $out -Recurse | Measure-Object Length -Sum).Sum / 1MB)
Write-Host ""
Write-Host "Done."
Write-Host "  Folder: $out ($megabytes MB)"
Write-Host "  Zip:    $zip"
Write-Host "Check: Markt.App.exe and MarktLauncher.exe should both be in the folder."
