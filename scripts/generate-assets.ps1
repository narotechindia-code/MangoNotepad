param(
    [string]$SourcePng = "X:\NaroDeskSpace\MangoNotepad\Logo\Logo.png",
    [string]$OutputDir = "X:\NaroDeskSpace\MangoNotepad\src\MangoNotepad.App\Assets"
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing

if (-not (Test-Path $SourcePng)) {
    throw "Source logo not found: $SourcePng"
}

New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null

$src = [System.Drawing.Image]::FromFile($SourcePng)

function Save-ResizedPng {
    param(
        [int]$Width,
        [int]$Height,
        [string]$FileName,
        [double]$PaddingRatio = 0.08
    )
    $bmp = New-Object System.Drawing.Bitmap($Width, $Height, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    $padX = [int]([Math]::Round($Width * $PaddingRatio))
    $padY = [int]([Math]::Round($Height * $PaddingRatio))
    $availW = $Width - (2 * $padX)
    $availH = $Height - (2 * $padY)

    $scale = [Math]::Min($availW / $src.Width, $availH / $src.Height)
    $drawW = [int]([Math]::Round($src.Width * $scale))
    $drawH = [int]([Math]::Round($src.Height * $scale))
    $posX = [int]([Math]::Round(($Width - $drawW) / 2))
    $posY = [int]([Math]::Round(($Height - $drawH) / 2))

    $g.DrawImage($src, $posX, $posY, $drawW, $drawH)
    $outPath = Join-Path $OutputDir $FileName
    $bmp.Save($outPath, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose()
    $bmp.Dispose()
    Write-Host "Generated $FileName ($Width x $Height)"
}

# Standard WinUI 3 / MSIX visual assets
Save-ResizedPng 50 50 "StoreLogo.png" 0.06
Save-ResizedPng 100 100 "StoreLogo.scale-200.png" 0.06
Save-ResizedPng 44 44 "Square44x44Logo.png" 0.04
Save-ResizedPng 88 88 "Square44x44Logo.scale-200.png" 0.04
Save-ResizedPng 16 16 "Square44x44Logo.targetsize-16.png" 0.02
Save-ResizedPng 16 16 "Square44x44Logo.targetsize-16_altform-unplated.png" 0.02
Save-ResizedPng 24 24 "Square44x44Logo.targetsize-24.png" 0.02
Save-ResizedPng 24 24 "Square44x44Logo.targetsize-24_altform-unplated.png" 0.02
Save-ResizedPng 32 32 "Square44x44Logo.targetsize-32.png" 0.02
Save-ResizedPng 32 32 "Square44x44Logo.targetsize-32_altform-unplated.png" 0.02
Save-ResizedPng 48 48 "Square44x44Logo.targetsize-48.png" 0.02
Save-ResizedPng 48 48 "Square44x44Logo.targetsize-48_altform-unplated.png" 0.02
Save-ResizedPng 256 256 "Square44x44Logo.targetsize-256.png" 0.02
Save-ResizedPng 256 256 "Square44x44Logo.targetsize-256_altform-unplated.png" 0.02

Save-ResizedPng 150 150 "Square150x150Logo.png" 0.14
Save-ResizedPng 300 300 "Square150x150Logo.scale-200.png" 0.14
Save-ResizedPng 310 150 "Wide310x150Logo.png" 0.14
Save-ResizedPng 620 300 "Wide310x150Logo.scale-200.png" 0.14
Save-ResizedPng 620 300 "SplashScreen.png" 0.18
Save-ResizedPng 1240 600 "SplashScreen.scale-200.png" 0.18
Save-ResizedPng 256 256 "AppIcon.png" 0.04

# Generate proper multi-resolution .ico (PNG-encoded entries for 16, 24, 32, 48, 64, 128, 256)
$icoSizes = @(16, 24, 32, 48, 64, 128, 256)
$icoFrames = @()

foreach ($sz in $icoSizes) {
    $bmp = New-Object System.Drawing.Bitmap($sz, $sz, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    $pad = [int]([Math]::Round($sz * 0.03))
    $avail = $sz - (2 * $pad)
    $scale = [Math]::Min($avail / $src.Width, $avail / $src.Height)
    $drawW = [int]([Math]::Round($src.Width * $scale))
    $drawH = [int]([Math]::Round($src.Height * $scale))
    $posX = [int]([Math]::Round(($sz - $drawW) / 2))
    $posY = [int]([Math]::Round(($sz - $drawH) / 2))
    $g.DrawImage($src, $posX, $posY, $drawW, $drawH)

    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $icoFrames += [PSCustomObject]@{ Size = $sz; Bytes = $ms.ToArray() }
    $ms.Dispose()
    $g.Dispose()
    $bmp.Dispose()
}

$icoPath = Join-Path $OutputDir "MangoNotepad.ico"
$fs = [System.IO.File]::Create($icoPath)
$bw = New-Object System.IO.BinaryWriter($fs)

# ICONDIR header
$bw.Write([uint16]0) # reserved
$bw.Write([uint16]1) # type: icon
$bw.Write([uint16]$icoFrames.Count)

$offset = 6 + (16 * $icoFrames.Count)
foreach ($frame in $icoFrames) {
    $w = if ($frame.Size -ge 256) { [byte]0 } else { [byte]$frame.Size }
    $h = if ($frame.Size -ge 256) { [byte]0 } else { [byte]$frame.Size }
    $bw.Write($w)
    $bw.Write($h)
    $bw.Write([byte]0) # colors
    $bw.Write([byte]0) # reserved
    $bw.Write([uint16]1) # planes
    $bw.Write([uint16]32) # bpp
    $bw.Write([uint32]$frame.Bytes.Length)
    $bw.Write([uint32]$offset)
    $offset += $frame.Bytes.Length
}

foreach ($frame in $icoFrames) {
    $bw.Write($frame.Bytes)
}

$bw.Flush()
$bw.Dispose()
$fs.Dispose()
$src.Dispose()

Write-Host "Generated MangoNotepad.ico successfully."
