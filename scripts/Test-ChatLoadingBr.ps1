$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$files = @(
    (Join-Path $repo 'ScavPrototypeMP/Content/RoomChat.cs')
    (Join-Path $repo 'ScavPrototypeMP/SyncSystems/BattleRoyaleSpawn.cs')
    (Join-Path $PSScriptRoot 'ChatLoadingBrTests/Program.cs')
)
$program = Add-Type -Path $files -PassThru | Where-Object Name -eq Program
$program.GetMethod('Main', [Reflection.BindingFlags]'Static,NonPublic').Invoke($null, $null)
python (Join-Path $PSScriptRoot 'ChatLoadingBrTests/check_hooks.py') $repo
exit $LASTEXITCODE
