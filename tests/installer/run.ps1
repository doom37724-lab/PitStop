# Tests the real installer script (installer\PitStop.iss) with a throwaway copy: its own app id, name, lock, install
# folder, Start menu folder and data folder, and a text file instead of the app. The real PitStop and its history are
# never touched. Everything runs on an invisible desktop, so no window appears. Cleans up after itself.
# Run: powershell -ExecutionPolicy Bypass -File tests\installer\run.ps1      (needs Inno Setup 6)
# -OldDeleteOrder also shows that 0.3.1's own uninstaller, and an upgrade without the rescue, do lose the history.
param([string]$Script = "", [switch]$OldDeleteOrder)
$ErrorActionPreference = "Stop"
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
if (-not $Script) { $Script = Join-Path $repo "installer\PitStop.iss" }
$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw "Inno Setup 6 is needed for this test." }
Add-Type -Path (Join-Path $PSScriptRoot "HiddenDesktop.cs")

$tag = "PitStopInstallerTest$PID"
$work = Join-Path ([IO.Path]::GetTempPath()) $tag
$app = "$work\app"; $data = "$work\data"; $menu = "$work\menu"
$key = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\${tag}_is1"
$script:failed = 0
function Check($what, $ok) { if ($ok) { "  OK      $what" } else { $script:failed++; "  FAILED  $what" } }

function Build($iss, $payload, $name, $extra = @()) {
  $defines = @("/DAppIdValue=$tag", "/DAppName=$tag", "/DMutexName=Local\$tag", "/DSrc=$work\$payload", "/DDataDir=$data", "/DMenuDir=$menu") + $extra
  & $iscc /Q @defines "/O$work\setup" "/F$name" $iss | Out-Null
  if ($LASTEXITCODE -ne 0) { throw "Inno Setup could not build $name." }
}
function Install($name) {
  $code = [HiddenDesktop]::Run("$work\setup\$name.exe", "/VERYSILENT /SUPPRESSMSGBOXES /CURRENTUSER /NORESTART /TASKS=`"`" /DIR=`"$app`"", @(), 60)
  if ($code -ne 0) { throw "$name did not install (code $code)." }
}
function Uninstall($options = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART", $answers = @()) {
  $script:code = [HiddenDesktop]::Run("$app\unins000.exe", $options, [string[]]$answers, 60)
  # the uninstaller deletes its own program file just after it has finished
  for ($i = 0; $i -lt 40 -and (Test-Path "$app\unins000.exe") -and $script:code -eq 0; $i++) { Start-Sleep -Milliseconds 100 }
  if ($script:code -eq -1) { throw "The uninstaller got stuck: $([HiddenDesktop]::Seen -join '; ')" }
}
function Use-PitStop { # what PitStop leaves behind after being used
  New-Item -ItemType Directory -Force "$data\WebView2\EBWebView", "$data\more" | Out-Null
  Set-Content "$data\history.json" "my history"; Set-Content "$data\settings.json" "my settings"
  Set-Content "$data\more\x.txt" "x"; Set-Content "$data\WebView2\EBWebView\cache.bin" "cache"
}
function Test-Kept { (Test-Path "$data\history.json") -and (Get-Content "$data\history.json") -eq "my history" -and (Get-Content "$data\settings.json") -eq "my settings" -and (Test-Path "$data\more\x.txt") }
function Test-Gone { -not (Test-Path $app) -and -not (Test-Path $key) -and -not (Test-Path "$menu\$tag.lnk") }
function Get-Aside { @(Get-ChildItem $work -Directory -Filter "data.kept-*") }
function Reset { if (Test-Path "$app\unins000.exe") { Uninstall }; foreach ($d in @($app, $data) + @(Get-Aside | ForEach-Object FullName)) { if (Test-Path $d) { Remove-Item $d -Recurse -Force } } }
$questions = @("Are you sure you want to completely remove", "Yes", "successfully removed", "OK")

try {
  New-Item -ItemType Directory -Force "$work\new", "$work\old", "$work\temp" | Out-Null
  $env:TEMP = "$work\temp"; $env:TMP = "$work\temp" # the uninstaller's own working copies get tidied up too
  Set-Content "$work\new\PitStop.exe" "stand-in, new"
  Set-Content "$work\old\PitStop.exe" "stand-in, old"; Set-Content "$work\old\only-in-old.dll" "x"
  Build $Script "new" "new"
  Build (Join-Path $PSScriptRoot "old-style.iss") "old" "old"

  "Fresh install, silent uninstall"
  Install "new"; Check "installed" ((Test-Path "$app\PitStop.exe") -and (Test-Path $key) -and (Test-Path "$menu\$tag.lnk"))
  Use-PitStop; Uninstall
  Check "history and settings kept" (Test-Kept); Check "screen cache removed" (-not (Test-Path "$data\WebView2"))
  Check "program removed" (Test-Gone); Check "nothing left next door" ((Get-Aside).Count -eq 0)
  Install "new"; Check "installed again: history still there" (Test-Kept); Reset

  "Old version, upgraded, silent uninstall"
  Install "old"; Use-PitStop; Install "new"; Check "upgrade leaves the history alone" (Test-Kept)
  Uninstall
  Check "history and settings kept" (Test-Kept); Check "screen cache removed" (-not (Test-Path "$data\WebView2"))
  Check "files only the old version had are removed too" (Test-Gone); Reset

  "Asked, with the button that's already picked"
  Install "old"; Install "new"; Use-PitStop; Uninstall "" ($questions + @("Keep your undo history", "default"))
  Check "the question was asked, and Yes was already picked" (@([HiddenDesktop]::Seen | Where-Object { $_ -match "(?s)Keep your undo history and settings\?.*\| Yes$" }).Count -eq 1)
  Check "history and settings kept" (Test-Kept); Check "program removed" (Test-Gone); Reset

  "Asked, answered No"
  Install "new"; Use-PitStop; New-Item -ItemType Directory "$data.kept-20200101000000" | Out-Null
  Uninstall "" ($questions + @("Keep your undo history", "No"))
  Check "whole data folder removed" (-not (Test-Path $data)); Check "leftovers next door removed" ((Get-Aside).Count -eq 0); Check "program removed" (Test-Gone); Reset

  "History file in use"
  Install "old"; Install "new"; Use-PitStop
  $lock = [IO.File]::Open("$data\history.json", "Open", "Read", "None")
  try { Uninstall } finally { $lock.Close() }
  Check "uninstall stops with an error" ($script:code -ne 0); Check "nothing was lost" (Test-Kept); Check "PitStop is still installed" ((Test-Path "$app\PitStop.exe") -and (Test-Path $key)); Reset

  "An earlier uninstall was cut off halfway"
  foreach ($d in "20200101000000", "20210101000000") { New-Item -ItemType Directory "$data.kept-$d" | Out-Null; Set-Content "$data.kept-$d\history.json" $d }
  Install "new"; Check "the newest history is put back" ((Get-Content "$data\history.json") -eq "20210101000000")
  Check "the older one isn't thrown away" ((Get-Aside).Count -eq 1); Reset

  "Nothing to keep"
  Install "new"; New-Item -ItemType Directory $data | Out-Null; Uninstall; Check "no empty folder left" (-not (Test-Path $data)); Reset

  if ($OldDeleteOrder) {
    "Why this is needed (these two are meant to lose the history)"
    Install "old"; Use-PitStop; Uninstall; Check "0.3.1's uninstaller deletes the history" (-not (Test-Path $data)); Reset
    Build (Join-Path $PSScriptRoot "old-style.iss") "new" "line-gone" @("/DDropOldLine")
    Install "old"; Use-PitStop; Install "line-gone"; Uninstall; Check "only taking the line out still deletes it after an upgrade" (-not (Test-Path $data)); Reset
  }
}
catch { $script:failed++; "  FAILED  $_" }
finally {
  if (Test-Path "$app\unins000.exe") { try { Uninstall } catch { } }
  if (Test-Path $key) { Remove-Item $key -Recurse -Force }
  for ($i = 0; $i -lt 20 -and (Test-Path $work); $i++) { try { Remove-Item $work -Recurse -Force } catch { Start-Sleep -Milliseconds 250 } }
}
Check "tidied up" (-not (Test-Path $work) -and -not (Test-Path $key))
if ($script:failed) { "$($script:failed) FAILED"; exit 1 }
"All installer tests passed."
