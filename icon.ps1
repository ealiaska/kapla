# Рисует Kapla.ico: стеклянная капля. Запуск: powershell -STA -ExecutionPolicy Bypass -File icon.ps1
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase
# Поле 256×256. На мелких размерах отсвет и тонкая кромка превратились бы в грязь, поэтому там их нет.
$drop = 'M128,10 C142,48 214,104 214,164 A86,86 0 0 1 42,164 C42,104 114,48 128,10 Z'
function Get-Drawing([bool]$small) {
    $details = if ($small) { '' } else { @"
      <GeometryDrawing Geometry="$drop"><GeometryDrawing.Brush>
        <RadialGradientBrush Center="0.68,0.84" GradientOrigin="0.68,0.84" RadiusX="0.5" RadiusY="0.36"><GradientStop Color="#D9C9FBFF" Offset="0"/><GradientStop Color="#00C9FBFF" Offset="1"/></RadialGradientBrush>
      </GeometryDrawing.Brush></GeometryDrawing>
      <GeometryDrawing Geometry="M192,170 A64,64 0 0 1 142,226"><GeometryDrawing.Pen><Pen Brush="#B3FFFFFF" Thickness="7" StartLineCap="Round" EndLineCap="Round"/></GeometryDrawing.Pen></GeometryDrawing>
      <GeometryDrawing Geometry="$drop"><GeometryDrawing.Pen><Pen Thickness="5"><Pen.Brush>
        <LinearGradientBrush StartPoint="0,0" EndPoint="1,1"><GradientStop Color="#F2FFFFFF" Offset="0"/><GradientStop Color="#33FFFFFF" Offset="0.55"/><GradientStop Color="#B3FFFFFF" Offset="1"/></LinearGradientBrush>
      </Pen.Brush></Pen></GeometryDrawing.Pen></GeometryDrawing>
"@ }
    [Windows.Markup.XamlReader]::Parse(@"
<DrawingGroup xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
  <GeometryDrawing Geometry="$drop"><GeometryDrawing.Brush>
    <LinearGradientBrush StartPoint="0.3,0" EndPoint="0.7,1"><GradientStop Color="#FF8FE3FF" Offset="0"/><GradientStop Color="#FF2F9BFF" Offset="0.5"/><GradientStop Color="#FF2B4BE8" Offset="1"/></LinearGradientBrush>
  </GeometryDrawing.Brush></GeometryDrawing>
  $details
  <GeometryDrawing Geometry="M78,166 C78,138 94,114 112,94"><GeometryDrawing.Pen><Pen Brush="#F2FFFFFF" Thickness="$(if ($small) { 24 } else { 16 })" StartLineCap="Round" EndLineCap="Round"/></GeometryDrawing.Pen></GeometryDrawing>
</DrawingGroup>
"@)
}
$images = foreach ($size in 16, 20, 24, 32, 40, 48, 64, 128, 256) {
    $visual = New-Object Windows.Media.DrawingVisual
    $context = $visual.RenderOpen()
    $context.PushTransform((New-Object Windows.Media.ScaleTransform ($size / 256), ($size / 256)))
    $context.DrawDrawing((Get-Drawing ($size -lt 40)))
    $context.Close()
    $bitmap = New-Object Windows.Media.Imaging.RenderTargetBitmap $size, $size, 96, 96, ([Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $encoder = New-Object Windows.Media.Imaging.PngBitmapEncoder
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $png = New-Object IO.MemoryStream
    $encoder.Save($png)
    [pscustomobject]@{ Size = $size; Data = $png.ToArray() }
}
$writer = New-Object IO.BinaryWriter ([IO.File]::Create("$PSScriptRoot\Kapla.ico"))
$writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$images.Count)
$offset = 6 + 16 * $images.Count
foreach ($image in $images) {
    $side = [byte]($image.Size % 256) # 0 означает 256
    $writer.Write($side); $writer.Write($side); $writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]32)
    $writer.Write([uint32]$image.Data.Length); $writer.Write([uint32]$offset)
    $offset += $image.Data.Length
}
foreach ($image in $images) { $writer.Write([byte[]]$image.Data) }
$writer.Dispose()
"Kapla.ico: $($images.Count) размеров, $offset байт"
