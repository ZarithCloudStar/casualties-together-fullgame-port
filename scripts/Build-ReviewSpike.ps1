param([ValidateSet('PlaytestFullgame')][string]$Configuration = 'PlaytestFullgame')
$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'Build-ReviewRoslyn.ps1') -Configuration $Configuration -SpikeFixture
