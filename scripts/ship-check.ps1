# Ship check: what the game would run differently, and whether the dev tools stay out of the package.
#
# Two reads, one script, for any branch before it merges:
#
# 1. CAN PLAY REACH IT. Lists every changed line of plugin source (the Scrooge\ project folder)
#    since the base ref that sits outside a whole-file #if DEBUG fence. A whole-file fence (the
#    replay's files: #if DEBUG on the first line, its #endif on the last) compiles into the Debug
#    build the game dev-loads, but nothing in play reaches it except through a hook in a live file,
#    and those hooks ARE listed. So the listing is exactly what a reader must judge for "does the
#    game run this differently". A line inside an inline #if DEBUG block is listed and marked
#    [debug]: the Debug build the game dev-loads runs it like any live line. Removed lines are listed too (with the
#    base's line number). Untracked files under Scrooge\ count as added.
#
# 2. THE RELEASE PACKAGE CHECK (repo CLAUDE.md > Git & Release, "Dev tools never ride in the
#    Dalamud package"). Builds Release x64 into a temp folder (never bin\), opens the packager's
#    latest.zip, and reads the packaged Scrooge.dll's metadata. The names it searches for are
#    derived from the source, not kept by hand: every type and member declared inside an #if DEBUG
#    region (whole-file or inline) at the base or now, less any word the shipping code already used
#    at the base, plus every namespace only Debug code declares. A replay name a branch moves out of
#    its fence, or a fence it lifts, is therefore still searched for. Any of them defined in the package fails the check; RoundRecorder
#    (the recorder ships: it is a player setting) must be there.
#
# Guarantees, the same as scripts/scratch-compile.ps1: it never writes bin\ (it fails if any file
# under Scrooge\bin changed while it ran, the live DLL included), and it exits non-zero on a hit.
#
# Usage (from anywhere): pwsh scripts/ship-check.ps1 [-Base <ref>] [-Integration <branch>] [-Allow <names>] [-NoBuild]
#   -Base         the ref to diff from; default: the merge-base of HEAD with -Integration
#   -Integration  the branch the live DLL builds from (default books)
#   -Allow        Debug names the branch means to ship under the same word (each one a reviewed call)
#   -NoBuild      the change listing only, no Release build (always exits 0)
# The listing compares the base with the working tree, so uncommitted edits show too.
# Exit code: 0 when the package holds none of the Debug names and RoundRecorder; 1 otherwise.

param(
  [string]$Base,
  [string]$Integration = 'books',
  [string[]]$Allow = @(),
  [switch]$NoBuild
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$repo = Split-Path -Parent $PSScriptRoot
$pluginDir = 'Scrooge'

function Invoke-Git { & git.exe -C $repo @args; if ($LASTEXITCODE -ne 0) { throw "git $args failed ($LASTEXITCODE)" } }

# ---------------------------------------------------------------------------------------------
# Classifying lines: whole-file fence, inline #if DEBUG block, or live.
# ---------------------------------------------------------------------------------------------

# True when the file is one #if DEBUG fence: its first line with content is #if DEBUG and the
# matching #endif is its last line with content (comment lines may sit above the fence).
function Test-WholeFence([string[]]$lines) {
  $first = -1; $last = -1
  for ($i = 0; $i -lt $lines.Count; $i++) {
    $t = $lines[$i].Trim([char]0xFEFF).Trim()
    if ($t -eq '') { continue }
    if ($first -lt 0 -and $t.StartsWith('//')) { continue }
    if ($first -lt 0) { $first = $i }
    $last = $i
  }
  if ($first -lt 0 -or $lines[$first].Trim([char]0xFEFF).Trim() -notmatch '^#if\s+DEBUG\s*$') { return $false }
  $depth = 0
  for ($i = $first; $i -le $last; $i++) {
    $t = $lines[$i].Trim()
    if ($t -match '^#if\b') { $depth++ }
    elseif ($t -match '^#endif\b') {
      $depth--
      if ($depth -eq 0) { return ($i -eq $last) }
    }
  }
  return $false
}

# Per line: 'fence' (the whole file is one #if DEBUG fence), 'debug' (inside an inline #if DEBUG
# arm), or 'live'. A directive line takes the state outside the block it opens or closes.
function Get-LineStates([string[]]$lines) {
  $n = $lines.Count
  $states = [string[]]::new($n)
  if (Test-WholeFence $lines) { for ($i = 0; $i -lt $n; $i++) { $states[$i] = 'fence' }; return ,$states }
  $stack = [System.Collections.Generic.List[object]]::new()
  $inDebug = { foreach ($f in $stack) { if ($f.Debug) { return $true } }; return $false }
  for ($i = 0; $i -lt $n; $i++) {
    $t = $lines[$i].Trim([char]0xFEFF).Trim()
    if ($t -match '^#if\s+(!?)\s*DEBUG\s*$') {
      $states[$i] = if (& $inDebug) { 'debug' } else { 'live' }
      $stack.Add([pscustomobject]@{ Debug = ($Matches[1] -ne '!'); Kind = 'debug' })
      continue
    }
    if ($t -match '^#if\b') { $states[$i] = if (& $inDebug) { 'debug' } else { 'live' }; $stack.Add([pscustomobject]@{ Debug = $false; Kind = 'other' }); continue }
    if ($t -match '^#(else|elif)\b' -and $stack.Count -gt 0) {
      $top = $stack[$stack.Count - 1]
      # #else of a DEBUG test flips the arm; an #elif under it is a non-DEBUG arm.
      if ($top.Kind -eq 'debug') { $top.Debug = if ($Matches[1] -eq 'else') { -not $top.Debug } else { $false } }
      $states[$i] = if (& $inDebug) { 'debug' } else { 'live' }
      continue
    }
    if ($t -match '^#endif\b' -and $stack.Count -gt 0) { $stack.RemoveAt($stack.Count - 1); $states[$i] = if (& $inDebug) { 'debug' } else { 'live' }; continue }
    $states[$i] = if (& $inDebug) { 'debug' } else { 'live' }
  }
  return ,$states
}

# Drops a // comment that is not inside a string literal (an even count of quotes before it).
function Remove-LineComment([string]$line) {
  $t = $line.TrimStart()
  if ($t.StartsWith('//') -or $t.StartsWith('/*') -or $t.StartsWith('*')) { return '' }
  $idx = 0
  while (($idx = $line.IndexOf('//', $idx)) -ge 0) {
    if ((($line.Substring(0, $idx)).Split('"').Count - 1) % 2 -eq 0) { return $line.Substring(0, $idx) }
    $idx += 2
  }
  return $line
}

function Read-WorkingLines([string]$rel) {
  $path = Join-Path $repo $rel
  if (-not (Test-Path -LiteralPath $path)) { return ,@() }
  return ,[System.IO.File]::ReadAllLines($path)
}

function Read-BaseLines([string]$ref, [string]$rel) {
  $out = & git -C $repo show "${ref}:$rel" 2>$null
  if ($LASTEXITCODE -ne 0) { return ,@() }
  return ,@($out | ForEach-Object { "$_".TrimEnd("`r") })
}

# ---------------------------------------------------------------------------------------------
# 1. Can play reach it: the changed lines outside a whole-file fence.
# ---------------------------------------------------------------------------------------------

if (-not $Base) { $Base = (Invoke-Git merge-base HEAD $Integration).Trim(); $baseLabel = "merge-base of HEAD with $Integration" }
else { $baseLabel = $Base }
$baseSha = (Invoke-Git rev-parse --short "$Base^{commit}").Trim()
$headSha = (Invoke-Git rev-parse --short HEAD).Trim()

$diff = @(Invoke-Git diff -U0 --no-color --no-ext-diff --no-renames $Base -- $pluginDir)
$changes = [System.Collections.Generic.List[object]]::new()   # one per file
$current = $null
foreach ($raw in $diff) {
  $l = "$raw".TrimEnd("`r")
  if ($l -match '^diff --git a/(.+?) b/(.+)$') {
    $current = [pscustomobject]@{ Path = $Matches[2]; Old = $null; New = $null; Lines = [System.Collections.Generic.List[object]]::new(); Binary = $false }
    $changes.Add($current); $oldNo = 0; $newNo = 0; continue
  }
  if ($null -eq $current) { continue }
  if ($l -match '^Binary files ') { $current.Binary = $true; continue }
  if ($l -match '^(---|\+\+\+) ' -or $l -match '^(index|new file|deleted file|old mode|new mode) ') { continue }
  if ($l -match '^@@ -(\d+)(?:,\d+)? \+(\d+)(?:,\d+)? @@') { $oldNo = [int]$Matches[1]; $newNo = [int]$Matches[2]; continue }
  if ($l.StartsWith('\')) { continue }
  if ($l.StartsWith('-')) { $current.Lines.Add([pscustomobject]@{ Sign = '-'; No = $oldNo; Text = $l.Substring(1) }); $oldNo++; continue }
  if ($l.StartsWith('+')) { $current.Lines.Add([pscustomobject]@{ Sign = '+'; No = $newNo; Text = $l.Substring(1) }); $newNo++; continue }
}
foreach ($u in @(Invoke-Git ls-files --others --exclude-standard -- $pluginDir)) {
  $rel = "$u".Trim(); if (-not $rel) { continue }
  $f = [pscustomobject]@{ Path = $rel; Old = $null; New = $null; Lines = [System.Collections.Generic.List[object]]::new(); Binary = $false }
  $text = Read-WorkingLines $rel
  for ($i = 0; $i -lt $text.Count; $i++) { $f.Lines.Add([pscustomobject]@{ Sign = '+'; No = $i + 1; Text = $text[$i] }) }
  $changes.Add($f)
}

"ship check: $repo"
"base $baseSha ($baseLabel) -> working tree at $headSha"
""
"1. Changed plugin lines outside a whole-file #if DEBUG fence (what play could reach):"
$listed = 0; $listedDebug = 0; $fencedFiles = @(); $lifted = @()
foreach ($f in $changes) {
  if ($f.Binary) { "  $($f.Path): binary file changed"; $listed++; continue }
  $isCs = $f.Path.EndsWith('.cs')
  $oldStates = if ($isCs) { Get-LineStates (Read-BaseLines $Base $f.Path) } else { @() }
  $newStates = if ($isCs) { Get-LineStates (Read-WorkingLines $f.Path) } else { @() }
  $shown = @()
  if ($isCs -and $oldStates.Count -gt 0 -and $oldStates[0] -eq 'fence' -and $newStates.Count -gt 0 -and $newStates[0] -ne 'fence') {
    $shown += "  FENCE LIFTED: this file was one #if DEBUG fence at the base; all $($newStates.Count) of its lines now compile into the Release package"
    $lifted += $f.Path
  }
  foreach ($c in $f.Lines) {
    $states = if ($c.Sign -eq '+') { $newStates } else { $oldStates }
    $state = if ($isCs -and $c.No -ge 1 -and $c.No -le $states.Count) { $states[$c.No - 1] } else { 'live' }
    if ($state -eq 'fence') { continue }
    $mark = if ($state -eq 'debug') { '[debug] ' } else { '' }
    if ($state -eq 'debug') { $listedDebug++ }
    $shown += ('  {0}{1,5}  {2}{3}' -f $c.Sign, $c.No, $mark, $c.Text)
  }
  if ($shown.Count -gt 0) { "  $($f.Path)"; $shown; $listed += $shown.Count }
  elseif ($f.Lines.Count -gt 0) { $fencedFiles += $f.Path }
}
if ($listed -eq 0) { "  none" }
""
"  $listed line(s) listed, $listedDebug of them [debug] (inside an inline #if DEBUG block: the Debug build the game dev-loads runs it like any live line; the Release package drops it)."
if ($fencedFiles.Count -gt 0) { "  Changed inside whole-file fences only, not listed: $($fencedFiles -join ', ')" }

if ($NoBuild) { ""; "2. Release package check skipped (-NoBuild)."; exit 0 }

# ---------------------------------------------------------------------------------------------
# 2. The Release package check.
# ---------------------------------------------------------------------------------------------

$keywords = @('return','await','var','throw','yield','new','using','if','else','while','for','foreach','switch','case','lock','typeof','nameof','sizeof','default','is','as','in','out','ref','not','and','or','when','where','get','set','init','base','this','goto')
$synthesized = @('MoveNext','SetStateMachine','Invoke','BeginInvoke','EndInvoke','PrintMembers','EqualityContract','Deconstruct','Equals','GetHashCode','ToString','Clone','Dispose','GetEnumerator','Current','Reset')
$modifiers = '(?:public|private|protected|internal|static|readonly|override|virtual|abstract|sealed|async|partial|extern|new|unsafe|const|required|volatile|event|file)'
$typeDecl = '\b(?:class|struct|interface|enum|record(?:\s+struct|\s+class)?)\s+([A-Za-z_]\w*)'
$memberDecl = "^\s*(?:$modifiers\s+)+(?!class\b|struct\b|interface\b|enum\b|record\b|delegate\b)[\w.<>\[\],?()\s]*?[\w>\]?)]\s+([A-Za-z_]\w*)\s*(?:<[^()]*>)?\s*(?:\(|=>|=|;|\{|$)"
$delegateDecl = "^\s*(?:$modifiers\s+)*delegate\s+[\w.<>\[\],?\s]+?\s+([A-Za-z_]\w*)\s*(?:<[^()]*>)?\s*\("
$bareDecl = '^\s*([\w.<>\[\],?]+?)\??\s+([A-Za-z_]\w*)\s*(?:<[^()]*>)?\s*\([^;]*\)\s*;\s*$'   # an interface member

$debugNames = [System.Collections.Generic.HashSet[string]]::new()
$debugNamespaces = [System.Collections.Generic.HashSet[string]]::new()
$shipTokens = [System.Collections.Generic.HashSet[string]]::new()
$shipNamespaces = [System.Collections.Generic.HashSet[string]]::new()
# Reads one version of a file: every word its live lines use (when $ship), and every type, member
# and namespace its #if DEBUG lines declare.
function Read-Declarations([string[]]$lines, [bool]$ship) {
  $states = Get-LineStates $lines
  for ($i = 0; $i -lt $lines.Count; $i++) {
    $code = Remove-LineComment $lines[$i]
    if ($code.Trim() -eq '' -or $code.Trim().StartsWith('#')) { continue }
    $ns = [regex]::Match($code, '^\s*namespace\s+([\w.]+)')
    if ($states[$i] -eq 'live') {
      if (-not $ship) { continue }
      foreach ($m in [regex]::Matches($code, '[A-Za-z_]\w*')) { [void]$shipTokens.Add($m.Value) }
      if ($ns.Success) { [void]$shipNamespaces.Add($ns.Groups[1].Value) }
      continue
    }
    if ($ns.Success) { [void]$debugNamespaces.Add($ns.Groups[1].Value); continue }
    foreach ($m in [regex]::Matches($code, $typeDecl)) { [void]$debugNames.Add($m.Groups[1].Value) }
    foreach ($pattern in @($memberDecl, $delegateDecl)) {
      $m = [regex]::Match($code, $pattern); if ($m.Success) { [void]$debugNames.Add($m.Groups[1].Value) }
    }
    $m = [regex]::Match($code, $bareDecl)
    if ($m.Success -and $keywords -notcontains $m.Groups[1].Value) { [void]$debugNames.Add($m.Groups[2].Value) }
  }
}

# The words shipping code uses are read at the BASE: a word the branch newly brings into shipping
# code that Debug code declares is a leak to answer for (rename it, or name it in -Allow), never a
# reason to stop searching for it. Debug declarations are read at both ends, so a lifted fence's
# names are still searched for.
$changedCs = @{}
foreach ($f in $changes) { if ($f.Path.EndsWith('.cs')) { $changedCs[$f.Path] = $true } }
$fenceCount = 0; $inlineFiles = 0
$sources = Get-ChildItem -LiteralPath (Join-Path $repo $pluginDir) -Recurse -Filter *.cs -File |
  Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' }
foreach ($file in $sources) {
  $rel = [System.IO.Path]::GetRelativePath($repo, $file.FullName).Replace([char]92, [char]47)
  $lines = [System.IO.File]::ReadAllLines($file.FullName)
  $states = Get-LineStates $lines
  if ($states.Count -gt 0 -and $states[0] -eq 'fence') { $fenceCount++ } elseif ($states -contains 'debug') { $inlineFiles++ }
  if ($changedCs.ContainsKey($rel)) {
    Read-Declarations (Read-BaseLines $Base $rel) $true
    Read-Declarations $lines $false
    $changedCs.Remove($rel)
  }
  else { Read-Declarations $lines $true }
}
foreach ($gone in @($changedCs.Keys)) { Read-Declarations (Read-BaseLines $Base $gone) $true }   # deleted since the base

$allowed = @($Allow | Where-Object { $_ })
$checked = @($debugNames | Where-Object { -not $shipTokens.Contains($_) -and $synthesized -notcontains $_ -and $allowed -notcontains $_ } | Sort-Object)
$shared = @($debugNames | Where-Object { $shipTokens.Contains($_) -or $synthesized -contains $_ } | Sort-Object)
$checkedNs = @($debugNamespaces | Where-Object { -not $shipNamespaces.Contains($_) } | Sort-Object)

""
"2. Release package check"
"  names derived from $fenceCount whole-file fence(s) and $inlineFiles file(s) with inline #if DEBUG blocks: $($checked.Count) to search for, $($shared.Count) skipped because shipping code already used the word at the base"
if ($allowed.Count -gt 0) { "  allowed to ship (-Allow): $($allowed -join ', ')" }
"  namespaces only Debug code declares: $(if ($checkedNs.Count) { $checkedNs -join ', ' } else { 'none' })"
"  searching for: $($checked -join ', ')"
if ($checked.Count -eq 0) { "  FAIL: no Debug names derived, so the search would prove nothing"; exit 1 }

$binDir = Join-Path $repo "$pluginDir\bin"
function Get-BinSnapshot {
  if (-not (Test-Path -LiteralPath $binDir)) { return '' }
  (Get-ChildItem -LiteralPath $binDir -Recurse -File | ForEach-Object { "$($_.FullName)|$($_.LastWriteTimeUtc.Ticks)|$($_.Length)" } | Sort-Object) -join "`n"
}
$binBefore = Get-BinSnapshot
$out = Join-Path $env:TEMP "scrooge-release-$PID"
if (Test-Path -LiteralPath $out) { Remove-Item -LiteralPath $out -Recurse -Force }

try {
  $log = & dotnet build (Join-Path $repo "$pluginDir\Scrooge.csproj") -c Release -p:Platform=x64 -o $out -nologo -clp:NoSummary 2>&1 | ForEach-Object { "$_" }
  $buildExit = $LASTEXITCODE
  $binMoved = (Get-BinSnapshot) -ne $binBefore
  "  Release build -> $out (exit $buildExit)"
  if ($binMoved) { "  FAIL: a file under $binDir changed during the build (the check must never write bin\)" }
  if ($buildExit -ne 0) { $log | Where-Object { $_ -match ': error ' } | Sort-Object -Unique | ForEach-Object { "  $_" }; "  FAIL: the Release build did not compile"; exit 1 }
  if ($binMoved) { exit 1 }

  $zip = Join-Path $out "$pluginDir\latest.zip"
  if (-not (Test-Path -LiteralPath $zip)) { "  FAIL: no packaged latest.zip at $zip"; exit 1 }
  Add-Type -AssemblyName System.IO.Compression.FileSystem
  $archive = [System.IO.Compression.ZipFile]::OpenRead($zip)
  try {
    $entry = $archive.Entries | Where-Object { $_.FullName -eq 'Scrooge.dll' } | Select-Object -First 1
    if (-not $entry) { "  FAIL: latest.zip holds no Scrooge.dll"; exit 1 }
    $bytes = [System.IO.MemoryStream]::new()
    $s = $entry.Open(); try { $s.CopyTo($bytes) } finally { $s.Dispose() }
  } finally { $archive.Dispose() }
  $bytes.Position = 0
  $pe = [System.Reflection.PortableExecutable.PEReader]::new($bytes)
  $md = [System.Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)

  # Every name the packaged DLL defines (types, methods, fields, properties, events), generic arity
  # trimmed; a compiler-made name such as <Name>b__0 or <Name>k__BackingField counts as Name.
  $defined = [System.Collections.Generic.HashSet[string]]::new()
  $namespaces = [System.Collections.Generic.HashSet[string]]::new()
  $add = {
    param($name)
    $plain = $name -replace '`\d+$', ''
    [void]$defined.Add($plain)
    foreach ($g in [regex]::Matches($plain, '<([A-Za-z_]\w*)>')) { [void]$defined.Add($g.Groups[1].Value) }
  }
  foreach ($h in $md.TypeDefinitions) { $t = $md.GetTypeDefinition($h); & $add $md.GetString($t.Name); [void]$namespaces.Add($md.GetString($t.Namespace)) }
  foreach ($h in $md.MethodDefinitions) { & $add $md.GetString($md.GetMethodDefinition($h).Name) }
  foreach ($h in $md.FieldDefinitions) { & $add $md.GetString($md.GetFieldDefinition($h).Name) }
  foreach ($h in $md.PropertyDefinitions) { & $add $md.GetString($md.GetPropertyDefinition($h).Name) }
  foreach ($h in $md.EventDefinitions) { & $add $md.GetString($md.GetEventDefinition($h).Name) }
  $pe.Dispose()

  $hits = @($checked | Where-Object { $defined.Contains($_) })
  $nsHits = @($checkedNs | Where-Object { $ns = $_; @($namespaces | Where-Object { $_ -eq $ns -or $_.StartsWith("$ns.") }).Count -gt 0 })
  $recorder = $defined.Contains('RoundRecorder')

  "  packaged Scrooge.dll: $($defined.Count) defined names, $($namespaces.Count) namespaces"
  if ($hits.Count -gt 0) { "  FAIL: Debug names in the package: $($hits -join ', ') (put each back inside its fence, rename the shipping one, or name it in -Allow if it ships on purpose)" }
  if ($nsHits.Count -gt 0) { "  FAIL: Debug-only namespaces in the package: $($nsHits -join ', ')" }
  if ($hits.Count -eq 0 -and $nsHits.Count -eq 0) { "  none of the Debug names or namespaces is in the package" }
  if ($recorder) { "  RoundRecorder is in the package (the recorder ships)" } else { "  FAIL: RoundRecorder is missing from the package" }
  if ($hits.Count -gt 0 -or $nsHits.Count -gt 0 -or -not $recorder) { "  RED"; exit 1 }
  "  GREEN"
  exit 0
}
finally {
  if (Test-Path -LiteralPath $out) { Remove-Item -LiteralPath $out -Recurse -Force -ErrorAction SilentlyContinue }
}
