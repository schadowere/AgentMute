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

    # Obsidian Equalizer squircle (#0D1017) + crisp specular hairline rim
    $bgBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 13, 16, 23))
    $g.FillPath($bgBrush, $path)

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

    $rimPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(42, 255, 255, 255), [float]([Math]::Max(1.0, 1.5 * $u)))
    $g.DrawPath($rimPen, $rimPath)

    # 3 crisp vertical AI brand equalizer bars (Claude #E07A5F, Antigravity #5B8DEF, Codex #10A37F)
    $bars = @(
        @{ X = 14.0; Y = 23.0; W = 9.0; H = 25.0; C = [System.Drawing.Color]::FromArgb(255, 224, 122, 95) },
        @{ X = 27.5; Y = 15.0; W = 9.0; H = 33.0; C = [System.Drawing.Color]::FromArgb(255, 91, 141, 239) },
        @{ X = 41.0; Y = 27.0; W = 9.0; H = 21.0; C = [System.Drawing.Color]::FromArgb(255, 16, 163, 127) }
    )
    foreach ($b in $bars) {
        $bx = $b.X * $u; $by = $b.Y * $u; $bw = $b.W * $u; $bh = $b.H * $u
        $br = [Math]::Min($bw, $bh) / 2.0
        $bd = $br * 2.0
        $bp = New-Object System.Drawing.Drawing2D.GraphicsPath
        $bp.AddArc($bx, $by, $bd, $bd, 180, 90)
        $bp.AddArc($bx + $bw - $bd, $by, $bd, $bd, 270, 90)
        $bp.AddArc($bx + $bw - $bd, $by + $bh - $bd, $bd, $bd, 0, 90)
        $bp.AddArc($bx, $by + $bh - $bd, $bd, $bd, 90, 90)
        $bp.CloseFigure()
        $bBrush = New-Object System.Drawing.SolidBrush($b.C)
        $g.FillPath($bBrush, $bp)
        $bBrush.Dispose(); $bp.Dispose()
    }

    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bytes = $ms.ToArray()

    $ms.Dispose(); $rimPen.Dispose(); $rimPath.Dispose(); $bgBrush.Dispose(); $path.Dispose(); $g.Dispose(); $bmp.Dispose()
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
