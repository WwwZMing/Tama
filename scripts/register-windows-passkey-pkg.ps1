<#
.SYNOPSIS
    为 Tama 桌面版注册/注销 Windows Sparse Package（稀疏包），提供 Windows 11 原生通行密钥所需的 Package Identity 与 COM Server 声明。

.DESCRIPTION
    为什么用 Sparse Package 而不是直接打完整 MSIX：
      1) 保留现有的自包含 EXE 目录部署（含 Satori GC）；
      2) AppxManifest.xml 已关闭文件/注册表虚拟化，Tama 仍直接读写 %LOCALAPPDATA%\Tama，卸载包绝不删除保险库；
      3) 开启 Windows 开发者模式时可直接用 -Register 注册，无需安装自签名证书；
      4) 随时可加 -Unregister 一键还原，不留残留。

.EXAMPLE
    .\scripts\register-windows-passkey-pkg.ps1
    .\scripts\register-windows-passkey-pkg.ps1 -ExternalLocation .\publish\satori-win-x64
    .\scripts\register-windows-passkey-pkg.ps1 -Unregister
#>
[CmdletBinding()]
param(
    [string]$ExternalLocation,
    [switch]$Unregister
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$pkgDir = Join-Path $repoRoot 'packaging\windows'
$manifestPath = Join-Path $pkgDir 'AppxManifest.xml'
$assetsDir = Join-Path $pkgDir 'Assets'
$packageName = 'Tama.PasswordManager'

if ($Unregister) {
    $existing = Get-AppxPackage -Name $packageName -ErrorAction SilentlyContinue
    if ($existing) {
        Write-Host "Removing sparse package $($existing.PackageFullName) ..." -ForegroundColor Yellow
        Remove-AppxPackage -Package $existing.PackageFullName
        Write-Host "Removed. Your vault in %LOCALAPPDATA%\Tama is untouched." -ForegroundColor Green
    } else {
        Write-Host "Package $packageName is not registered." -ForegroundColor Gray
    }
    exit 0
}

# 1. 自动定位 ExternalLocation（包含 Tama.Avalonia.Desktop.exe 的目录）
if (-not $ExternalLocation) {
    $candidates = @(
        (Join-Path $repoRoot 'apps\Tama.Avalonia.Desktop\bin\Debug\net11.0-windows10.0.19041.0'),
        (Join-Path $repoRoot 'publish\satori-win-x64'),
        (Join-Path $repoRoot 'publish\win-x64'),
        "$env:LOCALAPPDATA\Programs\Tama"
    )
    foreach ($c in $candidates) {
        if (Test-Path (Join-Path $c 'Tama.Avalonia.Desktop.exe')) {
            $ExternalLocation = $c
            break
        }
    }
}

if (-not $ExternalLocation) {
    throw "找不到包含 Tama.Avalonia.Desktop.exe 的输出目录。请先运行 dotnet build Tama.slnx 或显式传 -ExternalLocation <目录>。"
}

$ExternalLocation = (Resolve-Path $ExternalLocation).Path
$exePath = Join-Path $ExternalLocation 'Tama.Avalonia.Desktop.exe'
if (-not (Test-Path $exePath)) {
    throw "目录 $ExternalLocation 中不存在 Tama.Avalonia.Desktop.exe"
}

# 2. 从仓库已有的 appicon.ico 提取并生成 MSIX 必需的 PNG 图标（只读提取，不依赖外部工具）
New-Item -ItemType Directory -Force -Path $assetsDir | Out-Null
$icoPath = Join-Path $repoRoot 'src\Tama.Avalonia\Assets\appicon.ico'
if (-not (Test-Path $icoPath)) {
    throw "找不到图标文件: $icoPath"
}

Add-Type -AssemblyName System.Drawing

function Write-ScaledPng {
    param([System.Drawing.Image]$Source, [int]$Size, [string]$OutPath)
    $bmp = New-Object System.Drawing.Bitmap($Size, $Size)
    try {
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        try {
            $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
            $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
            $g.Clear([System.Drawing.Color]::Transparent)
            $g.DrawImage($Source, 0, 0, $Size, $Size)
        } finally {
            $g.Dispose()
        }
        $bmp.Save($OutPath, [System.Drawing.Imaging.ImageFormat]::Png)
    } finally {
        $bmp.Dispose()
    }
}

# 从 ICO 解析出最大 PNG 帧（256x256）
$icoBytes = [System.IO.File]::ReadAllBytes($icoPath)
$count = [BitConverter]::ToUInt16($icoBytes, 4)
$bestLen = 0
$bestOffset = 0
for ($i = 0; $i -lt $count; $i++) {
    $entryOff = 6 + $i * 16
    $len = [BitConverter]::ToInt32($icoBytes, $entryOff + 8)
    $off = [BitConverter]::ToInt32($icoBytes, $entryOff + 12)
    if ($len -gt $bestLen) {
        $bestLen = $len
        $bestOffset = $off
    }
}
$ms = New-Object System.IO.MemoryStream($icoBytes, $bestOffset, $bestLen)
try {
    $srcImg = [System.Drawing.Image]::FromStream($ms)
    try {
        Write-ScaledPng -Source $srcImg -Size 50  -OutPath (Join-Path $assetsDir 'StoreLogo.png')
        Write-ScaledPng -Source $srcImg -Size 44  -OutPath (Join-Path $assetsDir 'Square44x44Logo.png')
        Write-ScaledPng -Source $srcImg -Size 150 -OutPath (Join-Path $assetsDir 'Square150x150Logo.png')
    } finally {
        $srcImg.Dispose()
    }
} finally {
    $ms.Dispose()
}

# 同步一份到 ExternalLocation\Assets：Sparse Package 注册后 PackageRootFolder 指向 ExternalLocation，
# Windows 11 任务栏与开始菜单会从 ExternalLocation\Assets\Square44x44Logo.png 读取图标。
$externalAssetsDir = Join-Path $ExternalLocation 'Assets'
New-Item -ItemType Directory -Force -Path $externalAssetsDir | Out-Null
Copy-Item -Path (Join-Path $assetsDir '*.png') -Destination $externalAssetsDir -Force

# 3. 如有旧注册先干净卸载再重注册
$existing = Get-AppxPackage -Name $packageName -ErrorAction SilentlyContinue
if ($existing) {
    Write-Host "Updating existing sparse package $($existing.PackageFullName) ..." -ForegroundColor Cyan
    Remove-AppxPackage -Package $existing.PackageFullName
}

Write-Host "Registering Sparse Package:" -ForegroundColor Cyan
Write-Host "  Manifest         : $manifestPath"
Write-Host "  ExternalLocation : $ExternalLocation"

Add-AppxPackage -Register $manifestPath -ExternalLocation $ExternalLocation

$pkg = Get-AppxPackage -Name $packageName
Write-Host "Registered: $($pkg.PackageFullName)" -ForegroundColor Green

# 4. 只读自检：确认进程直接启动时已拿到 Package Identity（WinExe 需重定向 stdout 才能读到输出）
Write-Host "`n--- Verifying runtime Package Identity (--passkey-status) ---" -ForegroundColor Cyan
$tmpOut = [System.IO.Path]::GetTempFileName()
try {
    $proc = Start-Process -FilePath $exePath -ArgumentList '--passkey-status' -RedirectStandardOutput $tmpOut -Wait -PassThru -NoNewWindow
    Get-Content -Encoding UTF8 $tmpOut | Write-Host
    if ($proc.ExitCode -ne 0) {
        throw "--passkey-status exited with code $($proc.ExitCode)"
    }
} finally {
    if (Test-Path $tmpOut) { Remove-Item -Force $tmpOut }
}
