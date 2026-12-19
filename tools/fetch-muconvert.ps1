<#
.MD
# MaiDeck — 下载 MuConvert 转谱器

从 MuConvert 官方 Releases 下载未修改的 MuConvert.exe 到 vendor\MuConvert\。
MuConvert 是 LGPL-3.0 许可证的独立程序，MaiDeck 仅通过命令行调用；其 LICENSE / NOTICE
已提交在 vendor\MuConvert\ 下。

## 用法
    powershell -ExecutionPolicy Bypass -File tools\fetch-muconvert.ps1 [-Version 0.4.2]
#>
[CmdletBinding()]
param(
    [string]$Version = '0.4.2'
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$dest = Join-Path $repo "vendor\MuConvert\MuConvert.exe"
$url = "https://github.com/MuNET-OSS/MuConvert/releases/download/$Version/MuConvert.exe"

New-Item -ItemType Directory -Force -Path (Split-Path $dest -Parent) | Out-Null
Write-Host "[fetch-muconvert] 下载 v$Version -> $dest"
curl.exe -L --ssl-no-revoke --retry 3 -o $dest $url
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $dest) -or (Get-Item $dest).Length -lt 1MB) {
    Write-Error "下载失败，请手动从 $url 下载后放到 $dest"
}
Write-Host "[fetch-muconvert] 完成：$((Get-Item $dest).Length) 字节"