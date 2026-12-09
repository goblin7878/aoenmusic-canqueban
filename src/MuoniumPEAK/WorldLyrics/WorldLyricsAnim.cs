using UnityEngine;

namespace Muonium.Peak.WorldLyrics
{
    /// <summary>
    /// 世界歌词的全部动效时长与缓动，集中在这一处：改节奏只改这里，别把毫秒数散进 View / 行实现里。
    /// 缓动一律 <see cref="Mathf.SmoothStep"/>（t²(3-2t) 的 S 形曲线），不做 BPM 分析——
    /// 参考视频里没有可靠节拍数据，节奏感改由「行时长自适应」给出（见 <see cref="PaceForLine"/>）。
    ///
    /// 只有常量与纯函数，不读 Unity 对象、不持有状态，可以在任意线程调用（实际只在主线程用）。
    /// </summary>
    internal static class WorldLyricsAnim
    {
        // ---------------- 行级（毫秒，基准值，最后还要乘行速 Pace） ----------------

        /// <summary>行淡入的提前量：StartMs 前这么久开始淡入。</summary>
        internal const float LineFadeInLeadMs = 200f;

        /// <summary>行淡入时长（淡入从 0 到目标 alpha）。</summary>
        internal const float LineFadeInMs = 200f;

        /// <summary>
        /// 行结束的淡出时长（毫秒）。淡出窗口**必须在下一句开口前收干净**：
        /// 换行点（下一句 StartMs）那一刻旧行 alpha 已经是 0，屏幕上不会同时挂着两句。
        /// </summary>
        internal const float LineFadeOutMs = 420f;

        /// <summary>淡入同时的轻微放大起点（0.94 → 1.0）。</summary>
        internal const float LineScaleFrom = 0.94f;

        /// <summary>淡入同时的上移量（画布像素）：从 +6（下方）升到 0。</summary>
        internal const float LineRisePx = 6f;

        // ---------------- 逐词 ----------------

        /// <summary>未唱词开始淡入的提前量（相对该词的 StartMs）。</summary>
        internal const float WordFadeLeadMs = 120f;

        /// <summary>单词淡入完成所需的时长。</summary>
        internal const float WordFadeMs = 200f;

        // ---------------- 换行交叉淡化 ----------------

        /// <summary>旧行淡出 / 新行淡入的交叉时长。</summary>
        internal const float CrossFadeMs = 250f;

        /// <summary>交叉淡化期间旧行上移的画布像素。</summary>
        internal const float CrossFadeRisePx = 12f;

        // ---------------- 行速自适应 ----------------

        /// <summary>「短行」的分界（毫秒）：不长于它就按最快的节奏走。</summary>
        internal const float PaceShortMs = 1200f;

        /// <summary>「长行」的分界（毫秒）：不短于它就按最慢的节奏走。</summary>
        internal const float PaceLongMs = 6000f;

        /// <summary>短行的时长系数（动画略快）。</summary>
        internal const float PaceFast = 0.82f;

        /// <summary>长行的时长系数（动画略慢）。</summary>
        internal const float PaceSlow = 1.25f;

        /// <summary>任一阶段时长乘完行速后的下限（毫秒）：再快也别闪成一帧。</summary>
        internal const float PhaseMinMs = 120f;

        /// <summary>任一阶段时长乘完行速后的上限（毫秒）：再慢也别拖到下一句。</summary>
        internal const float PhaseMaxMs = 420f;

        // ---------------- 译文 ----------------

        /// <summary>译文字号相对主行的比例。</summary>
        internal const float TranslationScale = 0.48f;

        /// <summary>译文的整块不透明度（再乘行的淡入淡出）。</summary>
        internal const float TranslationAlpha = 0.85f;

        /// <summary>译文行带高度 = 译文字号 × 它。</summary>
        internal const float TranslationBandFactor = 1.35f;

        // ---------------- 性能预算 ----------------

        /// <summary>顶点色（逐词上色）每秒最多写几次；整块 alpha 走材质，不受这条限制。</summary>
        internal const int MaxColorUpdatesPerSecond = 20;

        /// <summary>两次顶点色写入之间的最短间隔（秒）。</summary>
        internal static readonly float ColorUpdateInterval = 1f / MaxColorUpdatesPerSecond;

        /// <summary>S 形缓动：输入被夹到 0..1，输出也是 0..1。</summary>
        internal static float Ease(float t)
        {
            return Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t));
        }

        /// <summary>
        /// 行速：短行动画略快、长行动画略慢。
        /// <c>pace = Lerp(0.82, 1.25, clamp01((行时长 - 1200) / (6000 - 1200)))</c>；
        /// 行时长未知（没有 EndMs）时按长行算，免得句子越唱越飘。
        /// </summary>
        internal static float PaceForLine(long startMs, long endMs)
        {
            if (endMs <= startMs) return PaceSlow;
            float span = endMs - startMs;
            if (span <= PaceShortMs) return PaceFast;
            if (span >= PaceLongMs) return PaceSlow;
            return Mathf.Lerp(PaceFast, PaceSlow, (span - PaceShortMs) / (PaceLongMs - PaceShortMs));
        }

        /// <summary>把基准时长换成实际时长：<c>clamp(基准 × pace, 120, 420)</c> 毫秒。</summary>
        internal static float PhaseMs(float baseMs, float pace)
        {
            return Mathf.Clamp(baseMs * pace, PhaseMinMs, PhaseMaxMs);
        }
    }
}

