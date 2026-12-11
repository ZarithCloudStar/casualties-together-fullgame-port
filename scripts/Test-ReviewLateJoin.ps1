param([string]$Run = 'fixed', [int]$Port = 7893, [switch]$Baseline, [string]$TestDll, [string]$GameSource = 'F:\cu-port\CU_102', [switch]$Layer10, [switch]$BlueprintXp, [switch]$SessionCleanup, [switch]$SessionCleanupOnly, [switch]$CandidateChecks, [switch]$ChipSync, [switch]$Spike)
$ErrorActionPreference = 'Stop'
if ($BlueprintXp -and ($Baseline -or $Layer10)) { throw 'BlueprintXp uses the full normal join and reconnect sequence.' }
$repo = Split-Path $PSScriptRoot -Parent
if (!$TestDll) { $TestDll = Join-Path $repo 'build\bugfix-PlaytestFullgame\CasualtiesMP.dll' }
$TestDll = (Resolve-Path -LiteralPath $TestDll).Path
$output = Join-Path $repo ("build\latejoin-tests\$Run-" + (Get-Date -Format 'yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Force (Join-Path $output 'save') | Out-Null
$runtime = & (Join-Path $PSScriptRoot 'Initialize-ReviewUnityRuntime.ps1') -Output $output -GameSource $GameSource
$launched = @()
$previousSave = $env:CT_ENDING_TEST_SAVE
function Start-Instance([string]$side, [string]$phase, [string]$playerName) {
    $loader = Join-Path $output "runtime-$phase"
    $source = 'F:\cu-port\CU_102\BepInEx'
    New-Item -ItemType Directory -Force (Join-Path $loader 'plugins\Together') | Out-Null
    foreach ($part in @('core','config','patchers')) { Copy-Item -LiteralPath (Join-Path $source $part) -Destination $loader -Recurse }
    Get-ChildItem (Join-Path $source 'plugins\Together') -File | Where-Object Name -NotIn @('CasualtiesMP.dll', 'Steamworks.NET.dll') | Copy-Item -Destination (Join-Path $loader 'plugins\Together')
    Copy-Item -LiteralPath (Join-Path $repo 'libs\dlls\CUCoreLib\CUCoreLib.dll') -Destination (Join-Path $loader 'plugins')
    Copy-Item -LiteralPath $TestDll -Destination (Join-Path $loader 'plugins\Together\CasualtiesMP.dll')
    $game = Join-Path $runtime "game-$side\CT_EndingTest_$side.exe"
    $guestCharacter = if ($BlueprintXp) { 2 } else { 1 }
    $role = if ($side -eq 'A') { "--mp-starthost --mp-setname $playerName --mp-setcharacter 0" } else { "--mp-startclient --mp-setname $playerName --mp-setcharacter $guestCharacter" }
    $common = "--mp-nosteam --mp-ending-test --mp-late-spawn-test --mp-late-phase=$phase --mp-charsel-timeout 0 --mp-ip-port 127.0.0.1:$Port -batchmode -nographics -disableaudio -noaudio"
    if ($Baseline) { $common += ' --mp-diagnosis' }
    if ($Layer10) { $common += ' --mp-layer10-spawn-test' }
    if ($BlueprintXp) { $common += ' --mp-blueprint-xp-test' }
    if ($CandidateChecks) { $common += ' --mp-candidate-checks' }
    if ($ChipSync) { $common += ' --mp-chip-sync-test' }
    if ($Spike) { $common += ' --mp-spike-probe' }
    $common += ' --mp-verify-headless-audio'
    if ($SessionCleanup -or $SessionCleanupOnly -or $CandidateChecks) { $common += ' --mp-session-cleanup-test' }
    if ($SessionCleanupOnly) { $common += ' --mp-session-cleanup-only' }
    $arguments = "$common $role --doorstop-target-assembly `"$loader\core\BepInEx.Preloader.dll`" -logFile `"$output\$phase.log`""
    Add-Content (Join-Path $output 'launch.txt') "$game $arguments"
    Start-Process -FilePath $game -WorkingDirectory (Split-Path $game -Parent) -WindowStyle Hidden -ArgumentList $arguments -PassThru
}
function Wait-Marker([string]$marker) {
    $deadline = [DateTime]::UtcNow.AddSeconds(150)
    while (!(Test-Path (Join-Path $output "save\$marker"))) {
        if (Test-Path (Join-Path $output 'save\failed')) { throw "Fixture failed: $(Get-Content (Join-Path $output 'save\failed')); $output" }
        if ($launched[0].HasExited) { throw "Host exited while waiting for $marker; $output" }
        if ([DateTime]::UtcNow -ge $deadline) { throw "Timeout waiting for $marker; $output" }
        Start-Sleep -Seconds 1
    }
}
try {
    $env:CT_ENDING_TEST_SAVE = Join-Path $output 'save'
    $launched += Start-Instance 'A' 'host' 'HOST'
    $launched += Start-Instance 'B' 'initial' 'FRIEND'
    "Started $Run; logs: $output"
    Get-FileHash $TestDll | Select-Object Path,Hash | ConvertTo-Json | Set-Content (Join-Path $output 'dll-sha256.json')
    if ($Spike) {
        Wait-Marker 'host.done'
        "PASS: $output" | Set-Content (Join-Path $output 'result.txt')
        "PASS: $output"
        return
    }
    Wait-Marker 'initial.done'
    if (!$launched[-1].HasExited) { Stop-Process -InputObject $launched[-1]; $launched[-1].WaitForExit(5000) | Out-Null }
    $phases = @(,@('new','FRIEND1'))
    if (!$Baseline -and !$Layer10 -and !$SessionCleanupOnly -and !$ChipSync) { $phases += ,@('off','FRIEND2'); $phases += ,@('saved','FRIEND') }
    foreach ($item in $phases) {
        $phase = $item[0]; $playerName = $item[1]
        Wait-Marker "join-$phase"
        $launched += Start-Instance 'B' $phase $playerName
        Wait-Marker "$phase.done"
        if (!$launched[-1].HasExited) { Stop-Process -InputObject $launched[-1]; $launched[-1].WaitForExit(5000) | Out-Null }
    }
    Wait-Marker 'host.done'
    if (Test-Path (Join-Path $output 'save\failed')) { throw "Fixture failed: $(Get-Content (Join-Path $output 'save\failed')); $output" }
    "PASS: $output" | Set-Content (Join-Path $output 'result.txt')
    "PASS: $output"
} finally {
    foreach ($process in $launched) { if (!$process.HasExited) { Stop-Process -InputObject $process; $process.WaitForExit(5000) | Out-Null } }
    $env:CT_ENDING_TEST_SAVE = $previousSave
}
