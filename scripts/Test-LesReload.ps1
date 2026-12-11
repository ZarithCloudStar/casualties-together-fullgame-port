$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
Add-Type -Path "$PSHOME\Microsoft.CodeAnalysis.dll"
Add-Type -Path "$PSHOME\Microsoft.CodeAnalysis.CSharp.dll"

$refs = [Collections.Generic.List[Microsoft.CodeAnalysis.MetadataReference]]::new()
foreach ($path in [AppContext]::GetData('TRUSTED_PLATFORM_ASSEMBLIES').Split([IO.Path]::PathSeparator)) {
    $refs.Add([Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile($path))
}
$assets = Get-Content "$repo\build\artifacts\CasualtiesTogether\obj\project.assets.json" -Raw | ConvertFrom-Json -AsHashtable
$cache = @($assets.packageFolders.Keys)[0]
# LiteEntitySystem requests the 1.3.8 assembly. The Unity distribution carries a
# different assembly version, which .NET's stricter loader will not bind here.
$paths = @(
    "$cache\k4os.compression.lz4\1.3.8\lib\net6.0\K4os.Compression.LZ4.dll"
    "$repo\libs\dlls\RefMagic.dll"
    "$repo\libs\dlls\LiteNetLib.dll"
    "$repo\libs\dlls\LiteEntitySystem.dll"
)
$harmonyDir = 'F:\cu-port\CU_102_C\BepInEx\core'
$paths += Join-Path $harmonyDir '0Harmony.dll'
foreach ($path in $paths) {
    [Runtime.Loader.AssemblyLoadContext]::Default.LoadFromAssemblyPath($path) | Out-Null
    $refs.Add([Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile($path))
}
$sources = @("$repo\ScavPrototypeMP\Net\LesStateValidation.cs", "$PSScriptRoot\LesReloadTests\Program.cs")
$parseOptions = [Microsoft.CodeAnalysis.CSharp.CSharpParseOptions]::Default.WithPreprocessorSymbols([string[]]@('FULLGAME'))
$trees = [Microsoft.CodeAnalysis.SyntaxTree[]]@(
    $sources | ForEach-Object {
        [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText([IO.File]::ReadAllText($_), $parseOptions, $_)
    }
)
$options = [Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions]::new([Microsoft.CodeAnalysis.OutputKind]::ConsoleApplication)
$compilation = [Microsoft.CodeAnalysis.CSharp.CSharpCompilation]::Create('LesReloadTests', $trees, $refs, $options)
$output = [IO.MemoryStream]::new()
try {
    $result = $compilation.Emit($output)
    if (!$result.Success) { throw ($result.Diagnostics -join [Environment]::NewLine) }
    [Reflection.Assembly]::Load($output.ToArray()).EntryPoint.Invoke($null, $null)
} finally {
    $output.Dispose()
}
