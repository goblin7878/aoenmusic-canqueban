# MuoniumPlayer for PEAK

Minecraft 版 MuoniumPlayer 的 PEAK 移植（C# / BepInEx 5 / Unity 6.3 Mono）。

- 目标游戏：PEAK（Unity 6000.3.15f1，Mono）
- Mod 加载器：BepInEx 5.4.23
- 只依赖 BepInEx + Harmony，不依赖 PEAKLib / PeakMusic / 其他音乐 mod

## 目录结构

```text
MuoniumPEAK-PEAK-port/
├─ MuoniumPEAK.slnx            一揽子构建（Core + 插件 + 3 个探测台）
├─ src/
│  ├─ MuoniumPEAK.Core/        纯逻辑，netstandard2.1，零 Unity 依赖：
│  │                           网易云 weapi/eapi、搜索/直链、扫码+Cookie 登录、
│  │                           歌单/收藏/每日推荐、LRC/YRC/翻译解析、队列、缓存、本地音源
│  └─ MuoniumPEAK/             BepInEx 插件：Unity 音频、F8 多页面板、封面、
│                              灵动岛、面板歌词、世界空间歌词（TMP SDF）、Photon 一起听
├─ tools/
│  ├─ NetEaseProbe/            网易云链路探测台（搜索、直链、扫码、歌单）
│  ├─ PlaybackProbe/           队列 / 缓存 / 播放逻辑探测台
│  ├─ LocalProbe/              本地音源探测台
│  ├─ deploy.ps1               构建并部署到 <游戏>/BepInEx/plugins/MuoniumPEAK/
│  ├─ package.ps1              Release 构建 + 组装 + 打 zip 到 dist/
│  └─ inspect-refs.ps1         检查产物程序集引用
├─ docs/
│  ├─ PORT-PLAN.md             分层映射、里程碑、已验证机制与现场修正记录
│  ├─ 安装说明.md
│  └─ 配置说明.md              全部配置项与默认值
└─ dist/
   ├─ MuoniumPlayer-PEAK-0.1.0.0/   可直接覆盖到游戏根目录的成品（BepInEx/...）
   └─ MuoniumPlayer-PEAK-0.1.0.0.zip
```

## 构建

```powershell
dotnet build MuoniumPEAK.slnx
```

## 部署到游戏

```powershell
powershell -ExecutionPolicy Bypass -File tools\deploy.ps1 -PeakDir "F:\SteamLibrary\steamapps\common\PEAK"
```

部署前先退出游戏（DLL 被占用时复制会失败）。

## 打包

```powershell
powershell -ExecutionPolicy Bypass -File tools\package.ps1
```

产物在 `dist/`（目录 + zip）。

## 游戏侧文件位置（重装或清理时看这里）

| 路径 | 内容 |
| --- | --- |
| `BepInEx/plugins/MuoniumPEAK/` | `MuoniumPEAK.dll`、`MuoniumPEAK.Core.dll`、`QRCoder.dll` |
| `BepInEx/config/com.muonium.peakmusic.cfg` | 全部配置（面板键、音源、世界歌词所有参数） |
| `BepInEx/config/MuoniumPEAK/music_auth.json` | 网易云凭据（cookie） |
| `BepInEx/config/MuoniumPEAK/cache/` | 在线音频下载缓存 |
| `BepInEx/config/MuoniumPEAK/local/` | 本地音乐目录（自己放 mp3 等） |

卸载：删掉上表三项（插件目录、配置目录、cfg）即可，游戏其余文件不受影响。

## 现状说明

- 本目录是完整源码 + 成品包；游戏目录里原先安装的插件、配置、缓存与凭据已按使用者的要求清除。
- 未实测项、已知取舍与每次现场修正见 `docs/PORT-PLAN.md` 第 5、10–13 节。