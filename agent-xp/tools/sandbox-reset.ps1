# Puts a test project back to a saved state (PowerShell 2.0 compatible: runs on the PCS 7 machine).
#
#   save:     powershell -File sandbox-reset.ps1 -Project D:\Progetti\SANDBOX_ -Baseline D:\Backup\SANDBOX_baseline -Save
#   restore:  powershell -File sandbox-reset.ps1 -Project D:\Progetti\SANDBOX_ -Baseline D:\Backup\SANDBOX_baseline
#
# Restore mirrors the baseline over the project folder (files added since are deleted). SIMATIC Manager, the CFC/SFC
# editors and WinCC Explorer must be closed: the script stops if one of them is running. The WinCC project of the OS
# is restored as files too; if WinCC still has it registered, open it once in WinCC Explorer after the restore.
# Only for test copies: never point -Project at a plant project.
param(
    [Parameter(Mandatory = $true)][string]$Project,
    [Parameter(Mandatory = $true)][string]$Baseline,
    [switch]$Save
)
$ErrorActionPreference = 'Stop'

if (-not (Test-Path (Join-Path $Project '*.s7p'))) { throw "$Project is not a STEP 7 project folder (no .s7p)" }
$busy = Get-Process -ErrorAction SilentlyContinue | Where-Object { 's7tgtopx', 's7jcfcax', 's7jsfcax', 'WinCCExplorer', 'PdlRt', 'GraCS' -contains $_.ProcessName }
if ($busy) { throw ("Close first: " + (($busy | ForEach-Object { $_.ProcessName }) -join ', ')) }

if ($Save) { $from = $Project; $to = $Baseline } else {
    if (-not (Test-Path (Join-Path $Baseline '*.s7p'))) { throw "$Baseline is not a saved project (no .s7p)" }
    $from = $Baseline; $to = $Project
}
Write-Host "$(if ($Save) { 'save' } else { 'restore' }): $from -> $to"
& robocopy $from $to /MIR /COPY:DAT /R:1 /W:1 /NP /NFL /NDL | Select-Object -Last 8
# robocopy: 0-7 = success (copied/extra/mismatched files), 8 or more = failures
if ($LASTEXITCODE -ge 8) { throw "robocopy failed with code $LASTEXITCODE" }
Write-Host 'done'
