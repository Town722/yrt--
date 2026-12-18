param(
    [Parameter(Mandatory=$true)][string]$OutRoot,
    [string[]]$Cases = @(),
    [int]$Rounds = 1,
    [string]$Profile = 'FIELD_AKM_12_8KG',
    [string]$Order = 'original',
    [int]$Width = 640,
    [int]$Height = 480,
    [int]$TimeoutSec = 120,
    [string]$ExtraEnv = ''
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'Build\Patrol.exe'
if (-not (Test-Path -LiteralPath $exe)) { throw "Missing $exe" }

New-Item -ItemType Directory -Force -Path $OutRoot | Out-Null
$OutRoot = (Resolve-Path -LiteralPath $OutRoot).Path

# The player reads these through Unity environment variables.
$env:PATROL_PROFILE = $Profile
if ($Profile -eq 'DEFAULT_HIGH') { Remove-Item Env:PATROL_PROFILE -ErrorAction SilentlyContinue }
if (-not [string]::IsNullOrWhiteSpace($ExtraEnv)) {
    foreach ($kv in $ExtraEnv.Split(';', [StringSplitOptions]::RemoveEmptyEntries)) {
        $parts = $kv.Split('=', 2)
        if ($parts.Count -eq 2) { Set-Item -Path ("Env:" + $parts[0].Trim()) -Value $parts[1] }
    }
}

$defaultOrder = @(
    'J1_R_o0','J2_L_o0','J2_R_o0','J3_L_o0',
    'J1_R_o1','J2_L_o1','J2_R_o1','J3_L_o1',
    'J1_R_o2','J2_L_o2','J2_R_o2','J3_L_o2'
)
if ($Cases.Count -eq 0) { $Cases = $defaultOrder }

for ($round = 1; $round -le $Rounds; $round++) {
    $ordered = @($Cases)
    switch ($Order) {
        'reverse' { [Array]::Reverse($ordered) }
        'seed1' {
            # Deterministic Fisher-Yates shuffle; does not change simulator physics seeds.
            $rng = [Random]::new(20261218 + $round)
            for ($i = $ordered.Count - 1; $i -gt 0; $i--) {
                $j = $rng.Next(0, $i + 1)
                $tmp = $ordered[$i]; $ordered[$i] = $ordered[$j]; $ordered[$j] = $tmp
            }
        }
        'original' { }
        default { throw "Unsupported Order: $Order" }
    }

    $roundName = "round{0}_{1}" -f $round, $Order
    $roundDir = Join-Path $OutRoot $roundName
    New-Item -ItemType Directory -Force -Path $roundDir | Out-Null
    $orderCsv = Join-Path $roundDir 'case_order.txt'
    ($ordered -join "`n") | Set-Content -Encoding UTF8 $orderCsv

    foreach ($case in $ordered) {
        $caseDir = Join-Path $roundDir ("{0}" -f $case)
        New-Item -ItemType Directory -Force -Path $caseDir | Out-Null
        $log = Join-Path $caseDir 'player.log'
        $env:PATROL_BRANCH_ONLY = $case
        "START $(Get-Date -Format o) case=$case round=$round profile=$Profile" | Set-Content -Encoding UTF8 (Join-Path $caseDir 'run_info.txt')
        $args = @(
            '-scenario','branch',
            '-out',$caseDir,
            '-logFile',$log,
            '-screen-fullscreen','0',
            '-screen-width',"$Width",
            '-screen-height',"$Height"
        )
        $sw = [Diagnostics.Stopwatch]::StartNew()
        $p = Start-Process -FilePath $exe -WorkingDirectory (Join-Path $root 'Build') -ArgumentList $args -PassThru -WindowStyle Minimized
        $exited = $p.WaitForExit($TimeoutSec * 1000)
        if (-not $exited) {
            try { $p.Kill($true) } catch { $p.Kill() }
            $p.WaitForExit(5000) | Out-Null
            "TIMEOUT after ${TimeoutSec}s" | Add-Content -Encoding UTF8 (Join-Path $caseDir 'run_info.txt')
        }
        $sw.Stop()
        "EXIT $(Get-Date -Format o) code=$($p.ExitCode) elapsed_s=$([math]::Round($sw.Elapsed.TotalSeconds,3))" | Add-Content -Encoding UTF8 (Join-Path $caseDir 'run_info.txt')
        if (Test-Path (Join-Path $caseDir 'branch_runs.csv')) {
            Copy-Item -Force (Join-Path $caseDir 'branch_runs.csv') (Join-Path $roundDir ("{0}_branch_runs.csv" -f $case))
        }
        if (Test-Path (Join-Path $caseDir 'branch_summary.json')) {
            Copy-Item -Force (Join-Path $caseDir 'branch_summary.json') (Join-Path $roundDir ("{0}_branch_summary.json" -f $case))
        }
    }
}
Remove-Item Env:PATROL_BRANCH_ONLY -ErrorAction SilentlyContinue
Write-Host "Branch runs complete: $OutRoot"
