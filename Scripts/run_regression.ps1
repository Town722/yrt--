# Quick regression for PatrolForestV2 (physics / projection / vision / anomalies / frozen)
# Usage: .\Scripts\run_regression.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$exe = Join-Path $root 'Build\Patrol.exe'
if (-not (Test-Path $exe)) { throw "Missing $exe; run build.ps1 first" }
$ev = Join-Path $root 'Docs\Evidence'

function Invoke-Scenario([string]$name, [string]$outRel, [string[]]$extra, [int]$timeoutSec) {
    $out = Join-Path $ev $outRel
    New-Item -ItemType Directory -Force -Path $out | Out-Null
    $argList = @('-scenario', $name, '-out', $out, '-logFile', (Join-Path $out 'player.log'), '-screen-fullscreen', '0', '-screen-width', '1280', '-screen-height', '720') + $extra
    $p = Start-Process -FilePath $exe -ArgumentList $argList -PassThru -WindowStyle Hidden
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while (-not $p.HasExited -and $sw.Elapsed.TotalSeconds -lt $timeoutSec) { Start-Sleep -Milliseconds 500 }
    if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force; throw "Scenario $name timed out" }
    Write-Host ("[regression] {0} exit={1} elapsed={2}s" -f $name, $p.ExitCode, [int]$sw.Elapsed.TotalSeconds)
}

Invoke-Scenario 'physics'    'M1\physics'          @()              90
Invoke-Scenario 'projection' 'M2\projection'       @()              40
Invoke-Scenario 'vision'     'M2\vision_probe'     @('-duration','12') 60
Invoke-Scenario 'anomalies'  'M4\anomalies'        @()              90
Invoke-Scenario 'frozen'     'M2\frozen'           @()              40

# Summary report from JSON/CSV evidence
$summary = Join-Path $ev 'M4\regression_summary.txt'
$lines = @()
$phys = Get-Content (Join-Path $ev 'M1\physics\physics_summary.json') -Raw | ConvertFrom-Json
foreach ($p in $phys.PSObject.Properties) {
    if ($p.Value -is [pscustomobject] -and $null -ne $p.Value.pass) {
        $lines += ("physics.{0}: {1}" -f $p.Name, $(if ($p.Value.pass) { 'PASS' } else { 'FAIL' }))
    }
}
$proj = Get-Content (Join-Path $ev 'M2\projection\projection_summary.json') -Raw | ConvertFrom-Json
$lines += ("projection.max_error_px={0} ({1})" -f $proj.max_error_px, $(if ($proj.pass) { 'PASS' } else { 'FAIL' }))
$vis = Get-Content (Join-Path $ev 'M2\vision_probe\vision_summary.json') -Raw | ConvertFrom-Json
$lines += ("vision.init_ok={0} native_errors={1} occlusion_stop={2} recover={3} final_plan_valid={4} final_plan_stop={5}" -f $vis.init_ok, $vis.native_error_count, $vis.occlusion_saw_stop, $vis.occlusion_recovered, $vis.final_plan_valid, $vis.final_plan_stop)
$lines | Set-Content -Path $summary -Encoding UTF8
$lines | ForEach-Object { Write-Host $_ }

$failed = @()
foreach ($l in $lines) { if ($l -match 'FAIL|init_ok=False|occlusion_stop=False|recover=False|final_plan_valid=False') { $failed += $l } }
if ($failed.Count -gt 0) { Write-Host ("REGRESSION FAILED: " + ($failed -join '; ')); exit 1 }
Write-Host 'REGRESSION PASSED'