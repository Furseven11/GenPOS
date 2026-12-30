<#
.SYNOPSIS
  Opens the built Windows app and looks at its window while it starts, so a plain white window is found before an owner sees it.

.DESCRIPTION
  Takes a picture of the window many times a second, writes down what was seen and when (watch.txt), and keeps a picture each time
  the window changes. Fails when the window stayed plain white longer than -LongestWhiteMs, or never showed a screen.
  Runs in Windows PowerShell 5.1. Only for a test machine: it starts the app with this user's own data folder.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File build\windows\Watch-Start.ps1 -Exe artifacts\windows\publish\UniversalPOS.App.exe -Out artifacts\start
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Exe,
    [Parameter(Mandatory)] [string] $Out,
    [int] $Seconds = 25,
    [int] $LongestWhiteMs = 400,
    # Beta app only: also fills it with the sample store and signs in (Drive-Beta.ps1).
    [switch] $SampleStore,
    [switch] $ReportOnly
)

$ErrorActionPreference = 'Stop'
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
public static class Eye
{
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
    private delegate bool Each(IntPtr window, IntPtr more);
    [DllImport("user32.dll")] private static extern bool EnumWindows(Each each, IntPtr more);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);

    /// <summary>The largest window on show of a program, or an empty rectangle.</summary>
    public static Rectangle Find(int processId)
    {
        var best = Rectangle.Empty;
        EnumWindows((window, _) =>
        {
            uint owner; Rect r; int hidden;
            GetWindowThreadProcessId(window, out owner);
            if (owner == processId && IsWindowVisible(window) && GetWindowRect(window, out r)
                && !(DwmGetWindowAttribute(window, 14, out hidden, 4) == 0 && hidden != 0))
            {
                var found = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
                if (found.Width > 200 && found.Height > 150 && found.Width * found.Height > best.Width * best.Height) best = found;
            }
            return true;
        }, IntPtr.Zero);
        return best;
    }

    /// <summary>The colour that fills most of the window, and how much of it, e.g. "#F8FAFC 97%".</summary>
    public static string MainColour(Bitmap picture)
    {
        var seen = new System.Collections.Generic.Dictionary<int, int>();
        int all = 0, best = 0, colour = 0;
        for (int y = 48; y < picture.Height - 12; y += 9)
            for (int x = 12; x < picture.Width - 12; x += 9)
            {
                int c = picture.GetPixel(x, y).ToArgb(), n;
                seen.TryGetValue(c, out n);
                seen[c] = ++n; all++;
                if (n > best) { best = n; colour = c; }
            }
        return "#" + (colour & 0xFFFFFF).ToString("X6") + " " + (100 * best / Math.Max(all, 1)) + "%";
    }

    /// <summary>A small picture as text, so it can be looked at in the log of the run.</summary>
    public static string Small(Bitmap picture)
    {
        int width = 480;
        using (var small = new Bitmap(picture, width, Math.Max(1, picture.Height * width / picture.Width)))
        using (var to = new System.IO.MemoryStream())
        {
            small.Save(to, System.Drawing.Imaging.ImageFormat.Jpeg);
            return Convert.ToBase64String(to.ToArray());
        }
    }

    /// <summary>"white" when everything under the title bar is one light colour, "plain" for one other colour, otherwise "screen".</summary>
    public static string Look(Bitmap picture)
    {
        int top = 48, edge = 12, same = 0, all = 0;
        var first = picture.GetPixel(edge, top);
        for (int y = top; y < picture.Height - edge; y += 5)
            for (int x = edge; x < picture.Width - edge; x += 5)
            {
                var c = picture.GetPixel(x, y);
                all++;
                if (Math.Abs(c.R - first.R) + Math.Abs(c.G - first.G) + Math.Abs(c.B - first.B) < 12) same++;
            }
        if (same < all * 0.998) return "screen";
        return first.R > 230 && first.G > 230 && first.B > 230 ? "white" : "plain";
    }
}
'@
[void][Eye]::SetProcessDPIAware()
New-Item -ItemType Directory -Force $Out | Out-Null
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$bounds = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds

$log = New-Object System.Collections.Generic.List[string]
$watch = [Diagnostics.Stopwatch]::StartNew()
$started = [DateTime]::UtcNow
$app = Start-Process -FilePath (Resolve-Path $Exe).Path -PassThru
$marks = Join-Path (Resolve-Path $Out).Path 'marks.txt'
Set-Content $marks ''
if ($SampleStore) {
    $Seconds = 1200
    $driver = Start-Process powershell -PassThru -WindowStyle Hidden -ArgumentList '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $PSScriptRoot 'Drive-Beta.ps1'), '-ProcessId', $app.Id, '-Marks', $marks
}
$small = New-Object System.Collections.Generic.List[string]
$last = ''; $since = 0; $white = 0; $longest = 0; $shown = $false; $kept = 0; $lastKept = -100000; $size = -1; $busyUntil = 20000
while ($watch.Elapsed.TotalSeconds -lt $Seconds -and -not $app.HasExited) {
    $window = [System.Drawing.Rectangle]::Intersect([Eye]::Find($app.Id), $bounds)
    $now = [int]$watch.ElapsedMilliseconds
    if ($SampleStore) {
        if ($driver.HasExited) { break }
        $written = (Get-Item $marks).Length
        if ($written -ne $size) { $size = $written; $busyUntil = $now + 20000 }
    }
    if ($window.Width -lt 100 -or $window.Height -lt 100) { $what = 'no window' }
    else {
        $picture = New-Object System.Drawing.Bitmap $window.Width, $window.Height
        $graphics = [System.Drawing.Graphics]::FromImage($picture)
        $graphics.CopyFromScreen($window.Location, [System.Drawing.Point]::Empty, $window.Size)
        $graphics.Dispose()
        $what = [Eye]::Look($picture)
        if ($kept -lt 200 -and ($what -ne $last -or $now - $lastKept -ge $(if ($now -lt $busyUntil) { 500 } else { 15000 }))) {
            $picture.Save((Join-Path (Resolve-Path $Out).Path ('{0:00000}-{1}.png' -f $now, $what)))
            $kept++; $lastKept = $now
            $small.Add(('PIC {0:00000} {1} {2} {3}' -f $now, $what, ([Eye]::MainColour($picture)), ([Eye]::Small($picture))))
        }
        $picture.Dispose()
    }
    if ($what -ne $last) {
        if ($last) { $log.Add(('{0,6} ms  {1} for {2} ms' -f $since, $last, ($now - $since))) }
        $last = $what; $since = $now
    }
    if ($what -eq 'white') { $longest = [Math]::Max($longest, $now - $since) }
    if ($what -eq 'screen') { $shown = $true }
    Start-Sleep -Milliseconds 15
}
$log.Add(('{0,6} ms  {1} until the end' -f $since, $last))
$log.Add("Longest plain white: $longest ms. Closed by itself: $($app.HasExited)")
foreach ($mark in Get-Content $marks | Where-Object { $_ }) {
    $at, $text = $mark -split '\|', 2
    $ms = ([DateTime]::Parse($at, $null, 'RoundtripKind') - $started).TotalMilliseconds
    $log.Add(('{0,6:0} ms  >> {1}' -f $ms, $text))
}
$log | Tee-Object -FilePath (Join-Path $Out 'watch.txt')
$small | Select-Object -First $(if ($SampleStore) { 70 } else { 16 })
if (-not $app.HasExited) { $app.Kill(); $app.WaitForExit() }

if ($longest -gt $LongestWhiteMs -or -not $shown) {
    if ($ReportOnly) { Write-Warning 'The window was plain white too long, or showed no screen.' }
    else { throw "The window was plain white for $longest ms (at most $LongestWhiteMs), or showed no screen." }
}
