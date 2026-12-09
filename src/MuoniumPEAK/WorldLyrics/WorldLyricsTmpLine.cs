using System;
using System.Collections.Generic;
using Muonium.Peak.Core.Contract;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;

namespace Muonium.Peak.WorldLyrics
{
    /// <summary>
    /// 一行歌词的 TMP 渲染，照 PeakMusic 的 Entry 做：主文本 + 一份「同字体同内容、不同透明度」的发光副本
    /// （**只有一份**：四道影子把字糊成一团，参考视频是一圈柔和光晕）+ 主行下方的一份译文，
    /// 逐字高亮直接改顶点色（textInfo.meshInfo[..].colors32 → UpdateVertexData），不重建字符串、不加富文本标签。
    ///
    /// 这里用 3D 版 <see cref="TextMeshPro"/>（它比 TextMeshProUGUI 多一个 MeshRenderer），并且刻意不挂在 Canvas 下：
    /// Canvas 渲染时会覆盖材质的深度状态，只有走 MeshRenderer 时材质上的状态才真的生效（PeakMusic 同法）。
    /// 代价是淡入淡出必须自己做——分两条通道，见下。
    ///
    /// 两条透明度通道（性能要求的落实处）：
    /// 1. 整块淡入淡出**每帧**写材质的 <c>_FaceColor.a</c>：不碰网格、不重建、不影响逐词颜色；
    /// 2. 逐词淡入/已唱高亮写顶点色，但按 <see cref="WorldLyricsAnim.MaxColorUpdatesPerSecond"/>
    ///    （≤20 次/秒）限流，且只在「逐词状态真的变了」时才写。
    /// 材质不支持 <c>_FaceColor</c> 时退回「整块 alpha 也乘进顶点色」，仍在同一限流内。
    ///
    /// 材质一律**从字体资产自带的材质克隆**（PeakMusic:943 同法），不复用裸 shader 新建材质：
    /// 字体资产的材质带着 _MainTex（SDF 图集）、_TextureWidth/_TextureHeight、_ScaleRatio*、图集关键字，
    /// 用 <c>new Material(shader)</c> 建出来的材质这些全没有，字形就没有贴图 —— 那正是「排版在跑、字不可见」的经典成因。
    /// </summary>
    internal sealed class WorldLyricsTmpLine : WorldLyricsLine
    {
        /// <summary>穿透地形用的 shader；名称与 PeakMusic TryOverlayShader（WorldLyricRenderer.cs:1054）一致。</summary>
        internal const string ThroughWallShaderName = "TextMeshPro/Distance Field";
        private const string ZTestProperty = "_ZTest";
        private const string MainTexProperty = "_MainTex";
        /// <summary>TMP SDF 的 "Face Color"：写它的 alpha 就是整块淡入淡出，且不产生任何网格改动。</summary>
        private const string FaceColorProperty = "_FaceColor";
        /// <summary>透明队列末尾：穿透时永远最后画。</summary>
        private const int ThroughWallQueue = 5000;
        /// <summary>
        /// MeshRenderer 的排序号。底板已按参考视频移除，这个值只影响同一队列里文字的先后，
        /// 保留 30001 是为了和旧的画布排序号（30000）错开，不与任何东西冲突。
        /// </summary>
        internal const int TextSortingOrder = 30001;

        /// <summary>发光副本相对主文本再远离相机 0.6 个画布像素。</summary>
        private const float GlowDepthOffset = 0.6f;

        /// <summary>译文再靠近相机 0.3 个画布像素（永远压在主行之上，不会被主行笔画切到）。</summary>
        private const float TranslationDepthOffset = 0.3f;

        /// <summary>发光强度系数：已唱词亮、未唱词淡（都再乘 Options.GlowStrength，默认 0.55 → 0.50 / 0.19）。</summary>
        private const float GlowLitFactor = 0.9f;
        private const float GlowRestFactor = 0.35f;

        /// <summary>TMP SDF 的 Glow Power：越大光晕越集中在字边，0.55 是「柔和一圈」。</summary>
        private const float GlowPower = 0.55f;

        /// <summary>描边颜色（只在 Options.OutlineWidth &gt; 0 时启用）。</summary>
        private const float OutlineColorAlpha = 0.75f;

        /// <summary>译文的 1 个 Shadow：TMP 的 Underlay，偏移/柔化/膨胀都按字号无关的比例给。</summary>
        private const float ShadowOffsetX = 0.08f;
        private const float ShadowOffsetY = 0.08f;
        private const float ShadowSoftness = 0.1f;
        private const float ShadowDilate = 0.05f;
        private const float ShadowAlpha = 0.75f;

        private static Shader _throughWallShader;
        private static bool _throughWallResolved;
        private static bool _throughWallOk;

        private readonly WorldLyricsOptions _options;

        private TextMeshPro _main;
        private TextMeshPro _glow;
        private TextMeshPro _translation;
        private Material _mainMaterial;
        private Material _glowMaterial;
        private Material _translationMaterial;

        private string _name = string.Empty;
        private bool _throughWallApplied;
        private string _throughWallNote = "off";
        private string _creationNote = string.Empty;
        /// <summary>发光材质的 shader 结论（native / upgraded / 不可用），只用于日志。</summary>
        private string _glowShaderNote = "off";

        /// <summary>CopyMeshInfoVertexData 的快照：换行/换字号后重新取一次，发光副本从这里拷顶点。</summary>
        private TMP_MeshInfo[] _baseline;

        /// <summary>字符下标 → 词片下标；null 表示「没有 yrc」或「词片文本和整行文本对不上」。</summary>
        private int[] _wordOfChar;
        private int _wordCount;
        private List<LyricWord> _words;

        private Color32 _sung = new Color32(255, 255, 255, 255);
        private Color32 _unsung = new Color32(255, 255, 255, 255);
        private Color32 _glowColor = new Color32(255, 255, 255, 255);
        private Color32 _translationColor = new Color32(255, 255, 255, 255);

        private string _text = string.Empty;
        private string _translationText = string.Empty;
        private float _fontSize;
        private float _translationFontSize;
        private float _width = float.NaN;
        private float _height = float.NaN;
        /// <summary>主行实际用的行带高度（按真实折行数算，不是整块行带），译文要紧贴它下面。</summary>
        private float _mainHeight = float.NaN;
        private float _topOffset;
        private bool _visible = true;
        private int _maxLines = 2;
        private float _alpha = 1f;
        private bool _translationShown;
        private FontStyles _fontStyles = FontStyles.Normal;

        /// <summary>材质是否带 <c>_FaceColor</c>：true 走「每帧改材质 alpha」的平滑路径。</summary>
        private bool _faceColorOk;
        private Color _faceColor = new Color(1f, 1f, 1f, 1f);

        /// <summary>发光副本的两个整块系数（已唱 / 未唱），由 Options.GlowStrength 推出。</summary>
        private float _glowLitScale = 0.5f;
        private float _glowRestScale = 0.19f;

        // 逐词状态（全部按词数预分配，帧循环里不再 new）
        private byte[] _wordLevel;
        private bool[] _wordLit;
        private byte[] _appliedLevel;
        private bool[] _appliedLit;
        private float _nextColorAt;
        private bool _wholeApplied;
        private float _wholeAlpha = -1f;
        /// <summary>顶点色必须无条件重写一次（网格刚重建）。</summary>
        private bool _forceWrite = true;
        /// <summary>折进顶点色的整块 alpha（只在没有 _FaceColor 通道时用）。</summary>
        private float _appliedAlphaInMesh = -1f;

        /// <summary>
        /// 这一行的材质是否真的做到了「穿透地形」——即三个材质的 shader 都有 _ZTest 且已写成 Always。
        /// 摆放方据此决定走高穿透还是走「墙前拉近」。
        /// </summary>
        internal bool ThroughWallApplied
        {
            get { return _throughWallApplied; }
        }

        /// <summary>穿透路径的结论（on / disabled / no-_ZTest / failed:…），只用于日志。</summary>
        internal string ThroughWallNote
        {
            get { return _throughWallNote; }
        }

        private WorldLyricsTmpLine(WorldLyricsOptions options)
        {
            _options = options ?? new WorldLyricsOptions();
        }

        /// <summary>
        /// 解析一次「TextMeshPro/Distance Field」是否可用（静态缓存 + 只写一次日志，照 PeakMusic TryOverlayShader）。
        /// 返回 null 表示不可用，调用方据此走「贴墙拉近」的回退。
        /// 注意：这里只能证明 shader 存在，不能证明它带 _ZTest —— 后者由 ApplyThroughWall 逐材质判定。
        /// </summary>
        internal static Shader ResolveThroughWallShader(Action<string> log)
        {
            if (!_throughWallResolved)
            {
                _throughWallResolved = true;
                try
                {
                    _throughWallShader = Shader.Find(ThroughWallShaderName);
                    _throughWallOk = _throughWallShader != null && _throughWallShader.isSupported;
                }
                catch (Exception)
                {
                    _throughWallShader = null;
                    _throughWallOk = false;
                }

                Note(log, "world lyrics: through-terrain shader '" + ThroughWallShaderName + "' " + (_throughWallOk
                    ? "found — applying _ZTest=Always per material only if the variant really exposes '" + ZTestProperty + "'"
                    : "unavailable — through-terrain off, relying on the wall-clamp distance"));
            }
            return _throughWallOk ? _throughWallShader : null;
        }

        internal static WorldLyricsTmpLine Create(string name, Transform parent, WorldLyricsFont font, Shader throughWall,
            int maxLines, WorldLyricsOptions options, Action<string> log)
        {
            var line = new WorldLyricsTmpLine(options);
            line._name = name;
            line._maxLines = Mathf.Max(1, maxLines);
            try
            {
                line.Build(parent, font, throughWall);
                Note(log, line._creationNote);
                return line;
            }
            catch (Exception e)
            {
                Note(log, "world lyrics: TMP line '" + name + "' failed: " + e.GetType().Name + ": " + e.Message);
                line.Release();
                return null;
            }
        }

        private void Build(Transform parent, WorldLyricsFont font, Shader throughWall)
        {
            if (font == null || font.Main == null) throw new InvalidOperationException("font asset missing");

            _fontStyles = ResolveFontStyles();

            // 先建发光副本、后建主文本，只影响同深度时的绘制顺序；真正的层序由 z 决定。
            string glowWallNote;
            string mainWallNote;
            string translationWallNote;
            bool glowOk;
            _glow = MakeText(_name + ".Glow", parent, font.Main, throughWall, out _glowMaterial, out glowOk, out glowWallNote);
            bool mainOk;
            _main = MakeText(_name, parent, font.Main, throughWall, out _mainMaterial, out mainOk, out mainWallNote);
            bool translationOk;
            _translation = MakeText(_name + ".Trans", parent, font.Main, throughWall, out _translationMaterial,
                out translationOk, out translationWallNote);
            _throughWallApplied = mainOk && glowOk && translationOk;
            _throughWallNote = mainWallNote;

            // 字体资产的材质是 Mobile SDF 变体，它没有 Glow 属性——不换 shader 的话「柔和发光」
            // 会静默不出现（属性写入被 HasProperty 挡掉）。这里只升级发光副本那一份材质。
            UpgradeGlowShader();

            _faceColorOk = _mainMaterial != null && _mainMaterial.HasProperty(FaceColorProperty);
            ApplyMaterialStyle();

            _creationNote = DescribeCreation();
        }

        private FontStyles ResolveFontStyles()
        {
            FontStyles styles = FontStyles.Normal;
            if (_options.Bold) styles |= FontStyles.Bold;
            if (_options.Italic) styles |= FontStyles.Italic;
            return styles;
        }

        /// <summary>
        /// 照 PeakMusic MakeText（WorldLyricRenderer.cs:921-950）：3D TextMeshPro + 从字体资产材质克隆的材质
        /// （描边/发光/穿透/阴影都写在克隆上）。字体样式（粗体/斜体）也在这里一次性写上。
        /// </summary>
        private TextMeshPro MakeText(string name, Transform parent, TMP_FontAsset font, Shader throughWall,
            out Material owned, out bool throughWallApplied, out string wallNote)
        {
            var go = new GameObject(name, typeof(RectTransform));
            var rect = (RectTransform)go.transform;
            rect.SetParent(parent, false);
            rect.localScale = Vector3.one;
            rect.localRotation = Quaternion.identity;
            rect.anchorMin = new Vector2(0.5f, 0.5f); // 居中对齐：三份文本按 y 偏移叠放，见 ApplyGeometry
            rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.sizeDelta = Vector2.zero;

            var text = go.AddComponent<TextMeshPro>();
            text.font = font;
            text.fontSize = 24f;
            text.fontStyle = _fontStyles;          // 参考视频的白色粗斜体
            text.extraPadding = true;              // 描边/发光需要额外 padding，否则贴边会被裁
            text.text = string.Empty;
            text.richText = false;                 // 逐字高亮走顶点色，不需要富文本标签
            text.textWrappingMode = TextWrappingModes.Normal;  // TMP 3.2 起 enableWordWrapping 已废弃，用它
            text.overflowMode = TextOverflowModes.Ellipsis;
            text.maxVisibleLines = _maxLines;
            text.alignment = TextAlignmentOptions.Center;
            text.color = Color.white;
            text.raycastTarget = false;

            // 关键一步：源材质是**字体资产自己的材质**，克隆保留 _MainTex（SDF 图集）与全部关键字。
            Material source = text.fontSharedMaterial;
            if (source == null) throw new InvalidOperationException("font material missing (font asset has no material)");

            var material = new Material(source);
            material.name = "MuoniumPEAK.WorldLyrics." + name;
            material.mainTexture = source.mainTexture; // 显式再挂一次图集：任何 shader 变体都不会把它空掉
            throughWallApplied = ApplyThroughWall(material, throughWall, out wallNote);

            text.fontSharedMaterial = material;
            if (text.renderer != null) text.renderer.sharedMaterial = material; // 同上，另走一次 Renderer 入口
            text.UpdateMeshPadding();
            owned = material;

            Renderer renderer = text.renderer;
            if (renderer != null)
            {
                renderer.shadowCastingMode = ShadowCastingMode.Off;
                renderer.receiveShadows = false;
                renderer.sortingOrder = TextSortingOrder;
            }
            rect.localScale = Vector3.one; // 明确非零，别让上游的 0 缩放把网格抹掉
            return text;
        }

        /// <summary>
        /// 字体资产的材质是 TMP 的 Mobile SDF 变体，没有 <c>_GlowColor</c> 等发光属性。
        /// 参考视频那种「柔和白光晕」需要完整版 <c>TextMeshPro/Distance Field</c>，所以只把**发光副本**那一份
        /// 材质换过去（主行/译文保持 Mobile，描边与阴影它都有）。换 shader 时显式重挂图集：
        /// <c>_MainTex</c> 虽按名字保留，但 shader 变体不同时重新绑定一次更稳。
        /// 这条日志是「发光到底有没有真的画出来」的唯一证据。
        /// </summary>
        private void UpgradeGlowShader()
        {
            if (_glowMaterial == null)
            {
                _glowShaderNote = "no material";
                return;
            }

            if (Mathf.Clamp01(_options.GlowStrength) <= 0.001f)
            {
                _glowShaderNote = "off (GlowStrength 0)";
                return;
            }

            if (_glowMaterial.HasProperty("_GlowColor"))
            {
                _glowShaderNote = "native (" + (_glowMaterial.shader != null ? _glowMaterial.shader.name : "?") + ")";
                return;
            }

            Shader full = null;
            try { full = Shader.Find("TextMeshPro/Distance Field"); }
            catch (Exception) { }

            if (full == null || !full.isSupported)
            {
                _glowShaderNote = "unavailable — glow will not render";
                return;
            }

            try
            {
                Texture atlas = _glowMaterial.mainTexture;
                _glowMaterial.shader = full;
                if (atlas != null) _glowMaterial.mainTexture = atlas;
                _glowShaderNote = _glowMaterial.HasProperty("_GlowColor")
                    ? "upgraded to '" + full.name + "'"
                    : "no _GlowColor in '" + full.name + "' — glow will not render";
            }
            catch (Exception e)
            {
                _glowShaderNote = "upgrade failed: " + e.GetType().Name;
            }
        }

        /// <summary>材质风格整体写一次：主文本描边（默认 0 = 不描边）、发光副本的光晕、译文的 1 个 Shadow。</summary>
        private void ApplyMaterialStyle()
        {
            ApplyOutline(_mainMaterial, Mathf.Clamp(_options.OutlineWidth, 0f, 0.5f));
            ApplyGlow(_glowMaterial, _glowColor, Mathf.Clamp01(_options.GlowStrength),
                Mathf.Clamp(_options.GlowRadius, 0f, 1f));
            ApplyShadow(_translationMaterial);

            float strength = Mathf.Clamp01(_options.GlowStrength);
            _glowLitScale = Mathf.Clamp01(strength * GlowLitFactor);
            _glowRestScale = Mathf.Clamp01(strength * GlowRestFactor);
        }

        /// <summary>
        /// 描边用 TMP 自带的 SDF 描边（shader 里的 OUTLINE_ON），不再叠 uGUI 的 Outline 组件。
        /// 每个属性都先 HasProperty：变体被 strip 时 EnableKeyword 是空操作，写属性还会抛。
        /// 宽度 0（默认）= 关掉关键字，回到「只有外发光」的视频观感。
        /// </summary>
        private static void ApplyOutline(Material material, float width)
        {
            if (material == null) return;
            try
            {
                if (!material.HasProperty("_OutlineWidth")) return;
                if (width <= 0.001f)
                {
                    material.DisableKeyword("OUTLINE_ON");
                    material.SetFloat("_OutlineWidth", 0f);
                    return;
                }

                material.EnableKeyword("OUTLINE_ON");
                material.SetFloat("_OutlineWidth", width);
                if (material.HasProperty("_OutlineColor"))
                {
                    material.SetColor("_OutlineColor", new Color(0f, 0f, 0f, OutlineColorAlpha));
                }
            }
            catch (Exception)
            {
                // 描边只是可读性加成，写不进去也不能打断建牌。
            }
        }

        /// <summary>发光副本的材质：把 TMP SDF 的 Glow 属性打开，逐字强度由顶点 alpha 控制（半径/强度来自 Options）。</summary>
        private static void ApplyGlow(Material material, Color32 glowColor, float strength, float radius)
        {
            if (material == null) return;
            try
            {
                if (!material.HasProperty("_GlowColor")) return;
                if (strength <= 0.001f || radius <= 0.001f)
                {
                    material.DisableKeyword("GLOW_ON");
                    return;
                }

                material.EnableKeyword("GLOW_ON");
                material.DisableKeyword("UNDERLAY_ON");
                material.SetColor("_GlowColor", glowColor);
                if (material.HasProperty("_GlowPower")) material.SetFloat("_GlowPower", GlowPower);
                if (material.HasProperty("_GlowOffset")) material.SetFloat("_GlowOffset", 0f);
                if (material.HasProperty("_GlowInner")) material.SetFloat("_GlowInner", radius * 0.1f);
                if (material.HasProperty("_GlowOuter")) material.SetFloat("_GlowOuter", radius);
            }
            catch (Exception)
            {
                // 同上：发光失败只是少一层光晕。
            }
        }

        /// <summary>译文的 1 个 Shadow：TMP 的 Underlay 关键字（不是 uGUI 的 Shadow 组件，3D 文本没有它）。</summary>
        private static void ApplyShadow(Material material)
        {
            if (material == null) return;
            try
            {
                if (!material.HasProperty("_UnderlayColor")) return;
                material.EnableKeyword("UNDERLAY_ON");
                material.SetColor("_UnderlayColor", new Color(0f, 0f, 0f, ShadowAlpha));
                if (material.HasProperty("_UnderlayOffsetX")) material.SetFloat("_UnderlayOffsetX", ShadowOffsetX);
                if (material.HasProperty("_UnderlayOffsetY")) material.SetFloat("_UnderlayOffsetY", -ShadowOffsetY);
                if (material.HasProperty("_UnderlayDilate")) material.SetFloat("_UnderlayDilate", ShadowDilate);
                if (material.HasProperty("_UnderlaySoftness")) material.SetFloat("_UnderlaySoftness", ShadowSoftness);
            }
            catch (Exception)
            {
                // 阴影只是可读性加成。
            }
        }

        /// <summary>
        /// 穿透地形：把材质换到 TextMeshPro/Distance Field 并把 _ZTest 改成 Always（CompareFunction.Always = 8），
        /// 再把 renderQueue 推到 5000。
        ///
        /// 三道保护（缺一条就会「日志说穿透开了，屏幕上什么都没有」）：
        /// 1. shader 已经是目标 shader 就不重设（TMP 字体材质的 shader 通常就是它，重设无收益）；
        /// 2. 换过去之后**必须**确认材质真的有 _ZTest —— PEAK 的构建里这个属性名不在任何序列化的 shader 属性表里
        ///    （对 PEAK_Data 的 assets/resS/level* 全量扫 ASCII 属性名，" _ZTest" 命中 0 次），
        ///    所以 HasProperty 为假是常态，此时把 shader 还原成字体自带的那个再返回 false；
        /// 3. 任何异常都还原 shader 并返回 false —— 调用方据此走「墙前拉近」。
        /// </summary>
        private static bool ApplyThroughWall(Material material, Shader throughWall, out string note)
        {
            note = "off";
            if (material == null) return false;
            if (throughWall == null)
            {
                note = "disabled (Options.AlwaysOnTop=false or shader unavailable)";
                return false;
            }

            Shader original = material.shader;
            try
            {
                if (material.shader != throughWall) material.shader = throughWall;

                if (!material.HasProperty(ZTestProperty))
                {
                    // 这个 shader 变体不带 _ZTest：换过去既不能穿透，还可能丢掉字体材质的图集状态。
                    if (original != null && material.shader != original) material.shader = original;
                    note = "off (shader has no '" + ZTestProperty + "' property)";
                    return false;
                }

                material.SetFloat(ZTestProperty, (float)CompareFunction.Always);
                material.renderQueue = ThroughWallQueue;
                note = "on (_ZTest=Always, renderQueue " + ThroughWallQueue + ")";
                return true;
            }
            catch (Exception e)
            {
                try { if (original != null) material.shader = original; } catch (Exception) { }
                note = "off (" + e.GetType().Name + " while switching shader)";
                return false;
            }
        }

        /// <summary>建牌时的一条结论日志：材质/图集/shader/队列/穿透/字体样式。</summary>
        private string DescribeCreation()
        {
            Renderer renderer = _main != null ? _main.renderer : null;
            Material material = renderer != null ? renderer.sharedMaterial : null;
            Texture atlas = material != null ? material.mainTexture : null;
            string atlasText = atlas != null
                ? "atlas ok (" + atlas.width + "x" + atlas.height + ")"
                : "atlas MISSING";
            return "world lyrics: TMP line '" + _name + "' material cloned from the font asset — " + atlasText
                + ", _MainTex=" + (material != null && material.HasProperty(MainTexProperty) ? "bound" : "absent")
                + ", shader '" + (material != null && material.shader != null ? material.shader.name : "NULL") + "'"
                + ", renderQueue " + (material != null ? material.renderQueue : 0)
                + ", sortingOrder " + (renderer != null ? renderer.sortingOrder : 0)
                + ", style " + _fontStyles
                + ", outline " + Mathf.Clamp(_options.OutlineWidth, 0f, 0.5f).ToString("0.00")
                + ", glow strength/radius " + Mathf.Clamp01(_options.GlowStrength).ToString("0.00") + "/"
                + Mathf.Clamp(_options.GlowRadius, 0f, 1f).ToString("0.00")
                + ", face-alpha channel " + (_faceColorOk ? "material _FaceColor" : "vertex color (<=20 writes/s)")
                + ", glow shader " + _glowShaderNote
                + ", through-terrain " + _throughWallNote;
        }

        // ---------------- 内容 ----------------

        /// <summary>换行/换歌：改文本、重排网格、重取顶点快照、重建「字符 → 词片」映射。null 表示清空。</summary>
        internal override void SetLine(LyricLine line)
        {
            string text = line != null && line.Text != null ? line.Text : string.Empty;
            _words = line != null ? line.Words : null;

            ApplyFontStyle();
            ApplyMaterialStyle();

            if (!string.Equals(_text, text, StringComparison.Ordinal))
            {
                _text = text;
                if (_main != null)
                {
                    _main.text = text;
                    _main.ForceMeshUpdate(true, true);
                }
                if (_glow != null)
                {
                    // 发光副本与主文本同内容：布局一致，才能把主文本的顶点逐字拷过去。
                    _glow.text = text;
                    _glow.ForceMeshUpdate(true, true);
                }
                CaptureBaseline();
            }

            BuildWordMap(text);
            InvalidateColors();
            Relayout();        // 折行数变了：主行高度与译文位置都要跟着变
            PushFaceAlpha();   // 网格重建后材质可能被 TMP 重置过，整块 alpha 重新写一次
        }

        /// <summary>主行下方的译文；null/空串表示这一行没有译文，行带按单行排版。</summary>
        internal override void SetTranslation(string translation)
        {
            _translationText = translation ?? string.Empty;
            ApplyTranslation(false);
        }

        /// <summary>
        /// 把 <see cref="_translationText"/> 落到文本上。显示与否由 <c>Options.ShowTranslation</c> 决定——
        /// 记住原始译文（而不是在拿不到译文时返回 null），否则「关掉再打开」会永远回不来。
        /// <paramref name="force"/> 用于设置变更：文本相同也要重排并重写顶点色。
        /// </summary>
        private void ApplyTranslation(bool force)
        {
            string text = _translationText ?? string.Empty;
            bool show = text.Length > 0 && _options.ShowTranslation;

            bool textChanged = force || !string.Equals(
                _translation != null ? _translation.text : string.Empty, text, StringComparison.Ordinal);
            bool stateChanged = show != _translationShown;
            _translationShown = show;

            if (_translation != null && textChanged)
            {
                _translation.text = text;
                _translation.ForceMeshUpdate(true, true);
            }

            if (_translation != null) SetRendererEnabled(_translation, _translationShown && _visible);

            if (textChanged || stateChanged || force)
            {
                Relayout();
                WriteTranslationColors();
            }
        }

        /// <summary>运行时改 Bold/Italic 也能生效（每换一行读一次 Options，设置页改动走 force）。样式变了要重排一次网格。</summary>
        private void ApplyFontStyle(bool force = false)
        {
            FontStyles styles = ResolveFontStyles();
            if (!force && styles == _fontStyles) return;
            _fontStyles = styles;

            if (_main != null) { _main.fontStyle = styles; _main.ForceMeshUpdate(true, true); }
            if (_glow != null) { _glow.fontStyle = styles; _glow.ForceMeshUpdate(true, true); }
            if (_translation != null) { _translation.fontStyle = styles; _translation.ForceMeshUpdate(true, true); }
            CaptureBaseline();
            InvalidateColors();
            PushFaceAlpha();
        }

        /// <summary>
        /// 设置页改样式时的一次性强制刷新：字号、粗斜体、发光/描边、译文开关全部重写一遍，
        /// 然后重排网格。字号之外的参数不重建文本对象，避免拖动数值时闪。
        /// </summary>
        internal override void RefreshStyle()
        {
            ApplyFontStyle(true);
            ApplyMaterialStyle();

            if (_main != null) _main.fontSize = _fontSize;
            if (_glow != null) _glow.fontSize = _fontSize;
            if (_translation != null) _translation.fontSize = _translationFontSize;

            if (_main != null) _main.ForceMeshUpdate(true, true);
            if (_glow != null) _glow.ForceMeshUpdate(true, true);
            if (_translation != null) _translation.ForceMeshUpdate(true, true);

            ApplyTranslation(true);
            InvalidateColors();
            PushFaceAlpha();
            WriteTranslationColors();
        }

        internal override void SetFontSize(float pixels)
        {
            pixels = Mathf.Max(1f, pixels);
            if (Mathf.Abs(pixels - _fontSize) < 0.01f) return;
            _fontSize = pixels;
            _translationFontSize = Mathf.Max(1f, pixels * WorldLyricsAnim.TranslationScale);

            if (_main != null) _main.fontSize = _fontSize;
            if (_glow != null) _glow.fontSize = _fontSize;
            if (_translation != null) _translation.fontSize = _translationFontSize;
            Relayout();
        }

        internal override void SetRect(float width, float height, float topOffset)
        {
            width = Mathf.Max(1f, width);
            height = Mathf.Max(1f, height);
            if (Mathf.Abs(width - _width) < 0.01f && Mathf.Abs(height - _height) < 0.01f)
            {
                if (Mathf.Abs(topOffset - _topOffset) < 0.01f) return;
                _topOffset = topOffset;
                ApplyPositions();
                return;
            }

            _width = width;
            _height = height;
            _topOffset = topOffset;
            Relayout();
        }

        /// <summary>
        /// 尺寸/字号/译文有无变了才走到这里（换行、换字号、窗口尺寸变化），逐帧路径不会进来：
        /// 主行与发光副本占上面一条带，译文占下面一条带（有译文时才切开），然后重建网格与顶点快照。
        /// </summary>
        private void Relayout()
        {
            if (_width <= 1f || _height <= 1f) return;

            float band = _translationShown
                ? Mathf.Min(_height * 0.45f, _translationFontSize * WorldLyricsAnim.TranslationBandFactor)
                : 0f;

            // 主行高度按**真实折行数**给：整块行带高是「最大行数 × 1.3 字高」，一句话只占一行时
            // 若仍按整块居中，文字上下各留半行空白，译文被推到很远——这就是「歌词和翻译间距超级大」。
            int lines = 1;
            try
            {
                TMP_TextInfo info = _main != null ? _main.textInfo : null;
                if (info != null && info.lineCount > 0) lines = Mathf.Clamp(info.lineCount, 1, Mathf.Max(1, _maxLines));
            }
            catch (Exception)
            {
                // 文本还没排版好时按单行算，下一次 Relayout 会纠正。
            }

            float mainNeeded = _fontSize * 1.35f * lines + _fontSize * 0.1f;
            float mainHeight = Mathf.Min(Mathf.Max(1f, _height - band), Mathf.Max(1f, mainNeeded));
            _mainHeight = mainHeight;

            ApplySize(_main, _width, mainHeight);
            ApplySize(_glow, _width, mainHeight);
            ApplySize(_translation, _width, Mathf.Max(1f, band));
            ApplyPositions();

            if (_main != null) _main.ForceMeshUpdate(true, true);
            if (_glow != null) _glow.ForceMeshUpdate(true, true);
            if (_translation != null) _translation.ForceMeshUpdate(true, true);
            CaptureBaseline();
            InvalidateColors();
            PushFaceAlpha();
        }

        /// <summary>
        /// 本行的 RectTransform。物体建的时候就是 <c>typeof(RectTransform)</c>，所以直接强转比
        /// <c>TMP_Text.rectTransform</c>（内部缓存 + GetComponent）更可靠：拿不到就说明物体已经不在了。
        /// </summary>
        private static RectTransform RectOf(TextMeshPro text)
        {
            return text != null ? text.transform as RectTransform : null;
        }

        private static void ApplySize(TextMeshPro text, float width, float height)
        {
            if (text == null) return;
            RectTransform rect = RectOf(text);
            if (rect == null) return;
            rect.sizeDelta = new Vector2(Mathf.Max(1f, width), Mathf.Max(1f, height));
            rect.localScale = Vector3.one;
        }

        /// <summary>
        /// 三份文本的叠放：主行/发光副本在上半条带居中，译文贴着它下面。位置每帧都可能变（跟随相机 +
        /// 淡入的 6px 上移），但只有这里（换行/换字号/尺寸变化）与 <see cref="SetRect"/> 的偏移分支会写。
        /// </summary>
        private void ApplyPositions()
        {
            float band = _translationShown && _translationFontSize > 0f
                ? Mathf.Min(_height * 0.45f, _translationFontSize * WorldLyricsAnim.TranslationBandFactor)
                : 0f;
            float mainHeight = _mainHeight > 1f ? _mainHeight : Mathf.Max(1f, _height - band);
            float mainY = band * 0.5f;
            float translationY = -mainHeight * 0.5f;

            ApplyPosition(_main, mainY, 0f);
            ApplyPosition(_glow, mainY, GlowDepthOffset);
            ApplyPosition(_translation, translationY, TranslationDepthOffset);
        }

        private void ApplyPosition(TextMeshPro text, float y, float depth)
        {
            if (text == null) return;
            RectTransform rect = RectOf(text);
            if (rect == null) return;
            rect.localPosition = new Vector3(0f, y - _topOffset, depth);
        }

        /// <summary>主文本刚重排完时快照一份顶点/UV，之后发光副本从这份快照拷顶点（PeakMusic 的 entry.Original）。</summary>
        private void CaptureBaseline()
        {
            _baseline = null;
            try
            {
                TMP_TextInfo info = _main != null ? _main.textInfo : null;
                if (info == null) return;
                _baseline = info.CopyMeshInfoVertexData();
            }
            catch (Exception)
            {
                _baseline = null;
            }
        }

        /// <summary>
        /// 字符下标 → 词片下标。yrc 的整行文本就是词片文本的顺序拼接（YrcParser:56 的 textBuilder），
        /// 长度对不上就放弃逐字（返回 null，上层整行同色），绝不按比例硬猜时间轴。
        /// </summary>
        private void BuildWordMap(string text)
        {
            _wordOfChar = null;
            _wordCount = 0;
            if (_words == null || _words.Count == 0) return;

            int total = 0;
            for (int i = 0; i < _words.Count; i++)
            {
                LyricWord word = _words[i];
                if (word != null && word.Text != null) total += word.Text.Length;
            }
            if (total != text.Length) return;

            var map = new int[text.Length];
            int at = 0;
            for (int i = 0; i < _words.Count; i++)
            {
                LyricWord word = _words[i];
                string piece = word != null && word.Text != null ? word.Text : string.Empty;
                for (int k = 0; k < piece.Length; k++, at++) map[at] = i;
            }

            _wordOfChar = map;
            _wordCount = _words.Count;

            // 逐词状态按词数预分配一次：帧循环里只读改写，不再 new（Tick 零分配）
            if (_wordLevel == null || _wordLevel.Length != _wordCount)
            {
                _wordLevel = new byte[_wordCount];
                _wordLit = new bool[_wordCount];
                _appliedLevel = new byte[_wordCount];
                _appliedLit = new bool[_wordCount];
            }
        }

        // ---------------- 逐词时间轴 ----------------

        /// <summary>
        /// 每帧入口（TMP 路径）：整体 alpha 写材质（平滑、零网格改动），逐词状态按 20 次/秒预算写顶点色。
        /// <paramref name="perWord"/> 为 false（预告行 / 没有 yrc）时整行同色，顶点色只在必要时写一次。
        /// 返回 true：本行接管着色，上层不再调 <see cref="ApplyHighlight"/>。
        /// </summary>
        internal override bool ApplyWordTimeline(long positionMs, float alpha, bool perWord)
        {
            alpha = Mathf.Clamp01(alpha);
            if (Mathf.Abs(alpha - _alpha) >= 0.001f)
            {
                _alpha = alpha;
                PushFaceAlpha();
            }

            if (_main == null) return true;

            if (!perWord || _wordOfChar == null || _wordCount == 0 || _wordLevel == null)
            {
                WriteWholeLineOnce();
                return true;
            }

            ComputeWordLevels(positionMs);
            if (!WordStateChanged()) return true;

            float now = Time.unscaledTime;
            if (now < _nextColorAt) return true;   // 预算不够就等下一帧，状态在数组里留着
            _nextColorAt = now + WorldLyricsAnim.ColorUpdateInterval;
            WriteColors(false);
            return true;
        }

        /// <summary>
        /// 逐词级别：未唱词在自己的 StartMs 前 <see cref="WorldLyricsAnim.WordFadeLeadMs"/> 开始淡入，
        /// <see cref="WorldLyricsAnim.WordFadeMs"/> 后到满；到 StartMs 即算「已唱」（换 Accent 色）。
        /// </summary>
        private void ComputeWordLevels(long positionMs)
        {
            for (int i = 0; i < _wordCount; i++)
            {
                LyricWord word = _words[i];
                if (word == null)
                {
                    _wordLevel[i] = 255;
                    _wordLit[i] = true;
                    continue;
                }

                float t = WorldLyricsAnim.Ease((positionMs - (word.StartMs - WorldLyricsAnim.WordFadeLeadMs))
                    / WorldLyricsAnim.WordFadeMs);
                _wordLevel[i] = (byte)Mathf.Clamp(Mathf.RoundToInt(t * 255f), 0, 255);
                _wordLit[i] = positionMs >= word.StartMs;
            }
        }

        private bool WordStateChanged()
        {
            if (_forceWrite) return true;
            if (_appliedLevel == null || _appliedLevel.Length != _wordCount) return true;
            // 没有 _FaceColor 通道时整块 alpha 也折进顶点色，它变了同样算「状态变了」
            if (!_faceColorOk && Mathf.Abs(_alpha - _appliedAlphaInMesh) >= 0.004f) return true;
            for (int i = 0; i < _wordCount; i++)
            {
                if (_wordLevel[i] != _appliedLevel[i] || _wordLit[i] != _appliedLit[i]) return true;
            }
            return false;
        }

        private void MarkWordStateApplied()
        {
            _forceWrite = false;
            _appliedAlphaInMesh = _alpha;
            if (_appliedLevel == null || _appliedLevel.Length != _wordCount) return;
            Array.Copy(_wordLevel, _appliedLevel, _wordCount);
            Array.Copy(_wordLit, _appliedLit, _wordCount);
        }

        /// <summary>没有 yrc 的行：整行同色（Accent），顶点色只在换行/重建网格后写一次。</summary>
        private void WriteWholeLineOnce()
        {
            float now = Time.unscaledTime;
            if (_wholeApplied && _faceColorOk) return;
            if (!_faceColorOk && Mathf.Abs(_wholeAlpha - _alpha) < 0.004f && _wholeApplied) return;
            if (now < _nextColorAt) return;

            _nextColorAt = now + WorldLyricsAnim.ColorUpdateInterval;
            WriteColors(true);
            _wholeApplied = true;
            _wholeAlpha = _alpha;
        }

        /// <summary>网格被重建（换行/换字号/换样式）后，顶点色回到 TMP 的默认值，必须重写一次。</summary>
        private void InvalidateColors()
        {
            _wholeApplied = false;
            _wholeAlpha = -1f;
            _forceWrite = true;
            _appliedAlphaInMesh = -1f;
        }

        /// <summary>整块淡入淡出：每帧只写材质 <c>_FaceColor</c> 的 alpha，不碰网格。</summary>
        private void PushFaceAlpha()
        {
            if (!_faceColorOk)
            {
                // 没有 _FaceColor 通道：alpha 退回顶点色，由 WriteColors 里的 mul 折进去（仍受 20 次/秒预算）。
                return;
            }

            SetFaceAlpha(_mainMaterial, _alpha);
            SetFaceAlpha(_glowMaterial, _alpha);
            SetFaceAlpha(_translationMaterial, _alpha * WorldLyricsAnim.TranslationAlpha);
        }

        private void SetFaceAlpha(Material material, float alpha)
        {
            if (material == null) return;
            _faceColor.a = Mathf.Clamp01(alpha);
            try { material.SetColor(FaceColorProperty, _faceColor); }
            catch (Exception) { }
        }

        /// <summary>顶点色写入口：主文本逐词两色 + 发光副本逐词 alpha。整块 alpha 由材质通道负责（缺失时乘进来）。</summary>
        private void WriteColors(bool wholeLine)
        {
            TMP_TextInfo info = _main != null ? _main.textInfo : null;
            if (info == null || info.characterInfo == null) return;

            float mul = _faceColorOk ? 1f : _alpha;

            TMP_CharacterInfo[] characters = info.characterInfo;
            for (int i = 0; i < info.characterCount; i++)
            {
                TMP_CharacterInfo character = characters[i];
                if (!character.isVisible) continue;

                int meshIndex = character.materialReferenceIndex;
                if (meshIndex < 0 || meshIndex >= info.meshInfo.Length) continue;

                Color32[] colors = info.meshInfo[meshIndex].colors32;
                int vertex = character.vertexIndex;
                if (colors == null || vertex < 0 || vertex + 3 >= colors.Length) continue;

                int level = 255;
                bool isLit = true;
                if (!wholeLine && _wordCount > 0)
                {
                    int word = WordOf(character.index);
                    if (word >= 0 && word < _wordCount)
                    {
                        level = _wordLevel[word];
                        isLit = _wordLit[word];
                    }
                }

                Color32 color = isLit ? _sung : _unsung;
                color.a = (byte)Mathf.Clamp(Mathf.RoundToInt(level * mul), 0, 255);
                colors[vertex] = color;
                colors[vertex + 1] = color;
                colors[vertex + 2] = color;
                colors[vertex + 3] = color;
            }

            try { _main.UpdateVertexData(TMP_VertexDataUpdateFlags.Colors32); }
            catch (Exception) { }

            ApplyGlowMesh(wholeLine, mul);

            // 没有 _FaceColor 通道时译文 alpha 也只能折进顶点色；有通道时它每帧由材质负责。
            if (!_faceColorOk) WriteTranslationColors();

            MarkWordStateApplied();
        }

        /// <summary>译文的顶点色：单色（无逐词），整块 alpha 由材质 <c>_FaceColor</c> 乘 TranslationAlpha 负责。</summary>
        private void WriteTranslationColors()
        {
            TMP_TextInfo info = _translation != null ? _translation.textInfo : null;
            if (info == null || info.characterInfo == null) return;

            float mul = _faceColorOk ? 1f : _alpha * WorldLyricsAnim.TranslationAlpha;
            Color32 color = _translationColor;
            color.a = (byte)Mathf.Clamp(Mathf.RoundToInt(255f * mul), 0, 255);

            TMP_CharacterInfo[] characters = info.characterInfo;
            for (int i = 0; i < info.characterCount; i++)
            {
                TMP_CharacterInfo character = characters[i];
                if (!character.isVisible) continue;

                int meshIndex = character.materialReferenceIndex;
                if (meshIndex < 0 || meshIndex >= info.meshInfo.Length) continue;

                Color32[] colors = info.meshInfo[meshIndex].colors32;
                int vertex = character.vertexIndex;
                if (colors == null || vertex < 0 || vertex + 3 >= colors.Length) continue;

                colors[vertex] = color;
                colors[vertex + 1] = color;
                colors[vertex + 2] = color;
                colors[vertex + 3] = color;
            }

            try { _translation.UpdateVertexData(TMP_VertexDataUpdateFlags.Colors32); }
            catch (Exception) { }
        }

        private int WordOf(int charIndex)
        {
            if (_wordOfChar == null || _wordOfChar.Length == 0) return 0;
            if (charIndex < 0) return 0;
            if (charIndex >= _wordOfChar.Length) return _wordOfChar[_wordOfChar.Length - 1];
            return _wordOfChar[charIndex];
        }

        /// <summary>
        /// 发光副本：先把主文本的顶点整段拷过去（两层字形必须严格重合），再逐字写「已唱更亮」的 alpha，
        /// 最后一次 UpdateVertexData(Vertices|Colors32)。光晕只有这一层，不叠影子。
        /// </summary>
        private void ApplyGlowMesh(bool wholeLine, float mul)
        {
            TMP_TextInfo source = _main != null ? _main.textInfo : null;
            TMP_TextInfo target = _glow != null ? _glow.textInfo : null;
            if (source == null || target == null) return;

            int meshes = Mathf.Min(source.meshInfo.Length, target.meshInfo.Length);
            for (int i = 0; i < meshes; i++)
            {
                Vector3[] from = _baseline != null && i < _baseline.Length ? _baseline[i].vertices : source.meshInfo[i].vertices;
                Vector3[] to = target.meshInfo[i].vertices;
                if (from == null || to == null) continue;
                Array.Copy(from, to, Mathf.Min(from.Length, to.Length));
            }

            TMP_CharacterInfo[] characters = target.characterInfo;
            if (characters != null)
            {
                for (int i = 0; i < target.characterCount; i++)
                {
                    TMP_CharacterInfo character = characters[i];
                    if (!character.isVisible) continue;

                    int meshIndex = character.materialReferenceIndex;
                    if (meshIndex < 0 || meshIndex >= target.meshInfo.Length) continue;

                    Color32[] colors = target.meshInfo[meshIndex].colors32;
                    int vertex = character.vertexIndex;
                    if (colors == null || vertex < 0 || vertex + 3 >= colors.Length) continue;

                    int level = 255;
                    bool isLit = true;
                    if (!wholeLine && _wordCount > 0)
                    {
                        int word = WordOf(character.index);
                        if (word >= 0 && word < _wordCount)
                        {
                            level = _wordLevel[word];
                            isLit = _wordLit[word];
                        }
                    }

                    Color32 color = _glowColor;
                    float scale = isLit ? _glowLitScale : _glowRestScale;
                    color.a = (byte)Mathf.Clamp(Mathf.RoundToInt(level * scale * mul), 0, 255);
                    colors[vertex] = color;
                    colors[vertex + 1] = color;
                    colors[vertex + 2] = color;
                    colors[vertex + 3] = color;
                }
            }

            try
            {
                _glow.UpdateVertexData(TMP_VertexDataUpdateFlags.Vertices | TMP_VertexDataUpdateFlags.Colors32);
            }
            catch (Exception) { }
        }

        /// <summary>
        /// 逐字上色（旧入口，保留给「按已唱词片数」的调用方）：已唱词片用 Accent、未唱用近白，
        /// 一次写完再 UpdateVertexData。TMP 路径现在由 <see cref="ApplyWordTimeline"/> 推进，这里只做等价映射。
        /// </summary>
        internal override void ApplyHighlight(int sungWords, float alpha)
        {
            _alpha = Mathf.Clamp01(alpha);

            if (_wordOfChar != null && _wordCount > 0 && _wordLevel != null)
            {
                int lit = Mathf.Clamp(sungWords, 0, _wordCount);
                for (int i = 0; i < _wordCount; i++)
                {
                    _wordLevel[i] = 255;
                    _wordLit[i] = i < lit;
                }
                WriteColors(false);
            }
            else
            {
                WriteColors(true);
                _wholeApplied = true;
                _wholeAlpha = _alpha;
            }

            PushFaceAlpha();
        }

        /// <summary>淡入淡出（不重建网格）：材质 alpha 通道；缺失时退回顶点色。</summary>
        internal override void SetAlpha(float alpha)
        {
            alpha = Mathf.Clamp01(alpha);
            if (Mathf.Abs(alpha - _alpha) < 0.002f) return;
            _alpha = alpha;
            PushFaceAlpha();
            if (_faceColorOk) return;

            // 没有 _FaceColor 通道：alpha 只能折进顶点色，仍然按 20 次/秒的预算写。
            float now = Time.unscaledTime;
            if (now < _nextColorAt) return;
            _nextColorAt = now + WorldLyricsAnim.ColorUpdateInterval;
            WriteColors(_wordOfChar == null || _wordCount == 0);
        }

        /// <summary>调色板：已唱 / 未唱 / 发光色 / 译文色。发光材质上的 _GlowColor 同步改一次。</summary>
        internal void SetPalette(Color sung, Color unsung, Color glow, Color translation)
        {
            _sung = sung;
            _unsung = unsung;
            _glowColor = glow;
            _translationColor = translation;
            if (_glowMaterial != null)
            {
                ApplyGlow(_glowMaterial, _glowColor, Mathf.Clamp01(_options.GlowStrength),
                    Mathf.Clamp(_options.GlowRadius, 0f, 1f));
            }
            InvalidateColors();
            WriteTranslationColors();
        }

        /// <summary>
        /// 整块淡到不可见时关掉渲染器，而不是把物体 SetActive(false)：
        /// 物体保持激活，TMP 的 ForceMeshUpdate/顶点上传才不会被「未激活」挡住（换歌时牌可能正淡着）。
        /// </summary>
        internal override void SetVisible(bool visible)
        {
            if (_visible == visible) return;
            _visible = visible;
            try
            {
                SetRendererEnabled(_main, visible);
                SetRendererEnabled(_glow, visible);
                SetRendererEnabled(_translation, visible && _translationShown);
            }
            catch (Exception)
            {
                // 正在被销毁的对象，忽略。
            }
        }

        private static void SetRendererEnabled(TextMeshPro text, bool enabled)
        {
            if (text == null) return;
            Renderer renderer = text.renderer;
            if (renderer != null)
            {
                renderer.enabled = enabled;
                return;
            }
            if (text.gameObject.activeSelf != enabled) text.gameObject.SetActive(enabled);
        }

        internal override float PreferredWidth
        {
            get { return _main != null ? _main.preferredWidth : 0f; }
        }

        internal override float PreferredHeight
        {
            get { return _main != null ? _main.preferredHeight : 0f; }
        }

        /// <summary>
        /// 自检：一行里把「字为什么看不见」需要的全部状态打出来——字体、字号、样式、行带尺寸、图集、shader、队列、
        /// 排序号、层号、渲染器是否开着、顶点色 alpha、字符/顶点数、世界包围盒。
        /// 字符数为 0 或顶点数为 0 表示网格是空的；atlas MISSING 表示材质丢了图集。
        /// </summary>
        internal override string SelfCheck()
        {
            try
            {
                TextMeshPro text = _main;
                if (text == null) return "tmp=missing";

                Renderer renderer = text.renderer;
                Material material = renderer != null ? renderer.sharedMaterial : null;
                Texture atlas = material != null ? material.mainTexture : null;
                RectTransform rect = RectOf(text);
                Vector2 size = rect != null ? rect.sizeDelta : Vector2.zero;

                int characters = 0;
                int vertices = 0;
                TMP_TextInfo info = text.textInfo;
                if (info != null)
                {
                    characters = info.characterCount;
                    if (info.meshInfo != null && info.meshInfo.Length > 0 && info.meshInfo[0].vertices != null)
                    {
                        vertices = info.meshInfo[0].vertices.Length;
                    }
                }

                Bounds bounds = renderer != null ? renderer.bounds : default(Bounds);
                TMP_FontAsset font = text.font;
                string fontText = font != null
                    ? font.name + "(" + font.faceInfo.pointSize + "pt)"
                    : "NULL";

                return "font=" + fontText
                    + " px=" + text.fontSize.ToString("0")
                    + " style=" + _fontStyles
                    + " rect=" + size.x.ToString("0") + "x" + size.y.ToString("0")
                    + " chars=" + characters
                    + " verts=" + vertices
                    + " mat=" + (material != null ? material.name : "NULL")
                    + " shader=" + (material != null && material.shader != null ? material.shader.name : "NULL")
                    + " atlas=" + (atlas != null ? "ok(" + atlas.width + "x" + atlas.height + ")" : "MISSING")
                    + " ztest=" + (material != null && material.HasProperty(ZTestProperty)
                        ? (_throughWallApplied ? "Always" : "present")
                        : "absent")
                    + " queue=" + (material != null ? material.renderQueue : 0)
                    + " sortOrder=" + (renderer != null ? renderer.sortingOrder : 0)
                    + " layer=" + text.gameObject.layer
                    + " renderer=" + (renderer != null ? (renderer.enabled ? "on" : "off") : "none")
                    + " alpha=" + Mathf.Clamp(Mathf.RoundToInt(_alpha * 255f), 0, 255)
                    + " words=" + _wordCount
                    + " translation=" + (_translationShown ? "on" : "off")
                    + " bounds=" + bounds.size.x.ToString("0.00") + "x" + bounds.size.y.ToString("0.00");
            }
            catch (Exception e)
            {
                return "self-check failed: " + e.GetType().Name + ": " + e.Message;
            }
        }

        internal override void Release()
        {
            _baseline = null;
            _wordOfChar = null;
            _words = null;
            _text = string.Empty;
            _translationText = string.Empty;
            _wordLevel = null;
            _wordLit = null;
            _appliedLevel = null;
            _appliedLit = null;

            if (_main != null)
            {
                try { UnityEngine.Object.Destroy(_main.gameObject); } catch (Exception) { }
                _main = null;
            }
            if (_glow != null)
            {
                try { UnityEngine.Object.Destroy(_glow.gameObject); } catch (Exception) { }
                _glow = null;
            }
            if (_translation != null)
            {
                try { UnityEngine.Object.Destroy(_translation.gameObject); } catch (Exception) { }
                _translation = null;
            }

            // 克隆材质归本行所有：字体资产是共享的（WorldLyricsFont 管），克隆不是。
            if (_mainMaterial != null)
            {
                try { UnityEngine.Object.Destroy(_mainMaterial); } catch (Exception) { }
                _mainMaterial = null;
            }
            if (_glowMaterial != null)
            {
                try { UnityEngine.Object.Destroy(_glowMaterial); } catch (Exception) { }
                _glowMaterial = null;
            }
            if (_translationMaterial != null)
            {
                try { UnityEngine.Object.Destroy(_translationMaterial); } catch (Exception) { }
                _translationMaterial = null;
            }
        }

        private static void Note(Action<string> log, string message)
        {
            if (log == null || string.IsNullOrEmpty(message)) return;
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
