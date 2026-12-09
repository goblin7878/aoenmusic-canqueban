<#
  构建并打包成可分发目录 + zip：
    dist/MuoniumPlayer-PEAK-<version>/
      BepInEx/plugins/MuoniumPEAK/{MuoniumPEAK.dll, MuoniumPEAK.Core.dll, QRCoder.dll}
      安装说明.md
      配置说明.md
    dist/MuoniumPlayer-PEAK-<version>.zip
  用法： powershell -File peak/tools/package.ps1 [-PeakDir "..."]
#>
param(
  [string]$PeakDir = 'F:\SteamLibrary\steamapps\common\PEAK'
)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $here '.artifacts\package'

dotnet build (Join-Path $here 'src\MuoniumPEAK\MuoniumPEAK.csproj') -c Release -v q --nologo --artifacts-path $artifacts "-p:PeakDir=$PeakDir"
if ($LASTEXITCODE -ne 0) { throw 'build failed' }

$out = Join-Path $artifacts 'bin\MuoniumPEAK\release'
$version = (Get-Item (Join-Path $out 'MuoniumPEAK.dll')).VersionInfo.FileVersion
if (-not $version) { $version = '0.1.0' }

$root = Join-Path $here "dist\MuoniumPlayer-PEAK-$version"
$pluginDir = Join-Path $root 'BepInEx\plugins\MuoniumPEAK'
if (Test-Path $root) { Remove-Item $root -Recurse -Force }
New-Item -ItemType Directory -Force -Path $pluginDir | Out-Null

foreach ($name in @('MuoniumPEAK.dll', 'MuoniumPEAK.Core.dll', 'QRCoder.dll')) {
  $src = Join-Path $out $name
  if (-not (Test-Path $src)) { throw "missing output: $name" }
  Copy-Item $src (Join-Path $pluginDir $name) -Force
}

foreach ($doc in @('安装说明.md', '配置说明.md')) {
  $src = Join-Path $here "docs\$doc"
  if (Test-Path $src) { Copy-Item $src (Join-Path $root $doc) -Force }
}

$zip = Join-Path $here "dist\MuoniumPlayer-PEAK-$version.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $root '*') -DestinationPath $zip -Force

"packaged -> $root"
"zip      -> $zip"
