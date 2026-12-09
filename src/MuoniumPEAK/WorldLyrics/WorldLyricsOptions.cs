using System;

namespace Muonium.Peak.WorldLyrics
{
    /// <summary>
    /// 两行歌词在屏幕上的分布方式。
    /// </summary>
    public enum WorldLyricsSideLayout
    {
        /// <summary>左右各一行：当前行在左（0.22），下一行在右（0.78）。这是「沿人物视角左右两侧」的默认形态。</summary>
        Both = 0,

        /// <summary>两行都在左侧，下一行在当前行下方。</summary>
        LeftOnly = 1,

        /// <summary>旧行为：两行居中，一行在另一行下面。</summary>
        Center = 2,
    }

    /// <summary>
    /// 世界歌词牌的尺寸与位置参数。字段随时可改，下一次帧更新生效；越界值在读取处再夹一次，
    /// 所以接线方（Config / PlayerPanel）写错值也不会把牌缩到 0 或翻到相机背后。
    /// 不读 Unity 对象，构造即可用；只在主线程读。
    ///
    /// 摆放模型照 PeakMusic（.artifacts/pm/PeakMusic/PeakMusic/WorldLyricRenderer.cs:1475-1549）：
    /// 每行一个 Viewport（x,y ∈ 0..1）→ 相机到该视口点的方向 × 距离 = 锚点，朝向相机再按左右侧倾斜。
    /// </summary>
    public sealed class WorldLyricsOptions
    {
        // ---------------- 摆放（视口模型） ----------------

        /// <summary>
        /// 歌词牌到相机的标称距离（米）。视口锚点方向由它决定，实际距离还会被「墙前拉近」和距离平滑改写
        /// （见 <see cref="Occlusion"/>）。读取处夹在 0.4 与 12 之间，并且不小于相机远裁剪面的一半。
        /// 默认 2.4m：PEAK 的主相机近裁剪面实测 1.00m（见启动日志），低于 ~1.05m 的牌会被近裁剪面切掉；
        /// 2.4m 又能保留明显的 3D 视差（太近会贴脸，太远会缩成一行小字）。
        /// </summary>
        public float Distance = 2.4f;

        /// <summary>
        /// 屏幕水平方向的左右边距（视口比例）。左右布局里当前行在 <c>SideX</c>，下一行在 <c>1 - SideX</c>。
        /// 夹在 0.05 与 0.45 之间。
        /// </summary>
        public float SideX = 0.22f;

        /// <summary>
        /// 两行歌词的基准视口高度（0..1，越大越靠上）。当前行就是它，下一行减 <see cref="LineGap"/>。
        /// 最终值再夹到 0.2..0.8（照 PeakMusic:1467 的 Clamp(LyricY, 0.2, 0.8)）。
        /// </summary>
        public float LyricY = 0.58f;

        /// <summary>两行之间的视口高度差（0..1）。夹在 0.02 与 0.5 之间。</summary>
        public float LineGap = 0.16f;

        /// <summary>
        /// 视线跟随开关。true（默认）：每帧按当前视口重算锚点，牌跟着视角走（PeakMusic 的做法）。
        /// false：锚点在他第一次算出来的世界位置冻结，转头时牌留在原地（有真实空间感的静态挂法）；
        /// 换行/换歌会把冻结位置重置到新行的视口点。
        /// </summary>
        public bool KeepInView = true;

        /// <summary>
        /// 每行寿命内的视口上飘速度（视口单位/秒，0 关闭）。照 PeakMusic:1466-1468 的「出生后缓慢上浮」，
        /// 只是幅度小得多（默认上限 0.06）。夹在 0 与 0.15 之间。
        /// </summary>
        public float Drift = 0.02f;

        /// <summary>
        /// 左右两侧的外翻倾斜角（度）。左侧取 -Yaw，右侧取 +Yaw（照 PeakMusic:1528-1529 的
        /// <c>Quaternion.Euler(-num27*0.35, side*num27*0.75, 0)</c>：depthLevel 1 → num27=6 → Yaw 4.5 / Pitch -2.1；
        /// depthLevel 2 → num27=13 → Yaw 9.75 / Pitch -4.55）。夹在 0 与 45 之间。
        /// </summary>
        public float Yaw = 4.5f;

        /// <summary>两行的俯仰倾斜角（度，负值让牌顶向相机方向倒）。含义与夹取同 <see cref="Yaw"/>。</summary>
        public float Pitch = -2.1f;

        /// <summary>
        /// 墙前拉近开关：true（默认）时用 <c>Physics.SphereCast</c> 探墙，把距离压到墙前
        /// （PeakMusic:1482-1506 的同一套算法），命中后 <c>dist = min(Distance, max(0.35, hit.distance - 0.18))</c>。
        /// 这是「牌被地形挡住 → 什么都看不见」的唯一可靠对策：它不依赖任何 shader 变体，
        /// 而穿透 shader 的 <c>_ZTest</c> 在 PEAK 的 TMP SDF shader 里并不保证存在（见 WorldLyricsTmpLine）。
        /// </summary>
        public bool Occlusion = true;

        /// <summary>墙前拉近的下限（米）。夹在 0.1 与 1.0 之间；同时永不小于相机近裁剪面 + 0.02。</summary>
        public float MinDistance = 0.35f;

        // ---------------- 字号与行宽 ----------------

        /// <summary>
        /// 字号倍率：1.0 表示当前行字高占屏幕高度的 <see cref="LineHeightFraction"/>。夹在 0.2 与 4 之间。
        /// 它改的是画布像素字号（栅格分辨率），世界缩放只负责 dist/Distance——
        /// 于是放大字号是「更清晰的更大字」，而不是把同一张图集拉糊。
        /// </summary>
        public float FontScale = 1f;

        /// <summary>
        /// 当前行字高占屏幕高度的比例（再乘 <see cref="FontScale"/>）。夹在 0.008 与 0.2 之间。
        /// 默认 0.10：照参考图实测（单行文本块高 ≈ 单行字高 × 1.2，1080p 下约 110–125px），
        /// </summary>
        public float LineHeightFraction = 0.10f;

        /// <summary>下一行相对当前行的字号比例（淡化用）。夹在 0.2 与 1 之间。</summary>
        public float NextLineScale = 0.72f;

        /// <summary>居中模式下牌宽占屏幕宽度的比例。夹在 0.1 与 0.98 之间。</summary>
        public float WidthFraction = 0.62f;

        /// <summary>
        /// 左右布局下每行行带占屏幕宽度的比例。夹在 0.1 与 0.5 之间。
        /// 默认 0.40：两行分别在 0.22 / 0.78，行带太宽会在屏幕中间撞在一起。
        /// </summary>
        public float SideWidthFraction = 0.40f;

        /// <summary>
        /// 居中模式下额外加在 <see cref="LyricY"/> 上的上下偏移（视口比例，负值向下）。
        /// 只在 <see cref="WorldLyricsSideLayout.Center"/> 生效，夹在 -0.4 与 0.4 之间。
        /// </summary>
        public float VerticalOffset = -0.18f;

        // ---------------- 字体风格（照参考视频：白色粗斜体 + 柔和外发光，无底板） ----------------

        /// <summary>
        /// 首选字体文件名（系统 Fonts 目录内，例如 <c>msyhbd.ttc</c>）。找不到时由 <see cref="WorldLyricsFont"/>
        /// 按内置候选顺序回退，不会因为写错名字就不出字。空串表示直接用内置顺序。
        /// </summary>
        public string Font = "msyhbd.ttc";

        /// <summary>TMP 字体样式里的粗体（<c>FontStyles.Bold</c>）。与 <see cref="Italic"/> 一起构成参考图的白色粗正体。</summary>
        public bool Bold = true;

        /// <summary>TMP 字体样式里的斜体（<c>FontStyles.Italic</c>）。默认关闭，保持参考图的粗正体。</summary>
        public bool Italic = false;

        /// <summary>
        /// 外发光强度（0..1）。1 = 已唱词也带满强度光晕，0 = 完全不发光。
        /// 实际写进顶点色的是 <c>强度 × 已唱/未唱系数</c>：已唱 0.9、未唱 0.35，所以默认 0.55 得到 0.50 / 0.19，
        /// 是「一圈柔和光晕」而不是四道影子——发光副本只有一份，见 WorldLyricsTmpLine。
        /// </summary>
        public float GlowStrength = 0.55f;

        /// <summary>外发光半径（0..1，映射到 TMP SDF 的 <c>_GlowOuter</c>；<c>_GlowInner</c> 取它的 0.1 倍）。夹在 0 与 1 之间。</summary>
        public float GlowRadius = 0.28f;

        /// <summary>
        /// 描边宽度（TMP SDF 的 <c>_OutlineWidth</c>，相对 em 的 SDF 外扩量）。0（默认）= 不描边，
        /// 只靠外发光托字；0.02–0.05 是「极细一圈」，再大就开始吃笔画。夹在 0 与 0.5 之间。
        /// </summary>
        public float OutlineWidth = 0f;

        /// <summary>主行下方是否显示译文（<c>LyricsDoc.Translation</c> 对应行非空时）。字号约 0.48、alpha 0.85、1 个 Shadow。</summary>
        public bool ShowTranslation = true;

        // ---------------- 穿透与显示 ----------------

        /// <summary>
        /// 穿透地形开关：TMP 行会把材质换成 TextMeshPro/Distance Field 并把 _ZTest 改成 Always（照 PeakMusic）。
        /// 但只有在那个 shader 变体真的带 _ZTest 时才生效；否则保留字体自带材质、关掉穿透，
        /// 遮挡完全交给 <see cref="Occlusion"/> 的墙前拉近，日志里会写明走了哪条路。
        /// </summary>
        public bool AlwaysOnTop = true;

        /// <summary>
        /// 一行最多显示几行（TMP 的 maxVisibleLines）：超出用 Ellipsis 裁掉，不会溢出到另一行的行带里。
        /// 行带高度固定为字号 × 2.6，2 行是默认值。
        /// </summary>
        public int MaxLines = 2;

        /// <summary>
        /// 预告行的不透明度。默认 0（不显示）——用户要的是「逐词拼出一句 → 整句消散 → 下一句再逐词出现」，
        /// 预告行会提前把下一句整句亮在屏幕上，让每一句看起来都是直接出现、没有逐词过程。
        /// 想恢复参考视频的「两句同屏」就把它调到 0.5–0.8。
        /// </summary>
        public float NextLineAlpha = 0f;

        /// <summary>
        /// 相机到本地角色的距离超过它就整块隐藏。0（默认）关闭该规则。
        /// 牌是相对相机每帧摆放的，本来不存在「太远」，这条只在 Camera.main 不是玩家自己的相机时才有意义。
        /// </summary>
        public float MaxPlayerDistance;

        /// <summary>距离衰减起点；0 关闭衰减。</summary>
        public float FadeStartDistance;

        /// <summary>距离衰减终点，必须大于 FadeStartDistance。</summary>
        public float FadeEndDistance;

        /// <summary>淡入淡出时长（秒）。用非缩放时间，暂停菜单里也能收干净。</summary>
        public float FadeSeconds = 0.25f;

        /// <summary>
        /// 左右分布方式。<see cref="WorldLyricsSideLayout.Both"/>（默认）是「沿人物视角左右两侧」。
        /// </summary>
        public WorldLyricsSideLayout SideLayout = WorldLyricsSideLayout.Both;
    }
}


