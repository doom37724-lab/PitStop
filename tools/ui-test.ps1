# Click-through test of every PitStop screen, using ONLY test items it makes itself:
#  - a dummy app that uses 600 MB (for game mode to suggest and close),
#  - a made-up startup entry "PitStopTest-UI" (marked New, switched off, then back on),
#  - a made-up scheduled task "PitStopTest-UI-Task" for your account only, at sign-in (listed, never switched; removed at the end),
#  - a made-up app "PitStop Test App" (installed into the test folder, then removed with one-click Uninstall),
#  - three made-up "old" files in %TEMP%\PitStopUITest (recycled, then restored).
# Uses its own data folder, so your real PitStop history and settings are not touched.
# Your own PitStop can stay open: the test copy runs beside it.
# Run: powershell -ExecutionPolicy Bypass -File tools\ui-test.ps1
$ErrorActionPreference = "Stop"
$repo = Split-Path $PSScriptRoot -Parent
$exe = Join-Path $repo "src\PitStop.App\bin\Debug\net10.0-windows\win-x64\PitStop.exe"
$dummy = Join-Path $repo "tests\PitStopDummy\bin\Debug\net10.0-windows\PitStopDummy.exe"
$work = Join-Path $env:TEMP "PitStopUITest"
$shots = Join-Path $repo "docs\screenshots\ui"
$run = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
$approved = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"

. (Join-Path $PSScriptRoot "common.ps1")
$builds = Join-Path $repo "src\PitStop.App\bin"; $dummies = Join-Path $repo "tests\PitStopDummy\bin"
# only copies started from this repo's build folder are ours to stop; any other one is somebody's real PitStop
function Stop-Ours($name, $folder) { Get-Process $name -ErrorAction SilentlyContinue | Where-Object { Test-InFolder $_.Path $folder } | Stop-Process }
Stop-Ours PitStop $builds
Stop-Ours PitStopDummy $dummies
if (Test-Path $work) { Remove-Item $work -Recurse -Force }
if (Test-Path $shots) { Remove-Item $shots -Recurse -Force }
New-Item -ItemType Directory -Force "$work\data", "$work\old", $shots | Out-Null

# made-up old files
$old = (Get-Date).AddDays(-30)
foreach ($n in "old-a.log", "old-b.tmp", "old-c.dat") {
  $p = "$work\old\$n"; [IO.File]::WriteAllBytes($p, [byte[]]::new(2MB + (Get-Random -Max 1000)))
  $f = Get-Item $p; $f.CreationTime = $old; $f.LastWriteTime = $old; $f.LastAccessTime = $old
}
# made-up installed app (per-user, inside the test folder) for the one-click uninstall test
$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "C:\Program Files (x86)\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
& $iscc /Q (Join-Path $repo "tests\TestApp\TestApp.iss") | Out-Null
Start-Process (Join-Path $repo "tests\TestApp\bin\PitStopTestApp-Setup.exe") -ArgumentList "/VERYSILENT /SUPPRESSMSGBOXES /CURRENTUSER /NORESTART /DIR=`"$work\apps\PitStopTestApp`"" -Wait
$testKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{3C1F7A52-9B0E-4D6A-8E21-7F5B0C9D1A44}_is1"
"Test app installed: " + (Test-Path $testKey)
# what the made-up app will leave behind: a file in its own folder, a folder in AppData, and a desktop shortcut
$left = "$env:APPDATA\PitStop Test App"; $link = Join-Path ([Environment]::GetFolderPath("Desktop")) "PitStop Test App.lnk"
New-Item -ItemType Directory -Force $left | Out-Null; Set-Content "$left\settings.ini" "made up"; Set-Content "$work\apps\PitStopTestApp\made-later.log" "made up"
$sc = (New-Object -ComObject WScript.Shell).CreateShortcut($link); $sc.TargetPath = "$work\apps\PitStopTestApp\readme.txt"; $sc.Save()
# made-up startup entry
New-ItemProperty -Path $run -Name "PitStopTest-UI" -Value "`"$dummy`" --from-startup" -PropertyType String -Force | Out-Null
# made-up scheduled task for this account only (no admin); if Windows refuses, the test says so and goes on without it
try {
  Register-ScheduledTask -TaskName "PitStopTest-UI-Task" -Action (New-ScheduledTaskAction -Execute $dummy -Argument "--from-task") `
    -Trigger (New-ScheduledTaskTrigger -AtLogOn -User "$env:USERDOMAIN\$env:USERNAME") -Description "Made up by the PitStop UI test" -Force | Out-Null
} catch { "Made-up scheduled task skipped: " + $_.Exception.Message }
# memory-hungry dummy app
$d = Start-Process $dummy -ArgumentList "--heavy" -PassThru
Start-Sleep 3

# two made-up after-game reports (no game is started; these are only for the page)
New-Item -ItemType Directory -Force "$work\data" | Out-Null
$reports = @{ Version = 1; Reports = @(
  @{ Id = "uitest1"; Game = "Made Up Game"; Started = "2026-12-13T20:00:00"; Ended = "2026-12-13T20:42:00"; Minutes = 42; Answer = "processor"
     Headline = "Your processor was maxed out for 31 minutes, but your graphics card was mostly idle."; Explain = "Made-up report for the click-through test."
     Numbers = @("Played: 42 minutes with the game in front", "Processor, whole: average 93%", "Graphics card: average 41%"); Unsure = @() },
  @{ Id = "uitest2"; Game = "Another <Made Up> Game"; Started = "2026-12-12T18:00:00"; Ended = "2026-12-12T18:15:00"; Minutes = 15; Answer = "nothing"
     Headline = "Nothing stood out."; Explain = "Made-up report."; Numbers = @("Played: 15 minutes with the game in front"); Unsure = @("Made-up unsure line.") }) }
$reports | ConvertTo-Json -Depth 5 | Set-Content -Encoding UTF8 "$work\data\game-reports.json"

# a "known" startup list in the test data folder holding every entry already there except the made-up one, so the
# Startup screen marks only "PitStopTest-UI" as New (names only; the folder is deleted at the end)
$known = @()
foreach ($r in @(@("UserRun", $run), @("MachineRun", "HKLM:\Software\Microsoft\Windows\CurrentVersion\Run"), @("MachineRun32", "HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run"))) {
  $k = Get-Item $r[1] -ErrorAction SilentlyContinue
  if ($k) { foreach ($n in $k.GetValueNames()) { if ($n -ne "PitStopTest-UI") { $known += @{ Id = "$($r[0])|$n"; Kind = $r[0]; ValueName = $n; Name = $n; FirstSeen = "2026-01-01T00:00:00Z"; Told = $true; Known = $true } } } }
}
foreach ($f in @(@("UserFolder", [Environment]::GetFolderPath("Startup")), @("CommonFolder", [Environment]::GetFolderPath("CommonStartup")))) {
  Get-ChildItem $f[1] -File -Force -ErrorAction SilentlyContinue | Where-Object { $_.Name -ne "desktop.ini" } | ForEach-Object {
    $known += @{ Id = "$($f[0])|$($_.Name)"; Kind = $f[0]; ValueName = $_.Name; Name = $_.Name; FirstSeen = "2026-01-01T00:00:00Z"; Told = $true; Known = $true } }
}
@{ Version = 1; Kinds = @("UserRun", "MachineRun", "MachineRun32", "UserFolder", "CommonFolder"); Entries = [object[]]$known } |
  ConvertTo-Json -Depth 4 | Set-Content -Encoding UTF8 "$work\data\startup-known.json"

$env:PITSTOP_DATA_DIR = "$work\data"; $env:PITSTOP_SHOTS = $shots; $env:PITSTOP_TEST_JS = Join-Path $PSScriptRoot "ui-test.js"
$p = Start-Process $exe -PassThru
if (-not $p.WaitForExit(420000)) { "PitStop test timed out"; $p | Stop-Process }
Remove-Item Env:PITSTOP_DATA_DIR, Env:PITSTOP_SHOTS, Env:PITSTOP_TEST_JS

"--- test log ---"; Get-Content "$shots\test-log.txt" -ErrorAction SilentlyContinue
"--- checks on the real PC ---"
"Test files back in place: " + (@(Get-ChildItem "$work\old" -File).Count -eq 3)
$sw = (Get-ItemProperty $approved -ErrorAction SilentlyContinue)."PitStopTest-UI"
"Test startup entry switched back on: " + (($null -eq $sw) -or (($sw[0] -band 1) -eq 0))
"Leftovers put back by Undo everything: " + ((Test-Path "$left\settings.ini") -and (Test-Path "$work\apps\PitStopTestApp\made-later.log") -and (Test-Path $link))
"Test app removed by one-click uninstall: " + (-not (Test-Path $testKey) -and -not (Test-Path "$work\apps\PitStopTestApp\readme.txt"))
"Dummy app reopened by Back to normal: " + [bool](Get-Process PitStopDummy -ErrorAction SilentlyContinue)

# tidy up everything the test made
Stop-Ours PitStopDummy $dummies
Remove-ItemProperty -Path $run -Name "PitStopTest-UI" -ErrorAction SilentlyContinue
Remove-ItemProperty -Path $approved -Name "PitStopTest-UI" -ErrorAction SilentlyContinue
Unregister-ScheduledTask -TaskName "PitStopTest-UI-Task" -Confirm:$false -ErrorAction SilentlyContinue
if (Test-Path $testKey) { $u = (Get-ItemProperty $testKey).UninstallString.Trim('"'); Start-Process $u -ArgumentList "/VERYSILENT /SUPPRESSMSGBOXES" -Wait }
Remove-Item $left, $link -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
"Tidied up."
