# Compiles bin\BBMusicPlayer.exe (and, with -Tests, bin\BBMusicPlayerTests.exe) with the .NET Framework 4.x
# compiler that ships with Windows 10. No SDK or package is needed.
param([switch]$Tests)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$bin = Join-Path $root 'bin'
New-Item -ItemType Directory -Force $bin | Out-Null

$sources = Get-ChildItem (Join-Path $root 'src') -Filter '*.cs' |
    Where-Object { $_.Name -ne 'Program.cs' } |
    Select-Object -ExpandProperty FullName
$refs = @(
    '/r:System.Drawing.dll',
    '/r:System.Windows.Forms.dll',
    '/r:System.Web.Extensions.dll',
    '/r:System.IO.Compression.dll',
    '/r:System.IO.Compression.FileSystem.dll'
)

# A running copy keeps its exe locked; recycle older .old-*.exe files and move a locked exe aside.
Add-Type -AssemblyName Microsoft.VisualBasic
Get-ChildItem $bin -Filter 'BBMusicPlayer.old-*.exe' -ErrorAction SilentlyContinue | ForEach-Object {
    try { [Microsoft.VisualBasic.FileIO.FileSystem]::DeleteFile($_.FullName, 'OnlyErrorDialogs', 'SendToRecycleBin') } catch {}
}
$main = Join-Path $bin 'BBMusicPlayer.exe'
if (Test-Path $main) {
    try { [IO.File]::Open($main, 'Open', 'ReadWrite', 'None').Dispose() }
    catch {
        Move-Item $main (Join-Path $bin ('BBMusicPlayer.old-{0}.exe' -f (Get-Date -Format 'yyyyMMdd-HHmmss')))
    }
}

$iconArg = if (Test-Path "$root\assets\app.ico") { @("/win32icon:$root\assets\app.ico") } else { @() }
$manifestArg = if (Test-Path "$root\src\app.manifest") { @("/win32manifest:$root\src\app.manifest") } else { @() }
$program = Join-Path $root 'src\Program.cs'
$appFiles = if (Test-Path $program) { $sources + @($program) } else { $sources }

& $csc /nologo /optimize+ /target:winexe /platform:x64 $refs $iconArg $manifestArg "/out:$main" $appFiles
if ($LASTEXITCODE -ne 0) { throw 'csc failed building BBMusicPlayer.exe' }

if ($Tests) {
    $testFiles = Get-ChildItem (Join-Path $root 'tests') -Filter '*.cs' | Select-Object -ExpandProperty FullName
    & $csc /nologo /target:winexe /platform:x64 $refs $manifestArg "/out:$bin\BBMusicPlayerTests.exe" $sources $testFiles
    if ($LASTEXITCODE -ne 0) { throw 'csc failed building BBMusicPlayerTests.exe' }
}
