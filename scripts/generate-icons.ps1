param(
    [string]$OutDir = (Join-Path (Split-Path -Parent $PSScriptRoot) 'src\NetEngine.App\Assets')
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

function New-RoundedRectPath([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $path.AddArc($x, $y, $d, $d, 180, 90)
    $path.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $path.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $path.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

function New-IconBitmap([int]$size, [string]$state) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    $s = [single]($size / 256.0)
    $pad = [single](6 * $s)
    $w = [single]($size - 2 * $pad)

    $bgRect = New-RoundedRectPath $pad $pad $w $w ([single](58 * $s))
    $bgBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.PointF(0, 0)),
        (New-Object System.Drawing.PointF($size, $size)),
        [System.Drawing.Color]::FromArgb(255, 20, 32, 58),
        [System.Drawing.Color]::FromArgb(255, 7, 11, 22))
    $g.FillPath($bgBrush, $bgRect)

    $borderPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(110, 71, 95, 150), [single]([Math]::Max(1.0, 4 * $s)))
    $g.DrawPath($borderPen, $bgRect)

    # Soft glow in the upper-left corner.
    $glowPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $glowPath.AddEllipse([single](4 * $s), [single](4 * $s), [single](170 * $s), [single](170 * $s))
    $glowBrush = New-Object System.Drawing.Drawing2D.PathGradientBrush($glowPath)
    $glowBrush.CenterColor = [System.Drawing.Color]::FromArgb(58, 34, 211, 238)
    $glowBrush.SurroundColors = @([System.Drawing.Color]::FromArgb(0, 34, 211, 238))
    $g.FillPath($glowBrush, $glowPath)

    # Split motif: one trunk, two branches.
    $trunkPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 226, 238, 255), [single]([Math]::Max(2.0, 17 * $s)))
    $trunkPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $trunkPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $trunkPen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round

    $topPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 34, 211, 238), [single]([Math]::Max(2.0, 18 * $s)))
    $bottomPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 129, 140, 248), [single]([Math]::Max(2.0, 18 * $s)))
    foreach ($p in @($topPen, $bottomPen)) {
        $p.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
        $p.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
        $p.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    }

    # Trunk from node to split point.
    $g.DrawLine($trunkPen, [single](66 * $s), [single](128 * $s), [single](112 * $s), [single](128 * $s))

    # Branch curves.
    $topPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $topPath.AddBezier([single](108 * $s), [single](128 * $s), [single](145 * $s), [single](128 * $s), [single](150 * $s), [single](78 * $s), [single](198 * $s), [single](78 * $s))
    $g.DrawPath($topPen, $topPath)
    $botPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $botPath.AddBezier([single](108 * $s), [single](128 * $s), [single](145 * $s), [single](128 * $s), [single](150 * $s), [single](178 * $s), [single](198 * $s), [single](178 * $s))
    $g.DrawPath($bottomPen, $botPath)

    # Arrow heads (chevrons).
    $arrowTop = New-Object System.Drawing.Drawing2D.GraphicsPath
    $arrowTop.AddLines(@(
        (New-Object System.Drawing.PointF([single](184 * $s), [single](62 * $s))),
        (New-Object System.Drawing.PointF([single](202 * $s), [single](78 * $s))),
        (New-Object System.Drawing.PointF([single](184 * $s), [single](94 * $s)))))
    $g.DrawPath($topPen, $arrowTop)
    $arrowBot = New-Object System.Drawing.Drawing2D.GraphicsPath
    $arrowBot.AddLines(@(
        (New-Object System.Drawing.PointF([single](184 * $s), [single](162 * $s))),
        (New-Object System.Drawing.PointF([single](202 * $s), [single](178 * $s))),
        (New-Object System.Drawing.PointF([single](184 * $s), [single](194 * $s)))))
    $g.DrawPath($bottomPen, $arrowBot)

    # Origin node.
    $nodeBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 241, 247, 255))
    $g.FillEllipse($nodeBrush, [single](48 * $s), [single](110 * $s), [single](36 * $s), [single](36 * $s))
    $nodeInner = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 14, 24, 44))
    $g.FillEllipse($nodeInner, [single](58 * $s), [single](120 * $s), [single](16 * $s), [single](16 * $s))

    if ($state -eq 'on' -or $state -eq 'off') {
        $dotColor = if ($state -eq 'on') { [System.Drawing.Color]::FromArgb(255, 52, 211, 153) } else { [System.Drawing.Color]::FromArgb(255, 148, 163, 184) }
        $dotRect = New-Object System.Drawing.RectangleF([single](178 * $s), [single](178 * $s), [single](60 * $s), [single](60 * $s))
        $ringBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 10, 16, 30))
        $g.FillEllipse($ringBrush, [single](169 * $s), [single](169 * $s), [single](78 * $s), [single](78 * $s))
        $dotBrush = New-Object System.Drawing.SolidBrush($dotColor)
        $g.FillEllipse($dotBrush, $dotRect)
    }

    $g.Dispose()
    return $bmp
}

function Save-Ico([string]$path, [int[]]$sizes, [string]$state) {
    $images = @()
    foreach ($size in $sizes) {
        $bmp = New-IconBitmap $size $state
        $ms = New-Object System.IO.MemoryStream
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        $images += ,@($size, $ms.ToArray())
        $bmp.Dispose()
        $ms.Dispose()
    }

    $fs = [System.IO.File]::Create($path)
    $bw = New-Object System.IO.BinaryWriter($fs)
    $bw.Write([uint16]0)
    $bw.Write([uint16]1)
    $bw.Write([uint16]$images.Count)
    $offset = 6 + 16 * $images.Count
    foreach ($img in $images) {
        $size = $img[0]
        $data = $img[1]
        $dim = if ($size -ge 256) { 0 } else { $size }
        $bw.Write([byte]$dim)
        $bw.Write([byte]$dim)
        $bw.Write([byte]0)
        $bw.Write([byte]0)
        $bw.Write([uint16]1)
        $bw.Write([uint16]32)
        $bw.Write([uint32]$data.Length)
        $bw.Write([uint32]$offset)
        $offset += $data.Length
    }
    foreach ($img in $images) {
        $bw.Write([byte[]]$img[1])
    }
    $bw.Dispose()
    $fs.Dispose()
}

$sizes = @(16, 20, 24, 32, 40, 48, 64, 128, 256)
Save-Ico (Join-Path $OutDir 'app.ico') $sizes 'plain'
Save-Ico (Join-Path $OutDir 'tray-on.ico') $sizes 'on'
Save-Ico (Join-Path $OutDir 'tray-off.ico') $sizes 'off'

# Also keep 256px PNGs for the README and the window/tray bitmaps.
$docs = Join-Path (Split-Path -Parent $PSScriptRoot) 'docs'
New-Item -ItemType Directory -Force -Path $docs | Out-Null
foreach ($pair in @(@('app.png', 'plain'), @('tray-on.png', 'on'), @('tray-off.png', 'off'))) {
    $bmp = New-IconBitmap 256 $pair[1]
    $bmp.Save((Join-Path $docs $pair[0]), [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
}

Write-Host "Icons written to $OutDir"
