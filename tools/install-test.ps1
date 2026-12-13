# Installs the real PitStop silently for this user (without "start with Windows"), checks it runs, then uninstalls it.
# ONLY for a PC without PitStop: it refuses when PitStop is installed, running, or has left its history there.
# (tests\installer\run.ps1 tests keeping the history, with a throwaway copy, and is safe on any PC.)
# Run it OUTSIDE the Claude app (e.g. its Terminal panel), so AppData isn't redirected. Writes dist\install-test.txt.
$repo = Split-Path $PSScriptRoot -Parent
. (Join-Path $PSScriptRoot "common.ps1")
$real = @(Get-RealPitStop)
if ($real.Count) { "Stopped, nothing was changed. This test needs a PC without PitStop, but:"; $real | ForEach-Object { " - $_" }; exit 1 }

$out = Join-Path $repo "dist\install-test.txt"
$setup = Get-Item (Join-Path $repo "dist\PitStop-Setup-$(Get-InstallerVersion (Join-Path $repo 'installer\PitStop.iss')).exe") -ErrorAction SilentlyContinue
if (-not $setup) { "Build the installer first: tools\build-installer.ps1"; exit 1 }
$dir = Join-Path $env:LOCALAPPDATA "Programs\PitStop"
$log = @("Installer: $($setup.Name)")
function Check($what, $ok) { $script:log += ("{0}: {1}" -f $what, $(if ($ok) { "OK" } else { "FAILED" })) }

$installArgs = '/VERYSILENT /SUPPRESSMSGBOXES /CURRENTUSER /NORESTART /TASKS="" /LOG="' + (Join-Path $repo 'dist\install-log.txt') + '"'
$p = Start-Process $setup.FullName -ArgumentList $installArgs -PassThru -Wait
Check "Installer finished (exit code $($p.ExitCode))" ($p.ExitCode -eq 0)
Check "PitStop.exe installed in $dir" (Test-Path "$dir\PitStop.exe")
Check "Start menu shortcut" (Test-Path "$env:APPDATA\Microsoft\Windows\Start Menu\Programs\PitStop.lnk")
Check "No 'start with Windows' entry (not ticked)" ($null -eq (Get-ItemProperty "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run" -ErrorAction SilentlyContinue).PitStop)
$size = (Get-ChildItem $dir -Recurse -File | Measure-Object Length -Sum).Sum / 1MB
$log += ("Installed size: {0:N0} MB" -f $size)

$app = Start-Process "$dir\PitStop.exe" -PassThru
Start-Sleep 10
$running = Get-Process -Id $app.Id -ErrorAction SilentlyContinue
Check "Installed PitStop opens and keeps running" ($null -ne $running)
Check "Window title is PitStop" ($running.MainWindowTitle -eq "PitStop")
Check "Settings folder made in the real AppData" (Test-Path "$env:LOCALAPPDATA\PitStop")
$app | Stop-Process -ErrorAction SilentlyContinue
Start-Sleep 2
$mine = "$env:LOCALAPPDATA\PitStop\install-test.txt"; Set-Content $mine "made by install-test.ps1" # stands in for the history

$un = Start-Process "$dir\unins000.exe" -ArgumentList "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART" -PassThru -Wait
Start-Sleep 3
Check "Uninstaller finished (exit code $($un.ExitCode))" ($un.ExitCode -eq 0)
Check "Program folder removed" (-not (Test-Path "$dir\PitStop.exe"))
Check "Start menu shortcut removed" (-not (Test-Path "$env:APPDATA\Microsoft\Windows\Start Menu\Programs\PitStop.lnk"))
Check "Screen cache removed" (-not (Test-Path "$env:LOCALAPPDATA\PitStop\WebView2"))
Check "Settings and history kept" (Test-Path $mine)
# there was no PitStop folder before this test (checked at the top), so everything in it is the test's own
Remove-Item "$env:LOCALAPPDATA\PitStop" -Recurse -Force -ErrorAction SilentlyContinue
$log | Set-Content $out -Encoding utf8
$log
"DONE"
