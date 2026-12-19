# vendor 目录说明（构建输入）

`vendor/` 存放 MaiDeck 运行时需要、但因体积/许可证/版权原因**不提交到本仓库**的第三方产物。
克隆后按下面步骤在本机生成。

## 1. MuConvert（Simai → MA2 转谱器，LGPL-3.0）

```powershell
powershell -ExecutionPolicy Bypass -File tools\fetch-muconvert.ps1
```

或直接到 [MuConvert Releases](https://github.com/MuNET-OSS/MuConvert/releases) 下载 `MuConvert.exe`
放到 `vendor\MuConvert\MaiDeck` 的上一级、即 `vendor\MuConvert\MuConvert.exe`。
其 `LICENSE` 与 `NOTICE.txt` 已提交在本目录（LGPL 要求随二进制分发）。

## 2. MaiAudioConvert（本地音频 → 游戏 ACB/AWB，本项目源码 MIT）

`MaiAudioConvert` 的源码在 [`src/MaiAudioConvert/`](../src/MaiAudioConvert/README.md)，依赖
[XV2-Tools / AcbCore](https://github.com/MuNET-OSS/XV2-Tools)（MIT）、VGAudio、NAudio。
构建步骤见 `src/MaiAudioConvert/README.md`；产物（`MaiAudioConvert.exe` + 运行时 + `AcbCore.dll`
等）放入 `vendor\MaiAudioConvert\`。

> 需要 `nopreview.acb` 模板（一个约 6 KB 的 ACB 模板，来源于 GPL-3.0 的 MaiChartManager）。
> 本仓库不提交它，请从 [MaiChartManager](https://github.com/MuNET-OSS/MaiChartManager)
> 的 `MaiChartManager/Resources/nopreview.acb` 取得并放入 `vendor\MaiAudioConvert\`。

## 3. 封面（assets\jackets.zip，版权方内容）

由 `tools\extract-jackets.ps1` 从玩家本机游戏生成，不停留在 `vendor/`，生成到 `assets\jackets.zip`。