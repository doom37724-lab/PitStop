# Starts PitStop, lets it settle, measures its own CPU + memory (window + WebView2 parts),
# then saves a screenshot. Usage: powershell -File tools\check-cost.ps1 [-Shot docs\private-screenshots\x.png] [-Keep]
# (save shots under docs\private-screenshots: they can show your own paths and apps, and that folder is never committed)
param([string]$Shot = "", [switch]$Keep, [int]$Seconds = 10)
$exe = Join-Path $PSScriptRoot "..\src\PitStop.App\bin\Release\net10.0-windows\win-x64\PitStop.exe"
$p = Start-Process $exe -PassThru
Start-Sleep 8
function Get-Tree($root) {
  $all = Get-CimInstance Win32_Process
  $ids = @($root); $grew = $true
  while ($grew) { $grew = $false; foreach ($x in $all) { if ($ids -contains $x.ParentProcessId -and -not ($ids -contains $x.ProcessId)) { $ids += $x.ProcessId; $grew = $true } } }
  $ids
}
function Get-CpuMs($ids) { $t = 0; foreach ($x in (Get-Process -Id $ids -ErrorAction SilentlyContinue)) { $t += $x.TotalProcessorTime.TotalMilliseconds }; $t }
$ids = Get-Tree $p.Id
$c0 = Get-CpuMs $ids; Start-Sleep $Seconds; $c1 = Get-CpuMs $ids
$cores = [Environment]::ProcessorCount
$mem = (Get-Process -Id $ids -ErrorAction SilentlyContinue | Measure-Object PrivateMemorySize64 -Sum).Sum / 1MB
"PitStop parts: $($ids.Count) processes"
"CPU: {0:N2}% of the whole PC ({1:N0}% of one core)" -f (($c1 - $c0) / ($Seconds * 10 * $cores)), (($c1 - $c0) / ($Seconds * 10))
"Memory (private): {0:N0} MB" -f $mem
if ($Shot) {
  Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System; using System.Drawing; using System.Runtime.InteropServices;
public static class PsShot {
  [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint f);
  [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
  public struct RECT { public int L, T, R, B; }
  public static void Save(IntPtr h, string path) {
    SetProcessDPIAware(); RECT r; GetWindowRect(h, out r);
    using (var bmp = new Bitmap(r.R - r.L, r.B - r.T)) { using (var g = Graphics.FromImage(bmp)) { var dc = g.GetHdc(); PrintWindow(h, dc, 2); g.ReleaseHdc(dc); } bmp.Save(path); }
  }
}
'@
  [PsShot]::Save((Get-Process -Id $p.Id).MainWindowHandle, (Join-Path (Get-Location) $Shot)); "Screenshot: $Shot"
}
if (-not $Keep) { Stop-Process -Id $p.Id } else { "Left running: pid $($p.Id)" }
