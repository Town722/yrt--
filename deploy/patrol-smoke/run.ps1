param(
    [string]$Video="samples/demo.mp4",
    [ValidateSet("moving","stopped","unknown")][string]$Mode="moving",
    [string]$Model="baseline",
    [string]$Output="runs/playback"
)
$ErrorActionPreference="Stop"
Push-Location $PSScriptRoot
try {
    $py = ".\.venv\Scripts\python.exe"
    if (!(Test-Path $py)) {
        py -3.12 -m venv .venv
        if ($LASTEXITCODE) {throw "Python 3.12 required"}
        & $py -m pip install -r requirements-runtime.txt
        if ($LASTEXITCODE) {throw "Install failed"}
    }
    & $py demo.py --input $Video --mode $Mode --model $Model --out $Output
    if ($LASTEXITCODE) {throw "Replay failed"}
    Write-Output (Resolve-Path "$Output/demo.mp4")
} finally {
    Pop-Location
}
