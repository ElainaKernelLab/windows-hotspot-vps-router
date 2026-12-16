# 生成 V2 应用图标：
# 默认程序化绘制（圆角方形蓝紫渐变底 + 白色 Wi-Fi 弧形）；
# 传入 -Source <png> 时改为用指定图片生成（等比缩放到 256/48/32/16）。
# 输出：icon-source.png（256，供仓库/README 使用）与 app.ico（256/48/32/16）。
param(
    [string]$Output = (Join-Path $PSScriptRoot 'app.ico'),
    [string]$PngOutput = (Join-Path $PSScriptRoot 'icon-source.png'),
    [string]$Source = ''
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

function New-RoundedRectPath([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $path.AddArc($x, $y, $d, $d, 180, 90)
    $path.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $path.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $path.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

function New-IconBitmap([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)

    $s = [float]$size

    # 圆角方形渐变底
    $rectPath = New-RoundedRectPath (0.04 * $s) (0.04 * $s) (0.92 * $s) (0.92 * $s) (0.16 * $s)
    $pt1 = New-Object System.Drawing.PointF(0, 0)
    $pt2 = New-Object System.Drawing.PointF($s, $s)
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        $pt1, $pt2,
        [System.Drawing.Color]::FromArgb(255, 46, 76, 178),
        [System.Drawing.Color]::FromArgb(255, 22, 150, 224))
    $g.FillPath($brush, $rectPath)
    $brush.Dispose()
    $rectPath.Dispose()

    # Wi-Fi 弧形（向上开口，圆心在下方偏右一点居中）
    $pen = New-Object System.Drawing.Pen([System.Drawing.Color]::White, (0.075 * $s))
    $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $cx = 0.5 * $s
    $cy = 0.78 * $s

    $radius = 0.30 * $s
    $arcRect = New-Object System.Drawing.RectangleF(($cx - $radius), ($cy - $radius), (2 * $radius), (2 * $radius))
    $g.DrawArc($pen, $arcRect, 225, 90)

    $radius = 0.195 * $s
    $arcRect = New-Object System.Drawing.RectangleF(($cx - $radius), ($cy - $radius), (2 * $radius), (2 * $radius))
    $g.DrawArc($pen, $arcRect, 225, 90)

    $radius = 0.09 * $s
    $arcRect = New-Object System.Drawing.RectangleF(($cx - $radius), ($cy - $radius), (2 * $radius), (2 * $radius))
    $g.DrawArc($pen, $arcRect, 225, 90)

    # 底部圆点
    $dotR = 0.055 * $s
    $g.FillEllipse([System.Drawing.Brushes]::White, ($cx - $dotR), ($cy - $dotR), (2 * $dotR), (2 * $dotR))
    $pen.Dispose()

    $g.Dispose()
    return $bmp
}

function New-ScaledBitmap([System.Drawing.Bitmap]$source, [int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
    $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)
    $g.DrawImage($source, 0, 0, $size, $size)
    $g.Dispose()
    return $bmp
}

# ---------- 256 源图（PNG 压缩条目 + 仓库素材） ----------
if ($Source) {
    if (-not (Test-Path -LiteralPath $Source)) {
        throw "Source image not found: $Source"
    }
    $loaded = New-Object System.Drawing.Bitmap($Source)
    $src = New-ScaledBitmap $loaded 256
    $loaded.Dispose()
}
else {
    $src = New-IconBitmap 256
}
$src.Save($PngOutput, [System.Drawing.Imaging.ImageFormat]::Png)

function Get-BmpEntryBytes($bmp) {
    $w = $bmp.Width
    $h = $bmp.Height
    $rect = New-Object System.Drawing.Rectangle(0, 0, $w, $h)
    $data = $bmp.LockBits($rect, [System.Drawing.Imaging.ImageLockMode]::ReadOnly, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $stride = $data.Stride
    $pixels = New-Object byte[] ($stride * $h)
    [System.Runtime.InteropServices.Marshal]::Copy($data.Scan0, $pixels, 0, $pixels.Length)
    $bmp.UnlockBits($data)

    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter($ms)
    $bw.Write([int]40)
    $bw.Write([int]$w)
    $bw.Write([int]($h * 2))
    $bw.Write([int16]1)
    $bw.Write([int16]32)
    $bw.Write([int]0)
    $bw.Write([int]($w * $h * 4))
    $bw.Write([int]0)
    $bw.Write([int]0)
    $bw.Write([int]0)
    $bw.Write([int]0)
    for ($y = $h - 1; $y -ge 0; $y--) {
        $row = New-Object byte[] ($w * 4)
        [Array]::Copy($pixels, $y * $stride, $row, 0, $row.Length)
        $bw.Write($row)
    }
    $maskRowSize = [int]([Math]::Ceiling($w / 32.0) * 4)
    $mask = New-Object byte[] ($maskRowSize * $h)
    $bw.Write($mask)
    $bw.Flush()
    $result = $ms.ToArray()
    $bw.Dispose()
    $ms.Dispose()
    return ,$result
}

function Get-PngEntryBytes($bmp) {
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $result = $ms.ToArray()
    $ms.Dispose()
    return ,$result
}

$sizes = @(256, 48, 32, 16)
$images = @()
foreach ($s in $sizes) {
    $images += New-ScaledBitmap $src $s
}

$entries = New-Object System.Collections.ArrayList
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]
    if ($s -ge 256) {
        $data = Get-PngEntryBytes $images[$i]
    }
    else {
        $data = Get-BmpEntryBytes $images[$i]
    }
    [void]$entries.Add([PSCustomObject]@{
        Width = [byte]($s % 256)
        Height = [byte]($s % 256)
        Planes = [int16]1
        BitCount = [int16]32
        Bytes = $data
        Offset = $offset
    })
    $offset += $data.Length
}

$out = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter($out)
$bw.Write([int16]0)
$bw.Write([int16]1)
$bw.Write([int16]$entries.Count)
foreach ($e in $entries) {
    $bw.Write([byte]$e.Width)
    $bw.Write([byte]$e.Height)
    $bw.Write([byte]0)
    $bw.Write([byte]0)
    $bw.Write([int16]$e.Planes)
    $bw.Write([int16]$e.BitCount)
    $bw.Write([int]$e.Bytes.Length)
    $bw.Write([int]$e.Offset)
}
foreach ($e in $entries) {
    $bw.Write([byte[]]$e.Bytes)
}
$bw.Flush()
[System.IO.File]::WriteAllBytes($Output, $out.ToArray())
$bw.Dispose()
$out.Dispose()
foreach ($img in $images) { $img.Dispose() }
$src.Dispose()
Write-Output ("Icon written: " + $Output)
Write-Output ("PNG written: " + $PngOutput)
