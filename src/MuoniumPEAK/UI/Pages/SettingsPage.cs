using System;
using System.Collections.Generic;
using System.Threading;
using Muonium.Peak.Core.Contract;
using Muonium.Peak.WorldLyrics;
using UnityEngine;
using UnityEngine.UI;

namespace Muonium.Peak.UI.Pages
{
    /// <summary>
    /// Settings page: the account surface of the original player (扫码登录, manual cookie login and
    /// the post-login account check), the whole world-lyrics option set, and a read-only panel summary.
    /// Everything sits inside one vertical ScrollRect; every world-lyrics control writes its config
    /// entry, saves the file and pushes the change into the view immediately.
    /// QR image ownership and the check lifetime stay here, so releasing the panel releases the
    /// decoded Texture2D/Sprite and cancels any pending verification.
    /// </summary>
    internal sealed class SettingsPage : IPlayerPage
    {
        private const string PendingCheckText = "已应用凭据，正在校验…";
        private const string CheckFailedPrefix = "校验失败：";
        private const string CheckNoVerdictText = "登录校验未通过：cookie 无效";

        private const float RowHeight = 32f;

        private PlayerPageContext _context;
        private ScrollRect _scroll;
        private RectTransform _content;
        private QrLoginWidget _qrWidget;
        private InputField _cookieInput;
        private Text _account;
        private Text _selfCheck;
        private Text _source;
        private CancellationTokenSource _accountCts;

        /// <summary>Value-text refreshers: the controls read the config on every tick, so an external edit shows up.</summary>
        private readonly List<Action> _refreshers = new List<Action>();

        public void Build(RectTransform parent, PlayerPageContext context)
        {
            _context = context;

            _scroll = UiFactory.NewScrollView("Settings.Scroll", parent, out _content);
            UiFactory.Stretch(UiFactory.RectOf(_scroll), 0f, 0f, 0f, 0f);

            BuildAccountSection();
            BuildWorldLyricsSection();
            BuildPanelSection();

            context.AddCleanup(Release);
        }

        public void Refresh(PlayerPageContext context)
        {
            try
            {
                if (context == null) return;

                if (_source != null)
                {
                    IMusicSource active = context.ActiveSource;
                    _source.text = "音源: " + (active != null ? UiFactory.SafeText(active.DisplayName, active.Id) : "无");
                }

                if (_selfCheck != null)
                {
                    // Same string the title bar shows: one readout, mirrored, never re-derived here.
                    string badge = UiFactory.SafeText(context.AccountStatus, "等待结果…");
                    string note = context.AccountNote;
                    _selfCheck.text = "账号自检：" + badge
                        + (string.IsNullOrEmpty(note) ? string.Empty : "（" + note + "）");
                }

                for (int i = 0; i < _refreshers.Count; i++)
                {
                    try { _refreshers[i](); }
                    catch (Exception) { }
                }
            }
            catch (Exception e)
            {
                Report("refresh failed", e);
            }
        }

        // ---------------- 账号与登录 ----------------

        private void BuildAccountSection()
        {
            AddCaption("Settings.Caption.Account", "账号与登录");

            RectTransform qrRow = AddRow("Settings.Qr", 236f);
            _qrWidget = new QrLoginWidget(_context.Qr, _context.Pump.Post, _context.Log);
            // A fresh credential exists only after the source persisted it; re-run the self-check then, or the
            // badge keeps showing the pre-login verdict until the next panel rebuild.
            _qrWidget.OnAuthorized = delegate
            {
                if (_context != null && _context.RequestAccountRecheck != null) _context.RequestAccountRecheck();
            };
            _qrWidget.Build(qrRow);

            RectTransform cookieRow = AddRow("Settings.Cookie", 38f);

            // Free-form on purpose: a full cookie carries '=', ';', '_' and '%' and Password masking
            // would hide MUSIC_U from the person pasting it. The value is never logged, only its length.
            _cookieInput = UiFactory.NewInputField("Settings.Cookie.Field", cookieRow, "粘贴 cookie 或 MUSIC_U", OnCookieSubmitted);
            UiFactory.SliceX(UiFactory.RectOf(_cookieInput), 0f, 0.56f, 0f, 8f);
            _cookieInput.contentType = InputField.ContentType.Custom;
            _cookieInput.characterLimit = 2048;

            Button login = UiFactory.NewButton("Settings.Cookie.Button", cookieRow, "登录", OnCookieLoginClicked, UiTheme.FontBody);
            UiFactory.SliceX(UiFactory.RectOf(login), 0.57f, 0.78f, 0f, 4f);

            Button logout = UiFactory.NewButton("Settings.Cookie.Logout", cookieRow, "退出登录", OnLogoutClicked, UiTheme.FontBody);
            UiFactory.SliceX(UiFactory.RectOf(logout), 0.79f, 1f, 4f, 0f);

            RectTransform accountRow = AddRow("Settings.Account.Status", 44f);
            _account = UiFactory.NewText("Settings.Account.Status.Text", accountRow, "未登录", UiTheme.FontCaption, TextAnchor.UpperLeft, UiTheme.TextDim);
            UiFactory.Stretch(UiFactory.RectOf(_account), 8f, 2f, 8f, 2f);
            _account.horizontalOverflow = HorizontalWrapMode.Wrap;

            // Mirror of the title-bar self-check: one verdict, two places, so the account state does
            // not depend on which page the user happens to be looking at.
            RectTransform selfCheckRow = AddRow("Settings.Account.SelfCheck", 26f);
            _selfCheck = UiFactory.NewText("Settings.Account.SelfCheck.Text", selfCheckRow, "账号自检：等待结果…", UiTheme.FontCaption, TextAnchor.MiddleLeft, UiTheme.TextDim);
            UiFactory.Stretch(UiFactory.RectOf(_selfCheck), 8f, 0f, 8f, 0f);
            _selfCheck.horizontalOverflow = HorizontalWrapMode.Wrap;
        }

        // ---------------- 世界歌词 ----------------

        private void BuildWorldLyricsSection()
        {
            AddCaption("Settings.Caption.WorldLyrics", "世界歌词 · 显示");

            AddToggle("Wl.Enabled", "显示世界歌词",
                delegate { return Settings == null || Settings.WorldLyrics.Value; },
                delegate(bool value) { Apply(delegate(Config c) { c.WorldLyrics.Value = value; }); });

            AddCycle("Wl.Layout", "布局（左右 / 仅左 / 居中）",
                delegate { return LayoutDisplay(Settings != null ? Settings.WorldLyricsLayout.Value : "Both"); },
                delegate
                {
                    Apply(delegate(Config c) { c.WorldLyricsLayout.Value = NextLayout(c.WorldLyricsLayout.Value); });
                });

            AddCycle("Wl.Font", "字体",
                delegate { return Settings != null ? Settings.WorldLyricsFont.Value : "msyhbd.ttc"; },
                delegate
                {
                    Apply(delegate(Config c) { c.WorldLyricsFont.Value = NextFont(c.WorldLyricsFont.Value); });
                });

            AddToggle("Wl.Bold", "粗体",
                delegate { return Settings == null || Settings.WorldLyricsBold.Value; },
                delegate(bool value) { Apply(delegate(Config c) { c.WorldLyricsBold.Value = value; }); });

            AddToggle("Wl.Italic", "斜体",
                delegate { return Settings != null && Settings.WorldLyricsItalic.Value; },
                delegate(bool value) { Apply(delegate(Config c) { c.WorldLyricsItalic.Value = value; }); });

            AddToggle("Wl.Translation", "中文译文",
                delegate { return Settings == null || Settings.WorldLyricsShowTranslation.Value; },
                delegate(bool value) { Apply(delegate(Config c) { c.WorldLyricsShowTranslation.Value = value; }); });

            AddCaption("Settings.Caption.Typography", "世界歌词 · 字号与排版");

            AddNumber("Wl.HeightFraction", "字高（占屏高）",
                delegate { return Settings != null ? Settings.WorldLyricsLineHeightFraction.Value : 0.10f; },
                delegate(float v) { Apply(delegate(Config c) { c.WorldLyricsLineHeightFraction.Value = v; }); },
                0.008f, 0.2f, 0.01f, "0.000");

            AddNumber("Wl.FontScale", "字号倍率",
                delegate { return Settings != null ? Settings.WorldLyricsFontScale.Value : 1f; },
                delegate(float v) { Apply(delegate(Config c) { c.WorldLyricsFontScale.Value = v; }); },
                0.2f, 4f, 0.1f, "0.0");

            AddNumber("Wl.NextLineScale", "下一行字号比例",
                delegate { return Settings != null ? Settings.WorldLyricsNextLineScale.Value : 0.72f; },
                delegate(float v) { Apply(delegate(Config c) { c.WorldLyricsNextLineScale.Value = v; }); },
                0.2f, 1f, 0.05f, "0.00");

            AddNumber("Wl.MaxLines", "每行最多折行数",
                delegate { return Settings != null ? Settings.WorldLyricsMaxLines.Value : 2; },
                delegate(float v) { Apply(delegate(Config c) { c.WorldLyricsMaxLines.Value = Mathf.RoundToInt(v); }); },
                1f, 5f, 1f, "0");

            AddCaption("Settings.Caption.Position", "世界歌词 · 位置与距离");

            AddNumber("Wl.Distance", "距离（米）",
                delegate { return Settings != null ? Settings.WorldLyricsDistance.Value : 2.4f; },
                delegate(float v) { Apply(delegate(Config c) { c.WorldLyricsDistance.Value = v; }); },
                0.4f, 12f, 0.2f, "0.0");

            AddNumber("Wl.SideX", "左右边距",
                delegate { return Settings != null ? Settings.WorldLyricsSideX.Value : 0.22f; },
                delegate(float v) { Apply(delegate(Config c) { c.WorldLyricsSideX.Value = v; }); },
                0.05f, 0.45f, 0.02f, "0.00");

            AddNumber("Wl.Y", "垂直位置",
                delegate { return Settings != null ? Settings.WorldLyricsY.Value : 0.58f; },
                delegate(float v) { Apply(delegate(Config c) { c.WorldLyricsY.Value = v; }); },
                0.2f, 0.8f, 0.02f, "0.00");

            AddNumber("Wl.LineGap", "两行间距",
                delegate { return Settings != null ? Settings.WorldLyricsLineGap.Value : 0.16f; },
                delegate(float v) { Apply(delegate(Config c) { c.WorldLyricsLineGap.Value = v; }); },
                0.02f, 0.5f, 0.02f, "0.00");

            AddNumber("Wl.Yaw", "左右外翻角（度）",
                delegate { return Settings != null ? Settings.WorldLyricsYaw.Value : 4.5f; },
                delegate(float v) { Apply(delegate(Config c) { c.WorldLyricsYaw.Value = v; }); },
                0f, 45f, 1f, "0.0");

            AddNumber("Wl.Pitch", "俯仰角（度）",
                delegate { return Settings != null ? Settings.WorldLyricsPitch.Value : -2.1f; },
                delegate(float v) { Apply(delegate(Config c) { c.WorldLyricsPitch.Value = v; }); },
                -45f, 45f, 1f, "0.0");

            AddCaption("Settings.Caption.Glow", "世界歌词 · 发光与描边");

            AddNumber("Wl.GlowStrength", "发光强度",
                delegate { return Settings != null ? Settings.WorldLyricsGlowStrength.Value : 0.55f; },
                delegate(float v) { Apply(delegate(Config c) { c.WorldLyricsGlowStrength.Value = v; }); },
                0f, 1f, 0.05f, "0.00");

            AddNumber("Wl.GlowRadius", "发光半径",
                delegate { return Settings != null ? Settings.WorldLyricsGlowRadius.Value : 0.28f; },
                delegate(float v) { Apply(delegate(Config c) { c.WorldLyricsGlowRadius.Value = v; }); },
                0f, 1f, 0.05f, "0.00");

            AddNumber("Wl.OutlineWidth", "描边宽度（0 = 无）",
                delegate { return Settings != null ? Settings.WorldLyricsOutlineWidth.Value : 0f; },
                delegate(float v) { Apply(delegate(Config c) { c.WorldLyricsOutlineWidth.Value = v; }); },
                0f, 0.5f, 0.02f, "0.00");

            AddCaption("Settings.Caption.Behaviour", "世界歌词 · 动效与遮挡");

            AddNumber("Wl.NextLineAlpha", "下一行不透明度",
                delegate { return Settings != null ? Settings.WorldLyricsNextLineAlpha.Value : 0.78f; },
                delegate(float v) { Apply(delegate(Config c) { c.WorldLyricsNextLineAlpha.Value = v; }); },
                0f, 1f, 0.05f, "0.00");

            AddNumber("Wl.FadeSeconds", "淡入淡出时长（秒）",
                delegate { return Settings != null ? Settings.WorldLyricsFadeSeconds.Value : 0.25f; },
                delegate(float v) { Apply(delegate(Config c) { c.WorldLyricsFadeSeconds.Value = v; }); },
                0f, 2f, 0.05f, "0.00");

            AddNumber("Wl.Drift", "上飘速度",
                delegate { return Settings != null ? Settings.WorldLyricsDrift.Value : 0.02f; },
                delegate(float v) { Apply(delegate(Config c) { c.WorldLyricsDrift.Value = v; }); },
                0f, 0.15f, 0.01f, "0.00");

            AddToggle("Wl.KeepInView", "跟随视角（关 = 冻结在首次位置）",
                delegate { return Settings == null || Settings.WorldLyricsKeepInView.Value; },
                delegate(bool value) { Apply(delegate(Config c) { c.WorldLyricsKeepInView.Value = value; }); });

            AddToggle("Wl.WallClamp", "贴墙拉近（洞里可见）",
                delegate { return Settings == null || Settings.WorldLyricsOcclusion.Value; },
                delegate(bool value) { Apply(delegate(Config c) { c.WorldLyricsOcclusion.Value = value; }); });

            AddToggle("Wl.ThroughTerrain", "尝试穿透地形（依赖 shader）",
                delegate { return Settings == null || Settings.WorldLyricsThroughWall.Value; },
                delegate(bool value) { Apply(delegate(Config c) { c.WorldLyricsThroughWall.Value = value; }); });
        }

        // ---------------- 面板摘要 ----------------

        private void BuildPanelSection()
        {
            AddCaption("Settings.Caption.Panel", "面板");

            RectTransform infoRow = AddRow("Settings.Panel.Info", 46f);
            _source = UiFactory.NewText("Settings.Panel.Source", infoRow, "音源: -", UiTheme.FontBody, TextAnchor.UpperLeft, UiTheme.Text);
            UiFactory.Stretch(UiFactory.RectOf(_source), 8f, 2f, 8f, 18f);

            RectTransform hintRow = AddRow("Settings.Panel.Hint", 40f);
            Text hint = UiFactory.NewText("Settings.Panel.Hint.Text", hintRow, "F8 显示 / 隐藏；顶栏「音源」按钮循环切换网易云与本地文件；本页所有歌词设置即时生效并自动保存", UiTheme.FontCaption, TextAnchor.UpperLeft, UiTheme.TextDim);
            UiFactory.Stretch(UiFactory.RectOf(hint), 8f, 0f, 8f, 0f);
            hint.horizontalOverflow = HorizontalWrapMode.Wrap;
        }

        // ---------------- 行构件的工厂 ----------------

        private RectTransform AddRow(string name, float height)
        {
            RectTransform row = UiFactory.NewRect(name, _content);
            var element = row.gameObject.AddComponent<LayoutElement>();
            element.minHeight = height;
            element.preferredHeight = height;
            return row;
        }

        private void AddCaption(string name, string title)
        {
            RectTransform row = AddRow(name, 28f);
            Text label = UiFactory.NewText(name + ".Text", row, title, UiTheme.FontBody, TextAnchor.LowerLeft, UiTheme.Text, true);
            UiFactory.Stretch(UiFactory.RectOf(label), 8f, 0f, 8f, 0f);
        }

        private static void AddLabel(RectTransform row, string text)
        {
            Text label = UiFactory.NewText(row.name + ".Label", row, text, UiTheme.FontCaption, TextAnchor.MiddleLeft, UiTheme.Text);
            RectTransform rect = UiFactory.RectOf(label);
            rect.anchorMin = new Vector2(0f, 0f);
            rect.anchorMax = new Vector2(0.46f, 1f);
            rect.offsetMin = new Vector2(8f, 0f);
            rect.offsetMax = new Vector2(-4f, 0f);
            label.horizontalOverflow = HorizontalWrapMode.Wrap;
        }

        private static RectTransform Controls(RectTransform row)
        {
            RectTransform area = UiFactory.NewRect(row.name + ".Controls", row);
            area.anchorMin = new Vector2(0.46f, 0f);
            area.anchorMax = new Vector2(1f, 1f);
            area.offsetMin = new Vector2(0f, 3f);
            area.offsetMax = new Vector2(-8f, -3f);
            return area;
        }

        /// <summary>One button that cycles through values; the label always shows the current value.</summary>
        private void AddCycle(string name, string label, Func<string> display, Action next)
        {
            RectTransform row = AddRow(name, RowHeight);
            AddLabel(row, label);
            RectTransform controls = Controls(row);

            Button button = UiFactory.NewButton(name + ".Button", controls, display(), delegate { next(); }, UiTheme.FontCaption);
            UiFactory.Stretch(UiFactory.RectOf(button), 0f, 0f, 0f, 0f);
            Text value = button.GetComponentInChildren<Text>();
            _refreshers.Add(delegate { if (value != null) value.text = display(); });
        }

        /// <summary>Boolean row: one button that flips the value.</summary>
        private void AddToggle(string name, string label, Func<bool> get, Action<bool> set)
        {
            AddCycle(name, label, delegate { return get() ? "开" : "关"; }, delegate { set(!get()); });
        }

        /// <summary>
        /// Numeric row as [-][value][+]. Deliberately not a slider: PEAK's pointer module does not
        /// deliver a reliable drag stream, so buttons are the only channel that always works.
        /// </summary>
        private void AddNumber(string name, string label, Func<float> get, Action<float> set,
            float min, float max, float step, string format)
        {
            RectTransform row = AddRow(name, RowHeight);
            AddLabel(row, label);
            RectTransform controls = Controls(row);

            Button minus = UiFactory.NewButton(name + ".Minus", controls, "−",
                delegate { set(Clamp(get() - step, min, max)); }, UiTheme.FontCaption);
            UiFactory.SliceX(UiFactory.RectOf(minus), 0f, 0.3f, 0f, 2f);

            Text value = UiFactory.NewText(name + ".Value", controls, get().ToString(format), UiTheme.FontCaption, TextAnchor.MiddleCenter, UiTheme.Text);
            UiFactory.SliceX(UiFactory.RectOf(value), 0.3f, 0.7f, 0f, 0f);

            Button plus = UiFactory.NewButton(name + ".Plus", controls, "＋",
                delegate { set(Clamp(get() + step, min, max)); }, UiTheme.FontCaption);
            UiFactory.SliceX(UiFactory.RectOf(plus), 0.7f, 1f, 2f, 0f);

            _refreshers.Add(delegate { if (value != null) value.text = get().ToString(format); });
        }

        private static float Clamp(float value, float min, float max)
        {
            if (float.IsNaN(value)) return min;
            return Mathf.Clamp(value, min, max);
        }

        // ---------------- 配置读写 ----------------

        private Config Settings
        {
            get { return _context != null ? _context.Config : null; }
        }

        private void Apply(Action<Config> write)
        {
            PlayerPageContext context = _context;
            Config config = context != null ? context.Config : null;
            if (config == null) return;

            try
            {
                write(config);
                config.Save();
                if (context.WorldLyricsSettingsChanged != null) context.WorldLyricsSettingsChanged();
            }
            catch (Exception e)
            {
                Report("apply setting", e);
            }
        }

        private static string LayoutDisplay(string value)
        {
            if (string.Equals(value, "LeftOnly", StringComparison.OrdinalIgnoreCase)) return "仅左侧";
            if (string.Equals(value, "Center", StringComparison.OrdinalIgnoreCase)) return "居中";
            return "左右两侧";
        }

        private static string NextLayout(string value)
        {
            if (string.Equals(value, "Both", StringComparison.OrdinalIgnoreCase)) return "LeftOnly";
            if (string.Equals(value, "LeftOnly", StringComparison.OrdinalIgnoreCase)) return "Center";
            return "Both";
        }

        private static string NextFont(string value)
        {
            string[] choices = WorldLyricsFont.FontChoices;
            int index = Array.FindIndex(choices, delegate(string item)
            {
                return string.Equals(item, value, StringComparison.OrdinalIgnoreCase);
            });
            if (index < 0) return choices[0];
            return choices[(index + 1) % choices.Length];
        }

        // ---------------- 账号处理器（保持不变） ----------------

        private void OnCookieSubmitted(string value)
        {
            OnCookieLoginClicked();
        }

        private void OnLogoutClicked()
        {
            try
            {
                ICookieLogin login = _context != null ? _context.Qr as ICookieLogin : null;
                if (login == null)
                {
                    _context.SetStatus("本音源不支持退出登录");
                    return;
                }

                string error;
                if (!login.ClearCredential(out error))
                {
                    _context.SetStatus(string.IsNullOrEmpty(error) ? "退出登录失败" : error);
                    return;
                }

                if (_cookieInput != null) _cookieInput.text = string.Empty;
                _context.SetStatus("已退出登录");
                if (_context.RequestAccountRecheck != null) _context.RequestAccountRecheck();
            }
            catch (Exception e)
            {
                _context.Log("logout failed: " + e.GetType().Name);
                _context.SetStatus("退出登录失败：" + e.GetType().Name);
            }
        }

        private void OnCookieLoginClicked()
        {
            try
            {
                PlayerPageContext context = _context;
                if (context == null) return;

                string cookie = _cookieInput != null ? _cookieInput.text : null;
                int length = cookie == null ? 0 : cookie.Length;
                if (length == 0)
                {
                    SetStatus("请先粘贴 cookie 或 MUSIC_U");
                    return;
                }

                var cookieLogin = context.Qr as ICookieLogin;
                if (cookieLogin == null)
                {
                    SetStatus("本音源不支持 cookie 登录");
                    SetAccount("本音源不支持 cookie 登录");
                    return;
                }

                bool applied;
                string error = null;
                try
                {
                    applied = cookieLogin.ApplyCookie(cookie, out error);
                }
                catch (Exception applyError)
                {
                    Log("cookie: ApplyCookie threw " + applyError.GetType().Name + " (length " + length + ")");
                    SetStatus("应用 cookie 失败：" + applyError.Message);
                    SetAccount("应用 cookie 失败：" + applyError.Message);
                    return;
                }

                if (applied)
                {
                    // Length only: the pasted value itself never reaches the log.
                    Log("cookie: applied (length " + length + ")");
                    // The field keeps the pasted value until the server confirms it, so a rejected
                    // cookie can be corrected in place instead of being re-pasted.
                    SetStatus(PendingCheckText);
                    SetAccount(PendingCheckText);
                    BeginAccountCheck(cookieLogin);
                }
                else
                {
                    // The rejection text comes from the source; the pasted value is never logged.
                    Log("cookie: rejected (length " + length + ")");
                    string message = string.IsNullOrEmpty(error) ? "cookie 被拒绝，请检查内容" : error;
                    SetStatus(message);
                    SetAccount(message);
                }
            }
            catch (Exception e)
            {
                Log("cookie: click handler failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        /// <summary>
        /// Runs the post-apply account check. The outcome is published through the pump, so a reply
        /// that lands after Destroy() cannot write a torn-down control.
        /// </summary>
        private void BeginAccountCheck(ICookieLogin login)
        {
            CancelAccountCheck();
            PlayerPageContext context = _context;
            if (context == null) return;

            CancellationTokenSource cts;
            try
            {
                cts = CancellationTokenSource.CreateLinkedTokenSource(context.Lifetime);
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            _accountCts = cts;
            VerifyAccountAsync(login, cts);
        }

        private async void VerifyAccountAsync(ICookieLogin login, CancellationTokenSource cts)
        {
            try
            {
                AccountCheck check = await login.CheckAccountAsync(cts.Token);
                if (cts.IsCancellationRequested) return;
                PlayerPageContext context = _context;
                if (context == null) return;
                AccountCheck snapshot = check;
                context.Pump.Post(delegate { ApplyAccountCheck(snapshot); });
            }
            catch (OperationCanceledException)
            {
                // Panel hidden or destroyed mid-flight: nothing to report.
            }
            catch (Exception e)
            {
                // Type name only; exception text can echo the request that carried the credential.
                Log("account check failed: " + e.GetType().Name);
                if (cts.IsCancellationRequested) return;
                PlayerPageContext context = _context;
                if (context == null) return;
                string text = CheckFailedPrefix + e.GetType().Name;
                context.Pump.Post(delegate { ApplyCheckFailure(text); });
            }
            finally
            {
                if (ReferenceEquals(_accountCts, cts)) _accountCts = null;
                try { cts.Dispose(); } catch { }
            }
        }

        private void ApplyAccountCheck(AccountCheck check)
        {
            try
            {
                if (check == null)
                {
                    ApplyCheckFailure(CheckFailedPrefix + "未返回结果");
                    return;
                }

                if (!check.LoggedIn)
                {
                    // check.Message already names the reason (未登录 / cookie 无效).
                    ApplyCheckFailure(string.IsNullOrEmpty(check.Message) ? CheckNoVerdictText : check.Message);
                    return;
                }

                string who = !string.IsNullOrEmpty(check.Nickname)
                    ? check.Nickname
                    : (check.UserId > 0 ? check.UserId.ToString() : string.Empty);
                SetStatus(string.IsNullOrEmpty(who) ? "登录成功" : "登录成功：" + who);
                SetAccount(string.IsNullOrEmpty(who) ? "已用 cookie 登录" : "已用 cookie 登录：" + who);
                if (_qrWidget != null)
                {
                    _qrWidget.ShowAccountStatus(string.IsNullOrEmpty(who) ? "已用 cookie 登录" : "已用 cookie 登录：" + who, true);
                }
                if (_cookieInput != null) _cookieInput.text = string.Empty;
                Log("account check: logged in (uid " + check.UserId + ")");
                // Re-run the shell's self-check so the title bar and the home page unlock together.
                PlayerPageContext context = _context;
                if (context != null && context.RequestAccountRecheck != null) context.RequestAccountRecheck();
            }
            catch (Exception e)
            {
                Log("account check apply failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private void ApplyCheckFailure(string message)
        {
            try
            {
                SetStatus(message);
                SetAccount(message);
                if (_qrWidget != null) _qrWidget.ShowAccountStatus(message, false);
            }
            catch (Exception e)
            {
                Log("account check status failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private void CancelAccountCheck()
        {
            CancellationTokenSource cts = _accountCts;
            _accountCts = null;
            if (cts == null) return;
            try
            {
                cts.Cancel();
                cts.Dispose();
            }
            catch (Exception e)
            {
                Log("account check cancel failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private void Release()
        {
            CancelAccountCheck();
            _refreshers.Clear();
            if (_qrWidget == null) return;
            try
            {
                _qrWidget.Release();
            }
            catch (Exception e)
            {
                Log("qr release failed: " + e.GetType().Name + ": " + e.Message);
            }
            _qrWidget = null;
        }

        private void SetStatus(string message)
        {
            try
            {
                if (_context != null && _context.SetStatus != null) _context.SetStatus(message);
            }
            catch (Exception e)
            {
                Log("status write failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private void SetAccount(string message)
        {
            try
            {
                if (_account != null) _account.text = message ?? string.Empty;
            }
            catch (Exception e)
            {
                Log("account write failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private void Log(string message)
        {
            try
            {
                if (_context != null && _context.Log != null) _context.Log(message);
            }
            catch
            {
                // Logging must never break the page.
            }
        }

        private void Report(string what, Exception e)
        {
            Log("settings page: " + what + ": " + e.GetType().Name + ": " + e.Message);
        }
    }
}