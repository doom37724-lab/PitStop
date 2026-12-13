# Tests tools\common.ps1 with made-up input only. Run: powershell -ExecutionPolicy Bypass -File tests\tools\run.ps1
$ErrorActionPreference = "Stop"
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
. (Join-Path $repo "tools\common.ps1")
$script:failed = 0
function Check($what, $ok) { if ($ok) { "  OK      $what" } else { $script:failed++; "  FAILED  $what" } }

Check "dotnet is found" (Test-Path (Get-Dotnet))
$path = $env:PATH; $env:PATH = ""
try { $fallback = try { Get-Dotnet } catch { "$_" } } finally { $env:PATH = $path }
Check "dotnet missing from PATH: the usual place, or a clear message" ($fallback -eq "C:\Program Files\dotnet\dotnet.exe" -or $fallback -like "The .NET SDK*")

$clean = '{"version":1,"projects":[{"path":"C:/x/A.csproj"},{"path":"C:/x/B.csproj"}]}'
Check "clean packages: nothing reported" (@(Get-PackageProblems $clean).Count -eq 0)
$package = '{"id":"Made.Up","resolvedVersion":"1.0.0","vulnerabilities":[{"severity":"High","advisoryurl":"https://example.com/1"}]}'
$direct = '{"version":1,"projects":[{"path":"C:/x/A.csproj","frameworks":[{"framework":"net10.0","topLevelPackages":[' + $package + ']}]}]}'
$deep = '{"version":1,"projects":[{"path":"C:/x/A.csproj","frameworks":[{"framework":"net10.0","transitivePackages":[' + $package + ']}]}]}'
Check "a bad package is reported" ((Get-PackageProblems $direct) -eq "A.csproj: Made.Up 1.0.0 (High, https://example.com/1)")
Check "a bad package inside another package is reported" (@(Get-PackageProblems $deep).Count -eq 1)
Check "a check that couldn't finish is reported" (@(Get-PackageProblems '{"version":1,"problems":[{"level":"error","text":"offline"}],"projects":[{"path":"a"}]}').Count -eq 1)
Check "an empty answer is reported" (@(Get-PackageProblems '{"version":1}').Count -eq 1)

$work = Join-Path ([IO.Path]::GetTempPath()) "PitStopToolsTest$PID"
New-Item -ItemType Directory $work | Out-Null
try {
  [IO.File]::WriteAllText("$work\a b.exe", "abc")
  $sum = Write-Checksum "$work\a b.exe"
  Check "checksum file: hash, two spaces, file name" ([IO.File]::ReadAllText($sum) -ceq "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad  a b.exe`r`n")
  Check "checksum file sits next to the installer" ($sum -eq "$((Get-Item "$work\a b.exe").FullName).sha256.txt")
} finally { Remove-Item $work -Recurse -Force }

Check "a copy from the build folder is ours" (Test-InFolder "C:\Repo\src\PitStop.App\bin\Debug\PitStop.exe" "c:\repo\src\PitStop.App\bin")
Check "the installed copy isn't" (-not (Test-InFolder "C:\Users\x\AppData\Local\Programs\PitStop\PitStop.exe" "C:\Repo\src\PitStop.App\bin"))
Check "a folder that only starts the same isn't" (-not (Test-InFolder "C:\Repo\src\PitStop.App\bin-old\PitStop.exe" "C:\Repo\src\PitStop.App\bin"))
Check "a copy whose place is hidden isn't" (-not (Test-InFolder $null "C:\Repo"))
Check "the installer has a version" ((Get-InstallerVersion (Join-Path $repo "installer\PitStop.iss")) -match '^\d+\.\d+\.\d+$')

if ($script:failed) { "$($script:failed) FAILED"; exit 1 }
"All tools tests passed."
