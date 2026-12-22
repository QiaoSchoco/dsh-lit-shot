param(
    [string]$Hotkey = 'Alt+A',
    [int]$MaxEdge = 1920,
    [int]$DshPid = 0,
    [string]$Theme = 'auto'
)

# Resident capture agent for dsh-lit-shot.
#
# Protocol (one JSON object per line, ASCII only):
#   stdout  {"event":"ready","ok":true,"hotkey":"Alt+A","error":""}
#           {"event":"hotkey","ok":true,"hotkey":"Ctrl+Shift+A","error":""}
#           {"event":"shot","path":"C:\\...\\shot-....png","width":1200,"height":800}
#           {"event":"focus","ok":true,"hwnd":123456}   (diagnostic, no reply expected)
#           {"event":"theme","theme":"light"}           (the overlay toolbar switched theme)
#           {"event":"cancel"}
#           {"event":"error","error":"..."}
#   stdin   capture
#           hotkey Alt+A
#           theme light|dark|auto
#           quit
#
# The overlay itself lives in overlay.cs (C# 5, compiled in memory by Add-Type).
# Keeping it in a real source file makes the WinForms part editable and reviewable.

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

$sourcePath = Join-Path $PSScriptRoot 'overlay.cs'
if (-not (Test-Path -LiteralPath $sourcePath)) {
    throw "overlay.cs is missing next to agent.ps1: $sourcePath"
}
$source = Get-Content -LiteralPath $sourcePath -Raw -Encoding UTF8
Add-Type -TypeDefinition $source -ReferencedAssemblies @('System.dll', 'System.Core.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll') -Language CSharp

# A pid file lets a maintainer (or a future route) find the resident agent without WMI.
$pidPath = Join-Path $env:TEMP 'dsh-lit-shot-agent.pid'
try { Set-Content -LiteralPath $pidPath -Value $PID -Encoding ASCII } catch { }

[Console]::Out.WriteLine('{"event":"boot"}')
[Console]::Out.Flush()
try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false } catch { }
try {
    [DshShot.Agent]::Start($Hotkey, $MaxEdge, $DshPid, $Theme)
}
finally {
    try { Remove-Item -LiteralPath $pidPath -Force -ErrorAction SilentlyContinue } catch { }
}
