# Builds dist\PitStop-Setup-<version>.exe: checks the packages for known security problems, runs the tests, publishes
# PitStop with .NET included (friends don't need to install anything), packs it with Inno Setup, then writes its
# SHA-256 checksum next to it. Put both files on the GitHub release.
$ErrorActionPreference = "Stop"
$repo = Split-Path $PSScriptRoot -Parent
Set-Location $repo
. (Join-Path $PSScriptRoot "common.ps1")
$dotnet = Get-Dotnet
$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "C:\Program Files (x86)\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw "Inno Setup 6 wasn't found." }

$version = Get-InstallerVersion installer\PitStop.iss
$appVersion = ([xml](Get-Content src\PitStop.App\PitStop.App.csproj -Raw)).Project.PropertyGroup.Version | Select-Object -First 1
if ($appVersion -ne $version) { throw "The app says version $appVersion but the installer says ${version}: make them the same first." }

& $dotnet restore PitStop.slnx -v q
if ($LASTEXITCODE -ne 0) { throw "Restore failed." }
$answer = (& $dotnet list PitStop.slnx package --vulnerable --include-transitive --format json) -join "`n"
if ($LASTEXITCODE -ne 0) { throw "The package security check failed (it needs internet): no installer built.`n$answer" }
$problems = @(Get-PackageProblems $answer)
if ($problems.Count) { throw "Packages with known security problems: no installer built.`n$($problems -join "`n")" }
"Packages: no known security problems."

& $dotnet test tests\PitStop.Core.Tests --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "Tests failed: no installer built." }
foreach ($t in "tests\page\run.ps1", "tests\tools\run.ps1", "tests\installer\run.ps1") {
  if (-not (Test-Path $t)) { continue }
  & powershell -NoProfile -ExecutionPolicy Bypass -File $t
  if ($LASTEXITCODE -ne 0) { throw "$t failed: no installer built." }
}
if (Test-Path publish) { Remove-Item publish -Recurse -Force }
& $dotnet publish src\PitStop.App -c Release -r win-x64 --self-contained true -o publish\PitStop --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "Publish failed." }
& $iscc /Q installer\PitStop.iss
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed." }
$setup = "dist\PitStop-Setup-$version.exe"
$sum = Write-Checksum $setup
Get-Item $setup | Select-Object Name, @{n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }
"Checksum ($(Split-Path $sum -Leaf)):"; Get-Content $sum
