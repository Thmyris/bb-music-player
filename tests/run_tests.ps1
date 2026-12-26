# Builds bin\BBMusicPlayer.exe and bin\BBMusicPlayerTests.exe, then runs hidden GUI and unit tests.
# No window is shown and no keyboard focus is taken.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$out = Join-Path $PSScriptRoot 'out'
& (Join-Path $root 'build.ps1') -Tests
New-Item -ItemType Directory -Force $out | Out-Null

$psi = New-Object Diagnostics.ProcessStartInfo (Join-Path $root 'bin\BBMusicPlayerTests.exe'), "`"$out`""
$psi.UseShellExecute = $false
$psi.CreateNoWindow = $true
$psi.RedirectStandardOutput = $true
$psi.RedirectStandardError = $true
$p = [Diagnostics.Process]::Start($psi)
$outTask = $p.StandardOutput.ReadToEndAsync()
$errTask = $p.StandardError.ReadToEndAsync()
if (-not $p.WaitForExit(60000)) {
    $hungPid = $p.Id
    try { $p.Kill() } catch {}
    try { [void]$p.WaitForExit(5000) } catch {}
    throw "BBMusicPlayerTests.exe timed out after 60s (killed pid $hungPid)"
}
$stdout = if ($outTask.Wait(2000)) { $outTask.Result } else { '' }
$stderr = if ($errTask.Wait(2000)) { $errTask.Result } else { '' }
if ($stdout.Trim().Length -gt 0) { Write-Output $stdout.TrimEnd() }
if ($stderr.Trim().Length -gt 0) { Write-Error $stderr.TrimEnd() }
$results = Join-Path $out 'results.txt'
if (Test-Path $results) { Get-Content $results }
exit $p.ExitCode
