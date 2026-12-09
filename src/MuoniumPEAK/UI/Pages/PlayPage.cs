using System;
using Muonium.Peak.Core.Contract;
using Muonium.Peak.UI.Cover;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Muonium.Peak.UI.Pages
{
    /// <summary>
    /// Play page: what is playing, the transport buttons and the volume slider. Reads the player
    /// through the Contract only; the shell keeps the player alive across page switches, so this
    /// page can be rebuilt or hidden without interrupting playback.
    /// </summary>
    internal sealed class PlayPage : IPlayerPage
    {
        private const string VolumeFormat = "音量 {0}%";
        private const float VolumeStep = 0.05f;
        private const string IdleTitle = "未在播放";

        private PlayerPageContext _context;
        private Text _title;
        private Text _artists;
        private RectTransform _progressFill;
        private Text _time;
        private Button _playPause;
        private Text _playPauseLabel;
        private Slider _volume;
        private Text _volumeLabel;
        private CoverView _cover;

        public void Build(RectTransform parent, PlayerPageContext context)
        {
            _context = context;

            Caption(parent, "Play.Caption.Now", "正在播放", 0f);

            RectTransform card = UiFactory.NewCell("Play.Card", parent, 0f, 1f, 26f, 132f, 0f, 0f);
            Image cardImage = UiFactory.NewPanel("Play.Card.Background", card, UiTheme.Surface, UiTheme.RadiusCard);
            UiFactory.Stretch(UiFactory.RectOf(cardImage), 0f, 0f, 0f, 0f);

            // Cover art sits on the right of the card; the text bands give up that width instead of overlapping it.
            GameObject coverObject = UiFactory.NewObject("Play.Card.Cover", card);
            var coverRect = (RectTransform)coverObject.transform;
            coverRect.anchorMin = new Vector2(1f, 1f);
            coverRect.anchorMax = new Vector2(1f, 1f);
            coverRect.pivot = new Vector2(1f, 1f);
            coverRect.sizeDelta = new Vector2(104f, 104f);
            coverRect.anchoredPosition = new Vector2(-14f, -14f);
            // The slot keeps its 104x104 rect; CoverRounded wraps it in a nine-sliced mask so the
            // corners are rounded without any layout pass or AspectRatioFitter.
            _cover = CoverView.Create(CoverRounded.Attach(coverRect, 10), 10, message => { if (_context != null) _context.Log(message); });

            RectTransform titleBand = UiFactory.NewBand("Play.Card.Title", card, 16f, 30f, 18f, 130f);
            _title = UiFactory.NewText("Play.Card.Title.Text", titleBand, IdleTitle, UiTheme.FontTitle, TextAnchor.MiddleLeft, UiTheme.Text, true);
            UiFactory.Stretch(UiFactory.RectOf(_title), 0f, 0f, 0f, 0f);

            RectTransform artistsBand = UiFactory.NewBand("Play.Card.Artists", card, 48f, 22f, 18f, 130f);
            _artists = UiFactory.NewText("Play.Card.Artists.Text", artistsBand, string.Empty, UiTheme.FontBody, TextAnchor.MiddleLeft, UiTheme.TextDim);
            UiFactory.Stretch(UiFactory.RectOf(_artists), 0f, 0f, 0f, 0f);

            RectTransform progressBand = UiFactory.NewBand("Play.Card.Progress", card, 80f, 6f, 18f, 130f);
            Image progressBackground = UiFactory.NewImage("Play.Card.Progress.Background", progressBand, UiTheme.Bar);
            UiFactory.Stretch(UiFactory.RectOf(progressBackground), 0f, 0f, 0f, 0f);

            Image progressFill = UiFactory.NewImage("Play.Card.Progress.Fill", progressBackground.transform, UiTheme.Accent);
            _progressFill = UiFactory.RectOf(progressFill);
            _progressFill.anchorMin = new Vector2(0f, 0f);
            _progressFill.anchorMax = new Vector2(0f, 1f);
            _progressFill.offsetMin = Vector2.zero;
            _progressFill.offsetMax = Vector2.zero;

            RectTransform timeBand = UiFactory.NewBand("Play.Card.Time", card, 92f, 20f, 18f, 130f);
            _time = UiFactory.NewText("Play.Card.Time.Text", timeBand, "00:00 / 00:00", UiTheme.FontCaption, TextAnchor.MiddleLeft, UiTheme.TextDim);
            UiFactory.Stretch(UiFactory.RectOf(_time), 0f, 0f, 0f, 0f);

            Caption(parent, "Play.Caption.Controls", "播放控制", 170f);

            RectTransform controls = UiFactory.NewBand("Play.Controls", parent, 196f, 44f, 0f, 0f);

            _playPause = UiFactory.NewButton("Play.Controls.PlayPause", controls, "播放", OnPlayPauseClicked, UiTheme.FontBody);
            UiFactory.SliceX(UiFactory.RectOf(_playPause), 0f, 0.24f, 0f, 4f);
            _playPauseLabel = _playPause.GetComponentInChildren<Text>();

            Button previous = UiFactory.NewButton("Play.Controls.Previous", controls, "上一首", OnPreviousClicked, UiTheme.FontBody);
            UiFactory.SliceX(UiFactory.RectOf(previous), 0.245f, 0.495f, 4f, 4f);

            Button next = UiFactory.NewButton("Play.Controls.Next", controls, "下一首", OnNextClicked, UiTheme.FontBody);
            UiFactory.SliceX(UiFactory.RectOf(next), 0.5f, 0.75f, 4f, 4f);

            Button stop = UiFactory.NewButton("Play.Controls.Stop", controls, "停止", OnStopClicked, UiTheme.FontBody);
            UiFactory.SliceX(UiFactory.RectOf(stop), 0.755f, 1f, 4f, 0f);

            Caption(parent, "Play.Caption.Volume", "音量", 252f);

            RectTransform volumeBand = UiFactory.NewBand("Play.Volume", parent, 276f, 36f, 0f, 0f);
            _volume = UiFactory.NewSlider("Play.Volume.Slider", volumeBand, InitialVolume(), OnVolumeChanged);
            UiFactory.SliceX(UiFactory.RectOf(_volume), 0f, 0.44f, 0f, 8f);

            // Drag alone is not enough: a slider needs a pointer that reports movement, and the game's own
            // pointer configuration has been unreliable. Buttons and the mouse wheel make volume reachable
            // even when dragging does nothing.
            Button quieter = UiFactory.NewButton("Play.Volume.Down", volumeBand, "-", () => NudgeVolume(-VolumeStep), UiTheme.FontBody);
            UiFactory.SliceX(UiFactory.RectOf(quieter), 0.45f, 0.52f, 4f, 2f);

            Button louder = UiFactory.NewButton("Play.Volume.Up", volumeBand, "+", () => NudgeVolume(VolumeStep), UiTheme.FontBody);
            UiFactory.SliceX(UiFactory.RectOf(louder), 0.53f, 0.6f, 2f, 8f);

            _volumeLabel = UiFactory.NewText("Play.Volume.Value", volumeBand, string.Format(VolumeFormat, Mathf.RoundToInt(InitialVolume() * 100f)), UiTheme.FontBody, TextAnchor.MiddleLeft, UiTheme.TextDim);
            UiFactory.SliceX(UiFactory.RectOf(_volumeLabel), 0.61f, 1f, 8f, 0f);

            var wheel = volumeBand.gameObject.AddComponent<VolumeWheelHandler>();
            wheel.Handler = delta => NudgeVolume(delta * VolumeStep);

            Button lyrics = UiFactory.NewButton("Play.Lyrics", parent, "查看歌词", OnLyricsClicked, UiTheme.FontBody);
            RectTransform lyricsRect = UiFactory.RectOf(lyrics);
            lyricsRect.anchorMin = new Vector2(0f, 1f);
            lyricsRect.anchorMax = new Vector2(0f, 1f);
            lyricsRect.pivot = new Vector2(0f, 1f);
            lyricsRect.anchoredPosition = new Vector2(0f, -324f);
            lyricsRect.sizeDelta = new Vector2(200f, 38f);

            context.AddCleanup(Release);
        }

        /// <summary>Drops the cover pin so the shared cache can evict the sprite; the canvas teardown frees the rest.</summary>
        private void Release()
        {
            try
            {
                if (_cover != null) _cover.Destroy();
            }
            catch (Exception e)
            {
                if (_context != null) _context.Log("cover release failed: " + e.GetType().Name);
            }

            _cover = null;
        }

        public void Refresh(PlayerPageContext context)
        {
            try
            {
                if (context == null) return;
                IMusicPlayer player = context.Player;

                Track current = null;
                long position = 0;
                long duration = 0;
                bool playing = false;
                float volume = 1f;
                try
                {
                    if (player != null)
                    {
                        current = player.Current;
                        position = player.PositionMs;
                        duration = player.DurationMs;
                        playing = player.IsPlaying;
                        volume = Mathf.Clamp01(player.Volume);
                    }
                }
                catch (Exception e)
                {
                    Report("player read failed", e);
                }

                if (_title != null) _title.text = current != null ? UiFactory.SafeText(current.Title, "未知曲目") : IdleTitle;
                if (_artists != null) _artists.text = current != null ? UiFactory.SafeText(current.Artists, "未知艺人") : string.Empty;
                if (_time != null) _time.text = UiFactory.FormatMs(position) + " / " + UiFactory.FormatMs(duration);
                if (_progressFill != null)
                {
                    float ratio = duration > 0 ? Mathf.Clamp01((float)((double)position / duration)) : 0f;
                    _progressFill.anchorMax = new Vector2(ratio, 1f);
                }
                if (_playPauseLabel != null) _playPauseLabel.text = playing ? "暂停" : "播放";
                if (_cover != null) _cover.SetUrl(current != null ? current.CoverUrl : null);
                if (_volume != null) _volume.SetValueWithoutNotify(volume);
                if (_volumeLabel != null) _volumeLabel.text = string.Format(VolumeFormat, Mathf.RoundToInt(volume * 100f));
            }
            catch (Exception e)
            {
                Report("refresh failed", e);
            }
        }

        private void OnPlayPauseClicked()
        {
            try
            {
                IMusicPlayer player = _context != null ? _context.Player : null;
                if (player == null) return;
                if (player.IsPlaying) player.Pause();
                else player.Resume();
                if (_playPauseLabel != null) _playPauseLabel.text = player.IsPlaying ? "暂停" : "播放";
            }
            catch (Exception e)
            {
                Report("play/pause failed", e);
            }
        }

        private void OnPreviousClicked()
        {
            SkipAsync("skip previous", true);
        }

        private void OnNextClicked()
        {
            SkipAsync("skip next", false);
        }

        private async void SkipAsync(string what, bool previous)
        {
            IMusicPlayer player = _context != null ? _context.Player : null;
            if (player == null) return;
            try
            {
                if (previous) await player.SkipPreviousAsync();
                else await player.SkipNextAsync();
            }
            catch (Exception e)
            {
                Report(what + " failed", e);
            }
        }

        private void OnStopClicked()
        {
            try
            {
                IMusicPlayer player = _context != null ? _context.Player : null;
                if (player == null) return;
                player.Stop();
                Refresh(_context);
            }
            catch (Exception e)
            {
                Report("stop failed", e);
            }
        }

        private void NudgeVolume(float delta)
        {
            float current = _context != null && _context.Player != null ? _context.Player.Volume : InitialVolume();
            OnVolumeChanged(Mathf.Clamp01(current + delta));
        }

        /// <summary>Wheel over the volume row; survives a pointer configuration that never delivers drags.</summary>
        private sealed class VolumeWheelHandler : MonoBehaviour, IScrollHandler
        {
            internal Action<float> Handler;

            public void OnScroll(PointerEventData eventData)
            {
                if (Handler == null || eventData == null) return;
                Handler(eventData.scrollDelta.y);
            }
        }

        private void OnVolumeChanged(float value)
        {
            try
            {
                float clamped = Mathf.Clamp01(value);
                IMusicPlayer player = _context != null ? _context.Player : null;
                if (player != null) player.Volume = clamped;
                if (_volume != null) _volume.SetValueWithoutNotify(clamped);
                if (_volumeLabel != null) _volumeLabel.text = string.Format(VolumeFormat, Mathf.RoundToInt(clamped * 100f));
            }
            catch (Exception e)
            {
                Report("volume change failed", e);
            }
        }

        private void OnLyricsClicked()
        {
            try
            {
                if (_context != null && _context.OpenLyrics != null) _context.OpenLyrics();
            }
            catch (Exception e)
            {
                Report("lyrics navigation failed", e);
            }
        }

        private float InitialVolume()
        {
            try
            {
                if (_context != null && _context.Player != null) return Mathf.Clamp01(_context.Player.Volume);
            }
            catch (Exception e)
            {
                Report("initial volume read failed", e);
            }
            return 1f;
        }

        private static void Caption(RectTransform parent, string name, string text, float top)
        {
            RectTransform band = UiFactory.NewBand(name, parent, top, 22f, 0f, 0f);
            Text label = UiFactory.NewText(name + ".Text", band, text, UiTheme.FontCaption, TextAnchor.MiddleLeft, UiTheme.TextDim);
            UiFactory.Stretch(UiFactory.RectOf(label), 0f, 0f, 0f, 0f);
        }

        private void Report(string what, Exception e)
        {
            try
            {
                if (_context != null && _context.Log != null) _context.Log("play page: " + what + ": " + e.GetType().Name + ": " + e.Message);
            }
            catch
            {
                // Logging must never break the page.
            }
        }
    }
}
