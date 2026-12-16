# 打包发行 zip：dist -> release\VPS-Hotspot-V2-v<Version>.zip
# 用法：powershell -NoProfile -ExecutionPolicy Bypass -File scripts\make-release.ps1 [-Version 1.0.0]
param(
    [string]$Version = '1.0.0',
    [string]$Root = (Split-Path $PSScriptRoot -Parent)
)

$ErrorActionPreference = 'Stop'
$dist = Join-Path $Root 'dist'
$releaseDir = Join-Path $Root 'release'

if (-not (Test-Path -LiteralPath (Join-Path $dist 'VPS-Hotspot-V2.exe'))) {
    throw 'dist 里没有 VPS-Hotspot-V2.exe。请先运行 src\gui\build.cmd。'
}
foreach ($forbidden in @('config.json', 'mihomo.yaml')) {
    if (Test-Path -LiteralPath (Join-Path $dist $forbidden)) {
        throw "dist 里存在 [$forbidden]，禁止打包（可能包含 WireGuard 私钥）。"
    }
}
if (Test-Path -LiteralPath (Join-Path $dist 'core\mihomo.exe')) {
    Write-Warning 'dist\core 里存在 mihomo.exe：发行包不会包含 core\（核心由一键部署下载）。'
}

New-Item -ItemType Directory -Force -Path $releaseDir | Out-Null
$zip = Join-Path $releaseDir ("VPS-Hotspot-V2-v$Version.zip")
if (Test-Path -LiteralPath $zip) {
    Remove-Item -LiteralPath $zip -Force
}

# 显式列出要打包的条目（不含 core/，也不含运行期产物）。
# 用 Push-Location + 相对路径：PowerShell 5.1 的 Compress-Archive 对
# FileInfo 数组会扁平化路径，只有相对路径列表能保留目录结构。
$entries = @('VPS-Hotspot-V2.exe', 'VPS-Hotspot-V2.exe.config', 'config.example.json', 'README.txt', 'engine')
Push-Location $dist
try {
    Compress-Archive -Path $entries -DestinationPath $zip -CompressionLevel Optimal
}
finally {
    Pop-Location
}

Write-Output ("Release: " + $zip)
Write-Output '包含内容：'
$files = @()
foreach ($e in $entries) {
    $item = Get-Item -LiteralPath (Join-Path $dist $e)
    if ($item.PSIsContainer) {
        $files += @(Get-ChildItem -LiteralPath $item.FullName -Recurse -File)
    }
    else {
        $files += $item
    }
}
foreach ($f in $files) {
    Write-Output ('  ' + $f.FullName.Substring($dist.Length + 1))
}
