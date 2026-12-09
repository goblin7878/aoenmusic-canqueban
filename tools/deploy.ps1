<#
  构建并把 P0 插件部署到 <PeakDir>/BepInEx/plugins/MuoniumPEAK/。
  用法： powershell -File peak/tools/deploy.ps1 [-PeakDir "..."]
  只复制插件自己的程序集：Newtonsoft.Json 用游戏自带 13.0.2；QRCoder 必带；
  System.Drawing.Common / System.Text.Encoding.CodePages / Unsafe 不复制（Mono 下不需要）。
#>
param(
  [string]$PeakDir = 'F:\SteamLibrary\steamapps\common\PEAK'
)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $here '.artifacts\deploy'

dotnet build (Join-Path $here 'src\MuoniumPEAK\MuoniumPEAK.csproj') -c Release -v q --nologo --artifacts-path $artifacts
if ($LASTEXITCODE -ne 0) { throw 'build failed' }

$out = Join-Path $artifacts 'bin\MuoniumPEAK\release'
$target = Join-Path $PeakDir 'BepInEx\plugins\MuoniumPEAK'
New-Item -ItemType Directory -Force -Path $target | Out-Null

foreach ($name in @('MuoniumPEAK.dll', 'MuoniumPEAK.Core.dll', 'QRCoder.dll')) {
  $src = Join-Path $out $name
  if (-not (Test-Path $src)) { throw "missing output: $name" }
  Copy-Item $src (Join-Path $target $name) -Force
  "copied $name"
}
"deployed -> $target"
