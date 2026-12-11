param([string]$GameManaged = 'F:\cu-port\review\local-radial-host\CasualtiesUnknown_Data\Managed')
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$gameAssembly = (Resolve-Path (Join-Path $GameManaged 'Assembly-CSharp.dll')).Path
Push-Location $repo
try {
    & "$repo/build/compile-offline-test.ps1" -Name ParadiseSkinTests -Arguments @($gameAssembly)
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    python "$PSScriptRoot/ParadiseSkinTests/check_hooks.py" $repo
    exit $LASTEXITCODE
} finally {
    Pop-Location
}
