$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$srcDir = Join-Path $root 'src'
$distDir = Join-Path $root 'dist'
$assetsDir = Join-Path $root 'assets'

New-Item -ItemType Directory -Force -Path $distDir | Out-Null
New-Item -ItemType Directory -Force -Path $assetsDir | Out-Null

# 1. Generate crisp 32-bit RGBA AIOverseer "Watchtower Arc" Pure Platinum icon (.ico with embedded PNGs)
$icoPath = Join-Path $assetsDir 'AIOverseer.ico'
Add-Type -AssemblyName System.Drawing

function New-AppIconPngBytes([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    $u = $size / 64.0
    $pad = 2.0 * $u
    $w = $size - ($pad * 2.0)
    $r = 15.0 * $u
    $d = $r * 2.0

    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc($pad, $pad, $d, $d, 180, 90)
    $path.AddArc($pad + $w - $d, $pad, $d, $d, 270, 90)
    $path.AddArc($pad + $w - $d, $pad + $w - $d, $d, $d, 0, 90)
    $path.AddArc($pad, $pad + $w - $d, $d, $d, 90, 90)
    $path.CloseFigure()

    # Carbon Obsidian squircle (#141418 -> #09090B)
    $sqRect = New-Object System.Drawing.RectangleF($pad, $pad, $w, $w)
    $bgBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        $sqRect,
        [System.Drawing.Color]::FromArgb(255, 20, 20, 24),
        [System.Drawing.Color]::FromArgb(255, 9, 9, 11),
        45.0
    )
    $g.FillPath($bgBrush, $path)

    # Specular hairline rim
    $rimPad = 2.75 * $u
    $rimW = $size - ($rimPad * 2.0)
    $rimR = 14.25 * $u
    $rimD = $rimR * 2.0
    $rimPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $rimPath.AddArc($rimPad, $rimPad, $rimD, $rimD, 180, 90)
    $rimPath.AddArc($rimPad + $rimW - $rimD, $rimPad, $rimD, $rimD, 270, 90)
    $rimPath.AddArc($rimPad + $rimW - $rimD, $rimPad + $rimW - $rimD, $rimD, $rimD, 0, 90)
    $rimPath.AddArc($rimPad, $rimPad + $rimW - $rimD, $rimD, $rimD, 90, 90)
    $rimPath.CloseFigure()

    $rimPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(44, 255, 255, 255), [float]([Math]::Max(1.0, 1.5 * $u)))
    $g.DrawPath($rimPen, $rimPath)

    $cx = 32.0 * $u
    $cyOut = 34.5 * $u
    $cyIn = 35.0 * $u
    $rOut = 19.5 * $u
    $rIn = 12.5 * $u

    # Outer Watchtower horizon dome arc (Pure Platinum #FAFAFA)
    $outerPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 250, 250, 250), [float]([Math]::Max(1.4, 3.5 * $u)))
    $outerPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $outerPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $g.DrawArc($outerPen, [float]($cx - $rOut), [float]($cyOut - $rOut), [float]($rOut * 2.0), [float]($rOut * 2.0), 180.0, 180.0)

    # Inner secondary telemetry arc (Titanium #8E8E98)
    $innerPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(225, 142, 142, 152), [float]([Math]::Max(1.1, 2.3 * $u)))
    $innerPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $innerPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $g.DrawArc($innerPen, [float]($cx - $rIn), [float]($cyIn - $rIn), [float]($rIn * 2.0), [float]($rIn * 2.0), 180.0, 180.0)

    # Focal beacon core (Pure Platinum)
    $coreR = 4.6 * $u
    $coreBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 250, 250, 250))
    $g.FillEllipse($coreBrush, [float]($cx - $coreR), [float]($cyIn - $coreR), [float]($coreR * 2.0), [float]($coreR * 2.0))

    # Minimal horizon baseline
    $basePen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(165, 142, 142, 152), [float]([Math]::Max(1.1, 2.4 * $u)))
    $basePen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $basePen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $g.DrawLine($basePen, [float](16.0 * $u), [float](45.5 * $u), [float](48.0 * $u), [float](45.5 * $u))

    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bytes = $ms.ToArray()

    $ms.Dispose(); $basePen.Dispose(); $coreBrush.Dispose(); $innerPen.Dispose(); $outerPen.Dispose()
    $rimPen.Dispose(); $rimPath.Dispose(); $bgBrush.Dispose(); $path.Dispose(); $g.Dispose(); $bmp.Dispose()
    return ,$bytes
}

$sizes = @(16, 24, 32, 48, 64, 256)
$pngList = @()
foreach ($sz in $sizes) { $pngList += ,(New-AppIconPngBytes $sz) }

$fs = [System.IO.File]::Create($icoPath)
$bw = New-Object System.IO.BinaryWriter($fs)
$bw.Write([UInt16]0)             # reserved
$bw.Write([UInt16]1)             # type: icon
$bw.Write([UInt16]$sizes.Count)  # image count

$offset = 6 + (16 * $sizes.Count)
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $sz = $sizes[$i]
    $data = $pngList[$i]
    $dimByte = if ($sz -ge 256) { [Byte]0 } else { [Byte]$sz }
    $bw.Write($dimByte)
    $bw.Write($dimByte)
    $bw.Write([Byte]0)           # color palette
    $bw.Write([Byte]0)           # reserved
    $bw.Write([UInt16]1)         # color planes
    $bw.Write([UInt16]32)        # bpp
    $bw.Write([UInt32]$data.Length)
    $bw.Write([UInt32]$offset)
    $offset += $data.Length
}
foreach ($data in $pngList) { $bw.Write($data) }
$bw.Dispose()
$fs.Dispose()

# 2. Compile with Windows built-in .NET Framework 4.8 C# compiler
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) {
    throw "C# compiler not found at $csc"
}

$outExe = Join-Path $distDir 'AIOverseer.exe'
$prevExe = Join-Path $distDir 'AIOverseer.prev.exe'
if (Test-Path $prevExe) {
    try { Remove-Item $prevExe -Force -ErrorAction SilentlyContinue } catch {}
}
if (Test-Path $outExe) {
    try {
        $fsTest = [System.IO.File]::Open($outExe, 'Open', 'ReadWrite', 'None')
        $fsTest.Close()
    } catch {
        Write-Host "AIOverseer.exe is currently running — moving locked image to AIOverseer.prev.exe..."
        Move-Item -Path $outExe -Destination $prevExe -Force
    }
}
$manifest = Join-Path $srcDir 'app.manifest'
$csFiles = Get-ChildItem -Path $srcDir -Filter '*.cs' | ForEach-Object { $_.FullName }

$cscArgs = @(
    '/nologo',
    '/target:winexe',
    '/platform:x64',
    '/optimize+',
    '/utf8output',
    "/out:$outExe",
    "/win32manifest:$manifest",
    "/win32icon:$icoPath",
    '/reference:System.dll',
    '/reference:System.Core.dll',
    '/reference:System.Drawing.dll',
    '/reference:System.Windows.Forms.dll',
    '/reference:System.Net.Http.dll',
    '/reference:System.Security.dll',
    '/reference:System.Web.Extensions.dll'
) + $csFiles

Write-Host "Compiling AIOverseer.exe..."
& $csc @cscArgs
if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}

$info = Get-Item $outExe
Write-Host ("Built successfully: {0} ({1:N1} KB)" -f $info.FullName, ($info.Length / 1KB))

# 3. Optional Authenticode code signing via $env:AIOVERSEER_SIGN_CMD (or legacy AGENTMUTE_SIGN_CMD)
$signEnv = if (-not [string]::IsNullOrWhiteSpace($env:AIOVERSEER_SIGN_CMD)) { $env:AIOVERSEER_SIGN_CMD } else { $env:AGENTMUTE_SIGN_CMD }
if (-not [string]::IsNullOrWhiteSpace($signEnv)) {
    Write-Host "Signing AIOverseer.exe..."
    $signCmd = $signEnv.Replace('$f', "`"$outExe`"")
    cmd.exe /c $signCmd
    if ($LASTEXITCODE -ne 0) { throw "Code signing failed with exit code $LASTEXITCODE" }
}

# 4. Generate release SHA-256 checksum manifest
$hash = (Get-FileHash -Path $outExe -Algorithm SHA256).Hash.ToLowerInvariant()
$sumPath = Join-Path $distDir 'SHA256SUMS.txt'
Set-Content -Path $sumPath -Value ("{0}  AIOverseer.exe" -f $hash) -Encoding ASCII
Write-Host ("SHA-256: {0} (saved to SHA256SUMS.txt)" -f $hash)
