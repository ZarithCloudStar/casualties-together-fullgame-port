$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$files = @(
    (Join-Path $repo 'ScavPrototypeMP/Compatibility/RevivalControl.cs')
    (Join-Path $PSScriptRoot 'LaboratoryControlTests/Program.cs')
)
$program = Add-Type -Path $files -CompilerOptions '/define:FULLGAME' -PassThru | Where-Object Name -eq Program
$program.GetMethod('Main', [Reflection.BindingFlags]'Static,NonPublic').Invoke($null, $null)
