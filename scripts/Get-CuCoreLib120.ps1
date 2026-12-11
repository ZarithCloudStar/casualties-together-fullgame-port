param([string]$Archive)

$ErrorActionPreference = 'Stop'
$url = 'https://thunderstore.io/package/download/Jimmyking/CUCoreLib/1.2.0/'
$zipHash = 'B1699CE376DD87F391C3AF47B7629EE18DCC641EE849FB5134BFA12973F139D7'
$dllHash = 'E070E530F520597B9944175866C724A7D4C588DD76A112AB0D43926B0D9F3F3F'
$temporaryArchive = !$Archive
if ($temporaryArchive) { $Archive = [IO.Path]::GetTempFileName() }

try {
    if ($temporaryArchive) { Invoke-WebRequest -Uri $url -OutFile $Archive }
    if ((Get-FileHash -LiteralPath $Archive).Hash -ne $zipHash) { throw 'Thunderstore archive SHA256 mismatch.' }
    $zip = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $Archive).Path)
    try {
        $entry = $zip.GetEntry('CUCoreLib.dll')
        if ($null -eq $entry) { throw 'Thunderstore archive is missing CUCoreLib.dll.' }
        $stream = $entry.Open()
        try {
            $buffer = [IO.MemoryStream]::new()
            try {
                $stream.CopyTo($buffer)
                $buffer.Position = 0
                if ((Get-FileHash -InputStream $buffer).Hash -ne $dllHash) { throw 'CUCoreLib DLL SHA256 mismatch.' }
                $destination = Join-Path (Split-Path -Parent $PSScriptRoot) 'libs/dlls/CUCoreLib/CUCoreLib.dll'
                New-Item -Path (Split-Path -Parent $destination) -ItemType Directory -Force | Out-Null
                [IO.File]::WriteAllBytes($destination, $buffer.ToArray())
            } finally { $buffer.Dispose() }
        } finally { $stream.Dispose() }
    } finally { $zip.Dispose() }
    Get-FileHash -LiteralPath $destination
} finally {
    if ($temporaryArchive) { Remove-Item -LiteralPath $Archive }
}
