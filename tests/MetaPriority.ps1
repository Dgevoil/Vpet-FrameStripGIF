param(
    [string]$Program = (Join-Path $PSScriptRoot '..\FrameStrip.exe'),
    [string]$OutputRoot = [IO.Path]::GetTempPath()
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Program).Path)
$convert = $assembly.GetType('FrameStrip.Converter', $true).GetMethod('ConvertFile')
$folder = Join-Path $OutputRoot ('FrameStripGif-' + [Guid]::NewGuid().ToString('N'))
$null = New-Item -Path $folder -ItemType Directory
Write-Output "Test files in $folder"

function New-TestSheet([string]$Name, [int]$Width, [int]$Height) {
    $file = Join-Path $folder ($Name + '.png')
    $colors = @([Drawing.Color]::Red, [Drawing.Color]::Lime, [Drawing.Color]::Blue)
    $bitmap = [Drawing.Bitmap]::new($Width, $Height)
    try {
        for ($y = 0; $y -lt $Height; $y++) {
            for ($x = 0; $x -lt $Width; $x++) {
                $index = if ($Width -ge $Height) { [Math]::Floor(3*$x/$Width) } else { [Math]::Floor(3*$y/$Height) }
                $bitmap.SetPixel($x, $y, $colors[$index])
            }
        }
        $bitmap.Save($file, [Drawing.Imaging.ImageFormat]::Png)
    } finally { $bitmap.Dispose() }
    return $file
}

function Test-Export([string]$Image, [string]$Case, [string]$Meta, [int]$Size, [int]$Count) {
    $file = [IO.Path]::Combine($folder, $Case + '.gif')
    $arguments = [object[]]@($Image.ToString(), $file, 3, $false, $null, [Threading.CancellationToken]::None, $null)
    try {
        $result = $convert.Invoke($null, $arguments)
    } catch {
        if ($Count -ne 0 -or $_.Exception.GetBaseException().GetType().FullName -ne 'FrameStrip.InputError' -or
            (Test-Path -LiteralPath $file)) { throw }
        Write-Output "OK $Case rejected without creating a GIF"
        return
    }
    if ($Count -eq 0 -or [string]$result.MetaFile -ne $Meta) { throw "$Case selected the wrong layout" }
    $gif = [Drawing.Bitmap]::new($file)
    try {
        $time = [Drawing.Imaging.FrameDimension]::Time
        if ($gif.Width -ne $Size -or $gif.Height -ne $Size -or $gif.GetFrameCount($time) -ne $Count) {
            throw "$Case incorrect canvas or frame count"
        }
        if ($Case -eq 'horizontal') {
            $colors = @([Drawing.Color]::Blue, [Drawing.Color]::Red, [Drawing.Color]::Lime)
            $left = @(4, 0, 2)
            $top = @(2, 0, 1)
            for ($i = 0; $i -lt 3; $i++) {
                $null = $gif.SelectActiveFrame($time, $i)
                for ($y = 0; $y -lt $Size; $y++) {
                    for ($x = 0; $x -lt $Size; $x++) {
                        $p = $gif.GetPixel($x, $y)
                        if ($x -ge $left[$i] -and $x -lt $left[$i]+4 -and $y -ge $top[$i] -and $y -lt $top[$i]+6) {
                            if ($p.ToArgb() -ne $colors[$i].ToArgb()) { throw "Wrong frame $i at $x,$y" }
                        } elseif ($p.A -ne 0) { throw "Unexpected pixel in frame $i at $x,$y" }
                    }
                }
            }
        }
    } finally { $gif.Dispose() }
    Write-Output "OK $Case $Count frames at $Size x $Size"
}

$horizontal = New-TestSheet 'horizontal_0' 12 6
$shared = Join-Path $folder 'horizontal.meta'
$direct = [IO.Path]::ChangeExtension($horizontal, '.meta')
$layout = @('8,8,0,0,8,8,1', '0,8,0,4,6,4,2', '0,0,0,4,6,0,0', '0,4,0,4,6,2,1')
Test-Export $horizontal 'missing' '' 6 2
[IO.File]::WriteAllLines($shared, $layout)
Test-Export $horizontal 'horizontal' $shared 8 3
[IO.File]::WriteAllText($shared, 'invalid')
Test-Export $horizontal 'invalid' '' 6 2
[IO.File]::WriteAllLines($direct, $layout)
Test-Export $horizontal 'second-candidate' $direct 8 3
$layout[3] = '0,4,0,3,6,2,1'
[IO.File]::WriteAllLines($direct, $layout)
Test-Export $horizontal 'incomplete-coverage' '' 6 2

$vertical = New-TestSheet 'vertical' 6 12
$meta = $vertical + '.meta'
[IO.File]::WriteAllLines($meta, @('8,8,0,0,8,8,1', '0,0,8,6,4,2,4', '0,0,0,6,4,0,0', '0,0,4,6,4,1,2'))
Test-Export $vertical 'vertical' $meta 8 3
$square = New-TestSheet 'square' 6 6
$meta = [IO.Path]::ChangeExtension($square, '.meta')
[IO.File]::WriteAllLines($meta, @('6,6,0,0,6,6,1', '0,3,0,3,6,3,0', '0,0,0,3,6,0,0'))
Test-Export $square 'square' $meta 6 2
Test-Export (New-TestSheet 'irregular' 11 6) 'irregular' '' 0 0
