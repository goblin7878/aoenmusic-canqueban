using System;
using System.Collections.Generic;
using System.Reflection;
using Muonium.Peak.Core.Contract;
using Muonium.Peak.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Muonium.Peak.WorldLyrics
{
    /// <summary>
    /// 世界空间歌词牌，按 PeakMusic 的视口模型重做（.artifacts/pm/PeakMusic/PeakMusic/WorldLyricRenderer.cs）：
    ///
    /// 摆放（:1475-1549）
    ///   每行一个 Viewport(x,y ∈ 0..1) → dir = normalize(camera.ViewportToWorldPoint(vp) - camPos)
    ///   → anchor = camPos + dir * dist（:1521）→ rotation = Face(anchor, camera)（:1523/:1035-1041）
    ///   → 再按左右侧乘一个 yaw/pitch（:1528-1529）→ localScale = dist / Distance（:1549，屏幕上大小恒定）。
    /// 距离（:1482-1519）
    ///   SphereCast 探墙把距离压到墙前，再用「靠近 20 / 远离 4」的指数平滑；
    ///   探墙不依赖任何 shader 变体，是「牌在墙里 → 什么都看不见」的可靠对策。
    /// 材质
    ///   TMP 行的材质从字体资产材质克隆（图集/关键字全继承），穿透地形只在 shader 真的带 _ZTest 时才开。
    ///
    /// 一条 TMP 链上任何一步失败都整体降级到 uGUI Text + OS 字体；两条路共用同一套视口摆放。
    /// 全部成员只许在主线程调用；内部不加锁。生命周期由接线方掌握：Create 一次，Destroy 一次（幂等）。
    /// </summary>
    public sealed class WorldLyricsView
    {
        private const string RootName = "MuoniumPEAK.WorldLyrics";

        /// <summary>行带画布的排序号（只影响 uGUI 降级文本；TMP 文字是 MeshRenderer，靠 Renderer.sortingOrder）。</summary>
        private const int CanvasSortingOrder = 30000;

        /// <summary>文字挂点相对行带的深度（画布像素，负值朝相机）。TMP 文本因此永远压在同级画布内容前面。</summary>
        private const float TextDepth = -2f;

        // ---------------- 底板：已按参考视频移除 ----------------
        // 参考视频里没有黑色字幕条：文字直接浮在画面中，靠外发光从背景里跳出来。
        // 于是这里不再建 Image、不再算内边距、LayoutPlate 也不再画任何东西——只保留行带（Band）这个
        // 结构给 uGUI 降级文本当画布用。要恢复底板就只能在 Build 里重新 NewImage，别在逐帧路径里加回来。

        // ---------------- 距离与探墙（照 PeakMusic:1482-1519） ----------------

        /// <summary>探墙球半径（PeakMusic 的 0.16f）。</summary>
        private const float ProbeRadius = 0.16f;
        /// <summary>每行探墙的最短间隔（秒），PeakMusic:1486 同一数值。</summary>
        private const float ProbeInterval = 0.1f;
        /// <summary>命中距离小于它就当成「起点重叠」（自己身上/贴脸），不当作墙。</summary>
        private const float ProbeSelfHit = 0.02f;
        /// <summary>牌永远不小于「近裁剪面 + 这个余量」，否则会被近裁剪面切掉。</summary>
        private const float NearClipMargin = 0.02f;
        /// <summary>视口上飘速度与上限（秒）。</summary>
        private const float DriftSpeed = 1.5f;
        private const float DriftMaxSeconds = 3f;

        // ---------------- 逐字高亮 / 动效 ----------------

        /// <summary>
        /// uGUI 降级路径的富文本重建最小间隔：它只能靠整串富文本换色，所以限到 ≤15 次/秒。
        /// TMP 路径不用这条——它的逐词上色预算在 <see cref="WorldLyricsAnim.MaxColorUpdatesPerSecond"/>（20 次/秒）。
        /// </summary>
        private const float HighlightMinInterval = 1f / 15f;

        /// <summary>alpha 小于它就整块关掉（画布停画 + 渲染器关掉），避免空画布继续参与排序。</summary>
        private const float VisibleAlpha = 0.002f;

        /// <summary>
        /// <c>Physics.SphereCast</c> 的反射封装。
        ///
        /// 为什么要反射：Physics / RaycastHit / QueryTriggerInteraction 都在 UnityEngine.PhysicsModule 里，
        /// 而本工程 csproj 只引用了 UnityEngine、CoreModule、UIModule 等（见 MuoniumPEAK.csproj），
        /// 缺 PhysicsModule 的引用时编译器直接报 CS1069；csproj 不在本模块的改动边界内，
        /// 所以这里按签名反射一次并缓存 MethodInfo。解析失败（模块不在 AppDomain）就返回 false，
        /// 上层退回「不做墙前拉近、只用参考距离」，日志里会写明降级原因。
        /// 只在主线程调用；静态缓存一次，不重复反射。
        /// </summary>
        private static class PhysicsProbe
        {
            /// <summary>Unity 的 "Ignore Raycast" 层号；Physics.DefaultRaycastLayers 就是「除它以外的全部层」。</summary>
            private const int IgnoreRaycastLayer = 2;

            private static bool _resolved;
            private static bool _available;
            private static MethodInfo _sphereCast;
            /// <summary>Unity 6 的 RaycastHit 把 distance 暴露成属性（字段是 private 的 m_Distance）；老版本是 public 字段。两种都兼容。</summary>
            private static PropertyInfo _distanceProperty;
            private static FieldInfo _distanceField;
            /// <summary>SphereCast 第 4 个参数的 RaycastHit 类型，用来给 out 参数造一个装箱默认值。</summary>
            private static Type _hitType;
            private static object _ignoreTriggers;

            internal static bool Available
            {
                get { return _available; }
            }

            internal static void Resolve(Action<string> log)
            {
                if (_resolved) return;
                _resolved = true;
                try
                {
                    Type physics = Type.GetType("UnityEngine.Physics, UnityEngine.PhysicsModule");
                    if (physics == null)
                    {
                        Note(log, "world lyrics: UnityEngine.PhysicsModule not loaded — wall probe off, keeping the reference distance");
                        return;
                    }

                    MethodInfo[] methods = physics.GetMethods(BindingFlags.Public | BindingFlags.Static);
                    for (int i = 0; i < methods.Length; i++)
                    {
                        MethodInfo method = methods[i];
                        if (!string.Equals(method.Name, "SphereCast", StringComparison.Ordinal)) continue;

                        ParameterInfo[] parameters = method.GetParameters();
                        if (parameters.Length != 7) continue;
                        if (parameters[0].ParameterType != typeof(Vector3)) continue;
                        if (parameters[1].ParameterType != typeof(float)) continue;
                        if (parameters[2].ParameterType != typeof(Vector3)) continue;
                        if (!parameters[3].ParameterType.IsByRef) continue;
                        if (parameters[4].ParameterType != typeof(float)) continue;
                        if (parameters[5].ParameterType != typeof(int)) continue;
                        if (!parameters[6].ParameterType.IsEnum) continue;

                        Type hitType = parameters[3].ParameterType.GetElementType();
                        if (hitType == null) continue;

                        // Unity 6：RaycastHit.distance 是属性（get/set，字段是私有的 m_Distance）；老版本是 public 字段。
                        // 属性优先、字段兜底，两个都拿不到才算这个重载不可用。
                        PropertyInfo distanceProperty = hitType.GetProperty("distance", BindingFlags.Public | BindingFlags.Instance);
                        if (distanceProperty != null && !distanceProperty.CanRead) distanceProperty = null;
                        FieldInfo distanceField = distanceProperty == null
                            ? hitType.GetField("distance", BindingFlags.Public | BindingFlags.Instance)
                            : null;
                        if (distanceProperty == null && distanceField == null) continue;

                        _sphereCast = method;
                        _hitType = hitType;
                        _distanceProperty = distanceProperty;
                        _distanceField = distanceField;
                        _ignoreTriggers = Enum.ToObject(parameters[6].ParameterType, 1); // QueryTriggerInteraction.Ignore
                        _available = true;
                        break;
                    }

                    Note(log, _available
                        ? "world lyrics: wall probe ready (Physics.SphereCast via reflection, radius " + ProbeRadius.ToString("0.00")
                          + "m, every " + ProbeInterval.ToString("0.00") + "s per line)"
                        : "world lyrics: Physics.SphereCast(Vector3,float,Vector3,out RaycastHit,float,int,QueryTriggerInteraction) "
                          + "not found — wall probe off, keeping the reference distance");
                }
                catch (Exception e)
                {
                    _available = false;
                    Note(log, "world lyrics: wall probe setup failed: " + e.GetType().Name + ": " + e.Message);
                }
            }

            /// <summary>命中返回 true 并给出命中距离（米）；未命中或探针不可用返回 false。</summary>
            internal static bool SphereCast(Vector3 origin, float radius, Vector3 direction, float maxDistance,
                out float distance)
            {
                distance = 0f;
                if (!_available || _sphereCast == null || _hitType == null) return false;

                try
                {
                    // out 参数是值类型：Invoke 必须拿到一个装箱的实例（传 null 在 Unity 的 Mono 上会直接
                    // ArgumentException），调用后反射把改过的箱子写回 args[3]。
                    object hit = Activator.CreateInstance(_hitType);
                    var args = new object[]
                    {
                        origin, radius, direction, hit, maxDistance, ~(1 << IgnoreRaycastLayer), _ignoreTriggers,
                    };

                    if (!(bool)_sphereCast.Invoke(null, args)) return false;
                    object result = args[3];
                    if (result == null) return false;

                    object raw = _distanceProperty != null
                        ? _distanceProperty.GetValue(result, null)
                        : _distanceField.GetValue(result);
                    if (raw == null) return false;

                    distance = Convert.ToSingle(raw);
                    return true;
                }
                catch (Exception)
                {
                    // 反射路径出任何问题都按「没有墙」处理：宁可距离偏大，也不要因为异常让歌词不出牌。
                    return false;
                }
            }

            private static void Note(Action<string> log, string message)
            {
                if (log == null) return;
                try { log(message); }
                catch (Exception) { }
            }
        }

        /// <summary>一行歌词的整套渲染对象（行带画布 + 文本挂点）与它的摆放/动效状态。</summary>
        private sealed class Slot
        {
            internal string Name;
            /// <summary>世界摆放点：每帧由视口锚点与朝向写进来。</summary>
            internal RectTransform Root;
            /// <summary>行带画布（uGUI 降级文本用它当画布），世界尺寸跟着 Root 走。</summary>
            internal RectTransform Band;
            internal Canvas Canvas;
            internal CanvasGroup Group;
            /// <summary>TMP 文本挂点，刻意留在画布外（Canvas 会覆盖材质上的深度状态）。淡入的缩放/上移作用在这里。</summary>
            internal RectTransform TextMount;
            internal WorldLyricsLine Line;
            internal bool ThroughWallApplied;

            internal float BandWidth;
            internal float BandHeight;

            // ---------------- 动效状态 ----------------

            /// <summary>本槽固定占哪条视口带（x 0..1）。换行时一左一右交替，旧行在交叉淡化期间保持原侧。</summary>
            internal float ViewportX = -1f;
            /// <summary>相对 Options.LyricY 的纵向偏移（视口比例，负值向下）。</summary>
            internal float YOffset;
            /// <summary>最近一帧算出的行 alpha（0..1，不含全局可见度）。</summary>
            internal float LastFade;

            // uGUI 降级路径的富文本节流状态（TMP 路径不用：那是行内部的 20 次/秒顶点色预算）
            internal int AppliedSung = int.MinValue;
            internal float AppliedAlpha = -1f;
            internal float NextHighlightAt;

            // 距离状态（照 PeakMusic 的 Entry.Dist / TargetDist / NextProbe）
            internal float Dist;
            internal float TargetDist;
            internal float NextProbe;

            // 视口与冻结（Options.KeepInView=false 时用）
            internal Vector3 Viewport;
            internal float Born;
            internal bool Frozen;
            internal Vector3 FrozenPosition;
            internal Quaternion FrozenRotation;
            internal float FrozenScale = 1f;

            internal bool LoggedSelfCheck;
        }

        private readonly WorldLyricsOptions _options = new WorldLyricsOptions();

        private Action<string> _log;

        private GameObject _root;
        private RectTransform _rootRect;
        private WorldLyricsFont _font;
        private WorldLyricsDriver _driver;
        private Slot _current;
        private Slot _next;
        /// <summary>上一行：换行后留在原侧淡出+上移，新行同时从下方淡入（交叉淡化，不同时满不透明）。</summary>
        private Slot _outgoing;
        private bool _legacy;
        private bool _throughWall;
        private int _layer = -1;

        private LyricsDoc _doc;
        private int _index = -1;
        private long _positionMs;
        private bool _wantVisible;
        private bool _destroyed;
        private string _state = string.Empty;

        private float _alpha;
        private Camera _camera;
        private float _cameraProbeAt;
        private float _loggedDistance = -1f;
        private int _appliedFontPx = -1;
        private int _appliedNextPx = -1;
        private int _appliedWidth = -1;
        /// <summary>当前行槽实际用的字体文件；设置页改字体名时与它比对。</summary>
        private string _requestedFont = string.Empty;
        private bool _appliedAlwaysOnTop = true;
        private int _appliedMaxLines = 2;

        // ---------------- 参考视频的白色系调色板（不再用主题蓝） ----------------

        /// <summary>当前行已唱词：纯白。</summary>
        private static readonly Color SungColor = Color.white;
        /// <summary>当前行未唱词：亮灰白，高亮是「提亮」而不是换色。</summary>
        private static readonly Color UnsungColor = new Color(0.78f, 0.80f, 0.84f);
        /// <summary>参考视频里的白光晕，两层都用白色，强弱由 alpha（GlowStrength）控制。</summary>
        private static readonly Color GlowColor = Color.white;
        /// <summary>当前行的中文译文：略暗于主行。</summary>
        private static readonly Color TranslationCurrent = new Color(0.82f, 0.84f, 0.87f);
        /// <summary>预告行（下一句）的已唱/未唱：整体压暗，但仍是白色系。</summary>
        private static readonly Color NextSungColor = new Color(0.72f, 0.74f, 0.78f);
        private static readonly Color NextUnsungColor = new Color(0.55f, 0.58f, 0.62f);
        /// <summary>预告行的译文。</summary>
        private static readonly Color TranslationNext = new Color(0.58f, 0.61f, 0.66f);



        private WorldLyricsView()
        {
        }

        /// <summary>
        /// 建牌。成功后返回实例；建不起来（例如 Shader/字体异常）也会返回一个可用实例并在日志里说明，
        /// 免得接线方还得判空。log 可为 null。
        /// </summary>
        public static WorldLyricsView Create(Action<string> log)
        {
            var view = new WorldLyricsView();
            view._log = log;
            try
            {
                view.Build();
            }
            catch (Exception e)
            {
                view.Log("world lyrics: build failed: " + e.GetType().Name + ": " + e.Message);
                view.TearDown();
            }
            return view;
        }

        /// <summary>尺寸 / 距离 / 偏移等可调参数。改字段即可，下次帧更新生效。</summary>
        public WorldLyricsOptions Options
        {
            get { return _options; }
        }

        /// <summary>换歌词文档；null 或空文档表示「无歌词」，整块淡出。</summary>
        public void SetDocument(LyricsDoc doc)
        {
            if (_destroyed) return;
            try
            {
                _doc = doc;
                _index = -2; // 强制重算，避免换歌后 index 恰好相等而留下上一首的句子
                ApplyIndex();
                RefreshText();
            }
            catch (Exception e)
            {
                Log("world lyrics: set document failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        /// <summary>
        /// 播放进度（毫秒）。当前行索引在这里按二分找，行变化时才重写整行文本（含交叉淡化的交接）；
        /// 行内逐词进度与整块 alpha 在 Tick 里按它每帧推进，所以这里不做上色。
        /// </summary>
        public void SetPosition(long positionMs)
        {
            if (_destroyed) return;
            _positionMs = positionMs;
            ApplyIndex();
        }

        /// <summary>接线方要它出现/消失的总开关；真正的显示还要过「有歌词 / 有本地角色 / 距离够近」。</summary>
        public void SetVisible(bool visible)
        {
            if (_destroyed) return;
            _wantVisible = visible;
        }

        /// <summary>
        /// 换首选字体。先把新字体与三个新行槽建好，全部成功才替换；失败保留旧字体和旧行（不闪、不黑）。
        /// </summary>
        public void SetFont(string preferred)
        {
            if (_destroyed || _root == null) return;

            string name = preferred ?? string.Empty;
            if (string.Equals(name, _requestedFont, StringComparison.OrdinalIgnoreCase)) return;
            _requestedFont = name;

            WorldLyricsFont font = WorldLyricsFont.TryCreate(name, Log);
            if (font == null)
            {
                Log("world lyrics: font '" + name + "' unavailable, keeping the current font");
                return;
            }

            if (!TryRebuildSlots(font, true)) font.Release();
        }

        /// <summary>
        /// 把 Options 的当前值全部落到画面上（设置页每改一项调用一次）。
        /// 字体名 / 穿透 / 最大行数变化才重建行槽，其余参数只刷新样式与布局，避免拖动数值时闪。
        /// </summary>
        public void RefreshSettings()
        {
            if (_destroyed || _root == null) return;

            try
            {
                if (!string.Equals(_options.Font ?? string.Empty, _requestedFont ?? string.Empty,
                    StringComparison.OrdinalIgnoreCase))
                {
                    SetFont(_options.Font);
                }

                bool structural = _options.AlwaysOnTop != _appliedAlwaysOnTop
                    || Mathf.Max(1, _options.MaxLines) != _appliedMaxLines;
                if (structural && _font != null)
                {
                    TryRebuildSlots(_font, true);
                }

                RefreshSlotStyle(_current);
                RefreshSlotStyle(_next);
                RefreshSlotStyle(_outgoing);

                _appliedFontPx = -1;
                _appliedNextPx = -1;
                _appliedWidth = -1;
                _loggedDistance = -1f;

                AssignViewportSides();
                int fontPx;
                int nextPx;
                int widthPx;
                ComputeType(Mathf.Max(1, Screen.height), Mathf.Max(1, Screen.width), out fontPx, out nextPx, out widthPx);
                ApplyLayout(fontPx, nextPx, widthPx);
                RefreshText();

                Log("world lyrics: settings applied (font=" + (_font != null ? _font.MainFileName : "legacy")
                    + ", size=" + fontPx + "px, layout=" + _options.SideLayout
                    + ", dist=" + _options.Distance.ToString("0.00")
                    + ", glow=" + Mathf.Clamp01(_options.GlowStrength).ToString("0.00")
                    + ", translation=" + _options.ShowTranslation + ")");
            }
            catch (Exception e)
            {
                Log("world lyrics: settings apply failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private void RefreshSlotStyle(Slot slot)
        {
            if (slot == null || slot.Line == null) return;
            try
            {
                slot.Line.RefreshStyle();
            }
            catch (Exception e)
            {
                Log("world lyrics: style refresh failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        /// <summary>
        /// 用给定字体重建三个行槽（字体切换 / 穿透或最大行数变化）。
        /// 新槽全部建成后才释放旧槽；失败时释放半成品并保留旧槽。
        /// </summary>
        private bool TryRebuildSlots(WorldLyricsFont font, bool tmp)
        {
            if (font == null) return false;

            Slot current = null;
            Slot next = null;
            Slot outgoing = null;
            try
            {
                current = BuildSlot("Current", true, font, tmp);
                next = BuildSlot("Next", false, font, tmp);
                outgoing = BuildSlot("Outgoing", true, font, tmp);
            }
            catch (Exception e)
            {
                Log("world lyrics: rebuild failed (" + e.GetType().Name + ": " + e.Message
                    + "), keeping the current lines");
                ReleaseSlot(current);
                ReleaseSlot(next);
                ReleaseSlot(outgoing);
                return false;
            }

            WorldLyricsFont previous = _font;
            ReleaseSlots();
            _current = current;
            _next = next;
            _outgoing = outgoing;
            _font = font;
            _legacy = !tmp;
            _throughWall = tmp && current.ThroughWallApplied && next.ThroughWallApplied && outgoing.ThroughWallApplied;
            _appliedAlwaysOnTop = _options.AlwaysOnTop;
            _appliedMaxLines = Mathf.Max(1, _options.MaxLines);
            _appliedFontPx = -1;
            _appliedNextPx = -1;
            _appliedWidth = -1;
            _loggedDistance = -1f;

            if (previous != null && !ReferenceEquals(previous, font)) previous.Release();
            return true;
        }

        /// <summary>
        /// 销毁自建的根物体（连带两套行带画布、TMP 文本）、克隆材质，以及运行时生成的 TMP 字体资产
        /// （atlas 贴图 + material + asset）。幂等，重复调用无副作用。
        /// </summary>
        public void Destroy()
        {
            if (_destroyed) return;
            _destroyed = true;
            TearDown();
            _log = null;
        }

        // ---------------- 建牌 ----------------

        private void Build()
        {
            _root = new GameObject(RootName, typeof(RectTransform));
            UnityEngine.Object.DontDestroyOnLoad(_root);

            _rootRect = (RectTransform)_root.transform;
            _rootRect.position = Vector3.zero;
            _rootRect.rotation = Quaternion.identity;
            _rootRect.localScale = Vector3.one;

            // 字体：优先运行时生成 TMP SDF 字体资产；一份都建不起来就整体降级（日志里写清是哪一步失败的）。
            _requestedFont = _options.Font ?? string.Empty;
            _appliedAlwaysOnTop = _options.AlwaysOnTop;
            _appliedMaxLines = Mathf.Max(1, _options.MaxLines);

            _font = WorldLyricsFont.TryCreate(_requestedFont, Log);
            if (_font != null)
            {
                try
                {
                    _current = BuildSlot("Current", true, _font, true);
                    _next = BuildSlot("Next", false, _font, true);
                    _outgoing = BuildSlot("Outgoing", true, _font, true);
                    _throughWall = _current.ThroughWallApplied && _next.ThroughWallApplied
                        && _outgoing.ThroughWallApplied;
                }
                catch (Exception e)
                {
                    Log("world lyrics: TMP path failed (" + e.GetType().Name + ": " + e.Message
                        + "), releasing the font assets and falling back to uGUI Text");
                    ReleaseSlots();
                    try { _font.Release(); } catch (Exception) { }
                    _font = null;
                }
            }

            if (_font == null)
            {
                _legacy = true;
                _current = BuildSlot("Current", true, null, false);
                _next = BuildSlot("Next", false, null, false);
                _outgoing = BuildSlot("Outgoing", true, null, false);
            }

            ApplyLayer(null);

            if (_options.Occlusion) PhysicsProbe.Resolve(Log);

            int fontPx;
            int nextPx;
            int widthPx;
            ComputeType(Mathf.Max(1, Screen.height), Mathf.Max(1, Screen.width), out fontPx, out nextPx, out widthPx);
            ApplyLayout(fontPx, nextPx, widthPx);

            _driver = _root.AddComponent<WorldLyricsDriver>();
            _driver.View = this;

            Log("world lyrics: " + (_font != null
                    ? "TextMeshPro (3D) on two camera-free slots, runtime SDF font '" + _font.Description + "'"
                    : "uGUI Text fallback with the OS font '" + UiFontProvider.Name + "' (TMP font unavailable)")
                + ", layout " + _options.SideLayout
                + ", reference distance " + _options.Distance.ToString("0.00") + "m"
                + ", through-terrain " + (_throughWall ? "on" : "off (wall-clamp)")
                + ", occlusion probe " + (_options.Occlusion ? "on" : "off"));
        }

        /// <summary>
        /// 建一个行槽：世界摆放点 Root → 行带画布 Band（Canvas + CanvasGroup + 底板）+ 文本挂点 TextMount。
        /// TMP 文本挂在 TextMount 上（画布外），uGUI 降级文本挂在 Band 上（必须在画布内才会被画）。
        /// </summary>
        private Slot BuildSlot(string name, bool isCurrent, WorldLyricsFont font, bool tmp)
        {
            var slot = new Slot();
            slot.Name = name;
            slot.Born = Time.unscaledTime; // 上飘计时从建牌开始算，别让第一行一出生就飘到上限

            var slotGo = new GameObject("Slot." + name, typeof(RectTransform));
            slot.Root = (RectTransform)slotGo.transform;
            slot.Root.SetParent(_rootRect, false);
            slot.Root.localPosition = Vector3.zero;
            slot.Root.localRotation = Quaternion.identity;
            slot.Root.localScale = Vector3.one;

            var bandGo = new GameObject("Band", typeof(RectTransform));
            slot.Band = (RectTransform)bandGo.transform;
            slot.Band.SetParent(slot.Root, false);
            slot.Band.anchorMin = new Vector2(0.5f, 0.5f);
            slot.Band.anchorMax = new Vector2(0.5f, 0.5f);
            slot.Band.pivot = new Vector2(0.5f, 0.5f);
            slot.Band.localPosition = Vector3.zero;
            slot.Band.sizeDelta = Vector2.zero;

            slot.Canvas = bandGo.AddComponent<Canvas>();
            slot.Canvas.renderMode = RenderMode.WorldSpace;
            slot.Canvas.pixelPerfect = false;
            slot.Canvas.sortingOrder = CanvasSortingOrder;

            slot.Group = bandGo.AddComponent<CanvasGroup>();
            slot.Group.alpha = 0f;
            slot.Group.interactable = false;
            slot.Group.blocksRaycasts = false; // 世界牌永不截获射线

            // 底板（黑色半透明 Image + 九宫格圆角）已按参考视频整块删除：这里不再 NewImage。
            // 行带画布留着，是因为 uGUI 降级文本必须在画布内才会被画；TMP 文本走 TextMount（画布外）。
            if (tmp)
            {
                slot.TextMount = UiFactory.NewRect("TextMount", slot.Root);
                slot.TextMount.anchorMin = new Vector2(0.5f, 0.5f);
                slot.TextMount.anchorMax = new Vector2(0.5f, 0.5f);
                slot.TextMount.pivot = new Vector2(0.5f, 0.5f);
                slot.TextMount.sizeDelta = Vector2.zero;
                slot.TextMount.localPosition = new Vector3(0f, 0f, TextDepth);

                Shader throughWall = null;
                if (_options.AlwaysOnTop)
                {
                    throughWall = WorldLyricsTmpLine.ResolveThroughWallShader(Log);
                }
                else
                {
                    Log("world lyrics: through-terrain disabled by Options.AlwaysOnTop=false; depth test stays and the "
                        + "wall-clamp distance handles occlusion");
                }

                WorldLyricsTmpLine line = WorldLyricsTmpLine.Create(name, slot.TextMount, font, throughWall,
                    Mathf.Max(1, _options.MaxLines), _options, Log);
                if (line == null) throw new InvalidOperationException("TMP line '" + name + "' could not be created");

                slot.Line = line;
                slot.ThroughWallApplied = line.ThroughWallApplied;
                if (isCurrent) line.SetPalette(SungColor, UnsungColor, GlowColor, TranslationCurrent);
                else line.SetPalette(NextSungColor, NextUnsungColor, GlowColor, TranslationNext);
            }
            else
            {
                WorldLyricsLegacyLine line = WorldLyricsLegacyLine.Create(name, slot.Band, Log);
                if (line == null) throw new InvalidOperationException("legacy line '" + name + "' could not be created");

                slot.Line = line;
                if (isCurrent) line.SetPalette(SungColor, UnsungColor);
                else line.SetPalette(NextSungColor, NextUnsungColor);
            }

            return slot;
        }

        // ---------------- 每帧 ----------------

        /// <summary>LateUpdate 里的逐帧入口：摆放、缩放、淡入淡出，外加一次性的自检快照。</summary>
        internal void Tick()
        {
            if (_destroyed || _root == null) return;

            Camera cam = ResolveCameraCached();
            if (cam == null)
            {
                NoteState("no-camera", "world lyrics: no camera yet (boot / loading), hidden");
                Fade(0f, Time.unscaledDeltaTime);
                return;
            }

            Transform camTransform = cam.transform;
            float reference = ReferenceDistance(cam);
            int screenHeight = Mathf.Max(1, Screen.height);
            int screenWidth = Mathf.Max(1, Screen.width);
            float halfFovRad = Mathf.Clamp(cam.fieldOfView, 1f, 179f) * 0.5f * Mathf.Deg2Rad;
            // 参考距离上「1 画布像素」等于多少世界单位。字高按画布像素给，再乘 dist/Distance，
            // 于是屏幕上的字高与距离无关（等价于 PeakMusic:1549 的 localScale = 1 * Dist / Distance）。
            float unitAtReference = (2f * reference * Mathf.Tan(halfFovRad)) / screenHeight;

            float distance = Place(_current, cam, camTransform, reference, unitAtReference);
            Place(_next, cam, camTransform, reference, unitAtReference);
            Place(_outgoing, cam, camTransform, reference, unitAtReference);

            // 距离变了才记一行：既是「遮挡对策到底生效没有」的现场证据，也不会每帧刷日志。
            if (_loggedDistance < 0f || Mathf.Abs(distance - _loggedDistance) > 0.05f)
            {
                _loggedDistance = distance;
                Log("world lyrics: board at " + distance.ToString("0.00") + "m (reference " + reference.ToString("0.00")
                    + "m), camera near clip " + cam.nearClipPlane.ToString("0.00") + "m, through-terrain "
                    + (_throughWall ? "on" : "off (wall-clamp)")
                    + ", next line " + (_next != null ? _next.Dist.ToString("0.00") + "m" : "n/a"));
            }

            int fontPx;
            int nextPx;
            int widthPx;
            ComputeType(screenHeight, screenWidth, out fontPx, out nextPx, out widthPx);
            if (fontPx != _appliedFontPx || nextPx != _appliedNextPx || widthPx != _appliedWidth)
            {
                ApplyLayout(fontPx, nextPx, widthPx);
            }

            Fade(TargetAlpha(cam), Time.unscaledDeltaTime);
            AnimateSlots();
            LogSelfCheck(cam, camTransform);
        }

        /// <summary>
        /// 摆一行：视口 → 方向 → 墙前夹紧 → 平滑 → 锚点 → 朝向 + 左右倾斜 → 缩放。返回最终距离。
        /// 逐行照 PeakMusic:1475-1549 的顺序。
        /// </summary>
        private float Place(Slot slot, Camera cam, Transform camTransform, float reference, float unit)
        {
            if (slot == null || slot.Root == null) return reference;

            Vector3 camPos = camTransform.position;
            Vector3 viewport = ViewportPoint(slot);
            slot.Viewport = viewport;

            Vector3 direction = cam.ViewportToWorldPoint(new Vector3(viewport.x, viewport.y, reference)) - camPos;
            if (direction.sqrMagnitude < 0.0001f) direction = camTransform.forward;
            else direction.Normalize();

            float distance = ResolveDistance(slot, camPos, direction, cam, reference);
            Vector3 anchor = camPos + direction * distance;

            Quaternion rotation = Face(anchor, cam);
            float yaw = Mathf.Clamp(_options.Yaw, 0f, 45f);
            float pitch = Mathf.Clamp(_options.Pitch, -45f, 45f);
            if (yaw > 0.01f || Mathf.Abs(pitch) > 0.01f)
            {
                // PeakMusic:1528-1529 的同一构成：左侧 -1、右侧 +1，局部 yaw 外翻 + 固定 pitch。
                float side = viewport.x < 0.5f ? -1f : 1f;
                rotation = rotation * Quaternion.Euler(pitch, side * yaw, 0f);
            }

            float scale = distance / reference * unit;

            if (!_options.KeepInView && slot.Frozen)
            {
                anchor = slot.FrozenPosition;
                rotation = slot.FrozenRotation;
                scale = slot.FrozenScale;
            }
            else
            {
                slot.FrozenPosition = anchor;
                slot.FrozenRotation = rotation;
                slot.FrozenScale = scale;
                slot.Frozen = true;
            }

            slot.Root.SetPositionAndRotation(anchor, rotation);
            slot.Root.localScale = new Vector3(scale, scale, scale);
            return distance;
        }

        /// <summary>
        /// 一行的视口坐标：横向带由槽自己记着（左右交替 / 都在左边 / 居中），纵向 = LyricY + 槽的偏移 + 出生后上飘，
        /// y 最后夹在 0.2..0.8（PeakMusic:1467）。横向交替让当前行一左一右出现，与参考视频一致。
        /// </summary>
        private Vector3 ViewportPoint(Slot slot)
        {
            float y = Mathf.Clamp(_options.LyricY, 0.1f, 0.9f);
            if (_options.SideLayout == WorldLyricsSideLayout.Center)
            {
                y += Mathf.Clamp(_options.VerticalOffset, -0.4f, 0.4f);
            }
            if (slot != null)
            {
                y += slot.YOffset;
                y += DriftOf(slot);
            }
            y = Mathf.Clamp(y, 0.2f, 0.8f);

            float x = slot != null ? slot.ViewportX : -1f;
            if (x < 0f) x = DefaultViewportX(slot);
            return new Vector3(Mathf.Clamp01(x), y, 0f);
        }

        /// <summary>还没算过侧别时（建牌到第一行之间）的兜底横向位置。</summary>
        private float DefaultViewportX(Slot slot)
        {
            float side = Mathf.Clamp(_options.SideX, 0.05f, 0.45f);
            switch (_options.SideLayout)
            {
                case WorldLyricsSideLayout.LeftOnly:
                    return side;
                case WorldLyricsSideLayout.Center:
                    return 0.5f;
                default:
                    bool currentLeft = (_index & 1) == 0;
                    bool left = ReferenceEquals(slot, _current) ? currentLeft : !currentLeft;
                    return left ? side : 1f - side;
            }
        }

        /// <summary>
        /// 换行时给两个槽分配横向带：当前行左右交替（偶数行左、奇数行右），下一行永远占另一侧——
        /// 于是「下一行变成当前行」时位置正好接上，不用横向位移。旧行（_outgoing）保留自己原来那一侧。
        /// </summary>
        private void AssignViewportSides()
        {
            float side = Mathf.Clamp(_options.SideX, 0.05f, 0.45f);
            float gap = Mathf.Clamp(_options.LineGap, 0.02f, 0.5f);

            float currentX;
            float nextX;
            switch (_options.SideLayout)
            {
                case WorldLyricsSideLayout.LeftOnly:
                    currentX = side;
                    nextX = side;
                    break;
                case WorldLyricsSideLayout.Center:
                    currentX = 0.5f;
                    nextX = 0.5f;
                    break;
                default:
                    bool currentLeft = (_index & 1) == 0;
                    currentX = currentLeft ? side : 1f - side;
                    nextX = currentLeft ? 1f - side : side;
                    break;
            }

            if (_current != null)
            {
                _current.ViewportX = currentX;
                _current.YOffset = 0f;
            }
            if (_next != null)
            {
                _next.ViewportX = nextX;
                _next.YOffset = -gap;
            }
        }

        private float DriftOf(Slot slot)
        {
            float drift = Mathf.Clamp(_options.Drift, 0f, 0.15f);
            if (drift <= 0.0001f || slot == null) return 0f;
            float age = Mathf.Clamp((Time.unscaledTime - slot.Born) * DriftSpeed, 0f, DriftMaxSeconds);
            return age * drift;
        }

        /// <summary>参考距离：Options.Distance 夹到 0.4..12，并且不超过相机远裁剪面的一半。</summary>
        private float ReferenceDistance(Camera cam)
        {
            float value = Mathf.Clamp(_options.Distance, 0.4f, 12f);
            float far = cam != null && cam.farClipPlane > 0f ? cam.farClipPlane : 1000f;
            return Mathf.Min(value, far * 0.5f);
        }

        /// <summary>
        /// 距离：探墙（0.1s 一次）→ 指数平滑（靠近 20 / 远离 4，PeakMusic:1507-1519）→ 不小于「近裁剪面 + 余量」。
        /// 探墙只需要一次 SphereCast：PeakMusic 还有一条 <c>CheckSphere(0.3f)</c> 把距离压到 0.85m，
        /// 那个半径会把「相机贴在角色碰撞体里」当成贴墙，导致牌被永久钉在近裁剪面内侧——这里刻意不做。
        /// </summary>
        private float ResolveDistance(Slot slot, Vector3 camPos, Vector3 direction, Camera cam, float reference)
        {
            float target = reference;

            if (_options.Occlusion)
            {
                float now = Time.unscaledTime;
                if (now >= slot.NextProbe)
                {
                    slot.NextProbe = now + ProbeInterval;
                    target = ProbeDistance(camPos, direction, reference);
                    slot.TargetDist = target;
                }
                else if (slot.TargetDist > 0.01f)
                {
                    target = slot.TargetDist;
                }
            }

            if (slot.Dist <= 0.01f)
            {
                slot.Dist = target;
            }
            else
            {
                float rate = target < slot.Dist ? 20f : 4f;
                slot.Dist = Mathf.Lerp(slot.Dist, target, 1f - Mathf.Exp(-rate * Time.unscaledDeltaTime));
                if (Mathf.Abs(slot.Dist - target) < 0.01f) slot.Dist = target;
            }

            float floor = Mathf.Max(Mathf.Clamp(_options.MinDistance, 0.1f, 1f), cam.nearClipPlane + NearClipMargin);
            return Mathf.Max(floor, slot.Dist);
        }

        /// <summary>
        /// 墙前拉近：SphereCast 命中就压到墙前（PeakMusic:1487-1495 的同一算法）；命中距离太小视为起点重叠
        /// （相机贴在自己身上），按没命中处理。
        /// </summary>
        private float ProbeDistance(Vector3 camPos, Vector3 direction, float reference)
        {
            float hitDistance;
            if (!PhysicsProbe.SphereCast(camPos, ProbeRadius, direction, reference + ProbeRadius, out hitDistance))
            {
                return reference;
            }
            if (hitDistance <= ProbeSelfHit) return reference;

            float clamped = hitDistance - ProbeRadius - 0.22f;
            if (clamped < 0.6f) clamped = Mathf.Max(Mathf.Clamp(_options.MinDistance, 0.1f, 1f), hitDistance - 0.18f);
            return Mathf.Min(clamped, reference);
        }

        /// <summary>照 PeakMusic:1035-1041 的 Face：朝向 = LookRotation(anchor - camPos, camera.up)，退化时用相机旋转。</summary>
        private static Quaternion Face(Vector3 point, Camera cam)
        {
            Transform camTransform = cam.transform;
            Vector3 toPoint = point - camTransform.position;
            if (toPoint.sqrMagnitude <= 0.000001f) return camTransform.rotation;
            return Quaternion.LookRotation(toPoint, camTransform.up);
        }

        private void ComputeType(int screenHeight, int screenWidth, out int fontPx, out int nextPx, out int widthPx)
        {
            float scale = Mathf.Clamp(_options.FontScale, 0.2f, 4f);
            float heightFraction = Mathf.Clamp(_options.LineHeightFraction, 0.008f, 0.2f);

            fontPx = Mathf.Clamp(Mathf.RoundToInt(screenHeight * heightFraction * scale), 8, 400);
            nextPx = Mathf.Clamp(Mathf.RoundToInt(fontPx * Mathf.Clamp(_options.NextLineScale, 0.2f, 1f)), 6, 400);

            float fraction = _options.SideLayout == WorldLyricsSideLayout.Center
                ? Mathf.Clamp(_options.WidthFraction, 0.1f, 0.98f)
                : Mathf.Clamp(_options.SideWidthFraction, 0.1f, 0.5f);
            widthPx = Mathf.Clamp(Mathf.RoundToInt(screenWidth * fraction), 64, screenWidth);
        }

        /// <summary>
        /// 排版全部按画布像素算（1 画布像素 = 参考距离上 1 个屏幕像素），世界尺寸由行槽的 localScale 负责。
        /// 只有分辨率/字号/行宽真的变了才走到这里，因此这里重建网格也不会落进逐帧路径。
        /// </summary>
        private void ApplyLayout(int fontPx, int nextPx, int widthPx)
        {
            _appliedFontPx = fontPx;
            _appliedNextPx = nextPx;
            _appliedWidth = widthPx;

            // 行带高度按「MaxLines 行正文 + 译文带」实际算。以前固定 2.6 字高：
            // MaxLines 调大也没用（文字会被 Ellipsis 裁掉），译文又被推到整块行带下面。
            float translationBand = _options.ShowTranslation
                ? fontPx * WorldLyricsAnim.TranslationScale * WorldLyricsAnim.TranslationBandFactor + fontPx * 0.1f
                : 0f;
            int maxLines = Mathf.Clamp(_options.MaxLines, 1, 5);
            float mainHeight = fontPx * 1.1f + (maxLines - 1) * fontPx * 1.35f;
            float height = mainHeight + translationBand;

            float nextTranslationBand = _options.ShowTranslation
                ? nextPx * WorldLyricsAnim.TranslationScale * WorldLyricsAnim.TranslationBandFactor + nextPx * 0.1f
                : 0f;
            float nextHeight = nextPx * 1.1f + (maxLines - 1) * nextPx * 1.35f + nextTranslationBand;

            ApplySlotLayout(_current, fontPx, height, widthPx);
            ApplySlotLayout(_outgoing, fontPx, height, widthPx);  // 旧行与当前行同字号
            ApplySlotLayout(_next, nextPx, nextHeight, widthPx);

            // 字号/行宽变了要重推一次颜色：TMP 的网格已重建，降级路径也重写一次富文本。
            InvalidateSlotColors();
        }

        private void ApplySlotLayout(Slot slot, float fontPx, float height, float width)
        {
            if (slot == null) return;
            slot.BandWidth = width;
            slot.BandHeight = height;
            if (slot.Band != null) slot.Band.sizeDelta = new Vector2(width, height);
            if (slot.TextMount != null) slot.TextMount.sizeDelta = new Vector2(width, height);
            if (slot.Line != null)
            {
                slot.Line.SetFontSize(fontPx);
                slot.Line.SetRect(width, height, 0f);
            }
        }

        /// <summary>
        /// 相机每秒复核一次：上帝视角、过场、旁观都会换机位甚至换相机，Camera.main 也随之变。
        /// 相机变了要重挂 worldCamera 与层号（层号依赖 cullingMask）。
        /// </summary>
        private Camera ResolveCameraCached()
        {
            float now = Time.unscaledTime;
            Camera cam = _camera;
            if (cam != null && cam.isActiveAndEnabled && now < _cameraProbeAt) return cam;

            _cameraProbeAt = now + 1f;
            Camera resolved = WorldLyricsTarget.ResolveCamera();
            if (!ReferenceEquals(resolved, cam))
            {
                _camera = resolved;
                if (_current != null && _current.Canvas != null) _current.Canvas.worldCamera = resolved;
                if (_next != null && _next.Canvas != null) _next.Canvas.worldCamera = resolved;
                ApplyLayer(resolved);
            }
            return resolved;
        }

        /// <summary>
        /// 目标不透明度：接线开关 × 有歌词 × 有本地角色 × 距离衰减。
        /// 任何一项不满足都为 0 → 整块淡出（不是硬切），底板与两行文字一起淡掉。
        /// </summary>
        private float TargetAlpha(Camera cam)
        {
            if (!_wantVisible) return 0f;
            if (_doc == null || _doc.IsEmpty) return 0f;
            if (_index < 0 || _index >= _doc.Lines.Count) return 0f;

            WorldLyricsTarget.PlayerState player = WorldLyricsTarget.ReadLocalPlayer();
            if (!player.Present)
            {
                // 加载画面 / 主菜单 / 切场景：Character.localCharacter 为 null，静默隐藏而不是抛异常。
                NoteState("no-player", "world lyrics: local character missing (loading / menu), hidden");
                return 0f;
            }
            if (player.Incapacitated)
            {
                NoteState("incapacitated", "world lyrics: local character dead or passed out, hidden");
                return 0f;
            }

            float distance = Vector3.Distance(player.Position, cam.transform.position);
            float maxDistance = _options.MaxPlayerDistance;
            if (maxDistance <= 0f)
            {
                // Attenuation disabled: the board rides the camera, distance carries no meaning here.
                NoteState("shown", null);
                return 1f;
            }

            if (distance >= maxDistance)
            {
                NoteState("too-far", "world lyrics: camera " + distance.ToString("0.0") + "m from the player, hidden");
                return 0f;
            }

            float full = Mathf.Max(0.01f, _options.FadeStartDistance);
            float zero = Mathf.Max(full + 0.01f, _options.FadeEndDistance);
            float alpha = distance <= full ? 1f : (distance >= zero ? 0f : 1f - Mathf.InverseLerp(full, zero, distance));
            if (alpha <= 0f)
            {
                NoteState("faded-out", "world lyrics: distance attenuation reached zero at " + distance.ToString("0.0") + "m");
                return 0f;
            }
            NoteState("shown", null);
            return alpha;
        }

        /// <summary>
        /// 全局可见度：接线开关 × 有歌词 × 有本地角色 × 距离衰减的总 alpha（<see cref="TargetAlpha"/>）。
        /// 这里只推进这一个数；每一行自己的淡入淡出、缩放、上移由 <see cref="AnimateSlots"/> 每帧推。
        /// 只改颜色，不重建网格。
        /// </summary>
        private void Fade(float target, float deltaTime)
        {
            float seconds = Mathf.Max(0.05f, _options.FadeSeconds);
            _alpha = Mathf.MoveTowards(_alpha, Mathf.Clamp01(target), deltaTime / seconds);
        }

        // ---------------- 行级动效（每帧） ----------------

        /// <summary>
        /// 逐帧把三行推到屏幕上：
        /// 当前行 = 淡入（StartMs 前 200ms 起，200ms 完成）+ 0.94→1.0 放大 + 6px 上移，行尾 250ms 淡出；
        /// 预告行 = 固定在另一侧、按 NextLineAlpha 变淡，换行交叉期间先让位；
        /// 旧行（_outgoing）= 在原侧上移 12px 淡出 250ms。
        /// 全部时长来自 <see cref="WorldLyricsAnim"/>（基准值 × 行速，见 PaceForLine）；这里零字符串分配。
        /// </summary>
        private void AnimateSlots()
        {
            long positionMs = _positionMs;

            if (_current != null)
            {
                LyricLine line = CurrentLine();
                float fade = 0f;
                float scale = 1f;
                float offset = 0f;
                if (line != null) ComputeLineAnimation(line, positionMs, out fade, out scale, out offset);
                _current.LastFade = fade;
                PushSlot(_current, line, fade, scale, offset, positionMs);
            }

            if (_next != null)
            {
                LyricLine line = NextLine();
                float fade = line != null ? Mathf.Clamp01(_options.NextLineAlpha) : 0f;
                _next.LastFade = fade;
                PushSlot(_next, line, fade, 1f, 0f, positionMs);
            }
        }

        /// <summary>
        /// 一行的入场/出场曲线。全部以播放进度（毫秒）为准，所以暂停、拖动进度条都自然跟随；
        /// 行速 pace 让短行的动画略快、长行略慢（<see cref="WorldLyricsAnim.PaceForLine"/>）。
        /// 出场与入场互不重叠：旧行在下一句开口的那一刻已经是 0（见 <see cref="FadeOutAt"/>）。
        /// </summary>
        private void ComputeLineAnimation(LyricLine line, long positionMs, out float fade, out float scale,
            out float offset)
        {
            long end = LineEndMs(line);
            float pace = WorldLyricsAnim.PaceForLine(line.StartMs, end);
            float lead = WorldLyricsAnim.PhaseMs(WorldLyricsAnim.LineFadeInLeadMs, pace);
            float fadeIn = WorldLyricsAnim.PhaseMs(WorldLyricsAnim.LineFadeInMs, pace);
            float fadeOut = WorldLyricsAnim.PhaseMs(WorldLyricsAnim.LineFadeOutMs, pace);

            float tIn = WorldLyricsAnim.Ease((positionMs - (line.StartMs - lead)) / fadeIn);
            float tOut = FadeOutAt(line, end, positionMs, fadeOut);

            fade = Mathf.Min(tIn, tOut);
            scale = Mathf.Lerp(WorldLyricsAnim.LineScaleFrom, 1f, tIn);
            offset = Mathf.Lerp(WorldLyricsAnim.LineRisePx, 0f, tIn);
        }

        /// <summary>
        /// 退场曲线。目标只有一条：**下一句开始念时，这一句已经淡到 0**，不能两行同屏抢注意力。
        /// - 有显式 EndMs 且后面还有空档：念完之后淡出，窗口最多铺到下一句起点；
        /// - 行尾就是下一句起点（普通 LRC 的常态）：把淡出放在这一行最后 fadeOut 毫秒内，
        ///   但不超过行长的 45%，短句不会整句都在变暗。
        /// </summary>
        private float FadeOutAt(LyricLine line, long end, long positionMs, float fadeOut)
        {
            if (end == long.MaxValue) return 1f;

            long nextStart = NextLineStart();
            long fadeStart;
            long fadeEnd;

            if (nextStart > end)
            {
                fadeStart = end;
                fadeEnd = Math.Min(end + (long)fadeOut, nextStart);
            }
            else
            {
                long span = Math.Max(1L, end - line.StartMs);
                long window = Math.Min((long)fadeOut, Math.Max(1L, (long)(span * 0.45f)));
                fadeStart = end - window;
                fadeEnd = end;
            }

            if (fadeEnd <= fadeStart) return positionMs < fadeEnd ? 1f : 0f;
            if (positionMs <= fadeStart) return 1f;
            if (positionMs >= fadeEnd) return 0f;
            return 1f - WorldLyricsAnim.Ease((positionMs - fadeStart) / (float)(fadeEnd - fadeStart));
        }

        /// <summary>下一行的起点（毫秒）；没有下一行时返回 long.MaxValue。</summary>
        private long NextLineStart()
        {
            if (_doc == null || _doc.Lines == null) return long.MaxValue;
            int following = _index + 1;
            if (following < 0 || following >= _doc.Lines.Count) return long.MaxValue;
            LyricLine next = _doc.Lines[following];
            return next != null ? next.StartMs : long.MaxValue;
        }

        /// <summary>行尾：有 EndMs 就用它，否则用下一行的起点；最后一行没有终点（由索引归 -1 收掉）。</summary>
        private long LineEndMs(LyricLine line)
        {
            if (line == null) return long.MaxValue;
            if (line.EndMs > line.StartMs) return line.EndMs;
            int following = _index + 1;
            if (_doc != null && _doc.Lines != null && following > 0 && following < _doc.Lines.Count)
            {
                LyricLine next = _doc.Lines[following];
                if (next != null && next.StartMs > line.StartMs) return next.StartMs;
            }
            return long.MaxValue;
        }

        /// <summary>
        /// 把预告行（下一句）清空。换行不再做交叉淡化，所以预告行没有「让位」这回事了。
        /// </summary>
        private void ClearOutgoing()
        {
            if (_outgoing == null) return;
            if (_outgoing.Line != null)
            {
                try { _outgoing.Line.SetLine(null); } catch (Exception) { }
                try { _outgoing.Line.SetTranslation(null); } catch (Exception) { }
            }
            _outgoing.LastFade = 0f;
        }

        /// <summary>
        /// 把一个槽推到屏幕：CanvasGroup/画布开关 → 缩放与上移（只动 Transform）→ 行自己的着色。
        /// 逐词上色由行内部按 ≤20 次/秒的预算决定写不写，这里不做任何分配。
        /// </summary>
        private void PushSlot(Slot slot, LyricLine line, float fade, float scale, float offsetPx, long positionMs)
        {
            if (slot == null || slot.Line == null) return;

            float alpha = Mathf.Clamp01(fade) * _alpha;
            bool draw = alpha > VisibleAlpha;

            // 降级路径的 uGUI 文本在画布内，整块透明度由 CanvasGroup 负责，行色 alpha 会乘两次，所以它走自己的节流。
            if (slot.Group != null) slot.Group.alpha = Mathf.Clamp01(alpha);
            if (slot.Canvas != null && slot.Canvas.enabled != draw) slot.Canvas.enabled = draw;
            slot.Line.SetVisible(draw);
            if (!draw) return;

            ApplySlotTransform(slot, scale, offsetPx);

            // uGUI 降级路径的整块透明度由 CanvasGroup 负责，行色再乘一次会变成双份，所以传 1。
            float lineAlpha = _font != null ? alpha : 1f;

            // 旧行（line == null）只淡出，不再按当前进度重算逐词级别，保住它被顶掉那一刻的样子。
            if (line == null)
            {
                slot.Line.SetAlpha(lineAlpha);
                return;
            }

            // TMP 路径：行自己管着色与整块 alpha（当前行逐词推进，预告行整行同色）
            if (slot.Line.ApplyWordTimeline(positionMs, lineAlpha, ReferenceEquals(slot, _current))) return;

            float now = Time.unscaledTime;
            int sung = line.HasWords ? CountSungWords(line, positionMs) : -1;
            if (sung == slot.AppliedSung) return;
            if (now < slot.NextHighlightAt) return;

            slot.NextHighlightAt = now + HighlightMinInterval;
            slot.AppliedSung = sung;
            slot.AppliedAlpha = alpha;
            try
            {
                slot.Line.ApplyHighlight(sung, lineAlpha);
            }
            catch (Exception e)
            {
                Log("world lyrics: highlight failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        /// <summary>
        /// 淡入的缩放与上移作用在文本挂点（TMP）或行带画布（uGUI 降级）上：一次只写一个 Transform，
        /// 不改顶点、不重建网格，所以可以每帧做。
        /// </summary>
        private static void ApplySlotTransform(Slot slot, float scale, float offsetPx)
        {
            Transform target = slot.TextMount != null ? (Transform)slot.TextMount : slot.Band;
            if (target == null) return;

            float depth = slot.TextMount != null ? TextDepth : 0f;
            target.localPosition = new Vector3(0f, -offsetPx, depth);
            float s = scale > 0.0001f ? scale : 0.0001f;
            target.localScale = new Vector3(s, s, s);
        }

        /// <summary>
        /// 进度 → 行索引。换行只做一件事：硬切到新行。**不做「旧行在原侧再淡 250ms」**——
        /// 旧行在自己的行尾已经按 <see cref="FadeOutAt"/> 收到 alpha 0，再叠一层交叉淡出只会让两句同屏，
        /// 而用户明确要求「第二句开口时第一句必须已经消失」。
        /// 倒退/跳段/换歌同样直接切换（那时没有「唱完了」可言）。
        /// </summary>
        private void ApplyIndex()
        {
            int index = IndexAt(_positionMs);
            if (index == _index) return;

            _index = index;
            ClearOutgoing();
            RefreshText();
        }

        /// <summary>整行变化（换句、换歌、收起）时重写当前行与预告行的文本、译文和横向带，并重置上飘/冻结。</summary>
        private void RefreshText()
        {
            if (_current == null || _next == null) return;

            try
            {
                _current.Line.SetLine(CurrentLine());
                _current.Line.SetTranslation(TranslationAt(_index));
                _next.Line.SetLine(NextLine());
                _next.Line.SetTranslation(TranslationAt(_index + 1));
            }
            catch (Exception e)
            {
                Log("world lyrics: line update failed: " + e.GetType().Name + ": " + e.Message);
            }

            AssignViewportSides();
            ResetAnimation();
            InvalidateSlotColors();
        }

        /// <summary>译文按行整体推进：直接取 <c>LyricsDoc.Translation</c> 的同序号行；没有就返回 null。</summary>
        private string TranslationAt(int index)
        {
            // 显示开关不在这里判：译文原文必须一直送到行里，否则「关掉再打开」会永远拿不到文本。
            // 显隐交给 WorldLyricsTmpLine.ApplyTranslation（读 Options.ShowTranslation）。
            List<string> translation = _doc != null ? _doc.Translation : null;
            if (translation == null || index < 0 || index >= translation.Count) return null;
            string line = translation[index];
            return string.IsNullOrEmpty(line) ? null : line;
        }

        /// <summary>字号/行宽/文本变了：两行的降级富文本节流状态都要重来一次。</summary>
        private void InvalidateSlotColors()
        {
            InvalidateSlotColors(_current);
            InvalidateSlotColors(_next);
            InvalidateSlotColors(_outgoing);
        }

        private static void InvalidateSlotColors(Slot slot)
        {
            if (slot == null) return;
            slot.AppliedSung = int.MinValue;
            slot.AppliedAlpha = -1f;
            slot.NextHighlightAt = 0f;
        }

        /// <summary>换行：重置上飘计时，并让 KeepInView=false 的冻结位置在新行上重算一次。</summary>
        private void ResetAnimation()
        {
            float now = Time.unscaledTime;
            if (_current != null)
            {
                _current.Born = now;
                _current.Frozen = false;
            }
            if (_next != null)
            {
                _next.Born = now;
                _next.Frozen = false;
            }
        }


        private static int CountSungWords(LyricLine line, long positionMs)
        {
            if (line == null || line.Words == null) return 0;
            int sung = 0;
            for (int i = 0; i < line.Words.Count; i++)
            {
                LyricWord word = line.Words[i];
                if (word != null && positionMs >= word.StartMs) sung = i + 1;
            }
            return sung;
        }

        private LyricLine CurrentLine()
        {
            if (_doc == null || _doc.IsEmpty || _index < 0 || _index >= _doc.Lines.Count) return null;
            return _doc.Lines[_index];
        }

        private LyricLine NextLine()
        {
            if (_doc == null || _doc.IsEmpty || _index < 0) return null;
            int following = _index + 1;
            return following < _doc.Lines.Count ? _doc.Lines[following] : null;
        }

        /// <summary>二分找「已经开始」的最后一行；第一行之前返回 -1（前奏不显示任何东西）。</summary>
        private int IndexAt(long positionMs)
        {
            if (_doc == null || _doc.Lines == null || _doc.Lines.Count == 0) return -1;

            List<LyricLine> lines = _doc.Lines;
            LyricLine first = lines[0];
            if (first == null || positionMs < first.StartMs) return -1;

            int low = 0;
            int high = lines.Count - 1;
            int found = 0;
            while (low <= high)
            {
                int middle = (low + high) / 2;
                LyricLine line = lines[middle];
                long start = line != null ? line.StartMs : long.MaxValue;
                if (start <= positionMs)
                {
                    found = middle;
                    low = middle + 1;
                }
                else
                {
                    high = middle - 1;
                }
            }

            // 尾行唱完（且确实带 EndMs）就收掉，别把最后一句永远挂在屏幕上。
            // 收掉的时刻要等淡出走完（EndMs + LineFadeOutMs），否则最后一句是一刀切、没有渐隐。
            LyricLine last = lines[lines.Count - 1];
            if (last != null && found == lines.Count - 1 && last.EndMs > last.StartMs
                && positionMs > last.EndMs + (long)WorldLyricsAnim.LineFadeOutMs) return -1;
            return found;
        }

        /// <summary>
        /// 层号按相机 cullingMask 现场确认：反编译里没有脚本改主相机 cullingMask，默认全开；
        /// 真被裁剪时这里会退到下一个候选层，而不是让歌词静默消失。TMP 文字是 MeshRenderer，同样靠层可见性。
        /// 注意首选层 "Ignore Raycast"(2) 不在 Physics.DefaultRaycastLayers 里，所以墙前探针不会打到歌词自己。
        /// </summary>
        private void ApplyLayer(Camera cam)
        {
            if (_root == null) return;
            int layer = WorldLyricsTarget.ResolveUiLayer(cam);
            if (layer == _layer) return;
            _layer = layer;

            Transform[] all = _root.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < all.Length; i++)
            {
                try
                {
                    all[i].gameObject.layer = layer;
                }
                catch (Exception)
                {
                    // 正在被销毁的子物体，跳过即可。
                }
            }
        }

        /// <summary>
        /// 每行一次自检快照（每槽只打一条）：材质/图集/图元/渲染器状态 + 世界坐标/距离/是否在相机前方/世界缩放。
        /// 这条日志就是「布局在跑但看不见」的现场证据：atlas=MISSING / chars=0 / renderer=off / inFront=False
        /// 各自指向一种完全不同的成因，看这一行就能定。
        /// </summary>
        private void LogSelfCheck(Camera cam, Transform camTransform)
        {
            // 只要当前有歌词行就打（不看 alpha）：看不见的时候恰恰最需要这条日志。
            if (_index < 0) return;
            LogSlotSelfCheck(_current, cam, camTransform);
            LogSlotSelfCheck(_next, cam, camTransform);
        }

        private void LogSlotSelfCheck(Slot slot, Camera cam, Transform camTransform)
        {
            if (slot == null || slot.LoggedSelfCheck || slot.Line == null || slot.Root == null) return;
            slot.LoggedSelfCheck = true;

            Vector3 position = slot.Root.position;
            Vector3 toSlot = position - camTransform.position;
            float distance = toSlot.magnitude;
            float forwardDot = distance > 0.0001f ? Vector3.Dot(toSlot / distance, camTransform.forward) : 0f;
            bool inFront = forwardDot > 0f && distance > cam.nearClipPlane;
            float scale = slot.Root.lossyScale.x;
            string report = slot.Line.SelfCheck();

            // 三种「结构性不可见」：材质丢了图集 / 网格是空的 / 牌在相机后方或缩放为 0。
            bool suspect = report.IndexOf("MISSING", StringComparison.Ordinal) >= 0
                || report.IndexOf("chars=0", StringComparison.Ordinal) >= 0
                || report.IndexOf("missing", StringComparison.Ordinal) >= 0
                || !inFront
                || scale <= 0.0000001f;

            Log("world lyrics: self-check " + slot.Name + (suspect ? " SUSPECT" : string.Empty) + ": " + report
                + " | viewport=" + slot.Viewport.x.ToString("0.00") + "/" + slot.Viewport.y.ToString("0.00")
                + " world=(" + position.x.ToString("0.00") + "," + position.y.ToString("0.00") + ","
                + position.z.ToString("0.00") + ")"
                + " dist=" + distance.ToString("0.00") + "m"
                + " forwardDot=" + forwardDot.ToString("0.00")
                + " inFront=" + inFront
                + " nearClip=" + cam.nearClipPlane.ToString("0.00") + "m"
                + " worldScale=" + scale.ToString("0.0000"));
        }

        // ---------------- 收尾 ----------------

        private void ReleaseSlots()
        {
            ReleaseSlot(_current);
            ReleaseSlot(_next);
            ReleaseSlot(_outgoing);
            _current = null;
            _next = null;
            _outgoing = null;
        }

        private static void ReleaseSlot(Slot slot)
        {
            if (slot == null) return;
            if (slot.Line != null)
            {
                try { slot.Line.Release(); } catch (Exception) { }
                slot.Line = null;
            }
            if (slot.Root != null)
            {
                try { UnityEngine.Object.Destroy(slot.Root.gameObject); } catch (Exception) { }
                slot.Root = null;
            }
            slot.Band = null;
            slot.Canvas = null;
            slot.Group = null;
            slot.TextMount = null;
        }

        private void TearDown()
        {
            if (_driver != null)
            {
                try { _driver.View = null; } catch (Exception) { }
            }
            _driver = null;

            // 顺序要紧：先放两行（连带它们克隆的材质），再放字体资产，最后销毁根。
            // 字体资产是 TMP 文本引用着的，反过来会让 TMP 在销毁时去找已经没了的图集。
            ReleaseSlots();

            if (_font != null)
            {
                try { _font.Release(); }
                catch (Exception e) { Log("world lyrics: font release failed: " + e.GetType().Name + ": " + e.Message); }
                _font = null;
            }

            _rootRect = null;

            if (_root != null)
            {
                try { UnityEngine.Object.Destroy(_root); }
                catch (Exception e) { Log("world lyrics: root destroy failed: " + e.GetType().Name + ": " + e.Message); }
            }
            _root = null;

            _doc = null;
            _camera = null;
            _loggedDistance = -1f;
            _index = -1;
            _alpha = 0f;
            _appliedFontPx = -1;
            _appliedNextPx = -1;
            _appliedWidth = -1;
            _layer = -1;
            _throughWall = false;
            _legacy = false;
            _requestedFont = string.Empty;
            _appliedAlwaysOnTop = true;
            _appliedMaxLines = 2;
        }

        private void NoteState(string state, string message)
        {
            if (string.Equals(_state, state, StringComparison.Ordinal)) return;
            _state = state;
            if (message != null) Log(message);
        }

        private void Log(string message)
        {
            Action<string> log = _log;
            if (log == null) return;
            try
            {
                log(message);
            }
            catch (Exception)
            {
                // 日志通道自身出错不能反过来打断渲染。
            }
        }
    }
}
