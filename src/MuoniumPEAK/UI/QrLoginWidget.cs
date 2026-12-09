using System;
using System.Threading;
using System.Threading.Tasks;
using Muonium.Peak.Core.Contract;
using UnityEngine;
using UnityEngine.UI;

namespace Muonium.Peak.UI
{
    /// <summary>
    /// QR login section: a 扫码登录 button, the QR image decoded from the bytes the source returns,
    /// and a status line. Owns the Texture2D/Sprite so it can release them deterministically.
    /// </summary>
    internal sealed class QrLoginWidget
    {
        private const int QrSize = 180;
        private const int PollIntervalMs = 2000;

        // NetEase 8821 risk control is transient: retry the same ticket on a 2s cadence,
        // but stop after this many consecutive rejections and keep the QR image on screen.
        private const int MaxRetryableRejections = 5;
        private const string RetryableFallbackText = "网易风控拦截，请稍后重试，或改用下方 cookie 登录";
        private const string BlockedPersistentText = "登录被网易风控持续拦截，请稍后重试，或改用下方 cookie 登录";

        private readonly IQrLoginSource _qr;
        private readonly Action<Action> _post;
        private readonly Action<string> _log;

        private Image _qrImage;
        private Text _status;
        private Button _button;
        private Text _buttonLabel;

        private Texture2D _texture;
        private Sprite _sprite;
        private CancellationTokenSource _cts;
        private bool _busy;

        /// <summary>Invoked once a scan is authorized, so the account badge can re-check instead of staying stale.</summary>
        internal Action OnAuthorized;

        internal QrLoginWidget(IQrLoginSource qr, Action<Action> post, Action<string> log)
        {
            _qr = qr;
            _post = post;
            _log = log;
        }

        internal void Build(Transform parent)
        {
            Image frame = UiFactory.NewImage("QrFrame", parent, UiTheme.Field);
            UiFactory.Place(UiFactory.RectOf(frame), 0f, 0f, QrSize, QrSize);

            _qrImage = UiFactory.NewImage("QrImage", frame.transform, Color.white);
            UiFactory.Stretch(UiFactory.RectOf(_qrImage), 6f, 6f, 6f, 6f);
            _qrImage.preserveAspect = true;
            _qrImage.enabled = false;

            _status = UiFactory.NewText("QrStatus", parent, "未登录", 16, TextAnchor.UpperLeft, UiTheme.TextDim);
            UiFactory.Stretch(UiFactory.RectOf(_status), QrSize + 16f, 0f, 0f, QrSize - 60f);
            _status.horizontalOverflow = HorizontalWrapMode.Wrap;

            _button = UiFactory.NewButton("QrLoginButton", parent, "扫码登录", null, 18);
            UiFactory.Place(UiFactory.RectOf(_button), QrSize + 16f, QrSize + 8f, 200f, 38f);
            _buttonLabel = _button.GetComponentInChildren<Text>();
            _button.onClick.AddListener(OnLoginClicked);

            if (_qr == null)
            {
                _button.interactable = false;
                SetStatus("该音源不支持扫码登录");
            }
        }

        internal void Begin()
        {
            try
            {
                if (_qr == null)
                {
                    SetStatus("该音源不支持扫码登录");
                    return;
                }
                if (_busy) return;
                Cancel();
                _busy = true;
                PollLoopAsync();
            }
            catch (Exception e)
            {
                _busy = false;
                Log("qr: start failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        internal void Cancel()
        {
            CancellationTokenSource cts = _cts;
            _cts = null;
            if (cts == null) return;
            try
            {
                cts.Cancel();
                cts.Dispose();
            }
            catch (Exception e)
            {
                Log("qr: cancel failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        /// <summary>Releases the decoded QR texture and this widget's listeners.</summary>
        internal void Release()
        {
            Cancel();
            DestroyQrTexture();
            if (_button != null)
            {
                try
                {
                    _button.onClick.RemoveAllListeners();
                    _button = null;
                    _buttonLabel = null;
                }
                catch (Exception e)
                {
                    Log("qr: listener release failed: " + e.GetType().Name + ": " + e.Message);
                }
            }
        }

        /// <summary>
        /// Mirrors a cookie-login outcome in the QR status line so the two login sections never
        /// disagree. A confirmed login also stops any QR handshake still polling and drops the
        /// now-stale QR image.
        /// </summary>
        internal void ShowAccountStatus(string message, bool loggedIn)
        {
            try
            {
                if (loggedIn)
                {
                    Cancel();
                    DestroyQrTexture();
                }
                SetStatus(message);
            }
            catch (Exception e)
            {
                Log("qr: account status failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private void OnLoginClicked()
        {
            try
            {
                Begin();
            }
            catch (Exception e)
            {
                Log("qr: click handler failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private async void PollLoopAsync()
        {
            IQrLoginSource source = _qr;
            var cts = new CancellationTokenSource();
            _cts = cts;

            try
            {
                SetStatusAsync("正在获取二维码…");
                QrTicket ticket = await source.RequestQrAsync(cts.Token);
                if (cts.IsCancellationRequested) return;

                if (ticket == null || ticket.PngBytes == null || ticket.PngBytes.Length == 0)
                {
                    SetStatusAsync("二维码获取失败");
                    return;
                }

                QrTicket current = ticket;
                Post(delegate { ShowTicket(current); });

                // Consecutive 8821 rejections on this ticket; any non-retryable poll resets it.
                int retryableRejections = 0;

                while (!cts.IsCancellationRequested)
                {
                    await Task.Delay(PollIntervalMs, cts.Token);
                    if (cts.IsCancellationRequested) return;

                    QrPoll poll = await source.PollQrAsync(ticket, cts.Token);
                    if (cts.IsCancellationRequested) return;
                    if (poll == null) continue;

                    QrPollKind kind = poll.Kind;
                    string message = poll.Message;
                    string credential = poll.CredentialJson;
                    string display = poll.DisplayName;

                    if (kind == QrPollKind.Failed && poll.Retryable)
                    {
                        // Transient risk-control rejection: keep the ticket, the CTS and the 2s cadence.
                        retryableRejections++;
                        if (retryableRejections >= MaxRetryableRejections)
                        {
                            Log("qr: risk control rejected " + retryableRejections
                                + " consecutive polls, stopping; QR image kept for a manual retry");
                            Post(delegate { SetStatus(BlockedPersistentText); });
                            return;
                        }

                        string retryMessage = string.IsNullOrEmpty(message) ? RetryableFallbackText : message;
                        Log("qr: transient rejection " + retryableRejections + "/" + MaxRetryableRejections + ", retrying same ticket");
                        Post(delegate { SetStatus(retryMessage); });
                        continue;
                    }

                    retryableRejections = 0;
                    Post(delegate { ApplyPoll(kind, message, credential, display); });

                    if (kind == QrPollKind.Authorized || kind == QrPollKind.Expired || kind == QrPollKind.Failed) return;
                }
            }
            catch (OperationCanceledException)
            {
                // Panel closed or widget released: nothing to report.
            }
            catch (Exception e)
            {
                Log("qr: login failed: " + e.GetType().Name + ": " + e.Message);
                SetStatusAsync("扫码登录失败: " + e.Message);
            }
            finally
            {
                if (ReferenceEquals(_cts, cts)) _cts = null;
                _busy = false;
                try { cts.Dispose(); } catch { }
                Post(RefreshButton);
            }
        }

        private void ApplyPoll(QrPollKind kind, string message, string credential, string display)
        {
            try
            {
                switch (kind)
                {
                    case QrPollKind.Waiting:
                        SetStatus("等待扫码…");
                        break;
                    case QrPollKind.Scanned:
                        SetStatus("已扫码，请在手机上确认");
                        break;
                    case QrPollKind.Authorized:
                        SetStatus("登录成功" + (string.IsNullOrEmpty(display) ? string.Empty : "：" + display));
                        DestroyQrTexture();
                        if (!string.IsNullOrEmpty(credential))
                        {
                            Log("qr: authorized, credential ready (" + credential.Length + " chars) for the source layer to persist");
                        }

                        if (OnAuthorized != null)
                        {
                            try { OnAuthorized(); }
                            catch (Exception e) { Log("qr: authorized handler failed: " + e.GetType().Name + ": " + e.Message); }
                        }
                        break;
                    case QrPollKind.Expired:
                        SetStatus("二维码已过期，请重新获取");
                        DestroyQrTexture();
                        break;
                    case QrPollKind.Failed:
                        SetStatus("扫码登录失败" + (string.IsNullOrEmpty(message) ? string.Empty : "：" + message));
                        DestroyQrTexture();
                        break;
                    default:
                        if (!string.IsNullOrEmpty(message)) SetStatus(message);
                        break;
                }
            }
            catch (Exception e)
            {
                Log("qr: status update failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private void ShowTicket(QrTicket ticket)
        {
            DestroyQrTexture();
            Texture2D texture = null;
            try
            {
                texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                texture.name = "MuoniumPEAK QR";

                if (!texture.LoadImage(ticket.PngBytes))
                {
                    UnityEngine.Object.Destroy(texture);
                    SetStatus("二维码解码失败");
                    return;
                }

                texture.wrapMode = TextureWrapMode.Clamp;
                texture.filterMode = FilterMode.Bilinear;

                Sprite sprite = Sprite.Create(texture, new Rect(0f, 0f, texture.width, texture.height), new Vector2(0.5f, 0.5f), 100f);
                sprite.name = "MuoniumPEAK QR Sprite";

                _texture = texture;
                _sprite = sprite;

                if (_qrImage != null)
                {
                    _qrImage.sprite = sprite;
                    _qrImage.enabled = true;
                }

                SetStatus("请用手机 App 扫码登录");
            }
            catch (Exception e)
            {
                if (texture != null && !ReferenceEquals(texture, _texture))
                {
                    try { UnityEngine.Object.Destroy(texture); } catch { }
                }
                Log("qr: texture creation failed: " + e.GetType().Name + ": " + e.Message);
                SetStatus("二维码显示失败");
            }
        }

        private void DestroyQrTexture()
        {
            if (_qrImage != null)
            {
                _qrImage.sprite = null;
                _qrImage.enabled = false;
            }
            if (_sprite != null)
            {
                UnityEngine.Object.Destroy(_sprite);
                _sprite = null;
            }
            if (_texture != null)
            {
                UnityEngine.Object.Destroy(_texture);
                _texture = null;
            }
        }

        private void SetStatus(string message)
        {
            if (_status == null) return;
            try
            {
                _status.text = message ?? string.Empty;
            }
            catch (Exception e)
            {
                Log("qr: status write failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private void SetStatusAsync(string message)
        {
            Post(delegate { SetStatus(message); });
        }

        private void RefreshButton()
        {
            try
            {
                if (_button == null) return;
                _button.interactable = _qr != null;
                if (_buttonLabel != null) _buttonLabel.text = _busy ? "获取中…" : "扫码登录";
            }
            catch (Exception e)
            {
                Log("qr: button refresh failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private void Post(Action action)
        {
            if (_post == null) return;
            try
            {
                _post(action);
            }
            catch (Exception e)
            {
                Log("qr: post failed: " + e.GetType().Name + ": " + e.Message);
            }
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
