using Muonium.Peak.Core.Contract;

namespace Muonium.Peak.WorldLyrics
{
    /// <summary>
    /// 一行歌词的渲染对象。两个实现：TMP 版（<see cref="WorldLyricsTmpLine"/>，逐字顶点色 + 复制一份发光副本）
    /// 与降级 uGUI 版（<see cref="WorldLyricsLegacyLine"/>，TMP/字体资产建不起来时用）。
    /// 坐标一律是「画布像素」：1 单位 = 参考距离上 1 个屏幕像素，世界尺寸由摆放方（WorldLyricsView）的
    /// <c>dist / Distance</c> 缩放负责，所以屏幕上的字高与距离无关。
    /// 只在主线程调用。
    /// </summary>
    internal abstract class WorldLyricsLine
    {
        /// <summary>换行/换歌时传整行；null 表示「这一行没有内容」。</summary>
        internal abstract void SetLine(LyricLine line);

        /// <summary>字号（画布像素）。</summary>
        internal abstract void SetFontSize(float pixels);

        /// <summary>行带：宽、高与顶边离行带顶的距离（画布像素）。位置/尺寸真的变了才重排网格。</summary>
        internal abstract void SetRect(float width, float height, float topOffset);

        /// <summary>
        /// 上色。<paramref name="sungWords"/> 是已开始演唱的词片数，-1 表示「整行同色」
        /// （没有 yrc，或词片文本和整行文本对不上——这种情况下不猜时间轴）。
        /// <paramref name="alpha"/> 是整块不透明度，TMP 版写进顶点色 alpha，uGUI 版由 CanvasGroup 负责。
        /// </summary>
        internal abstract void ApplyHighlight(int sungWords, float alpha);

        /// <summary>
        /// 只改整块不透明度（淡入淡出）。TMP 版重写顶点色 alpha（不重建网格），uGUI 版改行色 alpha。
        /// 与 <see cref="ApplyHighlight"/> 分开，是因为淡入淡出每帧都在变，不该被 15 次/秒的高亮限流卡成台阶。
        /// </summary>
        internal abstract void SetAlpha(float alpha);

        /// <summary>整块淡到不可见时连渲染对象一起关掉（TMP 版走 MeshRenderer，Canvas 的 enable 管不到它）。</summary>
        internal abstract void SetVisible(bool visible);

        /// <summary>
        /// 主行下方的译文/副行；null 或空串表示这一行没有译文（行带按单行排版）。
        /// 默认空实现：uGUI 降级路径不显示译文（TMP 建不起来时的降级，日志里会写明走了哪条路）。
        /// </summary>
        internal virtual void SetTranslation(string translation)
        {
        }

        /// <summary>
        /// 按播放进度推进这一行的动效：整块 alpha 写进材质（每帧、零网格改动）；<paramref name="perWord"/> 为 true
        /// （当前行）时再按词自带 StartMs 淡入未唱词、把已唱词换成 Accent。
        /// 返回 true 表示本行接管了着色与整块透明度，上层不要再调 <see cref="ApplyHighlight"/>；
        /// false（默认，uGUI 降级路径）表示上层仍按整行两色推进。
        /// 预告行传 false：它的词都在未来，逐词推进只会把它整行按到 alpha 0。
        /// </summary>
        internal virtual bool ApplyWordTimeline(long positionMs, float alpha, bool perWord)
        {
            return false;
        }

        /// <summary>排版后的实际文字宽高（画布像素），底板按它收紧。</summary>
        internal abstract float PreferredWidth { get; }

        internal abstract float PreferredHeight { get; }

        /// <summary>
        /// 一条自检快照（材质/图集/图元/渲染器状态），给「牌在跑但看不见」这类现场定位用。
        /// 只读 Unity 对象、不改状态，可以在任意帧调用。
        /// </summary>
        internal abstract string SelfCheck();

        /// <summary>
        /// 运行中改了字号/粗斜体/发光/描边/译文开关时强制刷新一次（不换行、不重建文本对象）。
        /// 默认空实现：uGUI 降级路径没有这些材质级样式，字号与行带由上层重新下发。
        /// </summary>
        internal virtual void RefreshStyle()
        {
        }

        /// <summary>释放自建材质等资源；实例随之不可再用。</summary>
        internal abstract void Release();
    }
}
