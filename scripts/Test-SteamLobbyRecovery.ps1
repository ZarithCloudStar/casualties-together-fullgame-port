$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$files = @(
    (Join-Path $repo 'ScavPrototypeMP/Compatibility/SteamLobbyRecoveryWindow.cs')
    (Join-Path $PSScriptRoot 'SteamLobbyRecoveryTests/Program.cs')
)
$program = Add-Type -Path $files -CompilerOptions '/define:FULLGAME' -PassThru | Where-Object Name -eq Program
$program.GetMethod('Main', [Reflection.BindingFlags]'Static,NonPublic').Invoke($null, $null)
