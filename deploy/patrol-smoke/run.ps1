param(
    [string]$Video="samples/demo.mp4",
    [ValidateSet("moving","stopped","unknown")][string]$Mode="moving",
    [string]$Model="candidate",
    [ValidateSet("off","low","high")][string]$Scan="off",
    [string]$Output="runs/playback"
)
$ErrorActionPreference="Stop"
Push-Location $PSScriptRoot
try {
    $py = ".\.venv-runtime\Scripts\python.exe"
    if (!(Test-Path $py)) {
        py -3.12 -m venv .venv-runtime
        if ($LASTEXITCODE) {throw "Python 3.12 required"}
    }
    if (!(Test-Path .venv-runtime/ready)) {
        & $py -m pip install -r requirements-runtime.txt
        if ($LASTEXITCODE) {throw "Install failed"}
        New-Item -ItemType File .venv-runtime/ready | Out-Null
    }
    & $py environment.py $Model
    if ($LASTEXITCODE) {throw "Preflight failed"}
    & $py demo.py --input $Video --mode $Mode --model $Model --out $Output --scan $Scan
    if ($LASTEXITCODE) {throw "Replay failed"}
    Write-Output (Resolve-Path "$Output/demo.mp4")
} finally {
    Pop-Location
}
