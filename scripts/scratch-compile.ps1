# Scratch compile: proves the plugin compiles without touching the DLL the game loads.
#
# Builds Debug x64 into a temp folder (never bin\), prints the error and warning
# counts plus every warning outside ECommons, and fails if the live DLL's write
# time changed during the build. A plain `dotnet build` writes bin\x64\Debug,
# which the game dev-loads in place: that is a live deploy, not a compile check.
#
# Usage (from anywhere): pwsh scripts/scratch-compile.ps1
# Exit code: 0 on a clean compile with the live DLL untouched, 1 otherwise.

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repo 'Scrooge\Scrooge.csproj'
$liveDll = Join-Path $repo 'Scrooge\bin\x64\Debug\Scrooge.dll'
$out = Join-Path $env:TEMP 'scrooge-scratch'

$liveBefore = if (Test-Path $liveDll) { (Get-Item $liveDll).LastWriteTimeUtc } else { $null }

$log = & dotnet build $project -c Debug -p:Platform=x64 -o $out -nologo -clp:NoSummary 2>&1 | ForEach-Object { "$_" }
$buildExit = $LASTEXITCODE

# MSBuild prints each diagnostic once per line; de-duplicate on the text.
$errors = $log | Where-Object { $_ -match ': error ' } | Sort-Object -Unique
$warnings = $log | Where-Object { $_ -match ': warning ' } | Sort-Object -Unique
$ours = $warnings | Where-Object { $_ -notmatch '[\\/]ECommons[\\/]' }

$liveAfter = if (Test-Path $liveDll) { (Get-Item $liveDll).LastWriteTimeUtc } else { $null }
$liveMoved = $liveBefore -ne $liveAfter

"scratch compile -> $out"
"errors: $($errors.Count)  warnings: $($warnings.Count) (outside ECommons: $($ours.Count))"
$errors | ForEach-Object { "  $_" }
$ours | ForEach-Object { "  $_" }
if ($liveMoved) { "LIVE DLL CHANGED: $liveBefore -> $liveAfter (this was a deploy, not a scratch compile)" }
else { "live DLL untouched ($liveAfter UTC)" }

if ($buildExit -ne 0 -or $errors.Count -gt 0 -or $liveMoved) { exit 1 }
exit 0
