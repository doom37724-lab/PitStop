# Installs PitStop silently for this user (without "start with Windows"), checks it runs, then uninstalls it.
# Run it OUTSIDE the Claude app (e.g. its Terminal panel), so AppData isn't redirected. Writes dist\install-test.txt.
$repo = Split-Path $PSScriptRoot -Parent
$out = Join-Path $repo "dist\install-test.txt"
$setup = Get-ChildItem (Join-Path $repo "dist\PitStop-Setup-*.exe") | Select-Object -First 1
$dir = Join-Path $env:LOCALAPPDATA "Programs\PitStop"
$log = @("Installer: $($setup.Name)")
function Check($what, $ok) { $script:log += ("{0}: {1}" -f $what, $(if ($ok) { "OK" } else { "FAILED" })) }

Get-Process PitStop -ErrorAction SilentlyContinue | Stop-Process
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

$un = Start-Process "$dir\unins000.exe" -ArgumentList "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART" -PassThru -Wait
Start-Sleep 3
Check "Uninstaller finished (exit code $($un.ExitCode))" ($un.ExitCode -eq 0)
Check "Program folder removed" (-not (Test-Path "$dir\PitStop.exe"))
Check "Start menu shortcut removed" (-not (Test-Path "$env:APPDATA\Microsoft\Windows\Start Menu\Programs\PitStop.lnk"))
Check "Settings and history folder removed" (-not (Test-Path "$env:LOCALAPPDATA\PitStop"))
$log | Set-Content $out -Encoding utf8
$log
"DONE"
