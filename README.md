# RIALTO

> **Native Windows 4K private cinema for Quark & 115 cloud drives, built with pure WPF and `libmpv` GPU hardware decoding.**

**RIALTO** 是一款面向 Windows x64 的纯原生双网盘私人影院桌面端。它不依赖 Electron、浏览器内核或 Node.js 运行时，直接对接你的**夸克网盘**与 **115 网盘**——你只需像平时一样把影视资源转存到网盘，RIALTO 会自动完成片名解析、剧集归类，并**全自动同步高清海报、4K 全幅剧照、透明片名 Logo、评分简介、演职人员头像与外挂字幕**，配合内置 4K 原画直链引擎与 `libmpv` 硬解播放器，在家用电脑上获得影院级点播体验。

---

## 界面预览

### 首页全景海报墙与继续观看
![RIALTO 首页全景海报墙](docs/preview-home.jpg)

### 电影片库海报墙与多维筛选
![RIALTO 电影片库海报墙](docs/preview-library.jpg)

### 影片详情、演职人员与 4K 片源信息
![RIALTO 影片详情页](docs/preview-detail.jpg)

### 剧集分季选集与单集剧照简介
![RIALTO 剧集选集页](docs/preview-episodes.jpg)

---

## 核心特性

### 1. 全自动海报墙与视觉资产同步（零手动配置）
无需提前手动整理文件夹、无需手动找图、也无需申请第三方 API Key。登录网盘并勾选存放影视资源的目录后，RIALTO 会自动完成整个影视库的构建与美化：

- **自动同步全套视觉与元数据**：
  - **竖版海报**：自动匹配高清海报并本地缓存，海外影片优先获取英文原版海报，华语影片保留中文海报；
  - **4K 宽幅背景剧照 & 透明片名 Logo**：自动同步影院级 16:9 高清背景剧照与透明英文片名 Wordmark（如图中 *Doctor Strange*、*John Wick: Chapter 2* 效果）；
  - **完整影片资料**：自动拉取中译片名、评分、年份、片长、国家/地区、类型标签、剧情简介、导演与主演圆框头像，以及剧集单集剧照与中文简介。
- **智能片库解析与归类**：
  - 自动识别多季剧集合集（如 S01–S10 自动整合为单部剧集并按季分页选集）、过滤预告片 / 样片 / 花絮 / 广告噪声文件；
  - 针对网盘常见的反和谐混淆文件名做了专门清洗与文件夹增强识别；
  - 文件夹蓝光原盘（`BDMV` / `VIDEO_TS`）自动折叠杂项并锁定体积最大的主视频作为正片。
- **极速增量同步与手动锁定**：
  - 本地持久化目录缓存，后续新转存电影或剧集后点击右上角「同步」，仅增量扫描变动目录，快速入库；
  - 极少数冷门影片若自动匹配不合心意，可在详情页手动搜索重匹配、切换或导入自定义背景剧照，手动核定后永久锁定，后续同步永不覆盖。

### 2. 夸克 + 115 双网盘直连与片源合并
- 同时支持 **夸克网盘** 与 **115 网盘** 扫码登录 / Cookie 登录，登录态与索引完全保存在本地；
- 同一部电影或剧集同时存在两个网盘或多个清晰度版本时，自动合并为同一张海报条目，详情页一键切换片源通道与版本，避免海报墙重复堆叠。

### 3. 4K REMUX 原画直链与零卡顿流媒体引擎
- **内置本地 Range 并发代理（`LocalStreamProxy`）**：
  - 针对 4K 高码率原画直链进行有界多线程并发预读，缓冲窗口最高动态扩展至 50 秒 / 512 MiB；
  - **急需数据块 2 秒竞速救回（Hedged Retry）**：遇到单个 CDN 节点偶发卡死或抖动时，自动在 2 秒内并发拉起备用通道竞速补位；
  - **长片直链无感自动续签**：播放 2～3 小时 4K 大片过程中如遇网盘临时直链过期（HTTP 401/403/410），后台单飞自动刷新新地址并无感续播，不中断观影；
  - **断点续播尾索引预取**：恢复观看进度时异步预取文件尾部索引（MKV Cues），大幅缩短跳转等待时间；
  - **播放期零后台抢网**：进入播放页自动暂停后台海报/剧照/分集资料拉取，全部带宽专供视频流。
- **原生 `libmpv` GPU 硬解与色彩管理**：
  - 优先启用 `gpu-next`（`libplacebo`）渲染管线 + `hwdec=auto-safe` 硬件解码，原生支持 **4K 10-bit HEVC (H.265)、H.264、AV1、VP9**；
  - 支持 **HDR10 / HDR10+ / HLG / 杜比视界（Dolby Vision P5 / P8 / P7 RPU 色调映射）** 与 **TrueHD Atmos / DTS-HD MA / DTS:X / EAC3 / FLAC** 多音轨无缝切换；
  - 按 `I` 键随时呼出**实时播放诊断 HUD**，查看起播耗时、实时码率、缓存余量、硬解状态、丢帧计数，并支持导出脱敏诊断摘要。

### 4. 全能字幕引擎与剧集偏好记忆
- **内封字幕**：原画模式下原生渲染 MKV / M2TS 内嵌的 **PGS 蓝光图形字幕、ASS/SSA 特效字幕、SRT、VobSub**；
- **云端外挂字幕自动发现**：不仅支持视频同目录与父目录，还会自动扫描剧集分季下的**独立字幕子文件夹**（例如 `外挂双语字幕/`），精准按季/集匹配并静默加载对应字幕；
- **本地字幕与微调**：支持直接将本地 `.ass / .ssa / .srt / .vtt` 拖入播放画面即时加载，支持字号缩放与 ±0.5s 时间轴同步微调；
- **按剧集独立记忆**：手动选定某部剧的音轨或字幕（如原声 + 简中 / 双语）后，后续切集自动延续该偏好；剧集末尾提供 8 秒自动连播倒计时。

### 5. 原生桌面质感与流畅体验
- **纯原生 WPF + DirectX 界面**：无浏览器外壳内存开销，启用 `.NET` 多核 JIT 冷启动加速，双击即开并配有细腻的影院级浮现动效；
- **透明悬浮视觉语言**：全透明顶部导航栏 + 液态玻璃浮动胶囊控件、全局 `Noto Sans SC` 现代字体排版、支持窗口化与真全屏无缝切换；
- **高效检索与探索**：`Ctrl + K` 全局极速搜索（支持中文、英文、拼音首字母、导演与演员检索），详情页点击任意演职人员头像可查看同库参演作品集。

---

## 支持格式

- **主流单文件封装**
  `.mkv` `.mp4` `.m2ts` `.ts` `.mov` `.avi` `.m4v` `.wmv` `.flv` `.webm` `.rmvb` `.mpg` `.mpeg` `.vob`
- **高画质电影原盘**
  - **4K UHD REMUX（单文件 `.mkv` / `.m2ts`）**：完美支持，画质与音轨无损直出；
  - **展开的 `BDMV` / `VIDEO_TS` 文件夹原盘**：自动折叠杂项并锁定体积最大的主视频正片播放；
  - *暂不支持*：蓝光交互菜单、多段无缝拼接分片原盘，以及 `.iso` 光盘镜像文件。
- **视频与色彩规格**
  H.265 / HEVC (8/10-bit)、H.264 / AVC、AV1、VP9、MPEG-2、VC-1；支持 SDR / HDR10 / HDR10+ / HLG / Dolby Vision（杜比视界）。
- **音轨格式**
  TrueHD Atmos、DTS-HD MA、DTS:X、EAC3 (DDP)、AC3、FLAC、AAC 等多音轨无缝切换。
- **字幕格式**
  内封支持 PGS 蓝光图形字幕、ASS / SSA、SRT、VobSub；网盘外挂与本地拖入支持 `.ass` `.ssa` `.srt` `.vtt`。

---

## 快速开始（Windows x64）

### 方式一：PowerShell 一行命令安装（无需 Git / 无需配置环境）

打开 Windows PowerShell，直接复制粘贴运行下面这一行即可自动下载最新版 `RIALTO`（已含 `libmpv-2.dll` 播放内核）、校验 SHA-256 完整性、解压安装并在**桌面自动生成「RIALTO」快捷方式**：

```powershell
# 默认安装到 D:\RIALTO（若无 D 盘则安装到 %LOCALAPPDATA%\RIALTO）：
irm https://raw.githubusercontent.com/GeniusNefelibata/RIALTO/main/install.ps1 | iex

# 如需自定义安装目录（例如 E:\Apps\RIALTO）：
$env:RIALTO_DIR='E:\Apps\RIALTO'; irm https://raw.githubusercontent.com/GeniusNefelibata/RIALTO/main/install.ps1 | iex
```

### 方式二：直接下载开箱即用包

前往 [GitHub Releases](https://github.com/GeniusNefelibata/RIALTO/releases/latest) 下载 `RIALTO-Windows-x64-v*.zip`，解压到任意目录（例如 `D:\RIALTO`），双击 **`RIALTO.exe`** 即可直接使用（已内置 `libmpv-2.dll` 播放内核）。

### 方式三：源码一键编译与安装

无需安装 Visual Studio 或额外 .NET SDK，直接使用 Windows 系统自带的 `.NET Framework 4.x` 编译器即可编译（可通过 `git clone` 或在页面顶部点击 **Code → Download ZIP** 下载解压源码）：

```powershell
cd RIALTO

# 默认安装到当前目录（自带 Bypass，避免 Windows 禁止运行本地脚本报错）：
powershell -ExecutionPolicy Bypass -File .\build.ps1

# 或指定任意安装目录（例如 D:\RIALTO）：
powershell -ExecutionPolicy Bypass -File .\build.ps1 -InstallDir D:\RIALTO
```

运行后会自动完成以下全部步骤：
1. 自动编译并将 **`RIALTO.exe`** 输出到当前目录（或 `-InstallDir` 指定的目录）；
2. 自动检测目标目录是否缺少播放内核，如未找到则自动从 [shinchiro/mpv-winbuild-cmake](https://github.com/shinchiro/mpv-winbuild-cmake/releases) 下载最新 Windows x64 版 **`libmpv-2.dll`** 并提取到位（已存在则跳过）；
3. 自动在**用户桌面生成「RIALTO」快捷方式**并指向安装位置，完成后直接双击桌面图标即可开看。

> 可选参数：`-InstallDir <路径>` 指定安装目录；`-NoShortcut` 跳过桌面快捷方式创建；`-SkipMpv` 离线构建跳过内核下载。
> 如果系统已允许运行脚本，也可以直接简写为 `.\build.ps1` 或 `.\build.ps1 -InstallDir D:\RIALTO`。

---

## 首次使用说明

1. **登录与自动同步**
   - 双击桌面上的 **RIALTO** 图标启动，使用夸克或 115 App 扫码登录（或粘贴 Cookie）；
   - 在设置中勾选你的网盘影视文件夹，软件会自动扫描并后台同步全套海报、4K 剧照、透明片名 Logo 与演职人员信息。
2. **关于 4K 横版背景剧照与透明英文片名 Logo 的网络说明**
   - 竖版海报、中文片名、评分与剧情简介均支持国内直连自动获取；
   - **4K 横版背景剧照**与**透明英文片名 Logo** 来源于 TMDB（`themoviedb.org`），需处于可访问 TMDB 的网络环境；
   - 如同步完成后长时间显示「正在匹配影片素材…」或未加载横版背景 / 透明 Logo，请开启代理软件的「**系统代理**」或「**TUN 模式**」，然后点击软件右上角头像 →「**素材管理**」→「**补全缺失素材**」，即可自动补齐并永久本地缓存（缓存完成后日常看片无需代理）。
3. **如果自动下载内核失败（可选手动方式）**
   - 若因网络环境或旧版 Windows 导致 `libmpv-2.dll` 自动提取失败，可手动前往 [shinchiro/mpv-winbuild-cmake](https://github.com/shinchiro/mpv-winbuild-cmake/releases) 下载 `mpv-dev-x86_64-*.7z`，解压其中的 `libmpv-2.dll` 放到与 `RIALTO.exe` 同一目录即可。
4. **绿色便携存储**
   - 所有配置、片库索引、海报剧照缓存、字幕缓存与播放进度均保存在同级 `userdata/` 目录下，不写系统注册表，拷贝整个目录即可完整迁移。

---

## 常用快捷键

| 场景 | 快捷键 | 功能 |
| --- | --- | --- |
| 浏览 | `Ctrl + K` | 打开全局极速搜索（片名 / 拼音首字母 / 演员 / 导演） |
| 浏览 | 鼠标侧键 / `Alt + ←` | 后退 / 前进并恢复滚动位置与筛选状态 |
| 播放 | `Space` / `K` | 播放 / 暂停 |
| 播放 | `←` / `→` | 快退 / 快进 10 秒 |
| 播放 | `↑` / `↓` / 鼠标滚轮 | 调节音量 |
| 播放 | `M` | 静音 / 取消静音 |
| 播放 | `F` / 双击画面 | 切换全屏 / 退出全屏 |
| 播放 | `I` | 显示 / 隐藏实时播放诊断与码率 HUD |
| 播放 | `Esc` | 关闭弹层 / 直接退出播放页返回片库 |

---

## 免责声明

RIALTO 仅作为个人云盘本地媒体管理与播放客户端，**不提供、不索引、不存储、不分发任何第三方影视资源**。请遵守所在地区法律法规及各网盘服务条款，仅用于整理和播放你个人合法持有的媒体文件。

## License

[MIT License](./LICENSE) © 2026 Nefelibata
