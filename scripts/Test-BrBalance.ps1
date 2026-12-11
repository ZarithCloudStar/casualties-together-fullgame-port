$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$files = @(
    (Join-Path $repo 'ScavPrototypeMP/SyncSystems/BattleRoyaleBalance.cs')
    (Join-Path $repo 'ScavPrototypeMP/SyncSystems/BattleRoyaleSpawn.cs')
    (Join-Path $PSScriptRoot 'BrBalanceTests/Program.cs')
)
$program = Add-Type -Path $files -PassThru | Where-Object Name -eq Program
$program.GetMethod('Main', [Reflection.BindingFlags]'Static,NonPublic').Invoke($null, $null)
python (Join-Path $PSScriptRoot 'BrBalanceTests/check_hooks.py') $repo
exit $LASTEXITCODE
