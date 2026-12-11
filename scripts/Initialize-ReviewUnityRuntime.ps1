param(
    [Parameter(Mandatory)][string]$Output,
    [string]$GameSource = 'F:\cu-port\CU_102',
    [string]$Python = 'C:\Users\Zarith\AppData\Local\Programs\Python\Python313\python.exe'
)
$ErrorActionPreference = 'Stop'
$runtime = Join-Path $Output 'game-runtime'
$assembly = 'CasualtiesUnknown_Data\Managed\Assembly-CSharp.dll'
$gameHash = (Get-FileHash (Join-Path $GameSource $assembly)).Hash
$gameHash | Set-Content (Join-Path $Output 'game-assembly-sha256.txt')
foreach ($side in @('A','B')) {
    $gameFolder = Join-Path $runtime "game-$side"
    $dataFolder = Join-Path $gameFolder "CT_EndingTest_${side}_Data"
    New-Item -ItemType Directory -Force $gameFolder | Out-Null
    Get-ChildItem -LiteralPath $GameSource -File | Where-Object Name -NE 'CasualtiesUnknown.exe' | Copy-Item -Destination $gameFolder
    Copy-Item -LiteralPath (Join-Path $GameSource 'CasualtiesUnknown.exe') -Destination (Join-Path $gameFolder "CT_EndingTest_$side.exe")
    Copy-Item -LiteralPath (Join-Path $GameSource 'MonoBleedingEdge') -Destination $gameFolder -Recurse
    Copy-Item -LiteralPath (Join-Path $GameSource 'CasualtiesUnknown_Data') -Destination $dataFolder -Recurse
    if ((Get-FileHash (Join-Path $dataFolder 'Managed\Assembly-CSharp.dll')).Hash -ne $gameHash) {
        throw "Test runtime game assembly mismatch: $gameFolder"
    }

    $boot = Join-Path $dataFolder 'boot.config'
    $settings = @(Get-Content -LiteralPath $boot | Where-Object { $_ -notmatch '^(single-instance|disableaudio)=' })
    ($settings + 'disableaudio=1') | Set-Content -LiteralPath $boot
    $evidence = & $Python (Join-Path $PSScriptRoot 'Disable-TestUnityAudio.py') $dataFolder
    if ($LASTEXITCODE -ne 0) { throw 'The isolated Unity audio settings could not be verified.' }
    $evidence | Add-Content -LiteralPath (Join-Path $Output 'audio.txt')
    Write-Host $evidence
}
$runtime
