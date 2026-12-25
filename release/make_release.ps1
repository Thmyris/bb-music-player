<#
.SYNOPSIS
  Make a release of BarkBark Music Player: build release\out\BBMusicPlayer.apk, then (when asked, or with -Publish)
  publish it as GitHub release v<version> of Thmyris/bb-music-player, which the app's update check finds.
  The BarkBark suite's Android standard (android/README.md in the suite assets).

.DESCRIPTION
  By default every build raises versionName by 0.01 (via next_version.ps1), renames CHANGELOG.md's
  "## Unreleased" section to "## v<new> (today)", builds, and commits the version change (rolling
  both files back if Gradle fails). Pass -Current to build and publish the version already in
  app\build.gradle.kts without bumping.

.EXAMPLE
  .\release\make_release.ps1
.EXAMPLE
  .\release\make_release.ps1 -Current
.EXAMPLE
  .\release\make_release.ps1 -NoPublish
#>
param([switch]$Publish, [switch]$NoPublish, [switch]$Current)
# Not "Stop": in PowerShell 5.1 that turns Gradle's harmless stderr lines into fatal errors.
$ErrorActionPreference = "Continue"
$Repo = 'Thmyris/bb-music-player'
$RequireGoogleServices = $false
$root = Split-Path $PSScriptRoot -Parent
$out = Join-Path $PSScriptRoot "out"

$gradleFile = Join-Path $root "app\build.gradle.kts"
$changelogFile = Join-Path $root "CHANGELOG.md"
$utf8 = New-Object Text.UTF8Encoding $false

$old = (Select-String -Path $gradleFile -Pattern 'versionName = "([^"]+)"').Matches[0].Groups[1].Value
if (-not $old) { throw "No versionName found in app\build.gradle.kts." }

if ($Current) {
    $version = $old
    $tag = "v$version"
    "Release BarkBark Music Player $tag (current version)"
    "[1/2] Building..."
    & (Join-Path $root "gradlew.bat") -p $root assembleRelease
    if ($LASTEXITCODE -ne 0) { throw "Build failed." }
} else {
    $version = & (Join-Path $PSScriptRoot "next_version.ps1") $old
    $tag = "v$version"
    "Release BarkBark Music Player $tag (was v$old)"

    $gradleText = [IO.File]::ReadAllText($gradleFile, [Text.Encoding]::UTF8)
    $changelogText = [IO.File]::ReadAllText($changelogFile, [Text.Encoding]::UTF8)
    $heading = "## v$version ($(Get-Date -Format 'yyyy-MM-dd'))"
    $newChangelog = [regex]::Replace($changelogText, '(?m)^## Unreleased[^\r\n]*', $heading, 1)
    if ($newChangelog -eq $changelogText) {
        $nl = if ($changelogText -match "\r\n") { "`r`n" } else { "`n" }
        $first = [regex]::Match($changelogText, '(?m)^## ')
        if (-not $first.Success) { throw "CHANGELOG.md has no '## ' sections to put $tag above." }
        $newChangelog = $changelogText.Insert($first.Index, "$heading$nl$nl- No changes you'd notice.$nl$nl")
    }
    [IO.File]::WriteAllText($gradleFile, $gradleText.Replace("versionName = `"$old`"", "versionName = `"$version`""), $utf8)
    [IO.File]::WriteAllText($changelogFile, $newChangelog, $utf8)

    "[1/2] Building..."
    & (Join-Path $root "gradlew.bat") -p $root assembleRelease
    if ($LASTEXITCODE -ne 0) {
        [IO.File]::WriteAllText($gradleFile, $gradleText, $utf8)
        [IO.File]::WriteAllText($changelogFile, $changelogText, $utf8)
        throw "Build failed. The version stays v$old."
    }
    & git -C $root commit --quiet -m "Release $tag" -- app/build.gradle.kts CHANGELOG.md
    if ($LASTEXITCODE -ne 0) { throw "Couldn't commit the version change." }
}

$built = Join-Path $root "app\build\outputs\apk\release\app-release.apk"
if (-not (Test-Path $built)) { throw "No APK at $built." }
New-Item -ItemType Directory -Force $out | Out-Null
$apk = Join-Path $out "BBMusicPlayer.apk"
Copy-Item $built $apk -Force
$mb = [math]::Round((Get-Item $apk).Length / 1MB, 1)
"BarkBark Music Player $tag -> $apk ($mb MB)"

"[2/2] Publishing..."
if ($NoPublish) { "Not published (-NoPublish)."; return }
if ($RequireGoogleServices -and -not (Test-Path (Join-Path $root "app\google-services.json"))) {
    throw "No app\google-services.json, so this build has no cloud sync. Set it up (README) before publishing."
}
$changelog = [IO.File]::ReadAllText($changelogFile, [Text.Encoding]::UTF8)
$m = [regex]::Match($changelog, "(?ms)^## v?$([regex]::Escape($version))(?=[ \t\r\n])[^\r\n]*\r?\n(.*?)(?=^## |\z)")
if (-not $m.Success) { throw "CHANGELOG.md has no '## v$version' section for the release notes." }
$notes = Join-Path $out "notes.md"
[IO.File]::WriteAllText($notes, $m.Groups[1].Value.Trim(), $utf8)
if (-not (Get-Command gh -ErrorAction SilentlyContinue)) {
    "The GitHub CLI (gh) is not installed: upload BBMusicPlayer.apk to a new release yourself."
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
& gh release create $tag $apk --repo $Repo --target $head --title $tag --notes-file $notes
if ($LASTEXITCODE -ne 0) { throw "gh release create failed." }
"Published $tag. Phones find it within a day, or at once with Check for updates."
