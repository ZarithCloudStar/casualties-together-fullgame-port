$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$files = @(
    (Join-Path $repo 'ScavPrototypeMP/SyncSystems/GodmodeHealPolicy.cs')
    (Join-Path $PSScriptRoot 'ChatHealTests/Program.cs')
)
$program = Add-Type -Path $files -PassThru | Where-Object Name -eq Program
$program.GetMethod('Main', [Reflection.BindingFlags]'Static,NonPublic').Invoke($null, $null)
python (Join-Path $PSScriptRoot 'ChatHealTests/check_hooks.py') $repo
exit $LASTEXITCODE
