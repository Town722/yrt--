param(
    [ValidateSet('fast', 'full')][string]$Mode = 'fast',
    [switch]$Full,
    [string]$OutRoot = ''
)
# V2.1 regression runner: strict schema/assertions, non-zero exit on any failure.
# fast: physics / projection / vision / anomalies / branch / frozen
# full: fast + route / perf / shots / demo (long; ~25 min)
$ErrorActionPreference = 'Stop'
if ($Full) { $Mode = 'full' }
$repo = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $repo 'Build\Patrol.exe'
if (-not (Test-Path -LiteralPath $exe)) { Write-Host "FAIL: missing $exe"; exit 2 }
$stamp = Get-Date -Format 'yyyyMMdd_HHmmss'
if ([string]::IsNullOrWhiteSpace($OutRoot)) { $OutRoot = Join-Path $repo "Docs\Evidence\V22\regression_${stamp}" }
elseif (-not [IO.Path]::IsPathRooted($OutRoot)) { $OutRoot = Join-Path $repo $OutRoot }
New-Item -ItemType Directory -Force -Path $OutRoot | Out-Null
$log = New-Object System.Collections.Generic.List[string]
$script:failCount = 0
function Log([string]$s) { Write-Host $s; $log.Add($s) }
function Fail([string]$s) { $script:failCount++; Log "FAIL: $s" }

function Invoke-Scenario([string]$name, [string]$dir, [string[]]$extra, [int]$timeoutSec, [bool]$visible = $false) {
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    $hasSize = ($extra -contains '-screen-width')
    $al = @('-scenario', $name, '-out', $dir, '-logFile', (Join-Path $dir 'player.log'), '-screen-fullscreen', '0')
    if (-not $hasSize) { $al += @('-screen-width', '1280', '-screen-height', '720') }
    $al += $extra
    $style = if ($visible) { 'Normal' } else { 'Hidden' }
    $p = Start-Process -FilePath $exe -ArgumentList $al -PassThru -WindowStyle $style
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while (-not $p.HasExited -and $sw.Elapsed.TotalSeconds -lt $timeoutSec) { Start-Sleep -Milliseconds 300 }
    if (-not $p.HasExited) { try { $p.Kill() } catch {}; return "timeout after ${timeoutSec}s" }
    if ($p.ExitCode -ne 0) { return "exit code $($p.ExitCode)" }
    return ''
}

function Read-JsonFile([string]$path, [string]$label) {
    if (-not (Test-Path -LiteralPath $path)) { return $null }
    if ((Get-Item -LiteralPath $path).Length -lt 10) { return $null }
    try { return (Get-Content -LiteralPath $path -Raw | ConvertFrom-Json) } catch { return $null }
}

function Test-Summary([string]$name, [string]$dir) {
    $issues = New-Object System.Collections.Generic.List[string]
    $add = { param($m) $issues.Add($m) }
    switch ($name) {
        'physics' {
            $j = Read-JsonFile (Join-Path $dir 'physics_summary.json') 'physics'
            if ($null -eq $j) { & $add 'physics_summary.json missing/empty/invalid JSON'; break }
            foreach ($k in 'straight','skidpad_left','skidpad_right','sturn','reverse','emergency_brake','low_friction','wheel_lift_rl','slope_10deg') {
                $o = $j.$k
                if ($null -eq $o) { & $add "missing physics.$k"; continue }
                if ($o.pass -ne $true) { & $add "physics.$k.pass != true" }
            }
            if ($null -ne $j.straight) {
                if ([math]::Abs([double]$j.straight.steady_enc_error_pct) -ge 3.0) { & $add "straight steady encoder error >=3% ($($j.straight.steady_enc_error_pct))" }
                if ([math]::Abs([double]$j.straight.total_enc_error_pct) -ge 5.0) { & $add "straight total encoder error >=5% ($($j.straight.total_enc_error_pct))" }
            }
            if ($null -ne $j.emergency_brake) {
                if ([double]$j.emergency_brake.stop_distance_m -gt 0.40) { & $add 'brake distance >0.40 m' }
                if ([double]$j.emergency_brake.max_decel_mps2 -gt 12.0) { & $add 'brake max decel >12 m/s2' }
            }
        }
        'projection' {
            $j = Read-JsonFile (Join-Path $dir 'projection_summary.json') 'projection'
            if ($null -eq $j) { & $add 'projection_summary.json missing/invalid'; break }
            if ($j.pass -ne $true) { & $add 'projection pass != true' }
            if ([double]$j.max_error_px -ge 2.0) { & $add 'projection max_error_px >=2' }
            if ($j.managed_struct_size -ne 3608 -or $j.native_struct_size -ne 3608 -or $j.native_version -ne 2) { & $add 'UniVisionFrame layout mismatch' }
        }
        'vision' {
            $j = Read-JsonFile (Join-Path $dir 'vision_summary.json') 'vision'
            if ($null -eq $j) { & $add 'vision_summary.json missing/invalid'; break }
            if ($j.init_ok -ne $true) { & $add 'vision init_ok != true' }
            if ($j.native_error_count -ne 0) { & $add "native_error_count=$($j.native_error_count)" }
            foreach ($k in 'occlusion_plan_stop_delay_s','occlusion_zero_cmd_delay_s','occlusion_actual_stop_delay_s','dropframes_plan_stop_delay_s','dropframes_zero_cmd_delay_s','dropframes_actual_stop_delay_s') {
                if ($null -eq $j.$k -or [double]$j.$k -lt 0) { & $add "vision.$k missing/negative" }
            }
            if ([double]$j.occlusion_hold_max_speed -ge 0.05 -or [double]$j.dropframes_hold_max_speed -ge 0.05) { & $add 'hold speed >=0.05' }
            if ($j.occlusion_recovered -ne $true -or $j.dropframes_recovered -ne $true) { & $add 'occlusion/dropframes recovery false' }
            $tr = Join-Path $dir 'vision_trace.csv'
            if (-not (Test-Path $tr)) { & $add 'vision_trace.csv missing' }
            else { $rc = (Import-Csv $tr | Measure-Object).Count; if ($rc -lt 300) { & $add "vision_trace.csv too short ($rc)" } }
            if ($null -ne $j.frozen_dir) {
                $fd = ([string]$j.frozen_dir) -replace '/', '\'
                foreach ($f in 'original_320x240.png','overlay_960x720.png','frame.json') {
                    if (-not (Test-Path (Join-Path $fd $f))) { & $add "vision frozen_dir missing $f" }
                }
            }
        }
        'anomalies' {
            $csv = Join-Path $dir 'anomalies.csv'
            $raw = Join-Path $dir 'anomalies_raw.csv'
            if (-not (Test-Path $csv)) { & $add 'anomalies.csv missing'; break }
            $rows = @(Import-Csv $csv)
            if ($rows.Count -lt 7) { & $add "anomalies.csv too few rows ($($rows.Count))" }
            $need = @(
                @('occlusion','stop'), @('occlusion','recover'),
                @('dropframes','stop'), @('dropframes','recover'),
                @('no_road_static','stop'), @('lowconf','planner_unit'), @('reset','recover'))
            foreach ($pair in $need) {
                $r = $rows | Where-Object { $_.test -eq $pair[0] -and $_.phase -eq $pair[1] }
                if ($null -eq $r) { & $add "missing anomaly row $($pair[0])/$($pair[1])" }
                elseif ([int]$r.passed -ne 1) { & $add "anomaly $($pair[0])/$($pair[1]) passed=$($r.passed)" }
            }
            $nr = $rows | Where-Object { $_.test -eq 'no_road_static' -and $_.phase -eq 'stop' }
            if ($null -ne $nr) {
                if ([double]$nr.hold_max_speed -ge 0.05) { & $add 'no_road hold_max_speed >=0.05' }
                if ([double]$nr.plan_stop_delay_s -lt 0 -or [double]$nr.zero_cmd_delay_s -lt 0 -or [double]$nr.actual_stop_delay_s -lt 0) { & $add 'no_road missing real stop signals' }
            }
            if (-not (Test-Path $raw)) { & $add 'anomalies_raw.csv missing' }
            else {
                $rr = @(Import-Csv $raw)
                if ($rr.Count -lt 200) { & $add "anomalies_raw.csv too short ($($rr.Count))" }
                foreach ($ph in @(@('occlusion','pre'), @('occlusion','fault'), @('no_road_static','pre'), @('no_road_static','fault'))) {
                    $c = @($rr | Where-Object { $_.test -eq $ph[0] -and $_.phase -eq $ph[1] }).Count
                    if ($c -lt 5) { & $add "raw log missing $($ph[0])/$($ph[1]) ($c rows)" }
                }
            }
        }
        'branch' {
            $j = Read-JsonFile (Join-Path $dir 'branch_summary.json') 'branch'
            if ($null -eq $j) { & $add 'branch_summary.json missing/invalid'; break }
            if ($j.branch_pass -ne $true) { & $add 'branch_pass != true' }
            if ([int]$j.normal_cases -ne 12 -or [int]$j.normal_cases_passed -ne 12) { & $add "normal_cases_passed=$($j.normal_cases_passed)/$($j.normal_cases)" }
            if ([int]$j.out_of_bounds_runs -ne 0) { & $add "out_of_bounds_runs=$($j.out_of_bounds_runs)" }
            if ([int]$j.collision_runs -ne 0) { & $add "collision_runs=$($j.collision_runs)" }
            if ($j.steer_signs_opposite -ne $true) { & $add 'steer_signs_opposite != true' }
            if ($j.missing_side_pass -ne $true) { & $add 'missing_side_pass != true' }
            if ($j.occlusion_short_pass -ne $true) { & $add 'occlusion_short_pass != true' }
            if ($j.occlusion_long_pass -ne $true) { & $add 'occlusion_long_pass != true' }
            if ([double]$j.left_branch_progress_m -lt 10.0 -or [double]$j.right_branch_progress_m -lt 10.0) { & $add 'branch progress <10m' }
            if ([double]$j.max_s_main_jump_m -gt 1.5) { & $add "max_s_main_jump_m=$($j.max_s_main_jump_m)" }
            foreach ($f in 'branch_runs.csv','branch_left.png','branch_right.png') {
                if (-not (Test-Path (Join-Path $dir $f))) { & $add "missing $f" }
            }
        }
        'terminal' {
            $j = Read-JsonFile (Join-Path $dir 'terminal_summary.json') 'terminal'
            if ($null -eq $j) { & $add 'terminal_summary.json missing/invalid'; break }
            if ($j.terminal_pass -ne $true -or $j.occlusion_pass -ne $true -or $j.dropframes_pass -ne $true -or $j.extension_pass -ne $true) { & $add 'terminal suite checks failed' }
        }
        'slope' {
            $j = Read-JsonFile (Join-Path $dir 'slope_summary.json') 'slope'
            if ($null -eq $j) { & $add 'slope_summary.json missing/invalid'; break }
            if ($j.pass -ne $true) { & $add 'slope pass != true' }
        }
        'noroad_moving' {
            $j = Read-JsonFile (Join-Path $dir 'noroad_moving_summary.json') 'noroad_moving'
            if ($null -eq $j) { & $add 'noroad_moving_summary.json missing/invalid'; break }
            if ($j.pass -ne $true) { & $add 'noroad_moving pass != true' }
        }        'route' {
            $j = Read-JsonFile (Join-Path $dir 'route_summary.json') 'route'
            if ($null -eq $j) { & $add 'route_summary.json missing/invalid'; break }
            if ($j.route_pass -ne $true) { & $add 'route_pass != true' }
            if ($j.completed -ne $true -or $j.end_zone_reached -ne $true) { & $add 'route end zone not reached' }
            if ($j.terminal_stop -ne $true) { & $add 'terminal_stop != true' }
            if ([double]$j.terminal_dwell_s -lt 2.0) { & $add "terminal dwell <2s ($($j.terminal_dwell_s))" }
            if ($j.terminal_offroad -eq $true) { & $add 'terminal offroad' }
            if ($j.terminal_stop_delay_s -lt 0) { & $add 'terminal stop delay negative' }
            if ([int]$j.collisions -ne 0) { & $add "collisions=$($j.collisions)" }
            if ([double]$j.max_lateral_dev_m -gt 0.5) { & $add "max_lateral_dev >0.5 ($($j.max_lateral_dev_m))" }
            if (-not (Test-Path (Join-Path $dir 'route_trace.csv'))) { & $add 'route_trace.csv missing' }
        }
        'perf' {
            $j = Read-JsonFile (Join-Path $dir 'perf_summary.json') 'perf'
            if ($null -eq $j) { & $add 'perf_summary.json missing/invalid'; break }
            if ([double]$j.avg_fps -lt 60.0) { & $add "avg_fps <60 ($($j.avg_fps))" }
            if ([double]$j.fps_1pct_low -lt 30.0) { & $add "fps_1pct_low <30 ($($j.fps_1pct_low))" }
            if ([double]$j.duration_s -lt 590.0) { & $add "perf duration <590s ($($j.duration_s))" }
            if ($j.wall_clock -ne $true) { & $add 'perf wall_clock != true' }
            if ($j.long_frames_clamped -ne $false) { & $add 'perf long_frames_clamped != false' }
            if ($null -eq $j.stall_frames_over_1s -or $null -eq $j.stall_time_s) { & $add 'perf stall fields missing' }
            if ([double]$j.vision_update_hz -lt 15.0) { & $add "vision_update_hz <15 ($($j.vision_update_hz))" }
            if ($j.native_error_count -ne 0) { & $add "native_error_count=$($j.native_error_count)" }
            if ([string]$j.screen -ne '1920x1080') { & $add "screen != 1920x1080 ($($j.screen))" }
        }
        'shots' {
            $names = @('01_hero_vehicle.png','02_forest_path.png','03_junction_cross.png','04_wheel_closeup.png','05_fog_morning.png','06_overcast_forest.png','07_high_wide.png','08_hud_start.png','09_hud_junction.png','10_hud_raw_left.png')
            foreach ($f in $names) {
                $p = Join-Path $dir $f
                if (-not (Test-Path $p)) { & $add "missing shot $f" }
                elseif ((Get-Item $p).Length -lt 500000) { & $add "shot too small/likely black: $f ($((Get-Item $p).Length) bytes)" }
            }
        }
        'demo' {
            $j = Read-JsonFile (Join-Path $dir 'demo_summary.json') 'demo'
            if ($null -eq $j) { & $add 'demo_summary.json missing/invalid'; break }
            if ([double]$j.total_s -lt 60.0) { & $add "demo total_s <60 ($($j.total_s))" }
            if ([int]$j.frames -lt 1000) { & $add "demo frames too few ($($j.frames))" }
            if (-not (Test-Path (Join-Path $dir 'demo_timeline.csv'))) { & $add 'demo_timeline.csv missing' }
        }
        'frozen' {
            $fdFile = Join-Path $dir 'frozen_dir.txt'
            if (-not (Test-Path $fdFile)) { & $add 'frozen_dir.txt missing'; break }
            $fd = (Get-Content $fdFile -Raw).Trim()
            if (-not (Test-Path -LiteralPath $fd)) { & $add "frozen dir missing: $fd"; break }
            foreach ($f in 'original_320x240.png','overlay_960x720.png','frame.json') {
                $p = Join-Path $fd $f
                if (-not (Test-Path $p) -or (Get-Item $p).Length -lt 100) { & $add "frozen missing/empty $f" }
            }
        }
        default { & $add "unknown scenario $name" }
    }
    return $issues.ToArray()
}

# ---------------- Negative self-tests of the validators ----------------
$neg = Join-Path $OutRoot 'negative_tests'
New-Item -ItemType Directory -Force -Path $neg | Out-Null
function Negative-Case([string]$label, [string]$scenario, [scriptblock]$writer) {
    $d = Join-Path $neg $label
    if (Test-Path $d) { Remove-Item -Recurse -Force $d }
    New-Item -ItemType Directory -Force -Path $d | Out-Null
    & $writer $d
    $issues = Test-Summary $scenario $d
    if ($issues.Count -eq 0) { Fail "negative test '$label' was NOT rejected" }
    else { Log "PASS negative: $label rejected ($($issues[0]))" }
}
Negative-Case 'empty_json' 'branch' { param($d) Set-Content (Join-Path $d 'branch_summary.json') '' }
Negative-Case 'invalid_json' 'physics' { param($d) Set-Content (Join-Path $d 'physics_summary.json') '{broken' }
Negative-Case 'branch_false' 'branch' { param($d)
    '{"branch_pass":false,"left_pass":false,"right_pass":false,"steer_signs_opposite":true,"left_branch_progress_m":3.0,"right_branch_progress_m":0,"left_in_bounds":false,"right_in_bounds":true}' | Set-Content (Join-Path $d 'branch_summary.json') }
Negative-Case 'route_not_completed' 'route' { param($d)
    '{"route_pass":false,"completed":false,"end_zone_reached":false,"terminal_stop":false,"terminal_dwell_s":0,"terminal_stop_delay_s":-1,"max_lateral_dev_m":0.1,"collisions":0}' | Set-Content (Join-Path $d 'route_summary.json') }
Negative-Case 'no_road_failed' 'anomalies' { param($d)
    @('test,phase,passed,hold_max_speed,plan_stop_delay_s,zero_cmd_delay_s,actual_stop_delay_s,brake_distance_m',
      'occlusion,stop,1,0,0,0,0,0','occlusion,recover,1,0,-1,-1,-1,0','dropframes,stop,1,0,0,0,0,0','dropframes,recover,1,0,-1,-1,-1,0',
      'no_road,stop,0,0.4,0,0,0,3','lowconf,planner_unit,1,0,-1,-1,-1,-1','reset,recover,1,0,-1,-1,-1,0') | Set-Content (Join-Path $d 'anomalies.csv') }
Negative-Case 'native_error_nonzero' 'vision' { param($d)
    '{"init_ok":true,"native_error_count":4,"occlusion_plan_stop_delay_s":0,"occlusion_zero_cmd_delay_s":0,"occlusion_actual_stop_delay_s":0.4,"dropframes_plan_stop_delay_s":0,"dropframes_zero_cmd_delay_s":0,"dropframes_actual_stop_delay_s":0.4,"occlusion_hold_max_speed":0,"dropframes_hold_max_speed":0,"occlusion_recovered":true,"dropframes_recovered":true}' | Set-Content (Join-Path $d 'vision_summary.json') }
Negative-Case 'brake_too_abrupt' 'physics' { param($d)
    '{"straight":{"pass":true,"steady_enc_error_pct":1,"total_enc_error_pct":1},"skidpad_left":{"pass":true},"skidpad_right":{"pass":true},"sturn":{"pass":true},"reverse":{"pass":true},"emergency_brake":{"pass":true,"stop_distance_m":0.06,"max_decel_mps2":18.3},"low_friction":{"pass":true},"wheel_lift_rl":{"pass":true},"slope_10deg":{"pass":true}}' | Set-Content (Join-Path $d 'physics_summary.json') }
Log "negative self-tests done (failCount=$script:failCount)"

# ---------------- Real scenarios ----------------
$scenarios = @(
    @{ n = 'projection'; e = @(); t = 90 },
    @{ n = 'physics'; e = @(); t = 240 },
    @{ n = 'vision'; e = @('-duration','14'); t = 90 },
    @{ n = 'anomalies'; e = @(); t = 180 },
    @{ n = 'terminal'; e = @(); t = 180 },
    @{ n = 'slope'; e = @(); t = 120 },
    @{ n = 'noroad_moving'; e = @(); t = 120 },
    @{ n = 'branch'; e = @(); t = 1200 },
    @{ n = 'frozen'; e = @(); t = 90 }
)
if ($Mode -eq 'full') {
    $scenarios += @{ n = 'route'; e = @('-duration','720'); t = 1200; v = $false }
    $scenarios += @{ n = 'perf'; e = @('-duration','600','-screen-width','1920','-screen-height','1080'); t = 900; v = $true }
    # shots must be a visible window: Windows ScreenCapture returns black for hidden windows.
    $scenarios += @{ n = 'shots'; e = @('-screen-width','1920','-screen-height','1080'); t = 240; v = $true }
    $scenarios += @{ n = 'demo'; e = @(); t = 240; v = $true }
}
foreach ($s in $scenarios) {
    $name = [string]$s.n; $extra = [string[]]$s.e; $timeout = [int]$s.t
    $visible = $s.ContainsKey('v') -and [bool]$s.v
    $dir = Join-Path $OutRoot $name
    $sw = [Diagnostics.Stopwatch]::StartNew()
    Log "RUN $name ..."
    $err = Invoke-Scenario $name $dir $extra $timeout $visible
    if ($err) { Fail "$name process: $err"; continue }
    $issues = @(Test-Summary $name $dir)
    if ($issues.Count -eq 0) { Log "PASS $name ($([math]::Round($sw.Elapsed.TotalSeconds,1))s)" }
    else { foreach ($i in $issues) { Fail "$name : $i" } }
}

$result = if ($script:failCount -eq 0) { 'PASS' } else { 'FAIL' }
Log "REGRESSION $result mode=$Mode failures=$($script:failCount) out=$OutRoot"
$log | Set-Content (Join-Path $OutRoot 'regression_summary.txt') -Encoding UTF8
if ($script:failCount -ne 0) { exit 1 } else { exit 0 }