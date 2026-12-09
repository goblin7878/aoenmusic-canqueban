# MuoniumPlayer → PEAK 移植方案（P0）

> 核对日期 2026-12。事实来自本机实测；未实测项标「未确认」。

## 1 事实基线

| 项 | 实测值 | 证据 |
| --- | --- | --- |
| 游戏 | PEAK，Unity 6000.3.15f1，Mono | \`UnityPlayer.dll\` 版本、\`PEAK_Data/Managed\` |
| Mod 加载器 | BepInEx 5.4.23（winhttp/doorstop 已装，20+ 插件在跑） | \`BepInEx/core/BepInEx.dll\` 版本 |
| 网络栈 | 光子 PUN（PhotonUnityNetworking 等 7 个 dll） | \`PEAK_Data/Managed\` |
| SDK | dotnet 10.0.401 | \`dotnet --list-sdks\` |
| 插件目标框架 | netstandard2.1 | \`dotnet build\` 通过 |
| 游戏自带程序集 | System.Net.Http、Newtonsoft.Json 13.0.2、Unity.InputSystem、UnityEngine.UI、mscorlib 含 \`System.Security.Cryptography.Aes\` | Managed 目录 + 程序集字符串扫描 |
| 源 mod 规模 | 1952 个 Java 文件 / 42.8 万行 | 递归统计 |
| 源 mod UI | Skija 即时渲染 84 文件，**不可移植** | \`render/skija\` |
| 源 mod 音源 | 10 家 + LX 脚本 | README L92-143、\`core/ncm/**\` |

## 2 分层映射

| 原 Java 层 | PEAK 侧落点 | 说明 |
| --- | --- | --- |
| \`core/music/source/*\` HTTP 客户端 | \`src/MuoniumPEAK.Core/Sources/**\` | 纯 C# 重写，逐字段对照 Java |
| \`core/ncm/music/*MusicService\`（10 家） | \`Core/Sources/<provider>/**\` | 分批 |
| \`core/audio\` + JSyn/JDSP 重打包 | Unity \`AudioSource\` | P0 不搬 DSP |
| \`render/skija\` + \`core/screens/**\` | \`src/MuoniumPEAK/UI/**\` 运行时 uGUI | 完全重写 |
| \`core/lyrics3d\`、逐字歌词 | P1 | P0 仅 \`FetchLyricsAsync\` 契约 |
| \`mpparty-common\` 一起听 | P2，改用 PEAK 的 Photon PUN | 协议重新设计 |
| \`automix\`（ONNX）+ 音效 | P3 | 需 onnxruntime + 模型分发 |
| \`<tree>/compat/mc/**\`、\`mpserver-core\` | 不需要 | 单目标游戏、纯客户端 |

## 3 里程碑

- **P0（已落地，待游戏内实测）**：网易云 + 本地文件两个音源；扫码登录（含 QRCoder 失败降级）；下载缓存 → Unity 解码播放；运行时 uGUI 面板（搜索/列表/播放控制/音量/二维码）。
- **P1**：腾讯系五家（QQ、酷狗、波点、汽水、咪咕）；逐行/逐字歌词与悬浮歌词；歌单/收藏持久化；自动换源。
- **P2**：YouTube Music、B站、Spotify（无音频出口，走换源）、Apple Music；Photon 一起听。
- **P3**：AUTOMIX、音效链、3D 歌词、LX 脚本音源。

## 4 工程结构

\`\`\`text
peak/
  MuoniumPEAK.slnx                 一揽子构建（Core + Plugin + 3 个探测台）
  src/MuoniumPEAK.Core/            netstandard2.1，零 Unity：契约 + 音源 + 队列/缓存
  src/MuoniumPEAK/                 netstandard2.1，BepInEx 插件：入口、配置、音频、uGUI
  tools/{NetEase,Playback,Local}Probe/   net10.0 控制台，不开游戏即可验证
  tools/deploy.ps1                 构建 + 部署到 BepInEx/plugins/MuoniumPEAK/
  tools/inspect-refs.ps1           检查产物程序集引用
\`\`\`

契约（冻结，\`Core/Contract\`）：\`Track\`、\`StreamUrl\`、\`IMusicSource\`、\`IQrLoginSource\`、\`IMusicPlayer\`、\`IPlayerPanel\`。

## 5 P0 已验证 / 未验证

**已验证**：所有工程 0 错误构建；NetEaseProbe（搜索 10 命中、直链 206 + 8KB 真 MP3 头、二维码 PNG 360×360、QR 降级实测）；PlaybackProbe 100/100；LocalProbe 44/44；Core 层零 Unity 依赖（grep）。

**未验证（需真机）**：插件在 PEAK 内加载；F8 面板与字体/EventSystem；音频解码与出声；扫码登录端到端（802/803 未实测）；FLAC/m4a 的 \`AudioType.UNKNOWN\` 嗅探；QRCoder 在 Mono 下的类型加载。

## 6 风险与降级

| 风险 | 降级 |
| --- | --- |
| 网易云接口/签名变动 | 探测台先暴露；本地文件通道不受影响 |
| QRCoder 依赖 System.Drawing.Common（Mono 风险） | 已改为捕获 → \`QrUnavailableException\` 显示「请把 cookie 写入 music_auth.json」 |
| 匿名账号灰歌 | 45s 试听 / \`itemCode=404\` 会 WARN；扫码登录解除 |
| uGUI EventSystem 与 Input System 冲突 | 复用 \`EventSystem.current\`，缺失时 InputSystemUIInputModule → StandaloneInputModule |
| CJK 字形 | \`CreateDynamicFontFromOSFont\` 回退链 + \`LegacyRuntime.ttf\` 兜底 |
| 本地文件 >200MB | 扫描跳过并计数（未实测） |

## 7 决策记录

1. 分阶段移植，每阶段可玩；不做一次性对称移植。
2. 全新独立插件（\`com.muonium.peakmusic\`），只依赖 BepInEx + Harmony。
3. P0：在线搜索播放 + 极简面板；游戏内扫码登录；运行时 uGUI；下载到缓存再交 Unity 解码。
4. 十家音源全部纳入但分批；LX 脚本不纳入（P3 可选）。
5. 工程放当前目录 \`peak/\`（当前目录不是 git 工作副本）。
6. 本地文件**不进缓存**（不二次落盘）；本地文件缺失抛 \`FileNotFoundException\`，不退回网络路径。

## 8 游戏内机制（反编译 Assembly-CSharp 得到，已落地）

### 8.1 光标与角色输入闸门

```text
GUIManager.UpdateWindowStatus()        // 每帧遍历 MenuWindow.AllActiveWindows
   ├─ showCursorWhileOpen → windowShowingCursor
   │     └─ CursorHandler.Update(): 否则每帧强制 Locked + visible=false
   └─ blocksPlayerInput  → windowBlockingInput（+ lastBlockedInput 帧窗口）
         └─ Character.CanDoInput() = false
               └─ CharacterMovement: input.Sample(false) → ResetInput() → lookInput = 0
```

实现：`UI/GameInputGate.cs` 注册一个 `PeakMenuWindow : MenuWindow`（`blocksPlayerInput=true`、`showCursorWhileOpen=true`、`openOnStart=false`）到公开静态表 `MenuWindow.AllActiveWindows`。
因为 `MenuWindow.Open()/Close()` 是 Assembly-CSharp 的 `internal`，跨程序集直接调用非法，所以只操作列表而不调用它们——效果等价于游戏自己的窗口开关，无需 Harmony 补丁。

### 8.2 登录的两条通道

- 扫码：`/weapi/login/qrcode/unikey` + `client/login`，状态 800/801/802/803 与 Java `QrLoginState` 一致（801/800 已实测）。
- `8821` = 网易**风控**码（仓库 `mpserver-core/.../NeteaseTokenApi.java:100` 有同类记录），不是状态机成员；出现在手机扫码确认之后。
- 兜底：`Contract/ICookieLogin` + 面板「粘贴 cookie 或 MUSIC_U」入口，写入 `BepInEx/config/MuoniumPEAK/music_auth.json` 并即时生效，绕过扫码链路。

### 8.3 已踩到/未实测清单

| 项 | 状态 |
| --- | --- |
| 面板不出光标、界面被鼠标拖动 | 已修（8.1），待真机复验 |
| 扫码 8821 | 已加可重试 + 脱敏诊断日志 + cookie 兜底 |
| FLAC/m4a 的 `AudioType.UNKNOWN` 嗅探 | 未实测 |
| QRCoder 在 Mono 下的类型加载 | 已有降级路径，未实测 |
| 802/803 扫码成功链路 | 未实测（需真手机扫） |

## 9 「最大限度复刻」路线图（M1–M7）

原 mod 的可视化层规模（实测）：`core/screens/ncm` **234 个文件**（`NCMScreen` 158KB、`panels/NavigateBar` 199KB、`panels/HomePanel` 142KB、`MusicLyricsPanel` 118KB、`IslandSearchOverlay`/含灵动岛）、`core/lyrics3d` **24 个文件**、`mpparty-common` **27 个文件**。这是重写量级，不是移植量级；下面按「能等价 / 只能近似 / 不迁移」标注每个里程碑的保真度。

| 里程碑 | 内容 | 保真度 | 说明 |
| --- | --- | --- | --- |
| **M1 播放器外壳** | 顶栏 + 首页 + 搜索 + 播放页 + 歌词页 + 设置入口，多页框架 | 等价（布局与功能） | Skija 的绘制细节（模糊、取色、动效曲线）用 uGUI/着色器近似 |
| **M2 歌词引擎** | LRC / 翻译 / 逐字 yrc 解析；面板内滚动歌词 + 全屏歌词页 | 解析等价；渲染近似 | 原版有 12+ 种歌词渲染器（Cadenza/Cappella/Fume/Apple/Diorama/Sonnet…），逐个重建不现实，先做 2 种 |
| **M3 灵动岛** | 顶部胶囊：正在播放/进度/点开展开（搜索 + 切歌） | 等价 | 原版 `IslandSearchOverlay` + automix island 渲染 |
| **M4 3D 世界歌词** | 世界空间歌词牌，跟随摄像机、按距离衰减 | 近似 | 原版 `core/lyrics3d` 24 文件（字形图集、轨迹画布、多种 motion）；PEAK 里用 Quad+TMPro/Canvas 世界空间重建，风格取其形 |
| **M5 一起听** | 房间、成员、房主广播（歌名/直链/进度）、客户端跟随 | 协议重设计 | 原版是自建 TCP/局域网房间（`mpparty-common`）；PEAK 有 Photon PUN，改走 Photon 房间属性/RPC，**不是 1:1** |
| **M6 音源 10 家** | 腾讯系五家 → 海外四家（YouTube/B站/Spotify/Apple） | 等价（接口层） | 各家签名/登录逐家核实 |
| **M7 音效与 AUTOMIX** | 蝰蛇音效链、场景声学、HRTF、ONNX 节拍/分轨混音 | 近似/部分不做 | 原版依赖 JSyn/JDSP 与 ONNX 模型；Unity 侧需自建 DSP 链，AUTOMIX 需 onnxruntime + 模型分发 |

**不做一比一的部分，先说清**：Minecraft 专有的世界注入、Skija 绘制管线、Java DSP 重打包、原版设置项 200+ 条的全量语义。

## 10 M1–M3 落地记录（可对照实现）

| 里程碑 | 落点 | 已验证 | 未验证 |
| --- | --- | --- | --- |
| M1 多页外壳 | `UI/PlayerPanel.cs`（壳/页签/HUD 层）+ `UI/Pages/{Home,Search,Play,Lyrics,Settings}Page.cs` | 构建 0/0；页面隔离与切页不销毁播放器（静态） | 实际渲染与点击手感 |
| M2 歌词 | `Core/Lyrics/{LrcParser,YrcParser,LyricsParser}.cs`、`Core/Sources/NetEaseLyrics.cs`、`UI/Lyrics/LyricsView.cs` | 7 组解析用例 + 3 首真实曲目（67/46/71 行，含逐字） | 渲染与滚动跟随 |
| M3 灵动岛 | `UI/Island/{IslandWidget,IslandExpandedPanel,IslandCapsule,IslandTransition}.cs` | 构建 0/0；两态结构与事件/释放路径（静态） | 展开动画与点击 |

**关键实现事实**

1. 网易云歌词必须带 `yv=-1`，否则响应里没有 `yrc`（`tlyric.error=0` 但 `lyric=""`）——实测得出，已写入 `NetEaseLyrics`。
2. 歌词与音源共享同一个 `NetEaseApiCore`（`NetEaseSource.Lyrics` 懒加载），因此登录态能解锁会员歌词。
3. `IMusicPlayer.SeekTo` 支持「解码未完成时的挂起 seek」，语义为最后一次点击获胜。
4. 岛的 tick 挂在 canvas 根的 `IslandDriver` 上，窗口 `Hide` 后仍刷新；岛不在窗口层级里，`Destroy` 顺序保证「先断帧回调 → 再销毁岛 → 再销毁 canvas」。

**已知行为（有意）**

- 游玩中光标锁定，灵动岛只显示不可点；要点它先 F8 开面板（光标解锁、输入闸门生效）。不常驻注册输入闸门，避免永久锁死角色输入。
- 岛展开时的全屏 scrim 位于 HUD 层，压在窗口之上：窗口与岛同时打开时，点击先被 scrim 消费直到岛收起。
- 岛的构建会顺手确保 `EventSystem` 存在（若 PEAK 尚未创建），该对象随岛 `Destroy` 释放。

## 11 点击无响应：根因与修复（IL 级证据）

`Unity.InputSystem.dll` 里 `InputSystemUIInputModule.OnEnable()` 的 IL 顺序是
`base.OnEnable() → if (HasNoActions()) AssignDefaultActions() → ResetPointers() → HookActions() → EnableAllActions()`。

**只有「一个动作都没有」时才会补 Unity 默认动作**。PEAK 的模块里已有 `submit/cancel` 之类，`HasNoActions()` 为 false，
于是 `point/leftClick/scrollWheel` 一直是 null —— 光标在、控件在、点击进不了 uGUI。

修复：`UI/UiPointerInput.cs`
- 反射读 6 个私有字段（`m_PointAction/m_LeftClickAction/m_RightClickAction/m_MiddleClickAction/m_ScrollWheelAction/m_MoveAction`），
  只补 null 或 0-binding 的那些，**从不覆盖已有动作**；
- 必须走属性 setter（内部 `SwapAction` 会重挂 performed/canceled 回调，直接写字段等于没修）；
- 绑定：`<Mouse>/position`、`<Mouse>/leftButton`、`<Mouse>/rightButton`、`<Mouse>/middleButton`、`<Mouse>/scroll`、`<Gamepad>/leftStick|dpad` + 方向键 composite；
- `EventSystemBootstrap.Release` 在 `PlayerPanel.Hide/Destroy` 调用，倒序还原原值与 enable 状态，不改 PEAK 的输入映射。

诊断：`UiPointerInput.Diagnose` 打印 8 个动作字段的 null/enabled/绑定数、`actionsAsset` 名称，以及
屏幕中心与鼠标位置的 `RaycastAll` 命中数与最上层对象——日志里 `input: diagnose …` 可直接定位是「射线不到」还是「点击没接」。

## 12 2026-12-08 现场修正记录

1. **8821 更正**：先前判断「8821 是账号级风控、代码改不动」**不成立**。在补上「每响应收割 Set-Cookie」与
   `HttpClientHandler.UseCookies=false`（Mono 默认会吞掉手工 Cookie 头）之后，**weapi + type=1 扫码即通**，用户未改任何配置。
   结论：8821 的主因是**会话 cookie 丢失**，不是协议或 type。eapi 通道（`LoginTransport=eapi`，type=3）保留为备用。
2. **点击全线失效事故**：面板在插件加载期（灵动岛构建）调用 `EventSystemBootstrap.Ensure`，PEAK 尚未建 EventSystem，
   于是自建了一个并因其 `module=<none>` 误判又追加第二个 `InputSystemUIInputModule`，导致**整个游戏的鼠标点击失效**。
   现策略：绝不创建 EventSystem、绝不添加输入模块，缺失即延迟；并清理历史遗留的 `MuoniumPEAK EventSystem`。
3. **音量**：滑条拖动依赖指针移动事件（PEAK 的指针动作配置不可控），改为 `[−] [+]` 按钮 + 滚轮 + 滑条并存。
4. **灵动岛歌词**：胶囊 48→60px，第二行显示当前歌词（二分查行、超长省略）；展开态新增「歌词」页签（整行高亮、点行 seek）。
5. **封面**：`UI/Cover/` 运行时下载 + LRU(48) 内存缓存 + in-flight 去重；Mask 九宫格圆角 + EnvelopeParent 保比例；只淘汰未在屏条目。
6. **退出登录**：`ICookieLogin.ClearCredential` → 清内存 cookie 并把空态写回 `music_auth.json`，随后自动重跑账号自检。

## 13 2026-12-08 世界歌词样式与设置页（本轮）

**目标**：白色粗正体 + 柔和外发光 + 无底板 + 主行下方译文，全部参数可在设置页调整、即时生效并写盘。

| 层 | 落点 | 做了什么 |
| --- | --- | --- |
| `WorldLyricsOptions` | `Font` | 新增首选字体字段（默认 `msyhbd.ttc`，缺失按内置链回退） |
| `WorldLyricsLine` | `RefreshStyle()` | 基类空实现；uGUI 降级路径无材质级样式 |
| `WorldLyricsTmpLine` | `ApplyTranslation(force)` / `RefreshStyle` / `SetPalette(4 色)` | 译文开关不再让 `TranslationAt` 返回 null（关掉再开能恢复）；强制刷新字号与粗斜体；译文顶点色单独写；译文渲染器跟随 `ShowTranslation` |
| `WorldLyricsView` | 白色调色板、`SetFont`、`TryRebuildSlots`、`RefreshSettings` | 已唱纯白 / 未唱亮灰白 / 白发光 / 译文灰白；换字体与「穿透、MaxLines」变化才重建行槽（新槽建成后才释放旧槽）；其余参数只刷样式与布局 |
| `Config` | 12 个新键 | `LineGap/Drift/MinDistance/WidthFraction/SideWidthFraction/VerticalOffset/MaxLines/NextLineAlpha/MaxPlayerDistance/FadeStart/FadeEnd/FadeSeconds` |
| `PlayerPanel` | 全量映射 + 回调 | `ApplyWorldLyricsOptions` 读完所有键后调 `view.RefreshSettings()`，并同步总开关可见性 |
| `SettingsPage` | `ScrollRect` 滚动页 | 账号区（二维码 / cookie / 退出 / 自检）原样保留；世界歌词分五组：显示、字号与排版、位置与距离、发光与描边、动效与遮挡 |

**有意取舍**

1. 数值项一律用 `[−] 值 [＋]`，不用滑条——PEAK 的 pointer 模块不保证持续拖动事件（音量滑条的同一结论），按钮是唯一稳定通道。
2. 设置项每次改动都 `Config.Save()` + `ApplyWorldLyricsOptions()`，即改即见、重启保持。
3. `MaxLines` 与 `AlwaysOnTop` 属于结构性参数，改动会重建三个行槽；字号/发光等不重建，避免拖动数值时闪。

**已实测**：整解 `dotnet build` 0 警告 0 错误；部署 `MuoniumPEAK.dll` 280064 字节（SHA-256 `771b5031…42fd`），与 Release 产物一致。

**未实测**：游戏内视觉观感（白色/发光/译文比例）、字体切换耗时、TMP `GLOW_ON`/`OUTLINE_ON` 变体是否被 strip。

### 13.1 2026-12-08 追加：退场时序与发光 shader

1. **逐句退场不重叠**：旧的「换行后再让旧行交叉淡出 250ms」已删除（`StartOutgoing` 与 `_outgoing` 的逐帧推进）。现在一行只在**自己的时间轴里**退场：
   - 有显式 `EndMs` 且后面有空档：`EndMs` 之后淡出，窗口最多铺到下一句起点；
   - 行尾就是下一句起点（普通 LRC 常态）：淡出压在这一行最后 `min(420ms, 行长 45%)` 内；
   - 换行点那一刻旧行 alpha 已为 0，屏幕上不会同时出现两句。尾行的 `IndexAt` 收尾也延后到 `EndMs + 420ms`，让最后一句也有渐隐。
2. **发光材质换 shader**：字体资产材质是 `TextMeshPro/Mobile/Distance Field`，没有 `_GlowColor`，发光一直静默不渲染。现在只把**发光副本**那一份材质切到 `TextMeshPro/Distance Field`（重挂图集），创建日志新增 `glow shader native/upgraded/...`；`through-terrain` 日志也会打印真实原因（之前把子方法的原因丢了，恒为 `off`）。
3. **逐词拼句 + 默认不显示预告行**：`NextLineAlpha` 默认从 0.78 改为 0。预告行会把下一句整句提前亮出来，导致每一句看起来都是「直接整句出现」；关掉后只剩当前句，按 yrc 逐词淡入拼成整句。
4. **译文间距**：主行以前被放进「MaxLines × 1.3 字高」的整块行带里垂直居中，一句话只占一行时上下各留半行空白，译文被推到整块行带下面。现在主行高度按**真实折行数**（`textInfo.lineCount`）算，译文带紧贴其下；行带总高也改为 `MaxLines` 行正文 + 译文带（以前固定 2.6 字高，`MaxLines` 调大不生效、长句会被省略号裁掉）。
