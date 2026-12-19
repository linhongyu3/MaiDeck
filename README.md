# MaiDeck · 舞萌 DX 日服 1.71 桌面工具箱（便携文件夹版 · 精简）

**原生 Windows 桌面客户端**（C# / WPF）。不启动浏览器、不启动网页服务、没有控制台窗口、不需要解压或安装。
**打开 `MaiDeck\app` 文件夹 → 双击 `MaiDeck.exe`** 即用。

除 **B50 查分**、**自制谱导入** 外，本版新增 **Aime 卡 · 游戏数据**：支持读取**实体 Aime 卡**（PC/SC 读卡器现场刷卡 / 手动卡号 / 本机 `DEVICE\aime.txt`、`felica.txt`），查看这张卡的游戏存档（资料、统计、最近游玩、已游玩谱面）。

> 精简版 `MaiDeck` 整个文件夹约 **123 MB**（之前 616 MB 是因为同一套封面/工具在根目录和 app 里各存了一份，并且 WPF 应用与音频转码器各自带了一整套 .NET 运行时）。现在只保留 `app` 一份，运行时改用本机已安装的 **.NET 10 Desktop Runtime**（本机已装 10.0.8，无需另外安装）。磁盘占用约 134 MB（封面已打包成一个 zip，不再被 exFAT 大簇放大，见下方说明）。

---

## 一、目录结构（已整理）

```
MaiDeck\
  src\                   源码：MaiDeck（WPF）、MaiDeck.Core（核心库）、MaiAudioConvert（转码器源码）
  tests\                 83 个 C# 测试（零依赖运行器 + fixtures）
  tools\                 封面提取 / MuConvert 下载等构建辅助脚本
  assets\                构建输入：default_cover.png（已提交）；jackets.zip 由 scripts 在本机生成（不入库）
  vendor\                构建输入：MuConvert / MaiAudioConvert（二进制不入库，见 vendor\README.md）
  app\                   ★ 本地构建产物（约 122 MB）→ 双击 app\MaiDeck.exe（不入库）
  .gitignore / LICENSE / THIRD-PARTY-NOTICES.md   开源仓库文件
  build.bat              从 assets\ + vendor\ 装配出 app\，并保留 app\data
  启动 MaiDeck.bat        可选快捷启动器（启动 app\MaiDeck.exe）
  README.md
```

- **仓库只提交源码**：`app\`、`vendor\MuConvert\MuConvert.exe`、`vendor\MaiAudioConvert\`、`assets\jackets.zip` 以及所有用户数据都在 `.gitignore` 里。克隆后按「开源从零构建」小节在本机生成。
- 曲目封面（1562 张 JPEG）版权归 SEGA/曲目版权方，**永不提交**；由 `tools\extract-jackets.ps1` 从玩家本机游戏生成。

### 运行要求：.NET 10 Desktop Runtime

- 精简版依赖本机已装的 **.NET 10 Desktop Runtime**（`dotnet --list-runtimes` 中应有 `Microsoft.WindowsDesktop.App 10.x`；本机 10.0.8 已安装）。`MaiAudioConvert` 只需 `.NET 10 Runtime`。
- **本机直接双击即可运行**（已实测）。如果要把 `app` 拷到没有 .NET 10 的电脑：先安装 [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)，或自行用自包含方式重建（见下）。
- 想彻底不依赖运行时（自包含、体积会回到约 265 MB）：`dotnet publish src\MaiDeck\MaiDeck.csproj -c Release -r win-x64 -p:SelfContained=true -o _build_publish`；`MaiAudioConvert` 同理把 `-p:SelfContained=true`。**默认构建与当前交付是精简版**。

### 体积说明：616 MB 从哪来 → 现在多少

旧版 616 MB 的构成：

| 项目 | 旧大小 | 说明 |
| --- | ---: | --- |
| app 里的自包含 .NET/WPF 运行时 + 库 | ~132 MB | 整个 `.NET 10` 运行时被复制进 app |
| app\vendor\MaiAudioConvert 自包含运行时 | ~110 MB | 转码器自带一整套 .NET 运行时 |
| app\assets + 根目录 assets（重复） | 45.8 + 45.8 MB | 同一套封面存了两份 |
| app\vendor + 根目录 vendor（重复） | 192.3 + 192.3 MB | MuConvert + MaiAudioConvert 存了两份 |
| app\data\staging 等 | ~8 MB | 导入完成后的暂存 |

整理后：

| 项目 | 现在 | 处理方式 |
| --- | ---: | --- |
| app 程序本体（exe / dll / json） | ~1 MB | 改为**框架依赖**发布，使用本机已装 .NET 10（去掉 132 MB 运行时） |
| MaiAudioConvert | **1.8 MB**（原 118.6） | 改为框架依赖发布（AcbCore + NAudio + 运行时共享本机 .NET 10） |
| 封面 assets | 45.8 MB | 保留（1562 张离线封面，是现在最大的单项） |
| MuConvert | 73.7 MB | 保留（第三方自包含单文件，Simai→MA2 必需；没有更小版本） |
| app\data | ~0.02 MB | 清理 staging、保留 config/manifest/logs（空清单） |
| 根目录重复 assets / vendor | 0 | 删除，统一以 `app\` 内为准；测试与构建路径已更新 |
| 封面文件数量 | **1563 → 2 个** | 1562 张封面打包成 `app\assets\jackets.zip`（45.86 MB），解决大簇浪费 |
| **整个 MaiDeck 文件夹** | **约 123 MB（82 个文件）** | 之前 616 MB；磁盘占用预计约 134 MB |

已经在一两百 MB 范围内。还能再小的话只有：把 MuConvert 也改成框架依赖（需另编译，约省 70 MB）或把封面体积压到约 20 MB；但这两项分别有兼容性与画质风险，当前没有动。

### 为什么资源管理器显示「大小 139 MB，占用空间 310 MB」？

这不是文件真有 310 MB，而是 **I: 盘是 exFAT（Ventoy），簇大小 128 KB**：

- exFAT 上每个文件至少占 1 个簇 = **128 KB**。原来 1562 张封面平均只有 ~30 KB，却各自占 128 KB → 封面「大小」45.8 MB，实际占盘约 **195 MB**；再加上一堆小源码/配置/工具文件各自按 128 KB 取整，以及目录本身也要簇 → 总占用约 310 MB。
- 已处理：把 1562 张封面合并为单个 `app\assets\jackets.zip`（45.86 MB，**1 个文件**），程序直接从 zip 里按需读取（无需解压到磁盘）；现在整文件夹只剩 **82 个文件**，预计「占用空间」≈ **134 MB**（与「大小」~123 MB 接近）。目录、源码/测试小文件与系统报告方式会带来几 MB 差异。
- 若把整个 `MaiDeck` 文件夹复制到普通 **NTFS** 盘（4 KB 簇），即使不打包占用也接近实际大小；在 exFAT 盘上则保持现在打包后的形态即可。

---

## 二、运行与数据存储

**打开 `MaiDeck\app` → 双击 `MaiDeck.exe`**（或根目录 `启动 MaiDeck.bat`）。整个 `app` 文件夹可以复制到任意位置 / 任意盘；关闭窗口即退出。

### 数据保存在哪里

- **程序数据：全部在 `app\data\` 内**（不写 C 盘根目录、不写临时目录、不写 AppData）：
  - `app\data\config.json` — 自定义游戏路径
  - `app\data\manifest.json` — 已导入自制谱清单
  - `app\data\staging\` — 解析 / 音频转码暂存（成功导入后的旧暂存已清理；新导入时会生成）
  - `app\data\logs\` — 错误 / 启动日志
- **账号数据：只有这一项在程序外**：`C:\Users\<用户名>\AppData\Roaming\MaiDeck\session.json`（`%APPDATA%\MaiDeck\session.json`）。
  - 只在勾选「记住登录」时保存 Aqua Net 访问令牌（**不保存密码**）；退出登录会删除它。AppData 的 `MaiDeck` 文件夹里只有这一个文件。
- 设置页「数据目录」会直接显示 `app\data` 的完整路径，并在下面显示账号文件路径。
- `build.bat` 会把旧的 `app\assets` / `app\vendor` / `app\data` 原样搬到新构建的 app 里；**重新构建不会丢数据、封面和转码器**。
- 可选排障环境变量：`MAIDECK_DATA_DIR`（覆盖程序数据目录）、`MAIDECK_ACCOUNT_DIR`（覆盖账号目录）、`MAIDECK_STREAMING_ASSETS`（强制游戏数据目录）、`MAIDECK_AQUA_API` / `MAIDECK_AQUA_WEB`。

### 自定义游戏路径

`app` 放在模拟器目录内（附近有 `Package`）会自动检测；**把 `app` 移到别处后，到「设置 → 游戏数据 → 自定义游戏路径」指定**：

- 可填：模拟器根目录（含 `Package`，如 `I:\maimai1.71\maimai1.71`）、`...\Package`、`...\Sinmai_Data\StreamingAssets`、`...\Sinmai_Data`，或 `...\Sinmai.exe` 路径。
- 「保存并重新检测」：校验通过后立即载入曲库（1676 首）并写入 `app\data\config.json`；填错就地报错、不改原设置。
- 「恢复自动检测」清除自定义路径。未检测到游戏时：B50 登录仍可用；示例 B50 与自制谱导入会提示先设置路径。

---

## 三、B50 查分

1. 输入 **Aqua Net 账号**邮箱 / 密码（`https://web.my-aqua.net` 的账号，不是 SEGA 账号）。
2. 登录后用与网页版相同的接口读取 `playerInfo` 与 `rating`，展示 **B50 总 Rating**（Best 35 小计 + New 15 小计）、最高 Rating、游玩次数、Best 35 / NEW 15 卡片（封面、曲名、艺术家、难度、定数、达成率、评级、单曲 Rating）与 Rating 构成条。
3. 「刷新成绩」重新拉取；「退出登录」清除会话；「先看看示例数据」离线预览（「示例数据 · 非真实成绩」横幅，总 Rating 15608）。

隐私：密码只用于登录瞬时换 token，不落盘、不写日志；勾选「记住登录」才把 token 存 `%APPDATA%\MaiDeck\session.json`；网络只访问 Aqua Net API（及你点开的网页版链接）；无遥测。当前仅支持邮箱 + 密码登录。

---

## 四、Aime 卡 · 游戏数据（实体 Aime 卡读取）

左侧新增「**Aime 卡 · 数据**」页：读取**实体 Aime 卡**的卡号，匹配 Aqua Net 账号下绑定的卡片，并展示该卡对应的游戏存档（玩家资料 / 统计 / 最近游玩 / 已游玩谱面）。

### 读取方式（页面顶部「读取实体 Aime 卡」栏）

1. **PC/SC 读卡器现场刷卡（实体卡主路径）**：点「读取实体 Aime 卡」→ 20 秒内把实体 Aime 卡平放在读卡器上。
   - 通过 Windows PC/SC（`winscard.dll`）直接读卡；协议与 [Nat-Lab/aimeio-pcsc](https://github.com/Nat-Lab/aimeio-pcsc) 相同：
     - 经典 Aime（Mifare Classic 1K）：用 Aime 密钥读 block 2，取第 6–15 字节 → 20 位十六进制卡号；
     - 新式 FeliCa（Amuse IC 等）：GET UID → 8 字节 IDm → 16 位十六进制卡号。
   - 适用于 ACR122U、SONY PaSoRi RC-S300 等 **PC/SC 智能卡读卡器**（装好驱动后出现在 Windows 读卡器列表）；按 ATR 判断卡型（同 aimeio-pcsc），未知 ATR 时两种方式都尝试；失败会显示原因（读卡器被占用 / 无卡 / ATR 等）。
2. **手动卡号**：输入游戏里「查看卡号 / アクセスコード発行．確認」显示的 **20 位（经典 Aime）或 16 位（FeliCa）卡号** → 「用卡号读取」。没有 USB 读卡器或使用手机 NFC 时可用。
3. **本机卡文件**（兼容虚拟卡 / 游戏导出的实体卡记录）：`Package\DEVICE\aime.txt`（20 位）与 `felica.txt`（16 位）。页面默认读取它们；本机 `aime.txt` 是 segatools 虚拟卡（当前卡号与账号主卡匹配），**读实体卡请用上面 1 / 2 两种方式**。

### 读取游戏数据的流程

1. 读取卡号 → `GET /api/card/list`，在当前 Aqua Net 账号的卡片里匹配卡号（大小写不敏感）。
2. 未绑定到当前账号 → 弹窗确认「绑定实体 Aime 卡 …？」；确认后 `POST /api/card/bind?accessCode=…`（等同 Aqua Net 网页版「卡片 → 绑定新卡片」）；若该卡已绑定其他账号，服务器会拒绝并显示原因。
3. 若不是账号当前「主卡」→ 临时 `POST /api/card/set?cardId=…` 切到该卡读取，**读完立即切回原主卡**（警告条会注明；不改变账号的主卡设置）。
4. 读取 `playerInfo`、`profile/export`、`statistic`、`playlog/listDetail`，展示：
   - **Aime 卡卡面**：卡号（仅首尾，如 `1360 •••• •••• 4109`）、CARD #ID、`PHYSICAL CARD` / `MASTER CARD`、绑定时间 / 最近使用时间、持卡人；
   - **玩家资料**：昵称、称号、Rating / 最高 Rating / 游玩次数、玩家 ID、ROM / 数据版本、最近 / 初次游玩时间；
   - **游玩统计**：通关、Full Combo、Full Sync、All Perfect、SSS / SSS+、已游玩谱面数；
   - **最近游玩**：曲目、难度、定数、达成率、评级、DX 分数、COMBO / SYNC、FAST/LATE、CRITICAL PERFECT / PERFECT / GREAT / GOOD / MISS 判定、Rating 变化（如 70 → 93）、NEW 标记；
   - **已游玩谱面成绩**（`profile/export.userMusicDetailList`）：全部已游玩谱面的定数、达成率、评级、DX、游玩次数。
5. 「刷新数据」按当前读取来源重新拉取（实体卡会重新匹配 / 切换并恢复原主卡）。

### 说明与限制

- 本机当前没有连接 PC/SC 读卡器（`SCardListReaders` 返回无读卡器），因此 **PC/SC 现场刷卡路径已实现但尚未在真实读卡器上验证**；已验证：无读卡器时的提示、手动卡号读取真实 Aqua Net 游戏数据、卡号匹配 / 绑定 / 主卡切换 API 与映射的 mock 测试。
- 若实体卡读卡器是 **COM 串口 / Arduino / PN532 自定义固件**（非 PC/SC 智能卡读卡器），当前不能直接读取——请告知读卡器型号 / 固件协议再接。
- 实体卡的游戏数据来自 Aqua Net 的账号存档（不是从卡芯片读出的离线存档）；未登录 Aqua Net 时只能看到本机卡号，登录后才能读取游戏数据。
- 绑定需你确认；主卡切换是临时且自动恢复。卡号仅首尾四位显示在界面上，不写入日志或磁盘数据文件（仅内存中使用并发送给你登录的 Aqua Net）。

---

## 五、自制谱导入（含包内音频自动转码）

### 支持的内容

| 类型 | 谱面 | 音频 |
| --- | --- | --- |
| **Simai 包** | `maidata.txt`（`&inote_1..6` / 7 / 8 / 0 映射），MuConvert v0.4.2 转 MA2 | 包内 `track.mp3 / wav / m4a / aac / wma` → **自动转码为 ACB/AWB**，写入 `A002\SoundData` |
| **MA2 包** | 一个或多个 `*.ma2`（`_00`..`_04` 为难度），可带 `Music.xml` | 同上 |

支持 `.zip` 或本机文件夹 / `maidata.txt` / `.ma2`（≤ 80 MB）；可点击虚线区选择、拖文件进谱面区，或粘贴本机路径后「读取本机路径」。zip 可带一层顶层文件夹。

### 导入流程

1. **解析**：在 `app\data\staging\<token>` 解包、识别、调用 MuConvert（仅 Simai）、统计音符数。此步不写游戏目录。
2. **确认**：曲名、艺术家、谱师、BPM、各难度定数（1.0–15.9）、封面预览。
3. **音源**：
   - 包内有可转码音频 → 默认「**使用谱面包内的音频：track.mp3**」，无需再挑游戏内歌曲；导入时自动转为 `A002\SoundData\music{id%10000:06}.acb/.awb`，`Music.xml` 的 `cueName.id` 指向该别名。
   - 可点「改用游戏内歌曲音源」（或包内无可转码音频）→ 搜索并选中一首游戏内歌曲，复用其音频（不复制音频文件）。
4. **导入到游戏** → 成功卡片显示新曲 ID、难度定数、音源类型；**完全退出 Sinmai 再重启**后生效。
5. **已导入的自制谱** 列表：封面、曲名、#ID、艺术家/谱师、难度定数、音源、时间；「移除」→ 确认 → 删除 A002 内登记文件（含 SoundData 音频），需重启游戏。

### 包内音频转码细节

- 解码（MP3/WAV/M4A/AAC/WMA；Windows Media Foundation，MP3 失败回退 NAudio）→ 16bit PCM → VGAudio 编码 HCA → 用 `nopreview.acb` 模板经 Xv2CoreLib（AcbCore）写入 `ACB` + `AWB`（与 MaiChartManager `SetAudio` 同一路线）。
- `&first`（秒）：从音频开头裁剪 `&first` 秒对齐谱面（`padding = -first`；本次测试为 0.02 s）。
- `&bpm` 缺失 → 自动取谱面开头 `(BPM)`（`(92.5)` → 92.5）并提示确认；`Music.xml` 的 BPM 为整数，四舍五入（92.5 → 93）。
- 新曲 ID 从 200001 起，避让：已存在 ID/清单 ID、官谱歌曲别名、官谱封面别名、本地 LocalAssets 别名，以及已有 `SoundData\musicXXXXXX.acb` 的别名（避免覆盖官曲音频）。本次测试占用 **#200002**（官方已有 `music000001.*`）。
- 支持格式 mp3 / wav / m4a / aac / wma（≤ 60 MB）；**不支持 ogg / flac / opus 等**，这类包请改用游戏内音源。
- 包内音频模式：`A002\SoundData\music{alias:06}.acb` + `.awb`，`cueName.id = alias`、`cueName.str = 曲名`；移除时一起删除。
- 只写 `A002`（`music\music{id}\`、`LocalAssets\`、`SoundData\`），不触碰 A000/A001、`AquaMai.toml`、存档。
- 封面保留上传格式（jpg/png），写 `LocalAssets\{id:06}.{ext}` 与别名 `{alias:06}.{ext}`；未带封面用默认封面。
- Re:MASTER（`&inote_6` 或第 5 个难度）：`subLockType=0` + `subEventName.id=1`；否则 `subLockType=1` + `subEventName.id=0`。版本 1.71 / MAGiCAL（`version 27000`，AddVersion 27）。
- 导入失败回滚本次新建 A002 文件；移除只删清单登记且位于 A002 内的文件。
- 限制：不处理 PV/视频（`movieName=0`）；不处理 `&demo_seek`；仅标准 5 难度（不支持宴会场/双人 L/R 谱）。

### 本次 `track.zip` 实测（2026-12-18）

`C:\Users\linho\Desktop\track.zip`（2.69 MB）→ `maidata.txt` + `track.mp3` + 微信图片 jpg。

- 解析：**99 Glooms / Sta / 谱师 TLewe / `&inote_5` → MASTER 14.6 / 999 音符**；封面自动识别（740×740 jpg）。
- 缺 `&bpm` → 自动读谱面开头 `(92.5)`；Music.xml 写 93（带 warning）。
- 音频：`track.mp3` → `music000002.acb` + `.awb`（HCA，约 164.4 秒；回解码验证正常）。
- 分配 ID **#200002**（跳过 200001：其音频别名 000001 已被官方 SoundData 占用）。
- 写入真实 `A002`：`music\music200002\Music.xml`、`200002_03.ma2`、`LocalAssets\200002.jpg` & `000002.jpg`、`SoundData\music000002.acb` & `.awb`。
- 结果：`cueName.id = 2`、`cueName.str = 99 Glooms`、BPM 93、MASTER 14.6、999 音符、音源=包内音频。**重启 Sinmai 后**在选曲里找「99 Glooms」（maimai 分类 / MAGiCAL 或搜索）；可在「自制谱导入 → 已导入的自制谱」中看到并随时移除。
- 当前状态：这条测试导入已从应用里移除（`A002` 为空、`app\data\manifest.json` 为空清单、`staging` 已清）；需要时把同一个 `track.zip` 重新拖入即可再次导入。

---

## 六、测试与开发

### 开源从零构建（clean clone）

克隆后没有 `app\`，也没有第三方二进制 / 封面，按下面顺序在本机生成（需要 .NET 10 SDK + Python 3）：

```powershell
# 1) 从玩家本机游戏提取曲目封面 -> assets\jackets.zip（首次会自动 pip install UnityPy）
powershell -ExecutionPolicy Bypass -File tools\extract-jackets.ps1 -StreamingAssets "I:\maimai1.71\maimai1.71\Package\Sinmai_Data\StreamingAssets"

# 2) 下载 MuConvert（LGPL-3.0，Simai -> MA2）
powershell -ExecutionPolicy Bypass -File tools\fetch-muconvert.ps1

# 3) 构建 MaiAudioConvert（依赖 XV2-Tools/AcbCore + NAudio，见 src\MaiAudioConvert\README.md）
#    产物放入 vendor\MaiAudioConvert\，并把 nopreview.acb 模板也放进去（见 vendor\README.md）

# 4) 构建 WPF 应用，装配出 app\
build.bat
```

**增量重建**（已有 `app\`）：直接运行 `build.bat`。它会重新 publish，并从根目录 `assets\` + `vendor\` 重新装配 `app\assets`、`app\vendor`，同时**保留 `app\data`**（用户的 config / manifest / 日志）；`README.md` 同步到 `app\README.md`。构建前先关闭正在运行的 MaiDeck.exe。

**封面打包**：`assets\jackets.zip`（条目名 `{musicId % 10000:06}.jpg`，由 `tools\extract-jackets.ps1` 从玩家本机游戏生成）由 `JacketService` 直接按需读取；`assets\default_cover.png`（已提交，本项目的默认封面）。`JacketService` 顺序：游戏 `LocalAssets`（含自制曲）→ zip 内曲目封面（按 `musicId % 10000` 别名）→ 默认封面（文件夹版不联网抓图）。

**测试**（83 个，自包含；Aqua 测试使用 mock HTTP）：

```powershell
dotnet run --project tests\MaiDeck.Tests -c Release
# 83 个：AquaTests 47、AimeTests 9、ImportTests 10（含 PackageAudio_IsTranscodedToAcbAwb_AndRemovedCleanly）、
# CatalogTests 5、JacketTests 4、GamePathSettingsTests 5（含 ProgramDataIsInsideAppFolder_OnlySessionInAppData）、SessionTests 3
```

- 测试直接使用 `app\assets`、`app\vendor`（`FindAppRoot` 支持 `app\assets` 布局）；`app\` 是本机构建产物。
- 覆盖：Simai→MA2（真实 MuConvert）、MA2 包、Music.xml 字段、ID/别名冲突、失败回滚、移除、安全删除、包内 WAV→ACB/AWB 转码 / `cueName.id` / 清理、Aqua Net 登录/错误映射/B50 归一化/示例、曲库、封面、路径解析与持久化、会话、存储布局（程序数据在 app\data、账号只在 AppData）。
- UI Automation 已验证：精简版从 `app\MaiDeck.exe` 启动、B50 真实账号（Rating 93）、示例（15608）、`99 Glooms` 已导入列表（1 首）、设置页数据目录显示 `app\data` 与账号文件路径、无 .NET 自包含运行时；`MaiAudioConvert` 精简版完成真实 ACB 解码/转码验证。
- Aime 卡页实测：默认读 `DEVICE\aime.txt` → 匹配卡 #31030、Rating 93、9 次最近游玩、9 张已游玩谱面；无读卡器时点「读取实体 Aime 卡」显示未检测到 PC/SC 读卡器；手动输入实体 Aime 卡号 → `PHYSICAL CARD` 并读取真实游戏数据。
- 第三方：MuConvert v0.4.2（LGPL-3.0，见 `app\vendor\MuConvert\`）；MaiAudioConvert 基于 [XV2-Tools / AcbCore](https://github.com/MuNET-OSS/XV2-Tools)（含 VGAudio）与 NAudio（MIT），模板来自 [MaiChartManager](https://github.com/MuNET-OSS/MaiChartManager)；源码与构建说明在 `src\MaiAudioConvert\`；许可文本见 `app\vendor\MaiAudioConvert\XV2-Tools-LICENSE.txt`。
- 本工具与 SEGA / 舞萌官方无关；请仅用于你合法拥有的游戏环境与自己的账号。
