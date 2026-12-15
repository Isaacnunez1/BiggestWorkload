# Installs Noctera silently (to Program Files, with the task that opens it with administrator rights), checks it opens
# and quits properly, then uninstalls it and checks it left nothing behind but the user's data folder. Run by CI on a clean Windows machine.
param([Parameter(Mandatory)] [string] $Setup)
$ErrorActionPreference = 'Stop'

$dir = Join-Path $env:ProgramFiles 'Noctera'
$exe = Join-Path $dir 'Noctera.exe'
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'

function Wait-Gone([int] $seconds) {
    for ($i = 0; $i -lt $seconds * 2; $i++) {
        if (-not (Get-Process Noctera -ErrorAction SilentlyContinue)) { return $true }
        Start-Sleep -Milliseconds 500
    }
    return $false
}

Write-Host "Installing $Setup"
# Not "-Wait": that would also wait for Noctera, which setup opens afterwards and which keeps running.
$p = Start-Process $Setup -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/TASKS=startup' -PassThru
if (-not $p.WaitForExit(180000)) { throw "Setup did not finish within 3 minutes." }
if ($p.ExitCode -ne 0) { throw "Setup failed with code $($p.ExitCode)." }
if (-not (Test-Path $exe)) { throw "Noctera.exe was not installed to $dir." }
if (-not (Test-Path (Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Afina by Noctera.lnk'))) { throw "No Start menu shortcut." }
$entry = (Get-ItemProperty $run -Name Noctera -ErrorAction SilentlyContinue).Noctera
if ($entry -ne "`"$exe`" --background") { throw "Start-with-Windows entry is wrong: '$entry'." }
if (-not (Test-Path (Join-Path $dir 'PresentMon.exe'))) { throw "PresentMon.exe (frame rates) was not installed." }
& schtasks.exe /Query /TN '\Noctera\Noctera' | Out-Null
if ($LASTEXITCODE -ne 0) { throw "The task that opens Noctera with administrator rights was not registered." }
Write-Host "Installed, with PresentMon, Start menu shortcut, start-with-Windows entry and the administrator task."

# A quiet install opens Noctera afterwards; give it a moment, then make sure a second launch does not start a second copy.
for ($i = 0; $i -lt 30 -and -not (Get-Process Noctera -ErrorAction SilentlyContinue); $i++) { Start-Sleep -Milliseconds 500 }
if (-not (Get-Process Noctera -ErrorAction SilentlyContinue)) { throw "Noctera did not open after installing." }
Start-Sleep -Seconds 5
Start-Process $exe -ArgumentList '--background' | Out-Null
Start-Sleep -Seconds 4
$count = @(Get-Process Noctera -ErrorAction SilentlyContinue).Count
if ($count -ne 1) { throw "Expected one running Noctera, found $count." }
# Through the task, as the Start menu does for an account without administrator rights at hand: still one Noctera.
& schtasks.exe /Run /TN '\Noctera\Noctera' | Out-Null
if ($LASTEXITCODE -ne 0) { throw "The administrator task did not start." }
Start-Sleep -Seconds 4
$count = @(Get-Process Noctera -ErrorAction SilentlyContinue).Count
if ($count -ne 1) { throw "After the task: expected one running Noctera, found $count." }
Write-Host "Opened after install; a second launch, and one through the task, handed over to the first."

$q = Start-Process $exe -ArgumentList '--quit' -PassThru
if (-not $q.WaitForExit(30000)) { throw "Noctera --quit did not return." }
if (-not (Wait-Gone 25)) { throw "Noctera did not quit when asked." }
Write-Host "Quit properly when asked."

Start-Process $exe | Out-Null
Start-Sleep -Seconds 5
$p = Start-Process (Join-Path $dir 'unins000.exe') -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -PassThru
if (-not $p.WaitForExit(180000)) { throw "Uninstall did not finish within 3 minutes." }
if (-not (Wait-Gone 25)) { throw "Uninstall left Noctera running." }
for ($i = 0; $i -lt 20 -and (Test-Path $exe); $i++) { Start-Sleep -Milliseconds 500 }   # the uninstaller finishes in the background
if (Test-Path $exe) { throw "Uninstall left Noctera.exe behind." }
if (Test-Path (Join-Path $dir 'PresentMon.exe')) { throw "Uninstall left PresentMon.exe behind." }
if ((Get-ItemProperty $run -Name Noctera -ErrorAction SilentlyContinue)) { throw "Uninstall left the start-with-Windows entry." }
& schtasks.exe /Query /TN '\Noctera\Noctera' 2>$null | Out-Null
if ($LASTEXITCODE -eq 0) { throw "Uninstall left the administrator task." }
Write-Host "Uninstalled cleanly."
Write-Host "Installer test passed."
# The last check expects schtasks to fail, which would otherwise be this script's exit code.
exit 0
