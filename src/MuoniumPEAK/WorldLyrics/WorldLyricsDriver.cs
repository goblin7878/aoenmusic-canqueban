using System;
using UnityEngine;

namespace Muonium.Peak.WorldLyrics
{
    /// <summary>
    /// 世界歌词的逐帧驱动。挂在 WorldLyricsView 自己的根物体上，跟着根一起被销毁。
    /// LateUpdate + 高执行序号：MainCameraMovement 是 [DefaultExecutionOrder(500)] + LateUpdate
    /// （MainCameraMovement.cs:5 / :61，FOV 与机位都在那里写），先让它算完再摆牌，牌才不会慢一帧。
    /// </summary>
    [DefaultExecutionOrder(10000)]
    internal sealed class WorldLyricsDriver : MonoBehaviour
    {
        internal WorldLyricsView View;

        private void LateUpdate()
        {
            WorldLyricsView view = View;
            if (view == null) return;
            try
            {
                view.Tick();
            }
            catch (Exception e)
            {
                Debug.LogWarning("[MuoniumPEAK/WorldLyrics] frame failed: " + e.GetType().Name + ": " + e.Message);
            }
        }
    }
}
