$ErrorActionPreference = 'Stop'
$files = @(
    (Join-Path $PSScriptRoot '../ScavPrototypeMP/Extras/GearOwner.cs')
    (Join-Path $PSScriptRoot 'GearOwnerTests/Program.cs')
)
$program = Add-Type -Path $files -PassThru | Where-Object Name -eq Program
$entry = $program.GetMethod('Main', [Reflection.BindingFlags]'Static,NonPublic')
$previous = [Console]::Out
$output = [IO.StringWriter]::new()
try {
    [Console]::SetOut($output)
    $result = $entry.Invoke($null, $null)
} finally {
    [Console]::SetOut($previous)
    Write-Output $output.ToString().TrimEnd()
    $output.Dispose()
}
exit $result
