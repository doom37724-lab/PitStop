# Small helpers shared by the build and test scripts. Tested by tests\tools\run.ps1.

function Get-Dotnet { # the one on PATH, or the usual place
  $found = Get-Command dotnet -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
  if ($found) { return $found.Source }
  $usual = "C:\Program Files\dotnet\dotnet.exe"
  if (Test-Path $usual) { return $usual }
  throw "The .NET SDK wasn't found. Install .NET 10 SDK first."
}

function Get-InstallerVersion($iss) {
  if ((Get-Content $iss -Raw) -match '#define AppVersion "([\d.]+)"') { return $Matches[1] }
  throw "No AppVersion in $iss."
}

# Reads the answer of "dotnet list package --vulnerable --include-transitive --format json".
# Returns one line per known security problem (or per package list that couldn't be checked).
function Get-PackageProblems([string]$json) {
  $answer = $json | ConvertFrom-Json
  if (-not $answer.projects) { return "The package check gave no list of projects." }
  foreach ($p in @($answer.problems | Where-Object { $_ })) { "Couldn't check: $($p.text)" }
  foreach ($project in $answer.projects) {
    foreach ($f in @($project.frameworks | Where-Object { $_ })) {
      foreach ($package in @($f.topLevelPackages) + @($f.transitivePackages) | Where-Object { $_ }) {
        foreach ($v in @($package.vulnerabilities | Where-Object { $_ })) {
          "{0}: {1} {2} ({3}, {4})" -f (Split-Path $project.path -Leaf), $package.id, $package.resolvedVersion, $v.severity, $v.advisoryurl
        }
      }
    }
  }
}

# Writes "<hash>  <file name>" to <file>.sha256.txt next to the file (.txt so a double-click opens it) and returns that path.
function Write-Checksum($file) {
  $item = Get-Item $file
  $path = $item.FullName + ".sha256.txt"
  $hash = (Get-FileHash $item.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
  [IO.File]::WriteAllText($path, "$hash  $($item.Name)`r`n", (New-Object Text.ASCIIEncoding))
  $path
}

# True when the program was started from inside this folder. Unknown places count as "no", so we never stop those.
function Test-InFolder([string]$path, [string]$folder) {
  if (-not $path) { return $false }
  $full = [IO.Path]::GetFullPath($folder).TrimEnd('\') + '\'
  [IO.Path]::GetFullPath($path).StartsWith($full, [StringComparison]::OrdinalIgnoreCase)
}

# Every sign that PitStop really lives on this PC: installed for one user or everyone, running, or with saved history.
function Get-RealPitStop {
  foreach ($k in "HKCU:\Software", "HKLM:\SOFTWARE", "HKLM:\SOFTWARE\WOW6432Node") {
    if (Test-Path -LiteralPath "$k\Microsoft\Windows\CurrentVersion\Uninstall\{6E0C1B7A-5D2F-4C1E-9B5A-0F7C2D8E4A31}_is1") { "PitStop is installed" }
  }
  foreach ($f in "$env:LOCALAPPDATA\Programs\PitStop", "$env:ProgramFiles\PitStop") { if (Test-Path "$f\PitStop.exe") { "PitStop.exe is in $f" } }
  if (Get-Process PitStop -ErrorAction SilentlyContinue) { "PitStop is running" }
  if (@(Get-ChildItem $env:LOCALAPPDATA -Directory -Filter "PitStop*" -ErrorAction SilentlyContinue | Where-Object { $_.Name -eq "PitStop" -or $_.Name -like "PitStop.kept-*" }).Count) { "PitStop's settings and history are on this PC" }
}
