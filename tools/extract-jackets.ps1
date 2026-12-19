<#
.MD
# MaiDeck — 曲目封面提取脚本

从玩家本机「舞萌 DX 日服」的 AssetBundleImages 中提取曲目封面（.ab → 320px JPEG），
按游戏实际使用的 `musicId % 10000` 别名命名，并打包成应用所需的 `assets\jackets.zip`。

仅供对自己合法拥有的游戏数据使用；产出图片版权归 SEGA / 曲目版权方，勿上传到公开仓库。

## 用法
    powershell -ExecutionPolicy Bypass -File tools\extract-jackets.ps1 [-StreamingAssets <路径>]

不指定 `-StreamingAssets` 时会自动在脚本上级目录附近查找 `Package\Sinmai_Data\StreamingAssets`。

依赖：Python 3 + UnityPy（首次运行若缺失会尝试 `pip install UnityPy`）。
#>
[CmdletBinding()]
param(
    [string]$StreamingAssets
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$outDir = Join-Path $repo 'assets\jackets'
$zipPath = Join-Path $repo 'assets\jackets.zip'

# ---------- 1) 定位游戏 StreamingAssets ----------
if (-not $StreamingAssets) {
    $cands = @()
    # 向上找 Package\Sinmai_Data\StreamingAssets
    $d = Get-Item $repo
    for ($i = 0; $i -lt 5 -and $d; $i++) {
        $cands += (Join-Path $d.FullName 'Package\Sinmai_Data\StreamingAssets')
        $cands += (Join-Path $d.FullName 'maimai1.71\Package\Sinmai_Data\StreamingAssets')
        $d = Split-Path $d.FullName -Parent
    }
    $StreamingAssets = $cands | Where-Object { Test-Path (Join-Path $_ 'A000\AssetBundleImages\jacket') } | Select-Object -First 1
    if (-not $StreamingAssets) {
        Write-Error "未自动找到游戏数据目录，请用 -StreamingAssets 指定到 ...\Package\Sinmai_Data\StreamingAssets"
    }
}
Write-Host "[extract-jackets] StreamingAssets = $StreamingAssets"

# ---------- 2) 定位 Python ----------
$py = @(
    "$env:USERPROFILE\.dsh\dsh-runtimes\dsh-primary-runtime\dependencies\python\python.exe",
    (Get-Command python -ErrorAction SilentlyContinue).Source,
    (Get-Command py -ErrorAction SilentlyContinue).Source
) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $py) { Write-Error "未找到 Python，请先安装 Python 3。" }

# ---------- 3) 确保 UnityPy ----------
& $py -c "import UnityPy" 2>$null
if ($LASTEXITCODE -ne 0) {
    Write-Host "[extract-jackets] 正在安装 UnityPy（首次运行）..."
    & $py -m pip install UnityPy
    if ($LASTEXITCODE -ne 0) { Write-Error "UnityPy 安装失败，请手动执行：pip install UnityPy" }
}

# ---------- 4) 提取 ----------
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
& $py "$PSScriptRoot\extract_jackets.py" $StreamingAssets $outDir
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

# ---------- 5) 打包为 jackets.zip（无压缩，应用直接按名字读取条目）----------
Add-Type -AssemblyName System.IO.Compression.FileSystem
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
[System.IO.Compression.ZipFile]::CreateFromDirectory($outDir, $zipPath, [System.IO.Compression.CompressionLevel]::NoCompression, $false)
$cnt = (Get-ChildItem $outDir -File).Count
Write-Host "[extract-jackets] 完成：$cnt 张封面 -> $zipPath"