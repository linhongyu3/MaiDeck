# 第三方声明（Third-Party Notices）

MaiDeck 本体使用 **MIT** 许可证。下列第三方组件/项目以各自许可证分发；使用时请遵守其条款。

## 作为外部可执行文件 / 构建产物引用（不进入本仓库源码）

| 组件 | 用途 | 许可证 | 说明 |
| --- | --- | --- | --- |
| [MuConvert](https://github.com/MuNET-OSS/MuConvert) v0.4.2 | Simai → MA2 谱面转谱器 | **LGPL-3.0** | 以**未修改的独立可执行文件**通过命令行调用。LGPL 允许不修改地捆绑独立程序，但需同时分发其许可证与通知文本（本仓库 `vendor/MuConvert/LICENSE` 与 `NOTICE.txt`）。二进制 `MuConvert.exe` 不从本仓库分发，请从 [MuConvert Releases](https://github.com/MuNET-OSS/MuConvert/releases) 下载。 |

## 作为 MaiAudioConvert 的依赖（源码构建时引入，不进入 `app/vendor` 的提交）

`MaiAudioConvert`（本项目自带源码，见 `src/MaiAudioConvert/`）负责把 mp3/wav 等音频转成游戏 ACB/AWB，依赖以下库：

| 组件 | 用途 | 许可证 |
| --- | --- | --- |
| [XV2-Tools / AcbCore](https://github.com/MuNET-OSS/XV2-Tools) | ACB / AWB 读写 + VGAudio 打包 | **MIT**（Copyright 2024 LazyBone152） |
| [VGAudio](https://github.com/Thealexbarney/VGAudio)（含于 AcbCore） | HCA 音频编码 | **MIT** |
| [NAudio](https://github.com/naudio/NAudio) | MP3 解码（Media Foundation 失败时兜底） | **MIT**（Copyright Mark Heath） |

## 参考实现（思路 / 协议来源，非代码依赖）

| 项目 | 参考内容 | 许可证 |
| --- | --- | --- |
| [MaiChartManager](https://github.com/MuNET-OSS/MaiChartManager) | 自制谱导入流程、ACB/AWB 转码（`SetAudio`）、`&first` 偏移处理 | **GPL-3.0** |
| [AquaMai](https://github.com/MewoLab/AquaMai) | 运行时 mod；自制谱封面直读（`LoadLocalImages`） | Apache-2.0 |
| [aimeio-pcsc](https://github.com/Nat-Lab/aimeio-pcsc) | PC/SC 实体 Aime 卡读取协议 | README 未明确（引用前请自行确认） |
| [segatools](https://github.com/djhackersdev/segatools) | Aime 卡读写协议 | 公有领域（Unlicense） |

## 需要特别注意的版权项

1. **`nopreview.acb` 模板**：`MaiAudioConvert` 生成 ACB 时使用的最小 ACB 模板，来源于 GPL-3.0 的 MaiChartManager（本质是一个游戏格式的数据文件，约 6 KB）。本仓库不提交它；构建 `MaiAudioConvert` 时需自行从 MaiChartManager 资源目录取得，或改用自行生成的等价模板。此文件是 MaiDeck 唯一与 GPL 沾边的部件。

2. **曲目封面（1562 张 JPEG）**：由 `tools/extract-jackets.ps1` 从**玩家本机游戏**的 `.ab` 资源中提取，版权归 SEGA / 曲目版权方所有。本仓库**绝不提交**这些图片；每位用户对自己合法拥有的游戏数据运行提取脚本生成 `assets/jackets.zip`。

3. **Aqua Net**：第三方私服，API 由逆向得出，非官方接口。MaiDeck 仅与用户自己登录的服务器通信，不为该服务的可用性负责。

如需在发行版中携带第三方二进制，请保留其原始 LICENSE / NOTICE 文件（本仓库 `vendor/MuConvert/` 下已提供模板）。