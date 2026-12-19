# MaiDeck · 舞萌 DX 日服 1.71 桌面工具箱

MaiDeck 是一个面向「舞萌 DX 日服 1.71（MAGiCAL）」的**原生 Windows 桌面客户端**（C# / WPF / .NET 10）。不启动浏览器、不启动网页服务、没有控制台窗口、无需安装或解压——打开程序文件夹，双击 `MaiDeck.exe` 即可使用。

## 功能特性

- **B50 查分**：登录 Aqua Net 账号，读取 Best 35 + 当期版本 New 15，展示总 Rating、最高 Rating、游玩次数，以及每首歌的封面、定数、达成率、评级与单曲 Rating。
- **自制谱导入**：把 Simai（`maidata.txt`）或 MA2 自制谱导入本机游戏（写入独立的 `A002`），支持谱面包内的音频自动转成游戏 ACB/AWB，不覆盖任何官谱，可随时移除。
- **Aime 卡 · 游戏数据**：读取**实体 Aime 卡**（PC/SC 读卡器刷卡、手动输入游戏「查看卡号」里的 20 / 16 位卡号，或本机 `DEVICE\aime.txt` / `felica.txt`），查看这张卡绑定的游戏存档：玩家资料、游玩统计、最近游玩与已游玩谱面成绩。
- **界面**：白色 + `#66ccff` 原生 WPF 界面，无浏览器组件。

> 日服 1.71（MAGiCAL，AddVersion 27）的曲库、定数与国服不同；MaiDeck 只读取**你指定的本机日服数据**（`StreamingAssets\A000`、`A001`）。

---

## 一、快速开始

### 运行要求

- Windows 10 / 11（x64）。
- 按发行形态二选一（`release\` 下的两个发行包）：
  - **完整版 `MaiDeck-v*-win-x64-full.zip`**：已内置 .NET 10 运行时与 WPF，**无需安装 .NET**，解压即用（约 370 MB / 压缩 182 MB）。
  - **精简版 `MaiDeck-v*-win-x64-lite.zip`**：框架依赖，需先安装 [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)（`dotnet --list-runtimes` 可确认 `Microsoft.WindowsDesktop.App 10.x`；约 123 MB / 压缩 78 MB）。

### 启动

1. 取得 `app` 文件夹（从源码构建，见「[从源码构建](#六从源码构建)」，或从发布的发行包解压）。
2. 打开 `app` 文件夹，双击 **`MaiDeck.exe`**。
3. 整个 `app` 文件夹可复制到任意位置 / 任意盘；关闭窗口即退出，无后台进程。

### 数据保存在哪里

- **程序数据（全在 `app\data\` 内，不写 C 盘根目录、不写临时目录）**
  - `config.json` —— 自定义游戏路径
  - `manifest.json` —— 已导入自制谱清单
  - `staging\` —— 解析 / 音频转码暂存
  - `logs\` —— 错误 / 启动日志
- **账号数据（唯一在程序之外的项）**：`%APPDATA%\MaiDeck\session.json`，仅在勾选「记住登录」时保存 Aqua Net 访问令牌（**不保存密码**）；退出登录即删除。

可选环境变量（排障）：`MAIDECK_DATA_DIR`（覆盖程序数据目录）、`MAIDECK_ACCOUNT_DIR`（覆盖账号目录）、`MAIDECK_STREAMING_ASSETS`（强制游戏数据目录）、`MAIDECK_AQUA_API` / `MAIDECK_AQUA_WEB`。

### 自定义游戏路径

把 `app` 放在模拟器目录内（附近有 `Package`）会自动检测；放到别处时，在「设置 → 游戏数据 → 自定义游戏路径」中指定：

- 可填：模拟器根目录（含 `Package`，如 `I:\maimai1.71\maimai1.71`）、`...\Package`、`...\Sinmai_Data\StreamingAssets`、`...\Sinmai_Data`，或 `...\Sinmai.exe` 路径。
- 「保存并重新检测」：校验通过后立即载入曲库（1676 首）并写入 `app\data\config.json`；填错就地提示，不改变原设置。
- 「恢复自动检测」清除自定义路径。未检测到游戏时，B50 登录仍可用，但示例 B50 与自制谱导入会提示先设置路径。

---

## 二、B50 查分

1. 输入** Aqua Net 账号**（`https://web.my-aqua.net` 的账号，非 SEGA 账号）的邮箱与密码。
2. 登录后读取 `playerInfo` 与 `rating`，展示：
   - **B50 总 Rating** = Best 35 小计 + New 15 小计；
   - **BEST 35**（旧曲最佳）与 **NEW 15**（当期版本 `MAGiCAL` 新曲最佳）；
   - 每首歌：封面、曲名、艺术家、难度、定数、达成率、评级、单曲 Rating，以及最高 Rating、游玩次数、Rating 构成条。
3. 「刷新成绩」重新拉取；「退出登录」清除会话；「先看看示例数据」离线预览（界面显示「示例数据 · 非真实成绩」，总 Rating 15608）。

**隐私**：密码仅用于登录当次换取 token，不落盘、不写日志；仅勾选「记住登录」才把 token 存 `%APPDATA%\MaiDeck\session.json`；网络仅访问 Aqua Net API（及你主动打开的网页版链接）；当前仅支持邮箱 + 密码登录。

---

## 三、Aime 卡 · 游戏数据

读取**实体 Aime 卡**：匹配 Aqua Net 账号下绑定的卡片，展示该卡对应的游戏存档。

### 读取方式

1. **PC/SC 读卡器刷卡**：点「读取实体 Aime 卡」，20 秒内把实体卡平放在读卡器上（支持 ACR122U、SONY PaSoRi RC-S300 等 PC/SC 智能卡读卡器）。
   - 经典 Aime（Mifare Classic 1K）→ 20 位卡号；FeliCa（Amuse IC）→ 16 位卡号。协议与 [aimeio-pcsc](https://github.com/Nat-Lab/aimeio-pcsc) 一致。
2. **手动卡号**：输入游戏里「查看卡号 / アクセスコード発行．確認」显示的 20 / 16 位卡号。
3. **本机卡文件**：`Package\DEVICE\aime.txt`（20 位）与 `felica.txt`（16 位），兼容虚拟卡 / 游戏导出的实体卡记录。

### 流程

1. 读卡号 → `GET /api/card/list`，在账号卡片中匹配（大小写不敏感）。
2. 未绑定 → 确认后 `POST /api/card/bind`；若该卡已绑定其他账号，服务器拒绝并说明原因。
3. 若非当前主卡 → 临时 `POST /api/card/set` 切到该卡读取，**读完立即切回原主卡**（不改变账号主卡设置）。
4. 展示：Aime 卡卡面、玩家资料（昵称 / 称号 / Rating / 最高 Rating / 游玩次数 / ID / 版本 / 时间）、游玩统计、最近游玩（含判定明细与 Rating 变化）、已游玩谱面成绩。

**注意**：实体卡的游戏数据来自 Aqua Net 的账号存档；卡号仅首尾四位显示在界面，不写入日志或磁盘数据文件。若使用 COM 串口 / Arduino / PN532 等非 PC/SC 读卡器，当前未适配。

---

## 四、自制谱导入

### 支持的谱面包

| 类型 | 谱面 | 音频 |
| --- | --- | --- |
| Simai 包 | `maidata.txt`；MuConvert v0.4.2 转 MA2 | 包内 `mp3 / wav / m4a / aac / wma` → 自动转 ACB/AWB |
| MA2 包 | 一个或多个 `*.ma2`（`_00`..`_04`），可带 `Music.xml` | 同上 |

支持 `.zip` 或本机文件夹 / `maidata.txt` / `.ma2`（单包 ≤ 80 MB）；可点选、拖入文件，或粘贴本机路径后「读取本机路径」。

### 导入流程

1. **解析**：解包、识别类型、调用 MuConvert（仅 Simai）、统计音符数。
2. **确认**：曲名、艺术家、谱师、BPM、各难度定数（1.0–15.9）、封面预览。
3. **音源**：包内有可转码音频时默认「使用谱面包内音频」，自动写入 `A002\SoundData`；也可「改用游戏内歌曲音源」。
4. **导入到游戏** → 显示新曲 ID 与难度；**完全退出 Sinmai 再重启**后生效。
5. **已导入的自制谱**列表可随时「移除」（删除 A002 内登记文件，含音频），同样需重启游戏。

### 行为说明

- 仅写入 `A002`（`music\music{id}\`、`LocalAssets\`、`SoundData\`），不触碰 A000/A001、`AquaMai.toml` 或存档。
- 新曲 ID 从 200001 起分配，自动避让已有 ID、官谱 / 封面 / 音频别名冲突。
- `&bpm` 缺失时自动取谱面开头 `(BPM)`；`&first` 从音频开头裁剪对应时长；Re:MASTER 自动解禁。
- 导入失败自动回滚本次新建文件；移除只删除清单登记且位于 A002 内的文件。
- 限制：不处理 PV/视频、`&demo_seek`；仅标准 5 难度（不支持宴会场 / 双人 L/R 谱）。

---

## 五、体积与磁盘占用

两种发行形态的 `app` 体积：

| 形态 | 发行包 | app 大小 | 说明 |
| --- | --- | ---: | --- |
| 精简版（框架依赖） | `MaiDeck-v*-win-x64-lite.zip` | ~123 MB | 复用本机 .NET 10 运行时 |
| 完整版（内置 .NET 运行时） | `MaiDeck-v*-win-x64-full.zip` | ~370 MB | 无需安装 .NET，解压即用 |

两版都包含以下不变的部分：

| 内容 | 大小 | 说明 |
| --- | ---: | --- |
| MuConvert（Simai→MA2） | 73.7 MB | 第三方自包含单文件（LGPL-3.0），必需 |
| 曲目封面 `assets\jackets.zip` | 45.9 MB | 1562 张日服封面打包为单文件，程序按需读取 |
| .NET 运行时（仅自包含版） | ~250 MB | 主程序与 MaiAudioConvert 各带一套 |

说明：

- 封面已合并为单个 `jackets.zip`，避免在 **exFAT（128 KB 簇）** 等大簇文件系统上被大量小文件撑大占用——单文件下「占用空间」趋近「实际大小」；复制到 NTFS（4 KB 簇）盘上同样接近实际大小。

---

## 六、从源码构建（开源）

### 前置依赖

- **.NET 10 SDK**
- PowerShell 5.1+（Windows 自带）
- Python 3（仅提取封面时用到，首次运行会自动 `pip install UnityPy`）

### 一次性准备

```powershell
# 1) 从玩家本机游戏提取曲目封面 -> assets\jackets.zip（版权内容，不入库）
powershell -ExecutionPolicy Bypass -File tools\extract-jackets.ps1 -StreamingAssets "你的游戏\Package\Sinmai_Data\StreamingAssets"

# 2) 下载 MuConvert（LGPL-3.0）
powershell -ExecutionPolicy Bypass -File tools\fetch-muconvert.ps1

# 3) 构建 MaiAudioConvert（依赖 XV2-Tools/AcbCore + NAudio，见 src\MaiAudioConvert\README.md）
#    产物放入 vendor\MaiAudioConvert\，并放入 nopreview.acb 模板（见 vendor\README.md）
```

### 构建 app

```powershell
build.bat
```

`build.bat` 会发布 WPF 应用到 `app\`，并从根目录 `assets\` + `vendor\` 装配 `app\assets`、`app\vendor`，**保留 `app\data`**（用户的 config / manifest / 日志）。构建前请先关闭正在运行的 MaiDeck.exe。

### 测试

```powershell
dotnet run --project tests\MaiDeck.Tests -c Release
```

共 **83 个测试**（自包含；Aqua Net 相关使用 mock HTTP），覆盖：Simai→MA2、MA2 包、Music.xml 字段、ID/别名冲突、失败回滚、移除、安全删除、包内音频转码、B50 归一化、曲库、封面、路径解析与持久化、会话等。

---

## 七、第三方与许可

本项目代码以 **MIT** 许可发布（见 `LICENSE`）。第三方组件见 `THIRD-PARTY-NOTICES.md`：

- [MuConvert](https://github.com/MuNET-OSS/MuConvert)（LGPL-3.0）—— 独立可执行文件，不进入源码。
- [XV2-Tools / AcbCore](https://github.com/MuNET-OSS/XV2-Tools)（MIT）、VGAudio（MIT）、[NAudio](https://github.com/naudio/NAudio)（MIT）—— MaiAudioConvert 依赖。
- 参考实现：[MaiChartManager](https://github.com/MuNET-OSS/MaiChartManager)（GPL-3.0，转码思路 / `nopreview.acb` 模板来源）、[AquaMai](https://github.com/MewoLab/AquaMai)（Apache-2.0）。
- 曲目封面由玩家本机游戏 `.ab` 资源提取，版权归 SEGA / 曲目版权方，**仓库不分发**。

## 免责声明

MaiDeck 与 SEGA / 舞萌官方无关。请仅用于你合法拥有的游戏环境与自己的账号；Aqua Net 为第三方私服，其服务可用性不在本项目范围内。