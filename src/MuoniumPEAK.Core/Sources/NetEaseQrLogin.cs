using System;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Muonium.Peak.Core.Contract;
using QRCoder;

namespace Muonium.Peak.Core.Sources
{
    /// <summary>
    /// Thrown by RequestQrAsync when no usable ticket can be produced: the service refused to hand out a
    /// unikey, or the QR image could not be rendered (QRCoder missing under Unity Mono).
    /// The message is already user-facing: show it verbatim and offer the music_auth.json cookie fallback.
    /// </summary>
    public sealed class QrUnavailableException : Exception
    {
        public QrUnavailableException(string message, Exception inner) : base(message, inner)
        {
        }

        /// <summary>Same text as Message, named for UI code that must not reuse the exception wording.</summary>
        public string UserMessage
        {
            get { return Message; }
        }
    }

    /// <summary>
    /// NetEase QR login. Code mapping follows Java QrLoginState exactly:
    /// 801 WAITING, 802 SCANNED, 803 CONFIRMED -> Authorized, 800 EXPIRED, anything else Failed.
    /// 8821 is NetEase risk control rather than a state of that machine: it stays Failed for the UI, but the
    /// raw poll result marks it Retryable so the loop may ask again instead of ending the login.
    /// </summary>
    public sealed class NetEaseQrLogin : IQrLoginSource, IDisposable
    {
        public const string LoginUrlPrefix = "https://music.163.com/login?codekey=";

        /// <summary>Shown to the user when no QR image can be produced.</summary>
        public const string CookieFallbackHint = "二维码不可用，请把 cookie 写入 music_auth.json";

        /// <summary>User-facing text for 8821; the upstream message is appended when the service sends one.</summary>
        public const string RiskControlHint = "网易风控拦截(8821)，请稍后重试或用 cookie 登录";

        private const int PixelsPerModule = 8;

        private readonly NetEaseApiCore _api;
        private readonly bool _ownsApi;
        private bool _disposed;

        public NetEaseQrLogin(NetEaseOptions options) : this(new NetEaseApiCore(options), true)
        {
        }

        public NetEaseQrLogin(NetEaseApiCore api) : this(api, false)
        {
        }

        private NetEaseQrLogin(NetEaseApiCore api, bool ownsApi)
        {
            _api = api ?? throw new ArgumentNullException(nameof(api));
            _ownsApi = ownsApi;
        }

        public NetEaseApiCore Api
        {
            get { return _api; }
        }

        /// <summary>Cookie string accumulated by the QR handshake; the host persists it.</summary>
        public string Cookie
        {
            get { return _api.Cookie; }
        }

        /// <summary>
        /// Raw result of the most recent PollQrAsync, or null before the first poll. QrPoll is a shared
        /// contract and cannot carry new fields, so the host reads Retryable here to decide whether to keep
        /// polling after QrPollKind.Failed (true for 8821).
        /// </summary>
        public NetEaseQrPollResult LastPoll { get; private set; }

        /// <summary>
        /// Returns a complete ticket (key + content url + PNG) or throws QrUnavailableException; a partial
        /// ticket is never returned. Failure modes: unikey refused by the service, or the PNG cannot be
        /// rendered because QRCoder is unavailable at runtime.
        /// </summary>
        public async Task<QrTicket> RequestQrAsync(CancellationToken ct)
        {
            string key;
            try
            {
                key = await _api.CreateQrKeyAsync(ct).ConfigureAwait(false);
            }
            catch (QrUnavailableException)
            {
                throw;
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                throw Unavailable("无法获取登录二维码（unikey 获取失败）: " + Describe(ex), ex);
            }
            if (string.IsNullOrEmpty(key))
            {
                throw Unavailable("无法获取登录二维码（unikey 为空）", null);
            }

            string contentUrl = LoginUrlPrefix + key;
            byte[] png;
            try
            {
                png = RenderPng(contentUrl);
            }
            catch (QrUnavailableException)
            {
                throw;
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                // Reached when the failure happens before RenderPng's own body runs (type load / JIT of the
                // QRCoder calls). NoInlining on RenderPng keeps that failure at this call site.
                throw Unavailable(CookieFallbackHint + "（QRCoder 不可用: " + Describe(ex) + "）", ex);
            }
            if (png == null || png.Length == 0)
            {
                throw Unavailable(CookieFallbackHint + "（QRCoder 返回空图像）", null);
            }

            NetEaseLog.Info("二维码已生成 key=" + key + " pngBytes=" + png.Length);
            return new QrTicket { Key = key, ContentUrl = contentUrl, PngBytes = png };
        }

        public async Task<QrPoll> PollQrAsync(QrTicket ticket, CancellationToken ct)
        {
            if (ticket == null) throw new ArgumentNullException(nameof(ticket));
            if (string.IsNullOrEmpty(ticket.Key)) throw new ArgumentException("ticket.Key is required", nameof(ticket));
            NetEaseQrPollResult result = await _api.PollQrAsync(ticket.Key, ct).ConfigureAwait(false);
            LastPoll = result;
            var poll = new QrPoll();
            switch (result.Code)
            {
                case 803:
                    poll.Kind = QrPollKind.Authorized;
                    poll.Message = "登录成功";
                    poll.CredentialJson = new NetEaseCredential { NeteaseCookie = _api.Cookie }.ToJson();
                    poll.DisplayName = await _api.GetAccountNicknameAsync(ct).ConfigureAwait(false);
                    break;
                case 802:
                    poll.Kind = QrPollKind.Scanned;
                    poll.Message = "已扫码，请在手机上确认";
                    break;
                case 801:
                    poll.Kind = QrPollKind.Waiting;
                    poll.Message = "等待扫码";
                    break;
                case 800:
                    poll.Kind = QrPollKind.Expired;
                    poll.Message = "二维码已过期";
                    break;
                case NetEaseApiCore.RiskControlCode:
                    // Risk control, not a state machine step: the ticket is not spent, so QrPoll.Retryable
                    // tells the host to keep polling instead of tearing the dialog down.
                    poll.Kind = QrPollKind.Failed;
                    poll.Retryable = result.Retryable;
                    poll.Message = RiskControlHint +
                                   (string.IsNullOrEmpty(result.Message) ? "" : "（服务端: " + result.Message + "）");
                    LogUnmapped("二维码轮询被网易风控拦截", result);
                    break;
                default:
                    poll.Kind = QrPollKind.Failed;
                    // Copied rather than hard-coded false: today only 8821 is retryable upstream, so this
                    // stays false for every unmapped code without a second place to remember.
                    poll.Retryable = result.Retryable;
                    poll.Message = "未知状态 code=" + result.Code + (result.Message == null ? "" : " " + result.Message);
                    LogUnmapped("二维码轮询返回未映射状态", result);
                    break;
            }
            return poll;
        }

        /// <summary>
        /// One log line that answers "why did the service refuse": code, its message and the scrubbed body
        /// excerpt. Cookies, params and encSecKey never reach it (NetEaseApiCore.SafePreview redacts them).
        /// </summary>
        private static void LogUnmapped(string what, NetEaseQrPollResult result)
        {
            NetEaseLog.Warn(what + " code=" + result.Code.ToString(CultureInfo.InvariantCulture) +
                            " msg=" + (result.Message ?? "-") +
                            " retryable=" + (result.Retryable ? "true" : "false") +
                            " body=" + (result.BodyPreview ?? "<empty>"));
        }

        /// <summary>
        /// PNG bytes for a Unity Texture2D. QRCoder 1.4.3 drags in System.Drawing.Common and
        /// System.Text.Encoding.CodePages, which the plugin does not ship, so a missing or unloadable QRCoder
        /// must degrade instead of escaping: any failure becomes a QrUnavailableException carrying the
        /// cookie-file hint. NoInlining keeps a type-load/JIT failure inside the caller's try block.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static byte[] RenderPng(string content)
        {
            if (string.IsNullOrEmpty(content)) throw new ArgumentException("content is required", nameof(content));
            try
            {
                using (var generator = new QRCodeGenerator())
                using (QRCodeData data = generator.CreateQrCode(content, QRCodeGenerator.ECCLevel.M))
                using (var png = new PngByteQRCode(data))
                {
                    return png.GetGraphic(PixelsPerModule);
                }
            }
            catch (Exception ex)
            {
                throw Unavailable(CookieFallbackHint + "（QRCoder 渲染失败: " + Describe(ex) + "）", ex);
            }
        }

        private static QrUnavailableException Unavailable(string message, Exception inner)
        {
            NetEaseLog.Warn(message + (inner == null ? "" : " :: " + inner.GetType().Name + ": " + inner.Message));
            return new QrUnavailableException(message, inner);
        }

        private static string Describe(Exception ex)
        {
            if (ex == null) return "未知错误";
            return ex.GetType().Name + ": " + ex.Message;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_ownsApi) _api.Dispose();
        }
    }
}
