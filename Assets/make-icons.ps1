# Draws every icon file from Themes\Logo.xaml. Run it after changing the logo:
#   powershell -File Assets\make-icons.ps1
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase
$root = Split-Path $PSScriptRoot
$logo = [Windows.Markup.XamlReader]::Parse([IO.File]::ReadAllText("$root\Themes\Logo.xaml"))

function Get-Png([Windows.Media.DrawingVisual]$visual, [int]$width, [int]$height) {
    $bitmap = New-Object Windows.Media.Imaging.RenderTargetBitmap $width, $height, 96, 96, ([Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $encoder = New-Object Windows.Media.Imaging.PngBitmapEncoder
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $stream = New-Object IO.MemoryStream
    $encoder.Save($stream)
    return , $stream.ToArray()
}

function Get-IconPng([int]$size) {
    $key = if ($size -le 32) { 'LogoSmall' } else { 'Logo' }
    $visual = New-Object Windows.Media.DrawingVisual
    $context = $visual.RenderOpen()
    $context.DrawImage($logo[$key], (New-Object Windows.Rect 0, 0, $size, $size))
    $context.Close()
    return , (Get-Png $visual $size $size)
}

# Older Windows code only reads small icons in this plain format, not as PNG.
function Get-PlainIcon([int]$size) {
    $stream = New-Object IO.MemoryStream (, (Get-IconPng $size))
    $frame = [Windows.Media.Imaging.BitmapFrame]::Create($stream, 'None', 'OnLoad')
    $source = New-Object Windows.Media.Imaging.FormatConvertedBitmap $frame, ([Windows.Media.PixelFormats]::Bgra32), $null, 0
    $pixels = New-Object byte[] ($size * $size * 4)
    $source.CopyPixels($pixels, $size * 4, 0)
    $mask = New-Object byte[] ([math]::Ceiling($size / 32) * 4 * $size) # All zero: the pixels have their own transparency.

    $result = New-Object IO.MemoryStream
    $writer = New-Object IO.BinaryWriter $result
    $writer.Write([int]40); $writer.Write([int]$size); $writer.Write([int]($size * 2))
    $writer.Write([uint16]1); $writer.Write([uint16]32); $writer.Write([int]0)
    $writer.Write([int]($pixels.Length + $mask.Length))
    foreach ($unused in 1..4) { $writer.Write([int]0) }
    for ($row = $size - 1; $row -ge 0; $row--) { $writer.Write($pixels, $row * $size * 4, $size * 4) }
    $writer.Write([byte[]]$mask)
    return , $result.ToArray()
}

# Zonix.ico: one file with every size Windows asks for.
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$images = foreach ($size in $sizes) { if ($size -lt 256) { , (Get-PlainIcon $size) } else { , (Get-IconPng $size) } }
$file = New-Object IO.MemoryStream
$writer = New-Object IO.BinaryWriter $file
$writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $side = [byte]($sizes[$i] % 256) # 0 means 256.
    $writer.Write($side); $writer.Write($side); $writer.Write([uint16]0)
    $writer.Write([uint16]1); $writer.Write([uint16]32)
    $writer.Write([uint32]$images[$i].Length); $writer.Write([uint32]$offset)
    $offset += $images[$i].Length
}
foreach ($image in $images) { $writer.Write([byte[]]$image) }
[IO.File]::WriteAllBytes("$PSScriptRoot\Zonix.ico", $file.ToArray())

# The Chrome extension.
foreach ($size in 16, 32, 48, 128) { [IO.File]::WriteAllBytes("$root\chrome-extension\icons\$size.png", (Get-IconPng $size)) }

# The logo with its name, for the README. It has its own background, so it works on light and dark pages.
$visual = New-Object Windows.Media.DrawingVisual
$context = $visual.RenderOpen()
$background = New-Object Windows.Media.SolidColorBrush ([Windows.Media.ColorConverter]::ConvertFromString('#1B2130'))
$context.DrawRoundedRectangle($background, $null, (New-Object Windows.Rect 0, 0, 880, 280), 28, 28)
$context.DrawImage($logo['Logo'], (New-Object Windows.Rect 60, 50, 180, 180))
function Write-Words([string]$text, [string]$font, [double]$size, [string]$color, [double]$x, [double]$y) {
    $brush = New-Object Windows.Media.SolidColorBrush ([Windows.Media.ColorConverter]::ConvertFromString($color))
    $words = New-Object Windows.Media.FormattedText $text, ([Globalization.CultureInfo]::InvariantCulture), 'LeftToRight', (New-Object Windows.Media.Typeface $font), $size, $brush, 1.0
    $context.DrawText($words, (New-Object Windows.Point $x, $y))
}
Write-Words 'Zonix' 'Bahnschrift' 120 '#F1F4FB' 284 42
Write-Words 'Every sound in its zone' 'Segoe UI' 38 '#C0CADF' 290 178
$context.Close()
[IO.File]::WriteAllBytes("$PSScriptRoot\logo-wide.png", (Get-Png $visual 880 280))
'Icons made.'
