using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using BepInEx;
using Muonium.Peak.Audio;
using Muonium.Peak.Core.Contract;
using Muonium.Peak.Core.Playback;
using Muonium.Peak.Core.Sources;
using Muonium.Peak.Core.Sources.Local;
using Muonium.Peak.Party;
using Muonium.Peak.UI;
using UnityEngine;

namespace Muonium.Peak
{
    /// <summary>Composition root: the only place that knows every concrete implementation.</summary>
    internal static class App
    {
        private static Config _config;
        /// <summary>Plugin settings, reachable from UI code that is built without a Config reference.</summary>
        internal static Config Settings { get { return _config; } }
        private static NetEaseSource _source;
        private static LocalMusicSource _local;
        private static IQrLoginSource _qr;
        private static PartySyncService _party;
        private static UnityAudioEngine _engine;
        private static UnityMusicPlayer _player;
        private static PlayerPanel _panel;

        internal static IPlayerPanel Panel { get { return _panel; } }

        internal static void Launch(Plugin plugin, Config config)
        {
            _config = config;
            try
            {
                AudioCache cache = new AudioCache(ResolveUnderGame(config.CacheDirectory.Value));

                NetEaseOptions options = new NetEaseOptions
                {
                    Quality = ParseQuality(config.Quality.Value),
                    LoginQrType = config.LoginQrType.Value,
                    LoginTransport = config.LoginTransport.Value,
                    CredentialFilePath = ResolveUnderGame(Path.Combine("BepInEx", "config", "MuoniumPEAK", "music_auth.json")),
                };
                LoadStoredCookie(options);

                _source = new NetEaseSource(options);
                _qr = new QrLoginBridge(new NetEaseQrLogin(options), _source);

                string localDir = ResolveUnderGame(config.LocalDirectory.Value);
                Directory.CreateDirectory(localDir);
                _local = new LocalMusicSource(new LocalMusicOptions(localDir));
                _local.Rescan();

                _engine = new UnityAudioEngine(cache, plugin.gameObject);
                _player = new UnityMusicPlayer(_engine, new PlayQueue(), cache, _source);
                _panel = new PlayerPanel(new IMusicSource[] { _source, _local }, _player, _qr, _source.Lyrics, _source.Library, LogInfo);

                WireParty();

                Plugin.Log.LogInfo("wired: sources=netease+local(" + localDir + "), panel key=" + config.PanelKey.Value);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("wiring failed, plugin stays inert: " + e);
            }
        }

        internal static void Update()
        {
            if (_panel == null || _config == null) return;
            if (!HotkeyPressed(_config.PanelKey.Value)) return;
            try
            {
                _panel.Toggle();
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("panel toggle failed: " + e.Message);
            }
        }

        internal static void Shutdown()
        {
            try { if (_panel != null) _panel.Destroy(); } catch (Exception e) { Plugin.Log.LogWarning("panel destroy: " + e.Message); }
            try { if (_player != null) _player.Stop(); } catch (Exception) { }
            try { if (_player is IDisposable d) d.Dispose(); } catch (Exception) { }
            try { if (_engine != null) _engine.Dispose(); } catch (Exception) { }
            try { if (_source != null) _source.Dispose(); } catch (Exception) { }
            try { if (_qr is IDisposable q) q.Dispose(); } catch (Exception) { }
            try { if (_party != null) _party.Destroy(); } catch (Exception) { }

            _panel = null;
            _player = null;
            _engine = null;
            _source = null;
            _local = null;
            _party = null;
            _qr = null;
        }

        /// <summary>Listen-together over the game's own Photon room; a no-op outside a room.</summary>
        private static void WireParty()
        {
            try
            {
                _party = PartySyncService.Create(LogInfo);
                if (_player != null)
                {
                    _player.TrackChanged += _ => PublishParty();
                    _player.PlayingChanged += _ => PublishParty();
                }

                if (_party != null) _party.RemoteChanged += OnPartyRemote;
                Plugin.Log.LogInfo("[party] sync wired, available=" + (_party != null && _party.IsAvailable));
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[party] wiring failed: " + e.Message);
            }
        }

        private static void PublishParty()
        {
            try
            {
                if (_party == null || !_party.IsAvailable || _player == null) return;
                Track track = _player.Current;
                if (track == null) return;
                _party.Publish(track.Id, track.Title, track.Artists, track.SourceId, _player.PositionMs, _player.IsPlaying);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[party] publish failed: " + e.Message);
            }
        }

        private static void OnPartyRemote(PartyNowPlaying remote)
        {
            if (remote == null) return;

            Plugin.Log.LogInfo("[party] " + (string.IsNullOrEmpty(remote.SenderName) ? "peer" : remote.SenderName) +
                              " -> " + remote.Title + (remote.Playing ? " (playing)" : " (paused)"));

            if (_config == null || !_config.PartyFollow.Value) return;
            if (!remote.Playing || string.IsNullOrEmpty(remote.TrackId)) return;

            try
            {
                Track current = _player != null ? _player.Current : null;
                if (current != null && current.SourceId == remote.SourceId && current.Id == remote.TrackId) return;

                var adopted = new Track
                {
                    SourceId = remote.SourceId,
                    Id = remote.TrackId,
                    Title = remote.Title,
                    Artists = remote.Artists,
                };
                Plugin.Log.LogInfo("[party] following host: " + adopted.Title);
                Task ignored = _player != null ? _player.PlayAsync(adopted, CancellationToken.None) : null;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[party] follow failed: " + e.Message);
            }
        }

        private static void LoadStoredCookie(NetEaseOptions options)
        {
            try
            {
                NetEaseCredential stored = NetEaseCredential.Load(options.CredentialFilePath);
                if (stored != null && stored.HasCookie)
                {
                    options.Cookie = stored.NeteaseCookie;
                    Plugin.Log.LogInfo("netease credential loaded (" + stored.NeteaseCookie.Length + " chars)");
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("netease credential load failed: " + e.Message);
            }
        }

        /// <summary>Relative config paths resolve against the game root, which is the Unity process CWD.</summary>
        private static string ResolveUnderGame(string path)
        {
            if (string.IsNullOrEmpty(path)) return Path.Combine(Paths.GameRootPath, "MuoniumPEAK");
            return Path.IsPathRooted(path) ? path : Path.GetFullPath(Path.Combine(Paths.GameRootPath, path));
        }

        private static NetEaseQuality ParseQuality(string raw)
        {
            switch ((raw ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "standard":
                case "std":
                case "128":
                    return NetEaseQuality.Standard;
                case "lossless":
                case "sq":
                    return NetEaseQuality.Lossless;
                default:
                    return NetEaseQuality.High;
            }
        }

        private static void LogInfo(string message)
        {
            if (!string.IsNullOrEmpty(message)) Plugin.Log.LogInfo("[panel] " + message);
        }

        /// <summary>New Input System when it is running (PEAK ships it), legacy Input as a fallback.</summary>
        private static bool HotkeyPressed(KeyCode code)
        {
            try
            {
                UnityEngine.InputSystem.Keyboard keyboard = UnityEngine.InputSystem.Keyboard.current;
                if (keyboard != null && Enum.TryParse(code.ToString(), out UnityEngine.InputSystem.Key key))
                {
                    UnityEngine.InputSystem.Controls.KeyControl control = keyboard[key];
                    if (control != null && control.wasPressedThisFrame) return true;
                    return false;
                }
            }
            catch (Exception) { }

            try { return Input.GetKeyDown(code); }
            catch (Exception) { return false; }
        }

        /// <summary>Keeps the QR login and the search source on one cookie jar.</summary>
        private sealed class QrLoginBridge : IQrLoginSource, ICookieLogin, IDisposable
        {
            private readonly IQrLoginSource _inner;
            private readonly NetEaseSource _source;

            internal QrLoginBridge(IQrLoginSource inner, NetEaseSource source)
            {
                _inner = inner;
                _source = source;
            }

            public Task<QrTicket> RequestQrAsync(CancellationToken ct) { return _inner.RequestQrAsync(ct); }

            public async Task<QrPoll> PollQrAsync(QrTicket ticket, CancellationToken ct)
            {
                QrPoll poll = await _inner.PollQrAsync(ticket, ct).ConfigureAwait(false);
                if (poll != null && poll.Kind == QrPollKind.Authorized && !string.IsNullOrEmpty(poll.CredentialJson))
                {
                    try
                    {
                        NetEaseCredential credential = NetEaseCredential.ParseJson(poll.CredentialJson);
                        if (credential != null && credential.HasCookie)
                        {
                            _source.Cookie = credential.NeteaseCookie;
                            _source.SaveCredential();
                        }
                    }
                    catch (Exception e)
                    {
                        NetEaseLog.Warn("登录后同步 cookie 失败: " + e.Message);
                    }
                }
                return poll;
            }

            public bool ApplyCookie(string cookie, out string error)
            {
                error = null;
                string value = (cookie ?? string.Empty).Trim();
                if (value.Length == 0)
                {
                    error = "请粘贴 cookie 或 MUSIC_U 的值";
                    return false;
                }

                // Accept a bare MUSIC_U token as well as a full cookie header.
                if (value.IndexOf('=') < 0 && value.IndexOf(';') < 0)
                {
                    value = "MUSIC_U=" + value;
                }

                try
                {
                    _source.Cookie = value;
                    _source.SaveCredential();
                    Plugin.Log.LogInfo("[auth] credential applied manually (length " + value.Length + ")");
                    return true;
                }
                catch (Exception e)
                {
                    error = "写入凭据失败: " + e.Message;
                    Plugin.Log.LogWarning("[auth] manual credential failed: " + e.Message);
                    return false;
                }
            }

            public bool ClearCredential(out string error)
            {
                error = null;
                try
                {
                    _source.ClearCredential();
                    Plugin.Log.LogInfo("[auth] credential cleared by user");
                    return true;
                }
                catch (Exception e)
                {
                    error = "清除凭据失败: " + e.Message;
                    Plugin.Log.LogWarning("[auth] credential clear failed: " + e.Message);
                    return false;
                }
            }

            public Task<AccountCheck> CheckAccountAsync(CancellationToken ct)
            {
                return _source.CheckAccountAsync(ct);
            }

            public void Dispose()
            {
                IDisposable disposable = _inner as IDisposable;
                if (disposable != null) disposable.Dispose();
            }
        }
    }
}
