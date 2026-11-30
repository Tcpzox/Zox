# Capture a running Zox window to a PNG, with no screen involved.
#
# Usage:
#   pwsh -NoProfile -File tools/capture-window.ps1                       # every Zox window
#   pwsh -NoProfile -File tools/capture-window.ps1 -Title "Zox"          # only matching titles
#   pwsh -NoProfile -File tools/capture-window.ps1 -Out artifacts/shots  # choose the folder
#
# Why PrintWindow and not a screen grab: the app may be behind other
# windows, on another virtual desktop, or on a machine with nobody sitting
# at it. PW_RENDERFULLCONTENT (flag 2) asks the window to render itself
# into our DC, so the capture is the real composited WPF output rather
# than whatever happened to be on top of it. This is the same argument as
# tools/NavProbe: several defects here (nav doing nothing, the discarded
# TitleBar, the skin never loading) were invisible to the build and the
# tests, so review the pixels rather than trust the code.
#
# Screenshots go to artifacts/shots/ which is NOT committed - the folder
# is scratch space for a review pass, not documentation.
#
# PrintWindow is tried first because it captures the window even when it is
# occluded. It returns FALSE on a hardware-accelerated WPF surface - which is
# exactly what Zox is - and hands back a flat bitmap that is a few hundred
# bytes. So a false return (or an implausibly small file) falls back to
# CopyFromScreen over the window rect, which needs the window on top and
# visible. A flat capture is the dangerous failure here: it looks like a
# screenshot and reviews as "the screen is empty".

[CmdletBinding()]
param(
    [string]$ProcessName = "Zox",
    [string]$Title = "",
    [string]$Out = (Join-Path (Split-Path $PSScriptRoot -Parent) "artifacts/shots")
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing

$sig = @'
using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

public static class Win {
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    public delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern int GetWindowTextLength(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
    [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
'@

if (-not ("Win" -as [type])) { Add-Type -TypeDefinition $sig -ReferencedAssemblies System.Drawing }

if (-not (Test-Path $Out)) { New-Item -ItemType Directory -Path $Out -Force | Out-Null }

# Cheap liveness check on a capture. Loading it back through System.Drawing
# and averaging a strided sample is enough; this is a canary, not an analysis.
function Get-MeanLuma([string]$path) {
    $bmp = [System.Drawing.Bitmap]::FromFile($path)
    try {
        $sum = 0.0
        $n = 0
        for ($y = 0; $y -lt $bmp.Height; $y += 4) {
            for ($x = 0; $x -lt $bmp.Width; $x += 4) {
                $c = $bmp.GetPixel($x, $y)
                $sum += 0.2126 * $c.R + 0.7152 * $c.G + 0.0722 * $c.B
                $n++
            }
        }
        return $sum / $n
    }
    finally { $bmp.Dispose() }
}

$targets = [System.Collections.Generic.List[object]]::new()
$cb = [Win+EnumProc]{
    param($h, $l)
    if (-not [Win]::IsWindowVisible($h)) { return $true }
    $pid_ = 0
    [void][Win]::GetWindowThreadProcessId($h, [ref]$pid_)
    try { $p = Get-Process -Id $pid_ -ErrorAction Stop } catch { return $true }
    if ($p.ProcessName -ne $ProcessName) { return $true }
    $len = [Win]::GetWindowTextLength($h)
    if ($len -le 0) { return $true }
    $sb = New-Object System.Text.StringBuilder ($len + 1)
    [void][Win]::GetWindowText($h, $sb, $sb.Capacity)
    $t = $sb.ToString()
    if ($Title -and $t -notmatch $Title) { return $true }
    $r = New-Object Win+RECT
    [void][Win]::GetWindowRect($h, [ref]$r)
    if (($r.Right - $r.Left) -lt 40) { return $true }   # invisible helper windows
    $targets.Add([pscustomobject]@{ Handle = $h; Title = $t; Rect = $r }) | Out-Null
    return $true
}
[void][Win]::EnumWindows($cb, [IntPtr]::Zero)

if ($targets.Count -eq 0) {
    Write-Error "No visible '$ProcessName' window matched. Is the app running?"
}

$stamp = Get-Date -Format "yyyyMMdd-HHmmss"

# Restore a minimised window before measuring it. GetWindowRect on a minimised
# window returns the pre-minimise rect, so a capture "succeeds" and produces a
# frame of whatever happens to be sitting in that part of the screen.
function Restore-Target([IntPtr]$h) {
    if ([Win]::IsIconic($h)) {
        [void][Win]::ShowWindow($h, 9)          # SW_RESTORE
        Start-Sleep -Milliseconds 400
    }
}

# GetForegroundWindow is the only honest check. SetForegroundWindow returns
# true/false but Windows also silently refuses it when the calling process is
# not the active one, and CopyFromScreen does not care — it just copies
# whatever is on top. That produced a capture of a completely different
# window which measured as a plausible-looking 288 KB PNG, and the giveaway
# was only that the mean luma had jumped from 33 to 133. Verify, do not trust.
function Focus-Target([IntPtr]$h) {
    for ($i = 0; $i -lt 6; $i++) {
        [void][Win]::BringWindowToTop($h)
        [void][Win]::SetForegroundWindow($h)
        # HWND_TOP
        [void][Win]::SetWindowPos($h, [IntPtr]0, 0, 0, 0, 0, 0x0003)
        Start-Sleep -Milliseconds 250
        if ([Win]::GetForegroundWindow() -eq $h) { return $true }
    }
    return $false
}

foreach ($t in $targets) {
    $w = $t.Rect.Right - $t.Rect.Left
    $h = $t.Rect.Bottom - $t.Rect.Top

    [void][Win]::BringWindowToTop($t.Handle)
    [void][Win]::SetForegroundWindow($t.Handle)
    Start-Sleep -Milliseconds 350   # let the entrance animation settle

    Restore-Target $t.Handle
    $focused = Focus-Target $t.Handle
    Start-Sleep -Milliseconds 500   # entrance animation is 560ms

    $bmp = New-Object System.Drawing.Bitmap $w, $h, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $hdc = $g.GetHdc()
    # 2 = PW_RENDERFULLCONTENT
    $ok = [Win]::PrintWindow($t.Handle, $hdc, 2)
    $g.ReleaseHdc($hdc)
    $g.Dispose()
    $how = "PrintWindow"

    $slug = ($t.Title -replace '[^A-Za-z0-9]+', '-').Trim('-')
    if (-not $slug) { $slug = "window" }
    $path = Join-Path $Out "$slug-$stamp.png"
    $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    $kb = [math]::Round((Get-Item $path).Length / 1KB, 1)

    # A 640x400 WPF window with a background image and a wordmark is tens of
    # KB. Under ~8KB means we captured nothing and the file would read as
    # "the screen is empty" rather than "the capture failed".
    $flat = (-not $ok) -or ($kb -lt 8)
    if ($flat) {
        if ($ok) { Write-Warning "PrintWindow succeeded but produced a flat ${kb} KB image for '$($t.Title)' - retrying with CopyFromScreen." }
        else     { Write-Warning "PrintWindow returned false for '$($t.Title)' - falling back to CopyFromScreen (window must be on top and visible)." }

        if (-not $focused) {
            Write-Warning "Could not bring '$($t.Title)' to the foreground after 6 attempts."
            Write-Warning "A screen grab now would capture whatever is on top, NOT Zox. Refusing to write a misleading file."
            continue
        }

        $bmp2 = New-Object System.Drawing.Bitmap $w, $h, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $g2 = [System.Drawing.Graphics]::FromImage($bmp2)
        $g2.CopyFromScreen($t.Rect.Left, $t.Rect.Top, 0, 0, (New-Object System.Drawing.Size $w, $h))
        $g2.Dispose()
        $bmp2.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
        $bmp2.Dispose()
        $how = "CopyFromScreen"
        $kb = [math]::Round((Get-Item $path).Length / 1KB, 1)
        if ($kb -lt 8) {
            Write-Warning "Still flat (${kb} KB). The window is probably minimised, on another virtual desktop, or the session has no visible desktop."
        }
    }

    # Belt and braces: mean luma catches "we photographed a different window".
    # A Zox screen is a dark app on a dark skin, so anything much brighter than
    # this means the pixels are not Zox even though the grab "worked".
    $mean = Get-MeanLuma $path
    $suspect = ($mean -gt 90) -or ($mean -lt 8)
    if ($suspect) {
        Write-Warning ("Mean luma is {0:N1} - outside the range a Zox window produces (8-90)." -f $mean)
        Write-Warning "This is very likely not the Zox window. Re-run with the app focused, or check the capture by eye."
    }

    Write-Host ("captured  {0}x{1}  {2}  ({3} KB, via {4}, mean luma {5:N1})  - {6}" -f $w, $h, $path, $kb, $how, $mean, $t.Title)
}
