using System.Threading;
using System.Threading.Tasks;

namespace Muonium.Peak.Core.Contract
{
    public sealed class QrTicket
    {
        public string Key;
        /// <summary>PNG bytes of the QR code, ready for a Unity Texture2D.</summary>
        public byte[] PngBytes;
        public string ContentUrl;
    }

    public enum QrPollKind
    {
        Waiting,
        Scanned,
        Authorized,
        Expired,
        Failed,
    }

    public sealed class QrPoll
    {
        public QrPollKind Kind;
        public string Message;
        /// <summary>
        /// The server rejected this round for a transient reason (NetEase 8821 risk control): keep polling the
        /// same ticket instead of failing the login. Always false for Expired/Authorized.
        /// </summary>
        public bool Retryable;
        /// <summary>Serialized credential to persist, set only when Kind == Authorized.</summary>
        public string CredentialJson;
        public string DisplayName;
    }

    /// <summary>Sources that authenticate through a QR code scanned in a phone app.</summary>
    public interface IQrLoginSource
    {
        Task<QrTicket> RequestQrAsync(CancellationToken ct);
        Task<QrPoll> PollQrAsync(QrTicket ticket, CancellationToken ct);
    }
}
