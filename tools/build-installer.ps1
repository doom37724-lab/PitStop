# Builds dist\PitStop-Setup-<version>.exe: runs the tests, publishes PitStop with .NET included
# (friends don't need to install anything), then packs it with Inno Setup.
$ErrorActionPreference = "Stop"
$repo = Split-Path $PSScriptRoot -Parent
Set-Location $repo
$dotnet = "C:\Program Files\dotnet\dotnet.exe"
$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "C:\Program Files (x86)\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1

& $dotnet test tests\PitStop.Core.Tests --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "Tests failed: no installer built." }
if (Test-Path publish) { Remove-Item publish -Recurse -Force }
& $dotnet publish src\PitStop.App -c Release -r win-x64 --self-contained true -o publish\PitStop --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "Publish failed." }
& $iscc /Q installer\PitStop.iss
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed." }
Get-ChildItem dist\*.exe | Select-Object Name, @{n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }
