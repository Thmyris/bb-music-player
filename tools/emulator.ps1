<#
.SYNOPSIS
  Start the Android emulator, install the app's debug APK and open it.

.EXAMPLE
  .\tools\emulator.ps1           # install the last build and open it
  .\tools\emulator.ps1 -Build    # build first, then install and open
#>
param(
    [switch]$Build,
    [string]$Avd = "Android17_Pixel"
)

$ErrorActionPreference = "Continue"
$sdk = if ($env:ANDROID_HOME) { $env:ANDROID_HOME } else { Join-Path $env:USERPROFILE "Android\Sdk" }
$adb = Join-Path $sdk "platform-tools\adb.exe"
$emulator = Join-Path $sdk "emulator\emulator.exe"
$root = Split-Path $PSScriptRoot -Parent
$androidDir = Join-Path $root "android"
$apk = Join-Path $androidDir "app\build\outputs\apk\debug\app-debug.apk"

if ($Build) {
    & (Join-Path $androidDir "gradlew.bat") -p $androidDir assembleDebug
    if ($LASTEXITCODE -ne 0) { throw "Build failed." }
}
if (-not (Test-Path $apk)) { throw "No APK at $apk. Run with -Build." }

$running = & $adb devices | Select-String "^emulator-\d+\s+device"
if (-not $running) {
    Write-Host "Starting emulator $Avd ..."
    Start-Process -FilePath $emulator -ArgumentList "-avd", $Avd, "-no-boot-anim"
}

Write-Host "Waiting for Android to boot ..."
& $adb -e wait-for-device
do {
    Start-Sleep -Seconds 2
    $booted = (& $adb -e shell getprop sys.boot_completed 2>$null)
} while ("$booted".Trim() -ne "1")

Write-Host "Installing $apk ..."
& $adb -e install -r $apk
if ($LASTEXITCODE -ne 0) { throw "Install failed." }
& $adb -e shell am start -n com.barkbark.musicplayer/.MainActivity | Out-Null
Write-Host "Done. The app is open in the emulator."
