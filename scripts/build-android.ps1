# 构建纯 Kotlin + Jetpack Compose + C# NativeAOT (.so) 的 Android APK
#
# 流程：
#   1. 调用 scripts/build-native-android.ps1 编译并同步 libtama_core.so + libsqlite3mc.so + tama_core.h
#   2. 在 apps/Tama.Android 下调用 Gradle assembleRelease/assembleDebug
#
# 用法：
#   ./scripts/build-android.ps1                  # Release (arm64-v8a)
#   ./scripts/build-android.ps1 -Configuration Debug
#   ./scripts/build-android.ps1 -SkipNative      # 仅重编 Kotlin/Compose + JNI，不重编 C# NativeAOT
#
# 产物：apps/Tama.Android/app/build/outputs/apk/<config>/app-<config>.apk

[CmdletBinding()]
param(
    [string]$Sdk = '',
    [ValidateSet('Release', 'Debug')]
    [string]$Configuration = 'Release',
    [switch]$SkipNative
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$androidDir = Join-Path $repo 'apps/Tama.Android'

function Resolve-AndroidSdk {
    param([string]$Explicit)
    if (-not [string]::IsNullOrWhiteSpace($Explicit)) { return $Explicit }
    foreach ($name in 'ANDROID_SDK_ROOT', 'ANDROID_HOME') {
        $v = [Environment]::GetEnvironmentVariable($name, 'Process')
        if ([string]::IsNullOrWhiteSpace($v)) { $v = [Environment]::GetEnvironmentVariable($name, 'User') }
        if ([string]::IsNullOrWhiteSpace($v)) { $v = [Environment]::GetEnvironmentVariable($name, 'Machine') }
        if (-not [string]::IsNullOrWhiteSpace($v)) { return $v }
    }
    foreach ($c in "$env:USERPROFILE\android-sdk", (Join-Path $env:LOCALAPPDATA 'Android\Sdk')) {
        if ($c -and (Test-Path (Join-Path $c 'platforms'))) { return $c }
    }
    return ''
}

$Sdk = Resolve-AndroidSdk -Explicit $Sdk
if ([string]::IsNullOrWhiteSpace($Sdk) -or -not (Test-Path (Join-Path $Sdk 'platforms'))) {
    throw "找不到有效的 Android SDK：$Sdk"
}

if (-not $SkipNative) {
    & (Join-Path $PSScriptRoot 'build-native-android.ps1') -Configuration $Configuration
    if ($LASTEXITCODE -ne 0) { throw "NativeAOT 构建失败（exit $LASTEXITCODE）" }
}

$env:ANDROID_HOME = $Sdk
$env:ANDROID_SDK_ROOT = $Sdk

$task = if ($Configuration -eq 'Release') { ':app:assembleRelease' } else { ':app:assembleDebug' }
Write-Host "Gradle : gradlew.bat $task" -ForegroundColor DarkGray

Push-Location $androidDir
try {
    $mise = Get-Command mise -ErrorAction SilentlyContinue
    if ($mise) {
        & mise exec -- .\gradlew.bat $task
    } else {
        & .\gradlew.bat $task
    }
    if ($LASTEXITCODE -ne 0) { throw "Android APK 构建失败（exit $LASTEXITCODE）" }
}
finally {
    Pop-Location
}

$cfgLower = $Configuration.ToLowerInvariant()
$apkPath = Join-Path $androidDir "app/build/outputs/apk/$cfgLower/app-$cfgLower.apk"
if (Test-Path $apkPath) {
    $apk = Get-Item $apkPath
    Write-Host ("APK    : {0}  ({1:N1} MB, {2})" -f $apk.FullName, ($apk.Length / 1MB), $apk.LastWriteTime) -ForegroundColor Green
} else {
    Write-Warning "构建成功但未找到预期 APK：$apkPath"
}
