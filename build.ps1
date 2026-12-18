$ErrorActionPreference = 'Stop'
$env:PATH = "$env:WINDIR\System32;$env:WINDIR;$env:WINDIR\System32\Wbem;$env:PATH"
# Always build the real field vehicle (1:1 photos/spec) unless the caller explicitly asks for V2_LEGACY.
if ([string]::IsNullOrWhiteSpace($env:PATROL_VEHICLE_PROFILE)) { $env:PATROL_VEHICLE_PROFILE = 'FIELD_AKM_12_8KG' }
$root = $PSScriptRoot
$unity = 'D:\G\ProfessionalSoftware\Editor\Unity.exe'
if (-not (Test-Path $unity)) { throw "Unity editor not found: $unity" }
$log = Join-Path $root 'Docs\Evidence\build_all.log'
New-Item -ItemType Directory -Force -Path (Split-Path $log) | Out-Null
$p = Start-Process -FilePath $unity -ArgumentList @(
    '-batchmode', '-nographics', '-projectPath', $root,
    '-executeMethod', 'PatrolV2.EditorTools.PatrolV2Builder.BuildAllAndPlayer',
    '-quit', '-logFile', $log
) -PassThru -WindowStyle Hidden
$sw = [Diagnostics.Stopwatch]::StartNew()
while (-not $p.HasExited -and $sw.Elapsed.TotalSeconds -lt 300) { Start-Sleep -Seconds 2 }
if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force; throw 'Unity build timed out' }
Select-String -Path $log -Pattern 'error CS|BuildPlayer result' | Select-Object -Last 4 | ForEach-Object { $_.Line }
if ($p.ExitCode -ne 0) { throw "Unity build failed, exit=$($p.ExitCode), see $log" }
$logText = Get-Content -LiteralPath $log -Raw -ErrorAction SilentlyContinue
if ($logText -match 'error CS\d+') { throw "C# compile errors found in $log" }
if ($logText -notmatch 'BuildPlayer result=Succeeded') { throw "BuildPlayer did not report Succeeded, see $log" }
if (-not (Test-Path (Join-Path $root 'Build\Patrol.exe'))) { throw 'Build\Patrol.exe missing after build' }
if (-not (Test-Path (Join-Path $root 'Build\Patrol_Data\Plugins\x86_64\PatrolRoad.dll'))) { throw 'PatrolRoad.dll missing in player build' }
if (-not (Test-Path (Join-Path $root 'Build\Patrol_Data\Plugins\x86_64\opencv_world4100.dll'))) { throw 'opencv_world4100.dll missing in player build' }
Write-Host "Build OK -> Build\Patrol.exe"