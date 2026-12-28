#Requires -Version 7.2
param(
    [Parameter(Mandatory=$true)][string]$VPetDir,
    [string]$OutputRoot = (Join-Path $PSScriptRoot 'dist'),
    [string]$RuntimeRoot = (Join-Path $env:ProgramFiles 'dotnet\shared'),
    [uri]$SourceUrl
)
$ErrorActionPreference = 'Stop'
$VPetDir = (Resolve-Path -LiteralPath $VPetDir).Path
$OutputRoot = [System.IO.Path]::GetFullPath($OutputRoot)
$modPath = Join-Path $OutputRoot 'FrameStripGif'
$dllPath = Join-Path $modPath 'plugin\VPet.Plugin.FrameStripGif.dll'
if ($OutputRoot.StartsWith($VPetDir + '\', [StringComparison]::OrdinalIgnoreCase) -or $OutputRoot -eq $VPetDir) {
    throw 'Build outside the game directory to keep installed mods and workshop IDs intact.'
}
if (Test-Path -LiteralPath $modPath) {
    throw "Build folder already exists. Use a fresh -OutputRoot to avoid overwriting mod data: $modPath"
}
$info = [IO.File]::ReadAllLines((Join-Path $PSScriptRoot 'mod\info.lps'))
if ($SourceUrl) {
    if (!$SourceUrl.IsAbsoluteUri -or $SourceUrl.Scheme -ne 'https' -or $SourceUrl.UserInfo -or $SourceUrl.Query) {
        throw 'Use a permanent, public HTTPS source link without credentials or query parameters.'
    }
    # Escape URLs with the same LinePutScript version that reads the file in VPet.
    $lps = [Reflection.Assembly]::LoadFrom((Join-Path $VPetDir 'LinePutScript.dll'))
    $escape = $lps.GetType('LinePutScript.Sub').GetMethod('TextReplace')
    $url = $escape.Invoke($null,[object[]]@($SourceUrl.AbsoluteUri))
    $labels = @{'zh-Hans'='完整源码'; 'zh-Hant'='完整原始碼'; 'en'='Full source code'}
    for ($i=0; $i -lt $info.Length; $i++) {
        if ($info[$i] -match '^lang#([^:]+):\|' -and $info[$i].EndsWith(':|')) {
            $label = $labels[$Matches[1]]
            $info[$i] = $info[$i].Substring(0,$info[$i].Length-2) + '/n' + $label + '  ' + $url + ':|'
        }
    }
} else {
    Write-Verbose 'Local build. Supply -SourceUrl for the workshop description before publishing.'
}

# Compile with the Roslyn compiler included with PowerShell 7. No downloads.
function Get-DesktopRuntime([string]$Name) {
    $folder = Get-ChildItem -LiteralPath (Join-Path $RuntimeRoot $Name) -Directory |
        Where-Object { $_.Name -match '^8\.0\.\d+$' } |
        Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
    if (!$folder) { throw 'The .NET 8 Desktop Runtime is required.' }
    return $folder.FullName
}
$desktop = Get-DesktopRuntime 'Microsoft.WindowsDesktop.App'
$runtime = Get-DesktopRuntime 'Microsoft.NETCore.App'
$refs = [System.Collections.Generic.List[Microsoft.CodeAnalysis.MetadataReference]]::new()
foreach ($lib in @('System.Private.CoreLib','PresentationCore','PresentationFramework','WindowsBase',
    'System.Linq','System.Collections','System.Runtime','System.Threading','System.Threading.Thread',
    'System.Diagnostics.Process','System.Xaml','System.Xml.ReaderWriter','System.Private.Xml',
    'System.Threading.Tasks','System.Memory','System.IO','System.ObjectModel','System.ComponentModel',
    'System.ComponentModel.Primitives','System.Runtime.Extensions','System.Diagnostics.TraceSource',
    'System.Private.Uri','System.Runtime.InteropServices','System.Collections.NonGeneric',
    'System.Collections.Specialized','System.ComponentModel.TypeConverter')) {
    $path = Join-Path $desktop "$lib.dll"
    if (!(Test-Path -LiteralPath $path)) { $path = Join-Path $runtime "$lib.dll" }
    $refs.Add([Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile($path))
}
foreach ($lib in @('VPet-Simulator.Core','VPet-Simulator.Windows.Interface','VPet-Simulator.Unified',
    'LinePutScript','Panuon.WPF.UI','Panuon.WPF')) {
    $path = Join-Path $VPetDir "$lib.dll"
    $refs.Add([Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile($path))
}
$parse = [Microsoft.CodeAnalysis.CSharp.CSharpParseOptions]::Default.WithPreprocessorSymbols([string[]]@('VPET'))
$trees = [System.Collections.Generic.List[Microsoft.CodeAnalysis.SyntaxTree]]::new()
foreach ($file in @('Properties.cs','App.cs','Converter.cs','ColorTable.cs','GifWriter.cs','MetaLookup.cs','VPetAtlas.cs','FrameStripPlugin.cs')) {
    $code = [IO.File]::ReadAllText((Join-Path $PSScriptRoot $file))
    $trees.Add([Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText($code,$parse,$file))
}
$options = [Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions]::new([Microsoft.CodeAnalysis.OutputKind]::DynamicallyLinkedLibrary)
$options = $options.WithOptimizationLevel([Microsoft.CodeAnalysis.OptimizationLevel]::Release).WithDeterministic($true)
$compiler = [Microsoft.CodeAnalysis.CSharp.CSharpCompilation]::Create('VPet.Plugin.FrameStripGif',$trees,$refs,$options)
$resources = [System.Collections.Generic.List[Microsoft.CodeAnalysis.ResourceDescription]]::new()
foreach ($pair in @(@('FrameStrip.ico','FrameStrip.ico'),@('Main.xaml','FrameStrip.Main.xaml'),@('Artwork.png','FrameStrip.Artwork.png'))) {
    $sourceFile = Join-Path $PSScriptRoot $pair[0]
    $read = [Func[IO.Stream]]({ [IO.File]::OpenRead($sourceFile) }.GetNewClosure())
    $resources.Add([Microsoft.CodeAnalysis.ResourceDescription]::new($pair[1],$read,$true))
}
$stream = [IO.MemoryStream]::new()
$native = $compiler.CreateDefaultWin32Resources($true,$true,$null,$null)
try {
    $result = $compiler.Emit($stream,$null,$null,$native,$resources,$null,[Threading.CancellationToken]::None)
    $result.Diagnostics | Where-Object { $_.Severity -ne 'Hidden' } | ForEach-Object { $_.ToString() }
    if (!$result.Success) { throw 'VPet plugin compilation failed.' }
    New-Item -Path (Split-Path $dllPath) -ItemType Directory -Force | Out-Null
    [IO.File]::WriteAllBytes($dllPath,$stream.ToArray())
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'mod\icon.png') -Destination $modPath
    [IO.File]::WriteAllLines((Join-Path $modPath 'info.lps'),$info,[Text.UTF8Encoding]::new($false))
    Get-FileHash -Algorithm SHA256 -LiteralPath $dllPath
} finally {
    $native.Dispose()
    $stream.Dispose()
}
