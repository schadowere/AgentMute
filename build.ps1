$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$srcDir = Join-Path $root 'src'
$distDir = Join-Path $root 'dist'
$assetsDir = Join-Path $root 'assets'

New-Item -ItemType Directory -Force -Path $distDir | Out-Null
New-Item -ItemType Directory -Force -Path $assetsDir | Out-Null

# 1. Generate crisp 32-bit RGBA app icon (.ico with embedded PNGs)
$icoPath = Join-Path $assetsDir 'AgentMute.ico'
Add-Type -AssemblyName System.Drawing

function New-AppIconPngBytes([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)

    $pad = $size * 0.06
    $w = $size - ($pad * 2)
    $r = $size * 0.24
    $d = $r * 2
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc($pad, $pad, $d, $d, 180, 90)
    $path.AddArc($pad + $w - $d, $pad, $d, $d, 270, 90)
    $path.AddArc($pad + $w - $d, $pad + $w - $d, $d, $d, 0, 90)
    $path.AddArc($pad, $pad + $w - $d, $d, $d, 90, 90)
    $path.CloseFigure()

    $rect = New-Object System.Drawing.RectangleF($pad, $pad, $w, $w)
    $bgBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        $rect,
        [System.Drawing.Color]::FromArgb(255, 99, 102, 241),
        [System.Drawing.Color]::FromArgb(255, 67, 56, 202),
        45.0
    )
    $g.FillPath($bgBrush, $path)

    $u = $size / 32.0
    $pts = [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF((6.5 * $u), (12.5 * $u))),
        (New-Object System.Drawing.PointF((11.0 * $u), (12.5 * $u))),
        (New-Object System.Drawing.PointF((16.8 * $u), (7.5 * $u))),
        (New-Object System.Drawing.PointF((16.8 * $u), (24.5 * $u))),
        (New-Object System.Drawing.PointF((11.0 * $u), (19.5 * $u))),
        (New-Object System.Drawing.PointF((6.5 * $u), (19.5 * $u)))
    )
    $whiteBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::White)
    $g.FillPolygon($whiteBrush, $pts)

    $wavePen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 110, 231, 183), [float]([Math]::Max(1.6, 2.2 * $u)))
    $wavePen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $wavePen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $g.DrawArc($wavePen, [float](15.8 * $u), [float](11.2 * $u), [float](6.0 * $u), [float](9.6 * $u), -55, 110)
    $g.DrawArc($wavePen, [float](16.8 * $u), [float](7.6 * $u), [float](9.6 * $u), [float](16.8 * $u), -55, 110)

    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bytes = $ms.ToArray()

    $ms.Dispose(); $wavePen.Dispose(); $whiteBrush.Dispose(); $bgBrush.Dispose(); $path.Dispose(); $g.Dispose(); $bmp.Dispose()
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

$outExe = Join-Path $distDir 'AgentMute.exe'
$prevExe = Join-Path $distDir 'AgentMute.prev.exe'
if (Test-Path $prevExe) {
    try { Remove-Item $prevExe -Force -ErrorAction SilentlyContinue } catch {}
}
if (Test-Path $outExe) {
    try {
        $fsTest = [System.IO.File]::Open($outExe, 'Open', 'ReadWrite', 'None')
        $fsTest.Close()
    } catch {
        Write-Host "AgentMute.exe is currently running — moving locked image to AgentMute.prev.exe..."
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
    '/reference:System.Web.Extensions.dll'
) + $csFiles

Write-Host "Compiling AgentMute.exe..."
& $csc @cscArgs
if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}

$info = Get-Item $outExe
Write-Host ("Built successfully: {0} ({1:N1} KB)" -f $info.FullName, ($info.Length / 1KB))

# 3. Optional Authenticode code signing via $env:AGENTMUTE_SIGN_CMD (e.g. Azure Trusted Signing / signtool)
if (-not [string]::IsNullOrWhiteSpace($env:AGENTMUTE_SIGN_CMD)) {
    Write-Host "Signing AgentMute.exe..."
    $signCmd = $env:AGENTMUTE_SIGN_CMD.Replace('$f', "`"$outExe`"")
    cmd.exe /c $signCmd
    if ($LASTEXITCODE -ne 0) { throw "Code signing failed with exit code $LASTEXITCODE" }
}

# 4. Generate release SHA-256 checksum manifest
$hash = (Get-FileHash -Path $outExe -Algorithm SHA256).Hash.ToLowerInvariant()
$sumPath = Join-Path $distDir 'SHA256SUMS.txt'
Set-Content -Path $sumPath -Value ("{0}  AgentMute.exe" -f $hash) -Encoding ASCII
Write-Host ("SHA-256: {0} (saved to SHA256SUMS.txt)" -f $hash)
