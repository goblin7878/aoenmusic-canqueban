using System.Threading;
using System.Threading.Tasks;

namespace Muonium.Peak.Core.Contract
{
    /// <summary>
    /// Manual credential login, the fallback when the QR handshake is blocked.
    /// Implemented next to the source so the UI never has to know the credential file format.
    /// </summary>
    public interface ICookieLogin
    {
        /// <summary>Applies a pasted cookie (full cookie string or a bare MUSIC_U value) and persists it.</summary>
        bool ApplyCookie(string cookie, out string error);

        /// <summary>Drops the stored credential (logout). Returns false when nothing could be cleared.</summary>
        bool ClearCredential(out string error);

        /// <summary>Asks the server who this credential is, so the UI can prove the cookie was accepted.</summary>
        Task<AccountCheck> CheckAccountAsync(CancellationToken ct);
    }
}
