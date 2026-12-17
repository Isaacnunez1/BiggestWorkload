# Starts Noctera in demo mode, checks that it stays up, and saves screenshots of its pages.
# Demo mode shows a sample PC and changes nothing on the machine it runs on.
param(
    [Parameter(Mandatory)] [string] $Exe,
    [Parameter(Mandatory)] [string] $Out
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
New-Item -ItemType Directory -Force -Path $Out | Out-Null

Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class Win {
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    public struct RECT { public int Left, Top, Right, Bottom; }
}
"@
[Win]::SetProcessDPIAware() | Out-Null

# The whole window, even where it runs past the edge of the runner's small screen (PrintWindow draws it off-screen).
function Save-Window([IntPtr] $hwnd, [string] $name) {
    $r = New-Object Win+RECT
    [Win]::GetWindowRect($hwnd, [ref] $r) | Out-Null
    $w = $r.Right - $r.Left; $h = $r.Bottom - $r.Top
    $bmp = New-Object System.Drawing.Bitmap $w, $h
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $hdc = $g.GetHdc()
    $ok = [Win]::PrintWindow($hwnd, $hdc, 2)
    $g.ReleaseHdc($hdc)
    if (-not $ok) { $g.CopyFromScreen($r.Left, $r.Top, 0, 0, $bmp.Size) }
    $bmp.Save((Join-Path $Out "$name.png"), [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
    Write-Host "Saved $name.png ($w x $h)"
}

function Save-Shot([System.Diagnostics.Process] $p, [string] $name) { Save-Window $p.MainWindowHandle $name }

# For the download page: nudge the window's size and back first, so WPF draws every part of it afresh.
# PrintWindow can otherwise hand back parts of an earlier frame (a sidebar from another world) after many page changes.
function Save-Fresh([System.Diagnostics.Process] $p, [string] $name) {
    $h = $p.MainWindowHandle
    $r = New-Object Win+RECT
    [Win]::GetWindowRect($h, [ref] $r) | Out-Null
    $w = $r.Right - $r.Left; $ht = $r.Bottom - $r.Top
    # 0x0002 no move, 0x0004 no z-order, 0x0010 no activate
    [Win]::SetWindowPos($h, [IntPtr]::Zero, 0, 0, $w + 1, $ht, 0x16) | Out-Null
    Start-Sleep -Milliseconds 400
    [Win]::SetWindowPos($h, [IntPtr]::Zero, 0, 0, $w, $ht, 0x16) | Out-Null
    # Minimize and restore: Windows then asks for the whole window again, not just the parts that changed.
    [Win]::ShowWindow($h, 6) | Out-Null
    Start-Sleep -Milliseconds 500
    [Win]::ShowWindow($h, 9) | Out-Null
    [Win]::SetForegroundWindow($h) | Out-Null
    Start-Sleep -Milliseconds 1500
    # And a last nudge once it's back, in case the restore was still drawing.
    [Win]::SetWindowPos($h, [IntPtr]::Zero, 0, 0, $w + 1, $ht, 0x16) | Out-Null
    Start-Sleep -Milliseconds 300
    [Win]::SetWindowPos($h, [IntPtr]::Zero, 0, 0, $w, $ht, 0x16) | Out-Null
    Start-Sleep -Milliseconds 1000
    Save-Window $h $name
}

# A window of Noctera's other than the main one (the Hallmark), found by its title.
function Find-Window([string] $title) {
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $title)
    for ($i = 0; $i -lt 20; $i++) {
        $el = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children, $cond)
        # A window with an owner is listed under that owner, not on the desktop.
        if (-not $el -and $script:root) { $el = $script:root.FindFirst([System.Windows.Automation.TreeScope]::Children, $cond) }
        if ($el) { return $el }
        Start-Sleep -Milliseconds 500
    }
    # Say what is open instead, e.g. an error box.
    $all = [System.Windows.Automation.TreeWalker]::ControlViewWalker
    if ($script:root) {
        $c = $all.GetFirstChild($script:root)
        while ($c) { if ($c.Current.ControlType.ProgrammaticName -eq 'ControlType.Window') { Write-Host "Open window: $($c.Current.Name)"; $c.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition) | ForEach-Object { if ($_.Current.Name) { Write-Host "  $($_.Current.Name)" } } }; $c = $all.GetNextSibling($c) }
    }
    throw "Window '$title' did not open."
}

function Click-Button($root, [string] $name) {
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $name)
    $el = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
    if (-not $el) { throw "Button '$name' not found." }
    $el.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}

# Radio buttons (the Gaming / Creative switch) are selected, not invoked.
function Select-Item($root, [string] $name) {
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $name)
    $el = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
    if (-not $el) { throw "'$name' not found." }
    $el.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
}

# A sidebar section on the side shown now, or hidden with the other side.
function Expect-Shown($root, [string] $name) {
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $name)
    for ($i = 0; $i -lt 10; $i++) {
        $el = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
        if ($el -and -not $el.Current.IsOffscreen) { return }
        Start-Sleep -Milliseconds 300
    }
    throw "Expected '$name' to be shown."
}
function Expect-Hidden($root, [string] $name) {
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $name)
    $el = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
    if ($el -and -not $el.Current.IsOffscreen) { throw "Expected '$name' to be hidden." }
}

# Text that contains a phrase, for long messages with numbers in them.
function Expect-Contains($root, [string] $part) {
    for ($i = 0; $i -lt 10; $i++) {
        $all = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
        foreach ($el in $all) { if ($el.Current.Name -like "*$part*") { return } }
        Start-Sleep -Milliseconds 300
    }
    throw "Expected text containing '$part'."
}

# Two worlds: the Arena (Play, Network, Tune-up) and the Studio (Create, Files, Tune-up). The step to the other is at the foot of the sidebar.
$Worlds = @{ 'Play' = 'Gaming'; 'Network' = 'Gaming'; 'Lobby' = 'Gaming'; 'Create' = 'Creative'; 'Files' = 'Creative'; 'Atelier' = 'Creative' }

function Switch-To($root, [string] $world) {
    $door = if ($world -eq 'Creative') { 'Enter the Studio' } else { 'Enter the Arena' }
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $door)
    $el = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
    if ($el) { $el.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep -Milliseconds 800 }
}

# This world's home: the Lobby in the Arena, the Atelier in the Studio.
function Go-Home($root) {
    foreach ($place in @('Lobby', 'Atelier')) {
        $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $place)
        $el = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
        if ($el -and -not $el.Current.IsOffscreen) { Click-Button $root $place; Start-Sleep -Milliseconds 700; return }
    }
    throw 'Neither the Lobby nor the Atelier is in the sidebar.'
}

# The PC tools sit in each world's Tune-up, under Refine, Health and History. Clean up is the Studio's, Quiet Windows the Arena's.
$Tools = @{
    'Checkup' = @('Refine', ''); 'Fixes' = @('Refine', ''); 'Clean up' = @('Refine', 'Creative'); 'Start-up apps' = @('Refine', ''); 'Quiet Windows' = @('Refine', 'Gaming'); 'Lighter Windows' = @('Refine', '');
    'Drivers' = @('Health', ''); 'App updates' = @('Health', ''); 'Crashes' = @('Health', ''); 'Guardian' = @('Health', ''); 'Heat check' = @('Health', ''); 'Before and after' = @('History', ''); 'Undo changes' = @('History', '')
}
function Go-Tool($root, [string] $name) {
    $t = $Tools[$name]
    if ($t[1]) { Switch-To $root $t[1] }
    Click-Button $root 'Tune-up'
    Start-Sleep -Milliseconds 700
    Click-Button $root $t[0]
    Start-Sleep -Milliseconds 500
    Click-Button $root $name
    Start-Sleep -Milliseconds 500
}

# Goes to a sidebar section, then a tab inside it, stepping into the other world first when the section is there.
# 'Your PC' is the old name for the tools now in each world's Tune-up.
function Go($root, [string] $section, [string] $tab) {
    if ($section -eq 'Your PC') { Go-Tool $root $tab; return }
    if ($Worlds.ContainsKey($section)) { Switch-To $root $Worlds[$section] }
    Click-Button $root $section
    Start-Sleep -Milliseconds 700
    if ($tab) { Click-Button $root $tab }
}

# Text on screen is in the UI tree under its own words, so this checks what a person actually sees.
function Expect-Text($root, [string] $text) {
    for ($i = 0; $i -lt 10; $i++) {
        $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $text)
        if ($root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)) { return }
        Start-Sleep -Milliseconds 300
    }
    $p.Refresh()
    if ($p.HasExited) { throw "Noctera closed (code $($p.ExitCode)) while waiting for '$text'." }
    throw "Expected to see '$text' on screen."
}

# Focusing an element makes WPF scroll it into view, for screenshots of cards further down a page.
function Show-Element($root, [string] $name) {
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $name)
    $el = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
    if (-not $el) { throw "'$name' not found." }
    try { $el.SetFocus() } catch { }
}

function Toggle-Box($root, [string] $name) {
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $name)
    $el = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
    if (-not $el) { throw "Switch '$name' not found." }
    $el.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
}

$p = Start-Process -FilePath $Exe -ArgumentList '--demo' -PassThru
for ($i = 0; $i -lt 60 -and $p.MainWindowHandle -eq 0; $i++) { Start-Sleep -Milliseconds 500; $p.Refresh() }
if ($p.HasExited) { throw "Noctera exited during start-up (code $($p.ExitCode))." }
if ($p.MainWindowHandle -eq 0) { throw "Noctera opened no window." }

[Win]::SetForegroundWindow($p.MainWindowHandle) | Out-Null
Start-Sleep -Seconds 4   # sample scan + marble texture
Save-Shot $p 'overview'

$root = [System.Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)
# First launch: Home asks what the PC is mostly for. Gaming shows Play and Network; Creative shows Create and Files.
Expect-Text $root 'What do you mostly use this PC for?'
Save-Shot $p 'home-doors'
Click-Button $root 'Gaming door'
Start-Sleep -Seconds 1
Expect-Shown $root 'Play'
# Choosing a side runs the PC checkup straight away: one grade, the reasons behind it, and Fix everything.
for ($i = 0; $i -lt 40; $i++) {
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, 'WHAT COUNTS AGAINST IT')
    $el = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
    if ($el -and -not $el.Current.IsOffscreen) { break }
    Start-Sleep -Milliseconds 500
}
Expect-Shown $root 'WHAT COUNTS AGAINST IT'
Expect-Shown $root 'Checkup grade'
Expect-Contains $root ' / 100'
Save-Shot $p 'checkup-first-run'
Go-Home $root
# What Afina did for you: the all-time figures on the home (the demo PC has had Afina for most of a year).
Expect-Text $root 'SPACE FREED'
Expect-Text $root 'AUTO-SAVE COPIES'
Save-Shot $p 'home-gaming'
# Each world's home leads with its own world: the Lobby with games, the Atelier with projects.
Expect-Text $root 'READY TO PLAY'
Expect-Text $root 'Fixes for games'
Expect-Text $root 'LAST GAME'
Switch-To $root 'Creative'
Start-Sleep -Seconds 1
Expect-Shown $root 'Create'
Expect-Hidden $root 'Play'
Save-Shot $p 'home-creative'
Expect-Text $root 'READY TO CREATE'
Expect-Text $root 'Fixes for your work'
Expect-Text $root 'Pavilion facade.3dm'
Switch-To $root 'Gaming'
Start-Sleep -Milliseconds 500
Go-Tool $root 'Drivers'
Expect-Text $root 'Heat check'
Save-Shot $p 'arena-tune-up'
Switch-To $root 'Creative'
Expect-Text $root 'Enter the Arena'
Save-Shot $p 'studio-tune-up'
Switch-To $root 'Gaming'
Go-Home $root
# The demo has Rhino and Roblox open together: Noctera asks which goes first, once for these two.
Start-Sleep -Seconds 2
Expect-Text $root 'Rhino and Roblox are both open'
Save-Shot $p 'priority-question'
Click-Button $root 'Rhino first'
Start-Sleep -Seconds 2
$askCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, 'Share priority')
if ($root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $askCond)) { throw 'The priority question is still showing after Rhino first.' }
foreach ($place in @(@('Your PC', 'Fixes'), @('Your PC', 'Clean up'), @('Your PC', 'Undo changes'))) {
    Go $root $place[0] $place[1]
    Start-Sleep -Seconds 2
    Save-Shot $p (($place -join ' ') -replace ' ', '-').ToLower()
}

# Clean up asks before removing anything; in demo mode the clean only pretends.
# Proof: the first reading is taken on its own when Noctera first opens; it should be done by now.
Go $root 'Your PC' 'Before and after'
Start-Sleep -Seconds 4
Save-Shot $p 'proof-baseline'

# Home: the storage tile steps through the sample PC's two drives.
Go-Home $root
Start-Sleep -Milliseconds 500
Click-Button $root 'Next storage'
Start-Sleep -Milliseconds 500
Save-Shot $p 'overview-second-drive'
Click-Button $root 'Previous storage'

Go $root 'Your PC' 'Clean up'
Start-Sleep -Seconds 1
Click-Button $root 'CLEAN SELECTED'
Start-Sleep -Milliseconds 500
Save-Shot $p 'clean-up-confirm'
Click-Button $root 'Confirm clean up'
Start-Sleep -Seconds 3
Save-Shot $p 'clean-up-done'
# Creative leftovers: open the Rhino backups and tick one by hand.
Click-Button $root 'Choose Rhino backups (.3dmbak)'
Start-Sleep -Milliseconds 500
Toggle-Box $root 'Competition entry.3dmbak'
Start-Sleep -Milliseconds 500
Save-Shot $p 'clean-up-leftovers'

# A guide dialog, and a demo refinement that shows up under Restore points.
Go-Home $root
Start-Sleep -Seconds 1
Click-Button $root 'REFINE NOW'
Start-Sleep -Seconds 2
Save-Shot $p 'overview-after-refine'
Go $root 'Your PC' 'Undo changes'
Start-Sleep -Seconds 1
Save-Shot $p 'restore-points-after-refine'

# Proof: after the refinement, Home suggests another reading; take it there and see both side by side.
Go-Home $root
Start-Sleep -Seconds 1
Save-Shot $p 'overview-suggests-reading'
Click-Button $root 'Take another reading'
Start-Sleep -Seconds 7
Save-Shot $p 'proof-compared'
Go-Home $root
Start-Sleep -Seconds 1
Save-Shot $p 'overview-with-proof'

# Noctera Wrapped is switched off for now: Home shows no Wrapped banner.
Expect-Hidden $root 'Noctera Wrapped'
<#
# Noctera Wrapped (always offered in the demo, with a sample year): both pictures saved, for a look in the screenshots.
Expect-Text $root 'NOCTERA WRAPPED'
Click-Button $root 'Noctera Wrapped'
$ww = Find-Window 'Noctera Wrapped'
Start-Sleep -Seconds 2
Click-Button $ww 'Save Wrapped'
Start-Sleep -Seconds 1
$wpics = Join-Path $env:TEMP "Noctera-demo-$($p.Id)\Pictures"
Copy-Item (Get-ChildItem $wpics -Filter 'Noctera Wrapped * story.png' | Select-Object -First 1).FullName (Join-Path $Out 'wrapped-story.png')
Copy-Item (Get-ChildItem $wpics -Filter 'Noctera Wrapped ????.png' | Select-Object -First 1).FullName (Join-Path $Out 'wrapped-wide.png')
Click-Button $ww 'Close Wrapped'
#>
Start-Sleep -Seconds 1

# Weekly tune-up: switched on (in the demo the sample PC is rendering, so it waits for a quiet moment).
Go $root 'Your PC' 'Clean up'
Start-Sleep -Seconds 2
Toggle-Box $root 'Weekly tune-up'
Start-Sleep -Seconds 1
Save-Shot $p 'tune-up-on'

# Storage map: measure the sample C: drive, open the user folder, recycle an old export (two clicks).
Go $root 'Files' 'Storage'
Start-Sleep -Seconds 1
Click-Button $root 'Measure drive C:'
Start-Sleep -Seconds 2
Click-Button $root 'Open Users'
Start-Sleep -Milliseconds 500
Click-Button $root 'Open Isaac'
Start-Sleep -Seconds 1
Click-Button $root 'Recycle Old exports.zip'
Click-Button $root 'Recycle Old exports.zip'
Start-Sleep -Seconds 1
Save-Shot $p 'storage-map'

# Game reports: the sample session (with a measured frame rate), then turn frame-rate measurement on (demo: no prompt).
Go $root 'Play' 'Game reports'
Start-Sleep -Seconds 1
Save-Shot $p 'game-reports'
Click-Button $root 'Turn on frame-rate measurement'
Start-Sleep -Seconds 1
Click-Button $root 'Turn off frame-rate measurement'
Start-Sleep -Milliseconds 500
Click-Button $root 'Turn on frame-rate measurement'
Start-Sleep -Seconds 1
Save-Shot $p 'game-reports-fps-on'

# Two work modes, both automatic. Game mode (Gaming side) waits for a game; Work mode (Creative side) has already
# started for the sample PC's open creative app, with no question asked.
Go $root 'Play' 'Game mode'
Start-Sleep -Seconds 1
Expect-Text $root 'On. Starts by itself when a game runs.'
Save-Shot $p 'game-mode'
Go $root 'Create' 'Work mode'
Start-Sleep -Seconds 5
Expect-Contains $root 'Active for'
Toggle-Box $root 'Work mode switch'
Start-Sleep -Seconds 1
Expect-Text $root 'Off. Nothing changes when your apps open.'
Save-Shot $p 'work-modes-off'
Toggle-Box $root 'Work mode switch'
Start-Sleep -Seconds 5
Save-Shot $p 'work-modes-active'
# Change which goes first: share priority between Rhino and Roblox, then give it back to Rhino alone.
Expect-Contains $root 'Rhino goes first'
Click-Button $root 'Change which goes first'
Start-Sleep -Seconds 2
Click-Button $root 'Share priority'
Start-Sleep -Seconds 2
Expect-Contains $root 'Rhino and Roblox share priority'
Save-Shot $p 'work-modes-shared'
Click-Button $root 'Change which goes first'
Start-Sleep -Seconds 2
Click-Button $root 'Rhino first'
Start-Sleep -Seconds 2
# The sample PC has three Rhino files open: focus the big one.
# Each Rhino window is named by its file, not by the product.
Expect-Contains $root 'Chair study.3dm'
Expect-Contains $root 'Site model.3dm'
Click-Button $root 'Focus Pavilion facade.3dm'
Start-Sleep -Seconds 4
Save-Shot $p 'work-modes-focused'
Go-Home $root
Start-Sleep -Seconds 1
Save-Shot $p 'overview-work-mode-active'

Go $root 'Create' 'Auto-save'
# Recover is gone: crash backups live in Auto-save.
Expect-Hidden $root 'Recover'
Start-Sleep -Seconds 1
Click-Button $root 'Show copies of Pavilion facade.3dm'
Start-Sleep -Seconds 1
# Copies are numbered, oldest first; a new Rhino model never saved is copied too; crash backups have their own list.
Expect-Text $root 'Pavilion facade_006.3dm'
Expect-Text $root 'Pavilion facade_001.3dm'
Expect-Text $root 'Untitled.3dm'
Expect-Contains $root 'new model, not saved yet'
# A file left open without changes says so, instead of looking stuck.
Expect-Contains $root 'No changes since'
Expect-Text $root 'CRASH BACKUP'
Click-Button $root 'Show crash backups of Pavilion facade.3dm'
Start-Sleep -Milliseconds 500
Expect-Text $root 'Pavilion facade_002.3dm'
Click-Button $root 'Restore Pavilion facade_002.3dm'
Start-Sleep -Milliseconds 500
Expect-Text $root 'Demo mode: would put Pavilion facade_002.3dm next to the original.'
Show-Element $root 'Show copies of Pavilion facade.3dm'
Save-Shot $p 'snapshots'
Click-Button $root 'Delete copies of Bust study.zpr'
Click-Button $root 'Delete copies of Bust study.zpr'
# Auto-save follows what's open, wherever it's saved: a model in Documents, one on the studio's shared drive, a render
# on the desktop. One can be skipped and taken back; the crash guard's last copy; a new interval.
Expect-Text $root "Whatever you have open is copied every 10 minutes while it changes, wherever it's saved: this PC, the desktop or a shared drive."
Expect-Text $root 'Tower massing.3dm'
Expect-Contains $root '\\studio-nas\Projects\Tower'
Expect-Text $root 'Site plan render.psd'
Click-Button $root 'Skip Site plan render.psd'
Start-Sleep -Milliseconds 500
Expect-Text $root "Skipped. Not copied while it's open."
Click-Button $root 'Include Site plan render.psd'
Start-Sleep -Milliseconds 500
Expect-Hidden $root "Skipped. Not copied while it's open."
Expect-Text $root 'ALSO THESE FILES'
Expect-Contains $root 'Rhino had been working much longer than usual'
Select-Item $root 'Every 5 minutes'
Start-Sleep -Milliseconds 500
Expect-Text $root "Whatever you have open is copied every 5 minutes while it changes, wherever it's saved: this PC, the desktop or a shared drive."
Show-Element $root 'Files I have open switch'
Save-Shot $p 'auto-save-open'
Show-Element $root 'Crash guard switch'
Save-Shot $p 'auto-save'
# The Rhino plug-in: offered for the demo's Rhino 7 and 8, then connected.
Expect-Text $root 'Save unsaved Rhino work too'
Click-Button $root 'Add Noctera to Rhino'
Start-Sleep -Milliseconds 500
Expect-Contains $root 'Connected to Rhino 8.26'
Show-Element $root 'Crash guard switch'
Save-Shot $p 'auto-save-rhino'
Select-Item $root 'Every 10 minutes'

# Start-up apps: turning one off is a restore point; all-users ones too, now that Noctera has administrator rights.
Go $root 'Your PC' 'Start-up apps'
Start-Sleep -Seconds 1
Toggle-Box $root 'Start Steam with Windows'
Toggle-Box $root 'Start Adobe Creative Cloud with Windows'
Start-Sleep -Seconds 1
Expect-Hidden $root 'Turn it off in Task Manager'
Save-Shot $p 'startup-apps'
# Search narrows the list to matching apps; Clear brings them all back.
$cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, 'Search start-up apps')
$box = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
if (-not $box) { throw "The start-up search box was not found." }
$box.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('steam')
Start-Sleep -Milliseconds 700
Expect-Hidden $root 'Start Adobe Creative Cloud with Windows'
Expect-Text $root 'Start Steam with Windows'
Save-Shot $p 'startup-apps-search'
$box.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('zzqx')
Start-Sleep -Milliseconds 700
Expect-Contains $root 'No start-up apps match'
Click-Button $root 'Clear search'
Start-Sleep -Milliseconds 700
Expect-Text $root 'Start Adobe Creative Cloud with Windows'

# Game settings: the demo Roblox file is matched to the sample PC.
Go $root 'Play' 'Game settings'
Start-Sleep -Seconds 1
Save-Shot $p 'game-settings'
Click-Button $root 'Apply Roblox settings'
Start-Sleep -Seconds 1
Save-Shot $p 'game-settings-applied'
Click-Button $root 'Apply Fortnite settings'
Click-Button $root 'Apply Minecraft settings'
Start-Sleep -Seconds 1
Toggle-Box $root 'Match games automatically'
Start-Sleep -Seconds 4
Save-Shot $p 'game-settings-automatic'

# Roblox's levels, in its own card: Balanced previewed (Graphics Quality two levels down, plus Fast Flags), then applied.
Click-Button $root 'Roblox Balanced'
Start-Sleep -Seconds 1
Save-Shot $p 'roblox-balanced'
Click-Button $root 'Apply Roblox settings'
Start-Sleep -Seconds 1
Expect-Text $root 'Balanced: matched to this PC.'
Save-Shot $p 'roblox-balanced-applied'
# The other games fold away behind their arrow; opening one shows its settings.
Click-Button $root 'Show Fortnite settings'
Start-Sleep -Milliseconds 700
Show-Element $root 'Hide Fortnite settings'
Start-Sleep -Milliseconds 700
Save-Shot $p 'game-settings-fortnite-open'

# FPS history: the demo month of Roblox and Fortnite, Fortnite with its settings change marked.
Go $root 'Play' 'FPS history'
Start-Sleep -Seconds 2
Save-Shot $p 'fps-history'
Click-Button $root 'FPS history for Fortnite'
Start-Sleep -Seconds 1
Save-Shot $p 'fps-history-fortnite'

# Duplicates: the demo search finds four files kept more than once; one copy recycled (click, then confirm).
Go $root 'Files' 'Duplicates'
Start-Sleep -Seconds 1
Click-Button $root 'Find duplicates'
Start-Sleep -Seconds 3
Save-Shot $p 'duplicates'
Click-Button $root 'Recycle C:\Users\you\Downloads\Showreel 2026 final.mp4'
Click-Button $root 'Recycle C:\Users\you\Downloads\Showreel 2026 final.mp4'
Start-Sleep -Seconds 1
Save-Shot $p 'duplicates-recycled'

# Drivers: the demo search finds three; one is left out and the other two are installed.
Go $root 'Your PC' 'Drivers'
Start-Sleep -Seconds 3
Save-Shot $p 'drivers'
Toggle-Box $root 'Install AMD SMBus'
Click-Button $root 'Install selected drivers'
Start-Sleep -Seconds 5
Save-Shot $p 'drivers-installed'
# NVIDIA: the demo card's driver (560.94) is older than NVIDIA's newest Game Ready, so one click updates it.
# The step before (Files) left the Creative side on, which points Drivers at Studio: start from Gaming.
Switch-To $root 'Gaming'
Start-Sleep -Seconds 1
Go $root 'Your PC' 'Drivers'
Start-Sleep -Seconds 3
Expect-Contains $root 'New: GeForce Game Ready Driver 572.83'
# The Fixes item for the old driver installs it too, on the Drivers page, never sending you to NVIDIA's website.
Go $root 'Your PC' 'Fixes'
Start-Sleep -Seconds 1
Expect-Contains $root 'Graphics driver 560.94 is'
Click-Button $root 'UPDATE'
Start-Sleep -Seconds 5
Expect-Contains $root 'NVIDIA driver 572.83 is installed'
Save-Shot $p 'drivers-nvidia-updated'
# Game Ready and Studio follow the side. The newest Studio (572.70) is older than the Game Ready just installed (572.83),
# so the Creative side offers a switch, made with a clean install, then the Gaming side offers the way back.
Switch-To $root 'Creative'
Start-Sleep -Seconds 1
Go $root 'Your PC' 'Drivers'
Start-Sleep -Seconds 3
Expect-Contains $root "NVIDIA's newest Studio driver is 572.70, a little older than your 572.83"
Save-Shot $p 'drivers-switch-to-studio'
Click-Button $root 'Update NVIDIA driver'
Start-Sleep -Seconds 5
Expect-Contains $root 'Studio driver 572.70'
Expect-Contains $root "Up to date: 572.70 is NVIDIA's newest Studio driver"
Save-Shot $p 'drivers-studio'
Switch-To $root 'Gaming'
Start-Sleep -Seconds 1
Go $root 'Your PC' 'Drivers'
Start-Sleep -Seconds 3
Expect-Contains $root 'Your driver 572.70 is Studio. One click switches to GeForce Game Ready Driver 572.83'
Click-Button $root 'Update NVIDIA driver'
Start-Sleep -Seconds 5
Expect-Contains $root 'Game Ready driver 572.83'
Save-Shot $p 'drivers-back-to-game-ready'

# Ping check: the demo Wi-Fi is uneven to the router, so the Wi-Fi is named as the weak link.
Go $root 'Network' 'Ping check'
Start-Sleep -Seconds 1
Click-Button $root 'Check ping'
Start-Sleep -Seconds 4
Expect-Text $root 'Your Wi-Fi is the weak link'
Save-Shot $p 'ping-check'

# Wi-Fi: crowded 2.4 GHz with 5 GHz available; power saving turned off (a restore point) and steady Wi-Fi turned on.
Go $root 'Network' 'Wi-Fi'
Start-Sleep -Seconds 2
Save-Shot $p 'wifi'
Click-Button $root 'Turn off Wi-Fi power saving'
Toggle-Box $root 'Steady Wi-Fi while gaming'
Start-Sleep -Seconds 2
Save-Shot $p 'wifi-tuned'
# The whole network: the demo TP-Link lags when busy (grade C) and sits on a crowded channel.
Click-Button $root 'Check whole network'
Start-Sleep -Seconds 5
Expect-Text $root 'Turn on QoS (grade C when busy)'
Save-Shot $p 'wifi-whole-network'
Show-Element $root 'Check Wi-Fi again'
Start-Sleep -Milliseconds 500
Save-Shot $p 'wifi-router-steps'

# Heat check: live readings, the sample heat alert with its steps; alerts switched off and on again.
Go $root 'Your PC' 'Heat check'
Start-Sleep -Seconds 3
Save-Shot $p 'temperatures'
Toggle-Box $root 'Heat alerts'
Start-Sleep -Milliseconds 500
Toggle-Box $root 'Heat alerts'

# Clean up: the Recycle Bin option starts off; turn it on and off again.
Go $root 'Your PC' 'Clean up'
Start-Sleep -Seconds 1
Toggle-Box $root 'Empty the Recycle Bin too'
Start-Sleep -Milliseconds 500
Save-Shot $p 'clean-up-recycle-bin-on'
Toggle-Box $root 'Empty the Recycle Bin too'
Click-Button $root 'Select all'
Start-Sleep -Milliseconds 300
Click-Button $root 'Select all'

# Work mode: the recent list starts folded away.
Go $root 'Create' 'Work mode'
Start-Sleep -Seconds 1
Click-Button $root 'Show recent work modes'
Start-Sleep -Milliseconds 500
Save-Shot $p 'work-mode-recent'

# Quiet Windows (demo registry): one switch, then everything; the widgets switch shows how a refused change looks.
Go $root 'Your PC' 'Quiet Windows'
Start-Sleep -Seconds 1
Toggle-Box $root 'Turn off Ads and suggestions in Start'
Start-Sleep -Milliseconds 500
Click-Button $root 'Quiet everything'
Start-Sleep -Seconds 1
Save-Shot $p 'quiet-windows'
Toggle-Box $root 'Turn off Ads and suggestions in Start'
Start-Sleep -Milliseconds 500

# Lighter Windows (demo registry and effects), in both worlds' Tune-up: one switch on and off, then everything.
Switch-To $root 'Creative'
Go-Tool $root 'Lighter Windows'
Start-Sleep -Seconds 1
Expect-Text $root 'Every look below is on, as Windows comes.'
Save-Shot $p 'lighter-windows-before'
Toggle-Box $root 'Turn off See-through glass'
Start-Sleep -Milliseconds 500
Expect-Text $root '1 of 7 looks turned off.'
Toggle-Box $root 'Turn off See-through glass'
Start-Sleep -Milliseconds 500
Expect-Text $root 'Every look below is on, as Windows comes.'
Switch-To $root 'Gaming'
Go-Tool $root 'Lighter Windows'
Start-Sleep -Seconds 1
Click-Button $root 'Make it lighter'
Start-Sleep -Seconds 1
Expect-Text $root 'Windows is as light as it gets. Every look below is off.'
Save-Shot $p 'lighter-windows'

# FPS overlay: off until turned on; turning it on shows a short preview in the chosen corner.
Go $root 'Play' 'Game reports'
Start-Sleep -Seconds 1
Toggle-Box $root 'FPS overlay'
Click-Button $root 'Overlay top right'
Start-Sleep -Seconds 1
Save-Shot $p 'fps-overlay-settings'
# Three sizes: Large is nearly twice Small, for smaller screens.
Click-Button $root 'Overlay small'
Start-Sleep -Seconds 2
$small = (Find-Window 'Noctera FPS overlay').Current.BoundingRectangle.Width
Click-Button $root 'Overlay large'
Start-Sleep -Seconds 2
$large = (Find-Window 'Noctera FPS overlay').Current.BoundingRectangle.Width
Write-Host "FPS overlay: small $small px wide, large $large px wide."
if ($large -lt $small * 1.6) { throw "The large FPS overlay isn't much bigger than the small one ($small → $large)." }
Click-Button $root 'Overlay medium'
Toggle-Box $root 'FPS overlay'

# Hallmark: a picture of the sample PC, copied for Discord.
Go-Home $root
Start-Sleep -Seconds 1
Click-Button $root 'Share Hallmark'
$card = Find-Window 'Hallmark'
Start-Sleep -Seconds 1
Save-Window ([IntPtr] $card.Current.NativeWindowHandle) 'pc-card'
Click-Button $card 'Copy Hallmark'
Start-Sleep -Milliseconds 500
Click-Button $card 'Save Hallmark'
Start-Sleep -Seconds 1
$saved = Get-ChildItem (Join-Path $env:TEMP "Noctera-demo-$($p.Id)\Pictures") -Filter 'Hallmark*.png' -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $saved) { throw "The Hallmark was not saved." }
Copy-Item $saved.FullName (Join-Path $Out 'pc-card-image.png')
Click-Button $card 'Close Hallmark'
Start-Sleep -Seconds 1
# Home from the top, for the download page.
Click-Button $root 'Tune-up'
Start-Sleep -Seconds 1
Go-Home $root
Start-Sleep -Seconds 3
Save-Shot $p 'home-site'

# Suggestions: write one and send it (demo mode only pretends to send).
Click-Button $root 'Suggestions'
Start-Sleep -Seconds 1
Click-Button $root "Something isn't working"
$cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, 'Your suggestion')
$box = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
if (-not $box) { throw "The suggestion box was not found." }
$box.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('The storage tile could show free space in GB.')
Start-Sleep -Milliseconds 500
Save-Shot $p 'suggestions'
Click-Button $root 'Send suggestion'
Expect-Text $root 'Thank you.'
Save-Shot $p 'suggestions-sent'

Click-Button $root 'Settings'
Start-Sleep -Seconds 1
Save-Shot $p 'settings'

# Session cards: "See an example card" shows the after-game card by the clock, in its own small window.
Click-Button $root 'See an example card'
$desk = [System.Windows.Automation.AutomationElement]::RootElement
$cardCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, 'Afina card')
$card = $null
for ($i = 0; $i -lt 20 -and -not $card; $i++) { Start-Sleep -Milliseconds 300; $card = $desk.FindFirst([System.Windows.Automation.TreeScope]::Children, $cardCond) }
if (-not $card) { throw "The example card did not appear." }
Expect-Contains $card 'Card title:'
Start-Sleep -Milliseconds 800
Save-Window ([IntPtr]$card.Current.NativeWindowHandle) 'session-card'
Click-Button $card 'Close card'
Start-Sleep -Milliseconds 500

# Language: Spanish straight away, then back to English.
Click-Button $root 'Español'
Start-Sleep -Seconds 1
Expect-Text $root 'Idioma'
Expect-Text $root 'Buscar actualizaciones'
Save-Shot $p 'settings-spanish'
Go-Home $root
Start-Sleep -Seconds 1
Save-Shot $p 'overview-spanish'
Go $root 'Your PC' 'Clean up'
Start-Sleep -Seconds 1
Expect-Text $root 'SELECCIONADO PARA BORRAR'
Save-Shot $p 'clean-up-spanish'
Click-Button $root 'Settings'
Start-Sleep -Seconds 1
Click-Button $root 'English'
Start-Sleep -Seconds 1
Expect-Text $root 'Check for updates'
Save-Shot $p 'settings-english-again'

# Pictures for the download page: the same tour in English and in Spanish, from the top of each page.
function Site-Tour([string] $suffix) {
    $pics = Join-Path $env:TEMP "Noctera-demo-$($p.Id)\Pictures"
    # Each world's home: the Lobby (also the page's first picture) and the Atelier.
    Switch-To $root 'Gaming'; Click-Button $root 'Tune-up'; Start-Sleep -Seconds 1
    Go-Home $root; Start-Sleep -Seconds 3
    Save-Fresh $p "site-home$suffix"
    Switch-To $root 'Creative'; Start-Sleep -Seconds 1
    Go-Home $root; Start-Sleep -Seconds 3
    Save-Fresh $p "site-atelier$suffix"
    if ($suffix -eq '-es') { Expect-Contains $root 'Siguiente: Controlador Studio' }
    Go $root 'Create' 'Auto-save'; Start-Sleep -Seconds 2
    Show-Element $root 'Files I have open switch'; Start-Sleep -Seconds 1
    Save-Fresh $p "site-auto-save$suffix"
    foreach ($place in @(@('Create', 'Work mode', 'work-mode'), @('Your PC', 'Quiet Windows', 'quiet-windows'),
                         @('Your PC', 'Heat check', 'heat-check'), @('Create', 'Auto-save', 'snapshots'),
                         @('Play', 'Game settings', 'game-settings'), @('Your PC', 'Start-up apps', 'startup-apps'),
                         @('Your PC', 'Fixes', 'fixes'))) {
        Go $root $place[0] $place[1]
        Start-Sleep -Seconds 2
        Save-Fresh $p "site-$($place[2])$suffix"
    }
    Go $root 'Play' 'Game reports'
    Start-Sleep -Seconds 1
    Toggle-Box $root 'FPS overlay'
    Start-Sleep -Seconds 2
    Save-Fresh $p "site-game-reports$suffix"
    Toggle-Box $root 'FPS overlay'
    foreach ($kind in @(,@('Hallmark', 'Share Hallmark', 'pc-card'))) {
        Go-Home $root; Start-Sleep -Seconds 1
        Click-Button $root $kind[1]
        $w = Find-Window $kind[0]
        Start-Sleep -Seconds 1
        Click-Button $w "Save $($kind[0])"
        Start-Sleep -Seconds 1
        $f = Get-ChildItem $pics -Filter "$($kind[0])*.png" | Sort-Object LastWriteTime -Descending | Select-Object -First 1
        Copy-Item $f.FullName (Join-Path $Out "site-$($kind[2])$suffix.png")
        Click-Button $w "Close $($kind[0])"
        Start-Sleep -Seconds 1
    }
}
Site-Tour ''
Click-Button $root 'Settings'; Start-Sleep -Seconds 1
Click-Button $root 'Español'; Start-Sleep -Seconds 1
Site-Tour '-es'
# The rest of the app in Spanish, to check nothing is left in English.
foreach ($place in @(@('Your PC', 'Clean up', 'clean-up'), @('Your PC', 'Before and after', 'before-after'),
                     @('Files', 'Storage', 'storage'), @('Your PC', 'Undo changes', 'undo'),
                     @('Your PC', 'Drivers', 'drivers'), @('Play', 'FPS history', 'fps-history'), @('Files', 'Duplicates', 'duplicates'),
                     @('Network', 'Ping check', 'ping-check'), @('Network', 'Wi-Fi', 'wifi'), @('Your PC', 'Checkup', 'checkup'), @('Your PC', 'App updates', 'app-updates'), @('Your PC', 'Crashes', 'crashes'), @('Your PC', 'Guardian', 'guardian'))) {
    Go $root $place[0] $place[1]
    Start-Sleep -Seconds 2
    Save-Shot $p "es-check-$($place[2])"
}
Go $root 'Play' 'Game settings'
Start-Sleep -Seconds 2
Start-Sleep -Milliseconds 300
Save-Shot $p 'es-check-game-settings'
Click-Button $root 'Settings'; Start-Sleep -Seconds 1
Save-Shot $p 'es-check-settings'
Click-Button $root 'Suggestions'; Start-Sleep -Seconds 1
Save-Shot $p 'es-check-suggestions'
Click-Button $root 'Ask Noctera'; Start-Sleep -Seconds 1
Save-Shot $p 'es-check-ask'
Click-Button $root 'Settings'; Start-Sleep -Seconds 1
Click-Button $root 'English'; Start-Sleep -Seconds 1

# App updates: every app with a newer version, updated in one click. The demo's Discord is open, so it's left for later and says why.
Go-Tool $root 'App updates'
Start-Sleep -Seconds 2
Expect-Contains $root '5 apps have a newer version'
Click-Button $root 'Update all apps'
for ($i = 0; $i -lt 30; $i++) {
    $all = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
    if (@($all | Where-Object { $_.Current.Name -like '*4 updated, 1 left*' }).Count -gt 0) { break }
    Start-Sleep -Milliseconds 500
}
Expect-Contains $root '4 updated, 1 left'
Expect-Text $root 'The app is open. Close it and try again.'
Expect-Shown $root 'Update Discord'
Save-Shot $p 'app-updates'

# Crash explainer: the demo month has a graphics driver behind three crashes and an overlay behind two.
Go-Tool $root 'Crashes'
Start-Sleep -Seconds 2
Expect-Contains $root '7 crashes in the last 30 days'
Expect-Text $root 'The graphics driver is behind several crashes'
Expect-Text $root 'An overlay is in 2 crashes'
Expect-Text $root 'Blue screen: VIDEO_TDR_FAILURE'
Save-Shot $p 'crash-explainer'

# Guardian: Defender on and current, one threat it stopped, and one start-up app the demo PC didn't have before.
Go-Tool $root 'Guardian'
Start-Sleep -Seconds 3
Expect-Text $root 'Microsoft Defender is protecting this PC'
Expect-Text $root '1 threat stopped this month'
Expect-Contains $root 'New at start-up: '
Expect-Text $root 'Worth a look.'
Save-Shot $p 'guardian'

# Ask Noctera: a starter question, then a follow-up typed in. The demo answers from written examples and counts down.
Click-Button $root 'Ask Noctera'
Start-Sleep -Seconds 1
Expect-Text $root '10 free questions a day.'
Save-Shot $p 'ask-noctera-empty'
Click-Button $root 'Why is my PC slow?'
Expect-Contains $root 'Your PC has a C grade'
Expect-Text $root '9 questions left today.'
$cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, 'Your question')
$box = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
if (-not $box) { throw "The question box was not found." }
$box.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('What do my crashes mean?')
Start-Sleep -Milliseconds 500
Click-Button $root 'Ask'
Expect-Contains $root 'point to the graphics driver'
Expect-Text $root '8 questions left today.'
Start-Sleep -Milliseconds 500
Save-Shot $p 'ask-noctera'

# Fix everything, last, since it changes the demo PC the steps above rely on: the grade goes up and says so.
Switch-To $root 'Gaming'
Go-Tool $root 'Checkup'
Start-Sleep -Seconds 2
Expect-Shown $root 'Fix everything'
Click-Button $root 'Fix everything'
for ($i = 0; $i -lt 60; $i++) {
    $all = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
    if (@($all | Where-Object { $_.Current.Name -like 'Was *, now *' }).Count -gt 0) { break }
    Start-Sleep -Milliseconds 500
}
Expect-Contains $root ', now '
Save-Shot $p 'checkup-fixed'

$p.Refresh()
if ($p.HasExited) { throw "Noctera exited while being used (code $($p.ExitCode))." }
$p.Kill()

# What's New: after an update the window opens with a note of what it added; Got it closes it.
$p = Start-Process -FilePath $Exe -ArgumentList '--demo', '--show-whats-new' -PassThru
for ($i = 0; $i -lt 60 -and $p.MainWindowHandle -eq 0; $i++) { Start-Sleep -Milliseconds 500; $p.Refresh() }
if ($p.MainWindowHandle -eq 0) { throw "Noctera opened no window for What's New." }
[Win]::SetForegroundWindow($p.MainWindowHandle) | Out-Null
Start-Sleep -Seconds 4
$root = [System.Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)
Expect-Text $root "Here's what this update added."
Save-Shot $p 'whats-new'
Click-Button $root "Close What's New"
Start-Sleep -Milliseconds 500
Expect-Hidden $root "Here's what this update added."
$p.Kill()
Write-Host "Smoke test passed."
