$ErrorActionPreference = 'Stop'
$files = @(
    (Join-Path $PSScriptRoot '../ScavPrototypeMP/Compatibility/LoadReconnectWindow.cs')
    (Join-Path $PSScriptRoot 'LoadReconnectTests/Program.cs')
)
$program = Add-Type -Path $files -CompilerOptions '/define:FULLGAME' -PassThru | Where-Object Name -eq Program
$program.GetMethod('Main', [Reflection.BindingFlags]'Static,NonPublic').Invoke($null, $null)
