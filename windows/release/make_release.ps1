# Makes a release of BarkBark Music Player (the BarkBark suite's standard: apps/README.md in the BarkBark suite
# assets). From one build:
#   release\out\BBMusicPlayer-Portable-win.zip   a BBMusicPlayer folder with the app: unzip anywhere and run
#   release\out\BBMusicPlayer-Setup-win.exe      the installer (Inno Setup 6, release\installer.iss)
# then, when asked (or with -Publish), publishes both as GitHub release v<version> of Thmyris/bb-music-player,
# which the app's updater finds. The release notes are the version's "## v<version> (date)"
# section (or "## <version>") in CHANGELOG.md. make_release.bat runs this by double-click.
#
# Made by new_app_release.py; edit the settings below when the app changes.
param([switch]$Publish, [switch]$NoPublish)
$ErrorActionPreference = 'Stop'

# ---- the app ----
$App = @{
    Name           = 'BarkBark Music Player'
    # The file names: BBMusicPlayer.exe, BBMusicPlayer-Setup-win.exe, BBMusicPlayer-Portable-win.zip.
    Short          = 'BBMusicPlayer'
    Repo           = 'Thmyris/bb-music-player'
    # Where the version is written (relative to the project root), and a regex whose first group is it.
    VersionFile    = 'src\App.cs'
    VersionPattern = 'Version = "([^"]+)"'
    # Run in the project root by cmd; builds what Files names.
    Build          = 'powershell -NoProfile -ExecutionPolicy Bypass -File build.ps1'
    # What ships, relative to the project root ("folder\*" for a folder's contents).
    Files          = @('bin\BBMusicPlayer.exe')
}

$root = Split-Path $PSScriptRoot -Parent
$repoRoot = Split-Path $root -Parent
$out = Join-Path $PSScriptRoot 'out'
$version = [regex]::Match((Get-Content (Join-Path $root $App.VersionFile) -Raw), $App.VersionPattern).Groups[1].Value
if (-not $version) { throw "No version found in $($App.VersionFile) with $($App.VersionPattern)." }
$tag = "v$version"
"Release $($App.Name) $tag"

"[1/4] Building..."
Push-Location $root
try {
    & cmd /c $App.Build
    if ($LASTEXITCODE -ne 0) { throw "The build failed (exit code $LASTEXITCODE)." }
} finally { Pop-Location }

Add-Type -AssemblyName Microsoft.VisualBasic
if (Test-Path $out) { [Microsoft.VisualBasic.FileIO.FileSystem]::DeleteDirectory($out, 'OnlyErrorDialogs', 'SendToRecycleBin') }
$stage = Join-Path $out "stage\$($App.Short)"
New-Item -ItemType Directory -Force $stage | Out-Null
foreach ($f in $App.Files) { Copy-Item -Path (Join-Path $root $f) -Destination $stage -Recurse -Force }
$updaterSrc = Join-Path $repoRoot 'updater'
if (Test-Path $updaterSrc) {
    $updaterDst = Join-Path $stage 'updater'
    New-Item -ItemType Directory -Force $updaterDst | Out-Null
    Get-ChildItem $updaterSrc -File | Where-Object { $_.Extension -in @('.py', '.pyw', '.txt') } | ForEach-Object {
        Copy-Item $_.FullName -Destination $updaterDst -Force
    }
}
if (-not (Test-Path (Join-Path $stage "$($App.Short).exe"))) { throw "The build has no $($App.Short).exe among the Files to ship." }

"[2/4] Portable: $($App.Short)-Portable-win.zip..."
Compress-Archive -Path $stage -DestinationPath (Join-Path $out "$($App.Short)-Portable-win.zip") -Force

"[3/4] Installer: $($App.Short)-Setup-win.exe..."
$iscc = @('C:\Program Files (x86)\Inno Setup 6\ISCC.exe', 'C:\Program Files\Inno Setup 6\ISCC.exe') | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 was not found. Install it from https://jrsoftware.org/isinfo.php; the portable zip is made.' }
& $iscc /Q "/DMyAppVersion=$version" (Join-Path $PSScriptRoot 'installer.iss')
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed (exit code $LASTEXITCODE)." }
[Microsoft.VisualBasic.FileIO.FileSystem]::DeleteDirectory((Join-Path $out 'stage'), 'OnlyErrorDialogs', 'SendToRecycleBin')
"Ready in release\out:"
Get-ChildItem $out | ForEach-Object { "  {0}  ({1:N0} KB)" -f $_.Name, ($_.Length / 1KB) }

"[4/4] Publishing..."
if ($NoPublish) { 'Not published (-NoPublish).'; return }
$clPath = Join-Path (Split-Path $root -Parent) 'CHANGELOG.md'
if (-not (Test-Path $clPath)) { $clPath = Join-Path $root 'CHANGELOG.md' }
$changelog = Get-Content $clPath -Raw
$m = [regex]::Match($changelog, "(?ms)^## v?$([regex]::Escape($version))(?=[ \t\r\n])[^\r\n]*\r?\n(.*?)(?=^## |\z)")
if (-not $m.Success) { throw "CHANGELOG.md has no '## v$version' section for the release notes." }
$notes = Join-Path $out 'notes.md'
Set-Content -Path $notes -Value $m.Groups[1].Value.Trim() -Encoding UTF8
if (-not (Get-Command gh -ErrorAction SilentlyContinue)) { 'The GitHub CLI (gh) is not installed: upload the two files to a new release yourself.'; return }
# "release not found" on stderr is the expected answer: in PowerShell 5.1 with 'Stop' it would throw.
$ErrorActionPreference = 'Continue'
& gh release view $tag --repo $App.Repo *> $null
$ErrorActionPreference = 'Stop'
if ($LASTEXITCODE -eq 0) { throw "Release $tag already exists. Raise the version in $($App.VersionFile) (and add its CHANGELOG.md section) first." }
# The release's tag goes on the commit GitHub has: it must be this one.
$head = (& git -C $root rev-parse HEAD).Trim()
& git -C $root fetch --quiet origin
$branch = (& git -C $root rev-parse --abbrev-ref HEAD).Trim()
$remote = (& git -C $root rev-parse "origin/$branch" 2>$null)
if ($head -ne "$remote".Trim()) { throw "This commit ($($head.Substring(0, 7))) is not on GitHub yet: push it first (git push)." }
if (-not $Publish) {
    $answer = Read-Host "Publish $tag to GitHub ($($App.Repo)) now? (y/n)"
    if ($answer -notmatch '^(y|yes)$') { 'Not published.'; return }
}
& gh release create $tag (Join-Path $out "$($App.Short)-Setup-win.exe") (Join-Path $out "$($App.Short)-Portable-win.zip") `
    --repo $App.Repo --target $head --title "$tag" --notes-file $notes
if ($LASTEXITCODE -ne 0) { throw 'gh release create failed.' }
"Published $tag. Running copies find it within a day, or at once with Check for updates."
