# 交叉编译 C# 核心逻辑库（Tama.NativeBridge）为 Android NativeAOT 共享库（libtama_core.so）
# 并把对应的 Android Bionic 版 libsqlite3mc.so 与 C 头文件同步到 apps/Tama.Android。
#
# 用法：
#   ./scripts/build-native-android.ps1                         # 默认 Release + arm64-v8a
#   ./scripts/build-native-android.ps1 -Configuration Debug
#   ./scripts/build-native-android.ps1 -Ndk C:\Users\erica\android-sdk\ndk\27.1.12297006
#
# 产物（同步到 apps/Tama.Android/app/src/main/jniLibs/arm64-v8a/）：
#   - libtama_core.so   （C# NativeAOT，导出 tama_core.h C ABI，16KB 页对齐，仅依赖 libc/libm/libdl）
#   - libsqlite3mc.so   （SQLite3MC Android Bionic 版，绝不混入 linux-arm64 glibc 版）

[CmdletBinding()]
param(
    [ValidateSet('Release', 'Debug')]
    [string]$Configuration = 'Release',
    [string]$Ndk = '',
    [int]$ApiLevel = 26
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repo 'src/Tama.NativeBridge/Tama.NativeBridge.csproj'
$androidApp = Join-Path $repo 'apps/Tama.Android/app/src/main'

function Resolve-AndroidNdk {
    param([string]$Explicit)
    if (-not [string]::IsNullOrWhiteSpace($Explicit) -and (Test-Path $Explicit)) { return $Explicit }

    foreach ($name in 'ANDROID_NDK_ROOT', 'ANDROID_NDK_HOME') {
        $v = [Environment]::GetEnvironmentVariable($name, 'Process')
        if ([string]::IsNullOrWhiteSpace($v)) { $v = [Environment]::GetEnvironmentVariable($name, 'User') }
        if ([string]::IsNullOrWhiteSpace($v)) { $v = [Environment]::GetEnvironmentVariable($name, 'Machine') }
        if (-not [string]::IsNullOrWhiteSpace($v) -and (Test-Path $v)) { return $v }
    }

    $sdkCandidates = @(
        $env:ANDROID_SDK_ROOT,
        $env:ANDROID_HOME,
        "$env:USERPROFILE\android-sdk",
        (Join-Path $env:LOCALAPPDATA 'Android\Sdk')
    ) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }

    foreach ($sdk in $sdkCandidates) {
        $ndkRoot = Join-Path $sdk 'ndk'
        if (Test-Path $ndkRoot) {
            $latest = Get-ChildItem $ndkRoot -Directory | Sort-Object Name -Descending | Select-Object -First 1
            if ($latest) { return $latest.FullName }
        }
    }
    return ''
}

$Ndk = Resolve-AndroidNdk -Explicit $Ndk
if ([string]::IsNullOrWhiteSpace($Ndk)) {
    throw '找不到 Android NDK。请设置 ANDROID_NDK_ROOT 或通过 -Ndk 指定。'
}

$llvmBin = Join-Path $Ndk 'toolchains\llvm\prebuilt\windows-x86_64\bin'
$clang = "aarch64-linux-android$ApiLevel-clang.cmd"
if (-not (Test-Path (Join-Path $llvmBin $clang))) {
    throw "NDK 中找不到 $clang（目录：$llvmBin）"
}

Write-Host "NDK    : $Ndk" -ForegroundColor DarkGray
Write-Host "Config : $Configuration (linux-bionic-arm64 -> arm64-v8a)" -ForegroundColor DarkGray

$env:ANDROID_NDK_ROOT = $Ndk
$env:PATH = "$llvmBin;$env:PATH"

$publishArgs = @(
    'publish', $project,
    '-c', $Configuration,
    '-r', 'linux-bionic-arm64',
    '-p:PublishAot=true',
    '-p:NativeLib=Shared',
    '-p:PublishAotUsingRuntimePack=true',
    '-p:DisableUnsupportedError=true',
    "-p:CppCompilerAndLinker=$clang"
)

& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) { throw "NativeAOT 发布失败（exit $LASTEXITCODE）" }

$pubDir = Join-Path $repo "src/Tama.NativeBridge/bin/$Configuration/net11.0/linux-bionic-arm64/publish"
$coreSo = Join-Path $pubDir 'libtama_core.so'
if (-not (Test-Path $coreSo)) { throw "未生成预期产物：$coreSo" }

# SQLite3MC 必须取 runtimes/android-arm64/native（Bionic），不能用 linux-bionic 回退出来的 linux-arm64 (glibc)
$nugetRoot = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }
$sqliteSo = Get-ChildItem (Join-Path $nugetRoot 'sqlite3mc.pclraw.lib') -Recurse -Filter 'libsqlite3mc.so' |
    Where-Object { $_.FullName -like '*\runtimes\android-arm64\native\*' } |
    Sort-Object FullName -Descending |
    Select-Object -First 1
if (-not $sqliteSo) { throw 'NuGet 缓存中找不到 android-arm64 版 libsqlite3mc.so' }

$jniLibs = Join-Path $androidApp 'jniLibs/arm64-v8a'
$cppInclude = Join-Path $androidApp 'cpp/include'
New-Item -ItemType Directory -Force $jniLibs, $cppInclude | Out-Null

Copy-Item $coreSo (Join-Path $jniLibs 'libtama_core.so') -Force
Copy-Item $sqliteSo.FullName (Join-Path $jniLibs 'libsqlite3mc.so') -Force
Copy-Item (Join-Path $repo 'src/Tama.NativeBridge/include/tama_core.h') (Join-Path $cppInclude 'tama_core.h') -Force

# 强校验：确保两个 .so 都完全脱离 glibc（无 libc.so.6）
$readelf = Join-Path $llvmBin 'llvm-readelf.exe'
foreach ($soPath in (Join-Path $jniLibs 'libtama_core.so'), (Join-Path $jniLibs 'libsqlite3mc.so')) {
    $needed = & $readelf -d $soPath | Select-String 'NEEDED'
    if ($needed -match 'libc\.so\.6|ld-linux') {
        throw "ELF 校验失败：$soPath 意外依赖了 glibc（$needed）"
    }
}

$coreInfo = Get-Item (Join-Path $jniLibs 'libtama_core.so')
$sqlInfo = Get-Item (Join-Path $jniLibs 'libsqlite3mc.so')
Write-Host ("OK     : libtama_core.so ({0:N2} MB) + libsqlite3mc.so ({1:N2} MB) -> {2}" -f ($coreInfo.Length/1MB), ($sqlInfo.Length/1MB), $jniLibs) -ForegroundColor Green
