using System;
using Muonium.Peak.Core.Contract;
using Muonium.Peak.UI.Cover;
using UnityEngine;
using UnityEngine.UI;

namespace Muonium.Peak.UI.Island
{
    /// <summary>
    /// Collapsed state: the always-on-top capsule (cover, playback status, title · artist, the line
    /// being sung, hairline progress and the transport action). It holds no state of its own, so the
    /// owner stays the single writer of every control.
    ///
    /// State and action are two separate widgets on purpose: the status light on the left reports
    /// what the player is doing, the button on the right edge is the only clickable transport
    /// control and its label always names the action a click performs.
    /// </summary>
    internal sealed class IslandCapsule
    {
        internal const float Width = 460f;
        internal const float Height = 60f;

        private const int Radius = 26;   // half of the 60 px height keeps the capsule reading as a pill
        private const float SidePadding = 14f;

        // Left cluster: 40 px cover, then the status light, then the text column. The transport
        // button is pinned to the right edge so a glance never mixes up state with action.
        private const float CoverLeft = 10f;
        private const float CoverSize = 40f;
        private const int CoverRadius = 8;
        private const float StateDotLeft = 56f;
        private const float StateDotSize = 8f;
        private const float StateTextLeft = 68f;
        private const float StateTextWidth = 40f;
        private const float TextLeft = 112f;
        private const float ActionWidth = 52f;
        private const float ActionHeight = 26f;
        private const float ActionRight = 10f;
        private const float TextRight = ActionRight + ActionWidth + 6f;

        private const string IdleTitle = "未在播放";
        private const string NoTrackText = "无播放";
        private const string PlayingText = "播放中";
        private const string PausedText = "已暂停";
        private const string PauseActionText = "暂停";
        private const string PlayActionText = "播放";
        private const string Ellipsis = "…";

        private Action<string> _log;
        private CoverView _cover;
        private Text _title;
        private Text _lyric;
        private Image _stateDot;
        private Text _stateLabel;
        private Button _action;
        private Text _actionLabel;
        private RectTransform _progressFill;

        internal RectTransform Root { get; private set; }

        internal void Build(RectTransform parent, Action onToggle, Action onPlayPause, Action<string> log)
        {
            _log = log;

            GameObject go = UiFactory.NewObject("Capsule", parent);
            Root = (RectTransform)go.transform;

            var background = UiFactory.ApplyRounded(go.AddComponent<Image>(), Radius);
            background.color = UiTheme.Surface;
            background.raycastTarget = true;

            var toggle = go.AddComponent<Button>();
            toggle.targetGraphic = background;
            toggle.navigation = new Navigation { mode = Navigation.Mode.None };
            if (onToggle != null) toggle.onClick.AddListener(delegate { onToggle(); });

            BuildCover();

            // Status light: a generated dot plus a word. A dot reads at a glance and, unlike a glyph,
            // never depends on the OS font carrying U+25B6; the word says the same thing in text and
            // uses Accent only while playing.
            _stateDot = UiFactory.ApplyRounded(UiFactory.NewImage("Capsule.State.Dot", Root, UiTheme.TextDim), (int)(StateDotSize * 0.5f));
            RectTransform dotRect = UiFactory.RectOf(_stateDot);
            dotRect.anchorMin = new Vector2(0f, 0.5f);
            dotRect.anchorMax = new Vector2(0f, 0.5f);
            dotRect.pivot = new Vector2(0f, 0.5f);
            dotRect.anchoredPosition = new Vector2(StateDotLeft, 0f);
            dotRect.sizeDelta = new Vector2(StateDotSize, StateDotSize);
            _stateDot.raycastTarget = false;

            _stateLabel = UiFactory.NewText("Capsule.State.Text", Root, NoTrackText, 11, TextAnchor.MiddleLeft, UiTheme.TextDim);
            RectTransform stateRect = UiFactory.RectOf(_stateLabel);
            stateRect.anchorMin = new Vector2(0f, 0.5f);
            stateRect.anchorMax = new Vector2(0f, 0.5f);
            stateRect.pivot = new Vector2(0f, 0.5f);
            stateRect.anchoredPosition = new Vector2(StateTextLeft, 0f);
            stateRect.sizeDelta = new Vector2(StateTextWidth, 20f);
            _stateLabel.horizontalOverflow = HorizontalWrapMode.Overflow;

            // The action button: right edge, label = what the click does ("暂停" while playing).
            _action = UiFactory.NewButton("Capsule.PlayPause", Root, PlayActionText, delegate { if (onPlayPause != null) onPlayPause(); }, 13);
            RectTransform chip = UiFactory.RectOf(_action);
            chip.anchorMin = new Vector2(1f, 0.5f);
            chip.anchorMax = new Vector2(1f, 0.5f);
            chip.pivot = new Vector2(1f, 0.5f);
            chip.anchoredPosition = new Vector2(-ActionRight, 0f);
            chip.sizeDelta = new Vector2(ActionWidth, ActionHeight);
            _actionLabel = _action.GetComponentInChildren<Text>();

            _title = UiFactory.NewText("Capsule.Title", Root, IdleTitle, 17, TextAnchor.MiddleLeft, UiTheme.Text);
            UiFactory.Stretch(UiFactory.RectOf(_title), TextLeft, 5f, TextRight, 29f);
            _title.horizontalOverflow = HorizontalWrapMode.Overflow;

            // Second row: the line being sung, directly under the title and above the progress hairline.
            _lyric = UiFactory.NewText("Capsule.Lyric", Root, string.Empty, 12, TextAnchor.MiddleLeft, UiTheme.TextDim);
            UiFactory.Stretch(UiFactory.RectOf(_lyric), TextLeft, 31f, TextRight, 13f);
            _lyric.horizontalOverflow = HorizontalWrapMode.Overflow;

            Image track = UiFactory.NewImage("Capsule.Progress.Background", Root, UiTheme.Bar);
            RectTransform trackRect = UiFactory.RectOf(track);
            trackRect.anchorMin = new Vector2(0f, 0f);
            trackRect.anchorMax = new Vector2(1f, 0f);
            trackRect.pivot = new Vector2(0.5f, 0f);
            trackRect.offsetMin = new Vector2(TextLeft, 7f);
            trackRect.offsetMax = new Vector2(-SidePadding, 10f);

            Image fill = UiFactory.NewImage("Capsule.Progress.Fill", track.transform, UiTheme.Accent);
            _progressFill = UiFactory.RectOf(fill);
            _progressFill.anchorMin = Vector2.zero;
            _progressFill.anchorMax = new Vector2(0f, 1f);
            _progressFill.offsetMin = Vector2.zero;
            _progressFill.offsetMax = Vector2.zero;
        }

        /// <summary>40 px artwork slot; its own rect is the exact slot size CoverView stretches into.</summary>
        private void BuildCover()
        {
            RectTransform slot = UiFactory.NewRect("Capsule.Cover", Root);
            slot.anchorMin = new Vector2(0f, 0.5f);
            slot.anchorMax = new Vector2(0f, 0.5f);
            slot.pivot = new Vector2(0f, 0.5f);
            slot.anchoredPosition = new Vector2(CoverLeft, 0f);
            slot.sizeDelta = new Vector2(CoverSize, CoverSize);

            _cover = CoverRounded.AttachCover(slot, CoverRadius, _log);
        }

        /// <summary>Single-line "title · artist", the shape the reference capsule uses.</summary>
        internal void SetTrack(Track track)
        {
            // null and "" both clear the slot back to its plate, so a track without artwork and no
            // track at all degrade to the same idle square instead of a stale picture.
            if (_cover != null) _cover.SetUrl(track == null ? null : track.CoverUrl);

            if (_title == null) return;
            if (track == null)
            {
                _title.text = IdleTitle;
                return;
            }

            string title = string.IsNullOrEmpty(track.Title) ? "未知曲目" : track.Title;
            _title.text = string.IsNullOrEmpty(track.Artists) ? title : title + " · " + track.Artists;
        }

        /// <summary>
        /// The line being sung. Null or empty leaves the row blank on purpose: the capsule must not
        /// grow a placeholder it cannot get rid of, and an empty row reads as "nothing to sing".
        /// </summary>
        internal void SetLyricLine(string text)
        {
            if (_lyric == null) return;

            string content = text ?? string.Empty;
            if (content.Length == 0)
            {
                if (_lyric.text.Length != 0) _lyric.text = string.Empty;
                return;
            }

            string fitted = Fit(_lyric, content);
            if (!string.Equals(_lyric.text, fitted, StringComparison.Ordinal)) _lyric.text = fitted;
        }

        /// <summary>
        /// Paints the status light from the authoritative player state. Called every frame, so it
        /// writes only when the reading changed: the caller does not have to detect transitions.
        /// </summary>
        internal void SetPlaybackState(bool hasTrack, bool playing)
        {
            bool isPlaying = hasTrack && playing;
            string status = !hasTrack ? NoTrackText : (isPlaying ? PlayingText : PausedText);
            Color color = isPlaying ? UiTheme.Accent : UiTheme.TextDim;

            if (_stateLabel != null)
            {
                if (!string.Equals(_stateLabel.text, status, StringComparison.Ordinal)) _stateLabel.text = status;
                if (_stateLabel.color != color) _stateLabel.color = color;
            }

            if (_stateDot != null && _stateDot.color != color) _stateDot.color = color;

            // The action label names the click, never the state: while playing the button says
            // "暂停" because pressing it pauses.
            if (_actionLabel != null)
            {
                string action = isPlaying ? PauseActionText : PlayActionText;
                if (!string.Equals(_actionLabel.text, action, StringComparison.Ordinal)) _actionLabel.text = action;
            }

            // With nothing loaded a transport click is a no-op, so the button is withdrawn rather
            // than offered as a dead control.
            if (_action != null && _action.gameObject.activeSelf != hasTrack) _action.gameObject.SetActive(hasTrack);
        }

        internal void SetProgress(long positionMs, long durationMs)
        {
            if (_progressFill == null) return;
            float ratio = durationMs > 0 ? Mathf.Clamp01((float)((double)positionMs / durationMs)) : 0f;
            _progressFill.anchorMax = new Vector2(ratio, 1f);
        }

        /// <summary>
        /// Drops the artwork slot through its own Destroy (it unpins the cache entry); the rest of
        /// the capsule goes away with the island root.
        /// </summary>
        internal void Clear()
        {
            if (_cover != null)
            {
                try { _cover.Destroy(); }
                catch (Exception e) { Log("island: capsule cover release failed: " + e.GetType().Name + ": " + e.Message); }
                _cover = null;
            }

            _title = null;
            _lyric = null;
            _stateDot = null;
            _stateLabel = null;
            _action = null;
            _actionLabel = null;
            _progressFill = null;
            Root = null;
            _log = null;
        }

        /// <summary>
        /// uGUI has no ellipsis mode and this row must never wrap into the progress hairline, so the
        /// widest prefix that still fits is measured before the write. Measurement needs a live font
        /// and a laid-out rect; without them the raw string is kept rather than dropping the line.
        /// </summary>
        private static string Fit(Text text, string content)
        {
            try
            {
                if (text.font == null) return content;

                float maxWidth = ((RectTransform)text.transform).rect.width - 2f;
                if (maxWidth <= 1f) return content;
                if (Measure(text, content) <= maxWidth) return content;

                int low = 0;
                int high = content.Length;
                while (low < high)
                {
                    int middle = (low + high + 1) / 2;
                    if (Measure(text, content.Substring(0, middle) + Ellipsis) <= maxWidth) low = middle;
                    else high = middle - 1;
                }

                return low <= 0 ? Ellipsis : content.Substring(0, low) + Ellipsis;
            }
            catch (Exception)
            {
                // A measurement failure must not cost the row its text.
                return content;
            }
        }

        private static float Measure(Text text, string value)
        {
            TextGenerationSettings settings = text.GetGenerationSettings(new Vector2(100000f, text.fontSize));
            return text.cachedTextGeneratorForLayout.GetPreferredWidth(value, settings) / text.pixelsPerUnit;
        }

        private void Log(string message)
        {
            try
            {
                if (_log != null) _log(message);
            }
            catch
            {
                // Logging must never break the widget.
            }
        }
    }
}
