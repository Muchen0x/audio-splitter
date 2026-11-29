<#
  clean-screenshots.ps1

  Housekeeping for probe screenshots. Everything the uidump probes capture lives
  under <repo>\test-screenshots (top level = latest run, uidump\ = per-probe sets,
  archive\ = old leftovers pulled in from bin\ and .workbuddy\tmp).

  This script walks that folder and sends *.png older than N days to the Recycle
  Bin (so a wrong run can still be undone). Nothing outside test-screenshots is
  touched -- docs\artifacts is documentation, not probe output.

  Usage:
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\clean-screenshots.ps1
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\clean-screenshots.ps1 -Days 3
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\clean-screenshots.ps1 -WhatIf

  Exit code: 0 on success, 1 on error.
#>
param(
    [int]$Days = 7,
    [switch]$WhatIf
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$shotDir  = Join-Path $repoRoot 'test-screenshots'

if (-not (Test-Path -LiteralPath $shotDir)) {
    Write-Output "SKIP no-screenshot-dir: $shotDir"
    exit 0
}

$cutoff = (Get-Date).AddDays(-$Days)
$files  = @(Get-ChildItem -LiteralPath $shotDir -Filter '*.png' -Recurse -File |
            Where-Object { $_.LastWriteTime -lt $cutoff })

if ($files.Count -eq 0) {
    Write-Output ("CLEAN keep-all: no png older than {0} days under {1}" -f $Days, $shotDir)
    exit 0
}

$totalBytes = ($files | Measure-Object -Property Length -Sum).Sum
if (-not $totalBytes) { $totalBytes = 0 }
$totalMB = [math]::Round($totalBytes / 1MB, 2)

if ($WhatIf) {
    foreach ($f in $files) {
        Write-Output ("WOULD-DELETE {0}  {1,8:N1} KB  {2}" -f $f.LastWriteTime.ToString('yyyy-MM-dd HH:mm'), ($f.Length / 1KB), $f.FullName)
    }
    Write-Output ("WOULD-DELETE total={0} files {1} MB older-than={2}d" -f $files.Count, $totalMB, $Days)
    exit 0
}

Add-Type -AssemblyName Microsoft.VisualBasic
$okCount = 0
$failList = @()
foreach ($f in $files) {
    try {
        [Microsoft.VisualBasic.FileIO.FileSystem]::DeleteFile(
            $f.FullName,
            [Microsoft.VisualBasic.FileIO.UIOption]::OnlyErrorDialogs,
            [Microsoft.VisualBasic.FileIO.RecycleOption]::SendToRecycleBin)
        $okCount++
    }
    catch {
        $failList += $f.FullName
    }
}

Write-Output ("CLEAN done: recycled={0} failed={1} freed={2} MB older-than={3}d dir={4}" -f `
    $okCount, $failList.Count, $totalMB, $Days, $shotDir)
foreach ($p in $failList) { Write-Output "FAILED $p" }
if ($failList.Count -gt 0) { exit 1 }
exit 0
