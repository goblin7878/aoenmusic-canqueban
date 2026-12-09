using System;
using System.Globalization;
using Muonium.Peak.Audio;

namespace Muonium.Peak.Party
{
    /// <summary>
    /// Publishes "now playing" state to everybody in the current PEAK (Photon PUN) room and surfaces
    /// what other members publish. The original mod used a self-hosted TCP room; that model does not
    /// exist in PEAK, so this rides the room PEAK already joined.
    ///
    /// Transport: one custom Photon event per publish, sent with ReceiverGroup.Others so the sender
    /// never receives its own state. Event code 173 sits in Photon's client range (1..199): PUN
    /// reserves 200..212 (Photon.Pun.PunEvent) and PEAK uses 0..4 and 18 (CustomCommandType).
    ///
    /// Everything is a safe no-op outside a real room (single player / offline mode / disconnected):
    /// no throw, no log flood.
    /// </summary>
    public sealed class PartySyncService
    {
        /// <summary>Custom Photon event code. Free in PEAK's room, inside Photon's client range.</summary>
        public const byte EventCode = 173;

        /// <summary>Minimum interval between two consecutive publishes of an unchanged state.</summary>
        private const int MinIntervalMs = 2000;

        private const byte PayloadVersion = 1;
        private const int PayloadFieldCount = 7;

        private readonly object _gate = new object();
        private readonly Action<string> _log;
        private readonly PhotonPartyBridge _bridge;

        private bool _destroyed;
        private bool _announcedSendFailure;

        private int _lastSendTick;
        private string _lastTrackId;
        private string _lastTitle;
        private string _lastArtists;
        private string _lastSourceId;
        private bool _lastPlaying;

        private PartySyncService(Action<string> log, PhotonPartyBridge bridge)
        {
            _log = log;
            _bridge = bridge;
            if (_bridge != null)
            {
                _bridge.CustomEventReceived += OnCustomEventReceived;
                _bridge.TrySubscribe();
            }
        }

        /// <summary>Raised on PUN's dispatch thread when another member publishes a different state.</summary>
        public event Action<PartyNowPlaying> RemoteChanged;

        public static PartySyncService Create(Action<string> log)
        {
            PhotonPartyBridge bridge = PhotonPartyBridge.Create();
            PartySyncService service = new PartySyncService(log, bridge);
            if (bridge == null && log != null)
            {
                log("party: Photon PUN not present, co-listening disabled");
            }

            return service;
        }

        /// <summary>True only inside a real Photon room; false offline, solo or before PEAK connects.</summary>
        public bool IsAvailable
        {
            get
            {
                if (_destroyed || _bridge == null)
                {
                    return false;
                }

                _bridge.TrySubscribe();
                return _bridge.IsAvailable;
            }
        }

        /// <summary>
        /// Broadcasts the local state to the rest of the room. Sends when the track/artist/source/playing
        /// identity changed, or otherwise at most once every <see cref="MinIntervalMs"/> so late joiners and
        /// drift get corrected. Position alone never forces a send.
        /// </summary>
        public void Publish(string trackId, string title, string artists, string sourceId, long positionMs, bool playing)
        {
            if (_destroyed || _bridge == null)
            {
                return;
            }

            if (!IsAvailable)
            {
                return;
            }

            lock (_gate)
            {
                int now = Environment.TickCount;
                bool changed = !string.Equals(trackId, _lastTrackId, StringComparison.Ordinal)
                    || !string.Equals(title, _lastTitle, StringComparison.Ordinal)
                    || !string.Equals(artists, _lastArtists, StringComparison.Ordinal)
                    || !string.Equals(sourceId, _lastSourceId, StringComparison.Ordinal)
                    || playing != _lastPlaying;

                if (!changed && unchecked(now - _lastSendTick) < MinIntervalMs)
                {
                    return;
                }

                _lastSendTick = now;
                _lastTrackId = trackId;
                _lastTitle = title;
                _lastArtists = artists;
                _lastSourceId = sourceId;
                _lastPlaying = playing;
            }

            object[] payload = new object[PayloadFieldCount];
            payload[0] = PayloadVersion;
            payload[1] = trackId ?? string.Empty;
            payload[2] = title ?? string.Empty;
            payload[3] = artists ?? string.Empty;
            payload[4] = sourceId ?? string.Empty;
            payload[5] = ClampPosition(positionMs);
            payload[6] = playing;

            Send(payload);
        }

        public void Destroy()
        {
            if (_destroyed)
            {
                return;
            }

            _destroyed = true;
            RemoteChanged = null;
            if (_bridge != null)
            {
                _bridge.CustomEventReceived -= OnCustomEventReceived;
                _bridge.Dispose();
            }
        }

        private void Send(object[] payload)
        {
            try
            {
                if (MainThreadDispatcher.IsMainThread)
                {
                    _bridge.Send(payload);
                    return;
                }

                MainThreadDispatcher.Post(() =>
                {
                    if (!_destroyed)
                    {
                        _bridge.Send(payload);
                    }
                });
            }
            catch (Exception e)
            {
                AnnounceSendFailure(e);
            }
        }

        /// <summary>Payload layout: [version, trackId, title, artists, sourceId, positionMs(int), playing].</summary>
        private void OnCustomEventReceived(int sender, object content)
        {
            if (_destroyed)
            {
                return;
            }

            object[] payload = content as object[];
            if (payload == null || payload.Length < PayloadFieldCount)
            {
                return;
            }

            byte version;
            try
            {
                version = Convert.ToByte(payload[0], CultureInfo.InvariantCulture);
            }
            catch (Exception)
            {
                return;
            }

            if (version != PayloadVersion || sender == _bridge.LocalActorNumber)
            {
                return;
            }

            long positionMs;
            try
            {
                positionMs = Convert.ToInt64(payload[5], CultureInfo.InvariantCulture);
            }
            catch (Exception)
            {
                positionMs = 0;
            }

            string senderName = _bridge.NameOf(sender);
            PartyNowPlaying state = new PartyNowPlaying(
                payload[1] as string,
                payload[2] as string,
                payload[3] as string,
                payload[4] as string,
                positionMs,
                payload[6] is bool && (bool)payload[6],
                string.IsNullOrEmpty(senderName) ? "Player " + sender.ToString(CultureInfo.InvariantCulture) : senderName);

            Action<PartyNowPlaying> handler = RemoteChanged;
            if (handler == null)
            {
                return;
            }

            try
            {
                handler(state);
            }
            catch (Exception e)
            {
                AnnounceSendFailure(e);
            }
        }

        private static int ClampPosition(long positionMs)
        {
            if (positionMs < 0)
            {
                return 0;
            }

            return positionMs > int.MaxValue ? int.MaxValue : (int)positionMs;
        }

        private void AnnounceSendFailure(Exception e)
        {
            if (_announcedSendFailure || _log == null)
            {
                return;
            }

            _announcedSendFailure = true;
            _log("party: " + e.GetType().Name + ": " + e.Message);
        }
    }
}
