<#
.SYNOPSIS
  Make a unified release of BarkBark Music Player: build release\out\BBMusicPlayer-android.apk plus
  windows\release\out\BBMusicPlayer-Setup-win.exe and BBMusicPlayer-Portable-win.zip, then (when asked,
  or with -Publish) publish all three side by side as GitHub release v<version> of
  Thmyris/bb-music-player.

.DESCRIPTION
  By default every build raises versionName by 0.01 (via next_version.ps1), updates
  windows\src\App.cs to match, renames CHANGELOG.md's "## Unreleased" section to
  "## v<new> (today)", builds both platforms, and commits the version change (rolling files
  back if either build fails). Pass -Current to build and publish the version already in
  android\app\build.gradle.kts and windows\src\App.cs without bumping.

.EXAMPLE
  .\release\make_release.ps1
.EXAMPLE
  .\release\make_release.ps1 -Current
.EXAMPLE
  .\release\make_release.ps1 -NoPublish
#>
param([switch]$Publish, [switch]$NoPublish, [switch]$Current, [switch]$NoWindows)
# Not "Stop": in PowerShell 5.1 that turns Gradle's harmless stderr lines into fatal errors.
$ErrorActionPreference = "Continue"
$Repo = 'Thmyris/bb-music-player'
$RequireGoogleServices = $false
$root = Split-Path $PSScriptRoot -Parent
$out = Join-Path $PSScriptRoot "out"

$androidDir = Join-Path $root "android"
$gradleFile = Join-Path $androidDir "app\build.gradle.kts"
$winAppFile = Join-Path $root "windows\src\App.cs"
$changelogFile = Join-Path $root "CHANGELOG.md"
$utf8 = New-Object Text.UTF8Encoding $false

$old = (Select-String -Path $gradleFile -Pattern 'versionName = "([^"]+)"').Matches[0].Groups[1].Value
if (-not $old) { throw "No versionName found in android\app\build.gradle.kts." }

$gradleOrig = [IO.File]::ReadAllText($gradleFile, [Text.Encoding]::UTF8)
$winAppOrig = if (Test-Path $winAppFile) { [IO.File]::ReadAllText($winAppFile, [Text.Encoding]::UTF8) } else { $null }
$changelogOrig = [IO.File]::ReadAllText($changelogFile, [Text.Encoding]::UTF8)

if ($Current) {
    $version = $old
    $tag = "v$version"
    "Release BarkBark Music Player $tag (current version)"
} else {
    $version = & (Join-Path $PSScriptRoot "next_version.ps1") $old
    $tag = "v$version"
    "Release BarkBark Music Player $tag (was v$old)"

    $heading = "## v$version ($(Get-Date -Format 'yyyy-MM-dd'))"
    $newChangelog = [regex]::Replace($changelogOrig, '(?m)^## Unreleased[^\r\n]*', $heading, 1)
    if ($newChangelog -eq $changelogOrig) {
        $nl = if ($changelogOrig -match "\r\n") { "`r`n" } else { "`n" }
        $first = [regex]::Match($changelogOrig, '(?m)^## ')
        if (-not $first.Success) { throw "CHANGELOG.md has no '## ' sections to put $tag above." }
        $newChangelog = $changelogOrig.Insert($first.Index, "$heading$nl$nl- No changes you'd notice.$nl$nl")
    }
    [IO.File]::WriteAllText($gradleFile, $gradleOrig.Replace("versionName = `"$old`"", "versionName = `"$version`""), $utf8)
    if ($winAppOrig) {
        $newWinApp = [regex]::Replace($winAppOrig, 'BarkBark\.Version", "[^"]+"', "BarkBark.Version`", `"$version`"")
        $newWinApp = [regex]::Replace($newWinApp, 'public const string Version = "[^"]+"', "public const string Version = `"$version`"")
        [IO.File]::WriteAllText($winAppFile, $newWinApp, $utf8)
    }
    [IO.File]::WriteAllText($changelogFile, $newChangelog, $utf8)
}

function Restore-VersionFiles {
    if (-not $Current) {
        [IO.File]::WriteAllText($gradleFile, $gradleOrig, $utf8)
        if ($winAppOrig) { [IO.File]::WriteAllText($winAppFile, $winAppOrig, $utf8) }
        [IO.File]::WriteAllText($changelogFile, $changelogOrig, $utf8)
    }
}

"[1/3] Building Android APK..."
& (Join-Path $androidDir "gradlew.bat") -p $androidDir assembleRelease
if ($LASTEXITCODE -ne 0) {
    Restore-VersionFiles
    throw "Android build failed. The version stays v$old."
}

$built = Join-Path $androidDir "app\build\outputs\apk\release\app-release.apk"
if (-not (Test-Path $built)) {
    Restore-VersionFiles
    throw "No APK at $built."
}
New-Item -ItemType Directory -Force $out | Out-Null
$apk = Join-Path $out "BBMusicPlayer-android.apk"
Copy-Item $built $apk -Force
$mb = [math]::Round((Get-Item $apk).Length / 1MB, 1)
"  Android: $apk ($mb MB)"

$assets = @($apk)
if (-not $NoWindows -and (Test-Path (Join-Path $root "windows\release\make_release.ps1"))) {
    "[2/3] Building Windows installer + portable zip..."
    & (Join-Path $root "windows\release\make_release.ps1") -NoPublish
    if ($LASTEXITCODE -ne 0) {
        Restore-VersionFiles
        throw "Windows build failed. The version stays v$old."
    }
    $winSetup = Join-Path $root "windows\release\out\BBMusicPlayer-Setup-win.exe"
    $winPortable = Join-Path $root "windows\release\out\BBMusicPlayer-Portable-win.zip"
    if (-not (Test-Path $winSetup) -or -not (Test-Path $winPortable)) {
        Restore-VersionFiles
        throw "Windows release artifacts are missing."
    }
    $assets += $winSetup
    $assets += $winPortable
} else {
    "[2/3] Skipping Windows build."
}

if (-not $Current) {
    & git -C $root commit --quiet -m "Release $tag" -- android/app/build.gradle.kts windows/src/App.cs CHANGELOG.md
    if ($LASTEXITCODE -ne 0) { throw "Couldn't commit the version change." }
}

"[3/3] Publishing..."
if ($NoPublish) { "Not published (-NoPublish)."; return }
if ($RequireGoogleServices -and -not (Test-Path (Join-Path $androidDir "app\google-services.json"))) {
    throw "No android\app\google-services.json, so this build has no cloud sync. Set it up (README) before publishing."
}
$changelog = [IO.File]::ReadAllText($changelogFile, [Text.Encoding]::UTF8)
$m = [regex]::Match($changelog, "(?ms)^## v?$([regex]::Escape($version))(?=[ \t\r\n])[^\r\n]*\r?\n(.*?)(?=^## |\z)")
if (-not $m.Success) { throw "CHANGELOG.md has no '## v$version' section for the release notes." }
$notes = Join-Path $out "notes.md"
[IO.File]::WriteAllText($notes, $m.Groups[1].Value.Trim(), $utf8)
if (-not (Get-Command gh -ErrorAction SilentlyContinue)) {
    "The GitHub CLI (gh) is not installed: upload the release files yourself."
    return
}
& gh release view $tag --repo $Repo *> $null
if ($LASTEXITCODE -eq 0) { throw "Release $tag already exists on GitHub." }
if (-not $Publish) {
    $answer = Read-Host "Push and publish $tag to GitHub ($Repo) now? (y/n)"
    if ($answer -notmatch '^(y|yes)$') { "Not published."; return }
}
$head = (& git -C $root rev-parse HEAD).Trim()
& git -C $root push --quiet
if ($LASTEXITCODE -ne 0) { throw "git push failed, so $tag is not published." }
$ghArgs = @('release', 'create', $tag) + $assets + @('--repo', $Repo, '--target', $head, '--title', $tag, '--notes-file', $notes)
& gh @ghArgs
if ($LASTEXITCODE -ne 0) { throw "gh release create failed." }
"Published $tag with $($assets.Count) assets to $Repo."
