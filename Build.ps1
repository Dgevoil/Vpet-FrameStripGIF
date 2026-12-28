param([string] $Output = (Join-Path $PSScriptRoot 'FrameStrip.exe'))
$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (-not (Test-Path -LiteralPath $framework)) {
    $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319'
}
$dest = [IO.Path]::GetFullPath($Output)
Push-Location -LiteralPath $PSScriptRoot
try {
    $options = @(
        '/nologo','/utf8output','/codepage:65001','/target:winexe','/platform:anycpu','/optimize+','/warn:4','/warnaserror+',
        '/win32manifest:app.manifest','/win32icon:FrameStrip.ico','/resource:Main.xaml,FrameStrip.Main.xaml',
        '/resource:FrameStrip.ico,FrameStrip.ico','/resource:Artwork.png,FrameStrip.Artwork.png','/reference:System.Xaml.dll',
        "/reference:$framework\WPF\WindowsBase.dll","/reference:$framework\WPF\PresentationCore.dll",
        "/reference:$framework\WPF\PresentationFramework.dll","/out:$dest",
        'App.cs','Converter.cs','ColorTable.cs','GifWriter.cs','MetaLookup.cs','VPetAtlas.cs','Properties.cs'
    )
    & "$framework\csc.exe" @options
    if ($LASTEXITCODE -ne 0) { throw 'Compilation failed.' }
    Get-Item -LiteralPath $dest | Select-Object FullName, Length
} finally {
    Pop-Location
}
