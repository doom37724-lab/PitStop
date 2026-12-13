# Tests PitStop's page (the real index.html, app.js, screens.js and app.css) in a browser with no window.
# PitStop itself isn't started and nothing on this PC is changed: stub.js stands in for it, and every name is made up.
# The page is put together in a new temp folder, with its own browser profile, and removed again afterwards.
# Run: powershell -ExecutionPolicy Bypass -File tests\page\run.ps1
# -Page: another wwwroot folder to test (e.g. an older version, to see the tests fail there).  -All: show every line.
param([string]$Page, [switch]$All)
$ErrorActionPreference = "Stop"
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
if (-not $Page) { $Page = Join-Path $repo "src\PitStop.App\wwwroot" }
$edge = @("${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe", "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $edge) { "Microsoft Edge wasn't found."; exit 2 }
$utf8 = New-Object Text.UTF8Encoding $false
$work = Join-Path ([IO.Path]::GetTempPath()) ("PitStopPageTest-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory $work | Out-Null
$bad = 0
try {
  Copy-Item (Join-Path $Page "*") $work -Recurse
  Copy-Item (Join-Path $PSScriptRoot "stub.js"), (Join-Path $PSScriptRoot "page-test.js") $work
  $html = [IO.File]::ReadAllText((Join-Path $work "index.html"), $utf8)
  $html = $html.Replace('<script src="app.js">', '<script src="stub.js"></script><script src="app.js">').Replace('</body>', '<script src="page-test.js"></script></body>')
  # once with the page's own safety rules, and once without them, so a name that does become page code really runs and is caught
  $open = [regex]::Replace($html, '<meta http-equiv="Content-Security-Policy"[^>]*>', '')
  if ($open -eq $html) { "The page has lost its safety rules (Content-Security-Policy)."; $bad++ }
  foreach ($run in @(@("with", $html), @("without", $open))) {
    $file = Join-Path $work "test-$($run[0]).html"
    [IO.File]::WriteAllText($file, $run[1], $utf8)
    $psi = New-Object Diagnostics.ProcessStartInfo $edge
    $psi.Arguments = "--headless=new --disable-gpu --no-first-run --disable-extensions --disable-sync --disable-background-networking --host-resolver-rules=`"MAP * ~NOTFOUND`" --window-size=1180,820 --virtual-time-budget=20000 --user-data-dir=`"$work\profile-$($run[0])`" --dump-dom `"$(([Uri]$file).AbsoluteUri)`""
    $psi.UseShellExecute = $false; $psi.CreateNoWindow = $true; $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true; $psi.StandardOutputEncoding = $utf8
    $p = [Diagnostics.Process]::Start($psi)
    $read = $p.StandardOutput.ReadToEndAsync(); $noise = $p.StandardError.ReadToEndAsync()   # the browser's own chatter: read so it can't block, not shown
    if (-not $read.Wait(120000)) { & taskkill.exe /PID $p.Id /T /F | Out-Null; "FAIL the browser didn't finish in time"; $bad++; continue }
    $dom = $read.Result
    $m = [regex]::Match($dom, '<pre id="results" data-failed="(\d+)" data-total="(\d+)">(.*?)</pre>', 'Singleline')
    if (-not $m.Success) { "FAIL the tests didn't run to the end ($($run[0]) safety rules)"; $bad++; continue }
    $lines = [Net.WebUtility]::HtmlDecode($m.Groups[3].Value) -split "`n" | Where-Object { $_ -and ($All -or $_ -notlike "PASS*") }
    $lines
    "{0} of {1} page checks passed ({2} the page's safety rules)" -f ([int]$m.Groups[2].Value - [int]$m.Groups[1].Value), $m.Groups[2].Value, $run[0]
    $bad += [int]$m.Groups[1].Value
  }
} finally {
  # the browser can hold on to its profile for a moment after it has finished
  for ($i = 0; $i -lt 20 -and (Test-Path $work); $i++) { try { Remove-Item $work -Recurse -Force -ErrorAction Stop } catch { Start-Sleep -Milliseconds 250 } }
}
if ($bad) { exit 1 }
