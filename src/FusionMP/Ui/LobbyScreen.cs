using System;
using System.Collections.Generic;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using FusionMP.Core.Logging;
using FusionMP.Core.Session;
using FusionMP.Core.Ui;
using Il2CppTMPro;
using FusionMP.TestMode;
using UnityEngine;
using UnityEngine.UI;

namespace FusionMP.Ui
{
    /// <summary>
    /// The multiplayer lobby: a modal over the main menu in Fusion's parchment style (OptionMenu), built from clones of Fusion's own pieces.
    /// If a source piece is missing it falls back to an IMGUI window and logs an ERROR. Main thread only.
    /// Buttons and bot commands call the same Net.* methods.
    /// </summary>
    public static class LobbyScreen
    {
        const float DesignW = 1600f, DesignH = 900f;
        const long ConfirmMs = 5000;

        sealed class Row
        {
            public GameObject Swatch = null!;
            public UiLabel Name = null!, HostTag = null!;
            public GameObject MarkRoot = null!, Mark = null!;
        }

        // Field texts (the single source of truth for actions; uGUI inputs are synced into it every frame).
        sealed class Fields
        {
            public string Name = "", HostPort = "", HostPw = "", JoinIp = "", JoinPort = "", JoinPw = "";
        }

        static readonly Fields F = new Fields();
        static bool _open, _fallback;
        static GameObject? _root;
        static readonly List<Collider2D> _disabledColliders = new List<Collider2D>();
        static readonly List<UiButton> _buttons = new List<UiButton>();
        static UiInput? _name, _hostPort, _hostPw, _joinIp, _joinPort, _joinPw;
        static UiButton? _host, _join, _ready, _readyLabelBtn, _leave, _back;
        static GameObject? _readyMark;
        static UiLabel? _status, _ipText;
        static readonly Row[] Rows = new Row[JoinRules.MaxPlayers];
        static HostAddresses _addresses = new HostAddresses(null, new string[0]);
        static string? _lastResult, _confirm;
        static long _confirmUntil;
        static bool _wasFocused;

        static UiInput?[] AllInputs() => new[] { _name, _hostPort, _hostPw, _joinIp, _joinPort, _joinPw };

        static bool AnyFieldFocused()
        {
            if (_fallback) return false;
            try { foreach (var i in AllInputs()) if (i != null && i.Field != null && i.Field.isFocused) return true; }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "lobby: focus check failed: " + ex.Message); }
            return false;
        }

        static void Unfocus()
        {
            try { foreach (var i in AllInputs()) if (i != null && i.Field != null && i.Field.isFocused) i.Field.DeactivateInputField(); }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "lobby: unfocus failed: " + ex.Message); }
        }

        public static bool IsOpen => _open;

        // ---------------------------------------------------------------- catch up or just borrow (a friend behind the host)

        static GameObject? _ask;
        static UiButton? _askYes, _askNo;

        static void AskFrame()
        {
            var j = Net.Join;
            if (_ask != null)
            {
                // Gone with the session, the screen, or a level the host started: unanswered means borrow.
                if (j == null || j.State != JoinState.InLobby || _root == null || j.Level.Phase != FusionMP.Core.Level.JoinPhase.None) CloseAsk();
                return;
            }
            if (_root == null || j == null || j.Level.Phase != FusionMP.Core.Level.JoinPhase.None) return;
            var text = FusionMP.Level.CatchUpAsk.Question();
            var tpl = text == null ? null : UiKit.LoadTemplates();
            if (text == null || tpl == null) return;
            _ask = UiKit.Clone(tpl.Background, "CatchUpAsk");
            for (int i = _ask.transform.childCount - 1; i >= 0; i--) UnityEngine.Object.DestroyImmediate(_ask.transform.GetChild(i).gameObject);
            foreach (var t in _ask.GetComponentsInChildren<Il2CppTMPro.TMP_Text>(true)) UnityEngine.Object.DestroyImmediate(t);
            UiKit.Place(_ask, _root.transform, 0, 0, 1100, 520);
            _ask.transform.SetAsLastSibling();
            var line = UiKit.Label(tpl, _ask.transform, "Question", text, 0, 90, 960, 280, 42, Il2CppTMPro.TextAlignmentOptions.Center);
            UiKit.KeepInside(line.T, 24, 6);
            _askYes = UiKit.Button(tpl, tpl.ButtonSmall, _ask.transform, "CatchUpButton", UserText.CatchUpButton, -250, -150, 380, 96, 38, () => AnswerAsk(true));
            _askNo = UiKit.Button(tpl, tpl.ButtonSmall, _ask.transform, "BorrowButton", UserText.BorrowButton, 250, -150, 380, 96, 38, () => AnswerAsk(false));
        }

        internal static string? LastLine => _lastResult;
        internal static bool Asking => _ask != null;

        internal static void AnswerAsk(bool catchUp)
        {
            CloseAsk();
            _lastResult = FusionMP.Level.CatchUpAsk.Answer(catchUp);
        }

        static void CloseAsk()
        {
            if (_ask != null) FusionMP.Level.CatchUpAsk.LevelStarting();   // closed unanswered (screen left, level start): borrow
            if (_askYes != null) UiKit.Forget(_askYes);
            if (_askNo != null) UiKit.Forget(_askNo);
            _askYes = _askNo = null;
            if (_ask != null) { UnityEngine.Object.Destroy(_ask); _ask = null; }
        }
        public static bool IsFallback => _fallback;

        // ---------------------------------------------------------------- open / close

        public static void Open()
        {
            if (_open) return;
            // Host and Join would install them anyway: done here, the click on them does not wait (start-up work 2026-12-08).
            FusionMP.Level.GameHooks.FinishLater("the lobby");
            _lastResult = null; _confirm = null;
            F.Name = LobbyLogic.PrefillName(Prefs.Name, GameInfo.PlayerNameFromSave());
            F.HostPort = Prefs.Port.ToString();
            F.JoinPort = Prefs.JoinPort.ToString();
            F.HostPw = Prefs.Password;
            F.JoinPw = Prefs.JoinPassword;
            F.JoinIp = Prefs.LastIp;
            _addresses = FindAddresses();
            _fallback = false;
            try { if (!BuildUi()) _fallback = true; }
            catch (Exception ex)
            {
                MpLog.I.Error(LogCat.ERROR, "LobbyScreen: building the Fusion-styled lobby failed, falling back to IMGUI: " + ex);
                TearDownUi();
                _fallback = true;
            }
            _open = true;
            DisableMenuColliders();
            MpLog.I.Info(LogCat.STATE, "lobby opened (" + (_fallback ? "IMGUI fallback" : "Fusion UI") + ")");
        }

        /// <summary>Opens the lobby (if closed) with a status line, e.g. after a level ended. Text must be a UserText string.</summary>
        public static void OpenWithMessage(string text)
        {
            Open();
            _lastResult = text;
        }

        /// <summary>Sets the status line while the lobby is open (a UserText string), or clears it with null.</summary>
        public static void SetMessage(string? text) { if (_open) _lastResult = text; }

        public static void Close()
        {
            if (!_open) return;
            SyncFromInputs();
            _open = false;
            TearDownUi();
            RestoreMenuColliders();
            MpLog.I.Info(LogCat.STATE, "lobby closed");
        }

        static void TearDownUi()
        {
            foreach (var b in _buttons) UiKit.Forget(b);
            _buttons.Clear();
            CloseAsk();
            if (_root != null) UnityEngine.Object.Destroy(_root);
            _root = null;
            _name = _hostPort = _hostPw = _joinIp = _joinPort = _joinPw = null;
            _host = _join = _ready = _readyLabelBtn = _leave = _back = null;
            _readyMark = null; _status = _ipText = null;
            for (int i = 0; i < Rows.Length; i++) Rows[i] = null!;
        }

        // Fusion's main-menu colliders sit under the lobby; switch them off so a click cannot reach the gravestones behind it.
        static void DisableMenuColliders()
        {
            _disabledColliders.Clear();
            try
            {
                var menu = GameObject.Find("Canvas/MainMenu(Clone)");
                if (menu == null) return;
                var cols = menu.GetComponentsInChildren<Collider2D>(false);
                for (int i = 0; i < cols.Length; i++)
                {
                    var c = cols[i];
                    if (c != null && c.enabled) { c.enabled = false; _disabledColliders.Add(c); }
                }
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "lobby: could not disable main-menu colliders: " + ex.Message); }
        }

        static void RestoreMenuColliders()
        {
            foreach (var c in _disabledColliders) { try { if (c != null) c.enabled = true; } catch { } }
            _disabledColliders.Clear();
        }

        // ---------------------------------------------------------------- uGUI build

        static bool BuildUi()
        {
            if (!UiKit.CanClick)
            {
                MpLog.I.Error(LogCat.ERROR, "LobbyScreen: the click component could not be registered, so Fusion-styled buttons would be dead. Falling back to IMGUI.");
                return false;
            }
            var tpl = UiKit.LoadTemplates();
            if (tpl == null) return false;
            var canvasUp = GameObject.Find("CanvasUp");
            if (canvasUp == null) { MpLog.I.Error(LogCat.ERROR, "LobbyScreen: CanvasUp not found. Falling back to IMGUI."); return false; }

            _root = UiKit.NewRect("FusionMP_Lobby", canvasUp.transform, canvasUp.layer);
            UiKit.Stretch(_root, canvasUp.transform, 0, 0, 0, 0);

            var bg = UiKit.Clone(tpl.Background, "Background");
            UiKit.Stretch(bg, _root.transform, 0, 0, 0, 0);
            var bgImg = bg.GetComponent<Image>(); if (bgImg != null) bgImg.raycastTarget = true;

            var content = UiKit.NewRect("Content", _root.transform, canvasUp.layer);
            var crt = UiKit.Place(content, _root.transform, 0, 0, DesignW, DesignH);
            var rr = _root.GetComponent<RectTransform>().rect;
            float rw = rr.width > 10 ? rr.width : 2034f, rh = rr.height > 10 ? rr.height : 1080f;
            float s = Math.Min(rw / DesignW, rh / DesignH);
            content.transform.localScale = new Vector3(s, s, 1f);
            var c = content.transform;

            var L = TextAlignmentOptions.Left; var C = TextAlignmentOptions.Center;
            // The parchment's own header ("Settings" + its shadow) is retitled so only one title shows.
            if (!RetitleHeader(bg, "Multiplayer")) UiKit.Label(tpl, c, "Title", "Multiplayer", 0, 395, 800, 80, 64, C);

            // Name
            Box nameBox = LobbyLayout.NameInput, joinBox = LobbyLayout.JoinHeader, statusBox = LobbyLayout.Status;
            UiKit.Label(tpl, c, "NameLabel", "Name", -600, 310, 180, 56, 34, L);
            _name = UiKit.Input(tpl, c, "NameInput", "Your name", nameBox.X, nameBox.Y, nameBox.W, nameBox.H, false, 32);

            // Host area (left)
            UiKit.Label(tpl, c, "HostHeader", "Host", -430, 235, 600, 60, 44, C);
            UiKit.Label(tpl, c, "HostPortLabel", "Port", -600, 170, 180, 56, 34, L);
            _hostPort = UiKit.Input(tpl, c, "HostPortInput", "7777", -340, 170, 360, 56, false, 5);
            UiKit.Label(tpl, c, "HostPwLabel", "Password", -600, 105, 180, 56, 34, L);
            _hostPw = UiKit.Input(tpl, c, "HostPwInput", "(optional)", -340, 105, 360, 56, true, 32);
            _host = Add(UiKit.Button(tpl, tpl.ButtonSmall, c, "HostButton", "Host", -430, 30, 230, 96, 40, DoHost));
            _ipText = UiKit.Label(tpl, c, "RadminIp", _addresses.Text, -430, -55, 700, 44, 30, C);

            // Join area (right)
            UiKit.Label(tpl, c, "JoinHeader", "Join", joinBox.X, joinBox.Y, joinBox.W, joinBox.H, 44, C);
            UiKit.Label(tpl, c, "JoinIpLabel", "IP", 175, 170, 170, 56, 34, L);
            _joinIp = UiKit.Input(tpl, c, "JoinIpInput", "26.x.x.x", 490, 170, 380, 56, false, 45);
            UiKit.Label(tpl, c, "JoinPortLabel", "Port", 175, 105, 170, 56, 34, L);
            _joinPort = UiKit.Input(tpl, c, "JoinPortInput", "7777", 490, 105, 380, 56, false, 5);
            UiKit.Label(tpl, c, "JoinPwLabel", "Password", 175, 40, 170, 56, 34, L);
            _joinPw = UiKit.Input(tpl, c, "JoinPwInput", "(optional)", 490, 40, 380, 56, true, 32);
            _join = Add(UiKit.Button(tpl, tpl.ButtonSmall, c, "JoinButton", "Join", 390, -35, 230, 96, 40, DoJoin));

            // Player list
            UiKit.Label(tpl, c, "PlayersHeader", "Players", -200, -110, 600, 50, 40, C);
            for (int i = 0; i < Rows.Length; i++)
            {
                float y = -160 - i * 50;   // six rows fit above the screen's lower edge
                var r = new Row();
                r.Swatch = UiKit.NewRect("Swatch" + i, c, canvasUp.layer);
                UiKit.Place(r.Swatch, c, -660, y, 36, 36);
                var sw = r.Swatch.AddComponent<Image>(); sw.raycastTarget = false; // flat colour from PlayerColors, no art
                r.Name = UiKit.Label(tpl, c, "RowName" + i, "", -420, y, 400, 46, 32, L);
                r.HostTag = UiKit.Label(tpl, c, "RowHost" + i, "", -120, y, 140, 46, 28, C);
                var cb = UiKit.CheckBox(tpl, c, "RowReady" + i, 60, y, 42);
                r.MarkRoot = cb.root; r.Mark = cb.mark;
                Rows[i] = r;
            }

            // Ready / Leave / Back
            var rb = UiKit.CheckBox(tpl, c, "ReadyToggle", 400, -170, 64);
            _readyMark = rb.mark;
            _ready = Add(UiKit.MakeClickable(rb.root, 64, 64, DoReady));
            var rl = UiKit.Label(tpl, c, "ReadyLabel", "Ready", 545, -170, 200, 56, 36, L);
            rl.T.raycastTarget = false;
            _readyLabelBtn = Add(UiKit.MakeClickable(rl.T.gameObject, 200, 56, DoReady));
            _leave = Add(UiKit.Button(tpl, tpl.ButtonSmall, c, "LeaveButton", "Leave", 480, -255, 230, 96, 40, DoLeave));
            _back = Add(UiKit.Button(tpl, tpl.Goback, c, "BackButton", "Back", 480, -345, 280, 56, 36, DoBack));

            // The status line sits right of the Name field; the longest messages wrap and shrink to stay in their place.
            _status = UiKit.Label(tpl, c, "Status", "", statusBox.X, statusBox.Y, statusBox.W, statusBox.H, LobbyLayout.StatusMaxFont, C);
            UiKit.KeepInside(_status.T, LobbyLayout.StatusMinFont, LobbyLayout.StatusMaxLines);

            // Fill the inputs
            _name.SetText(F.Name); _hostPort.SetText(F.HostPort); _hostPw.SetText(F.HostPw);
            _joinIp.SetText(F.JoinIp); _joinPort.SetText(F.JoinPort); _joinPw.SetText(F.JoinPw);
            _root.transform.SetAsLastSibling();
            return true;
        }

        // Background/Name and Background/Shadow are the TMP header texts of Fusion's OptionMenu ("Settings"); set both so no original text shows through.
        static bool RetitleHeader(GameObject background, string text)
        {
            int n = 0;
            foreach (var nm in new[] { "Name", "Shadow" })
            {
                var g = UiKit.Dive(background, nm);
                var t = g != null ? g.GetComponent<TMP_Text>() : null;
                if (t != null) { t.text = text; n++; }
            }
            if (n == 0) MpLog.I.Warn(LogCat.STATE, "lobby: header text objects (Background/Name, Background/Shadow) not found; using an own title");
            return n > 0;
        }

        static UiButton Add(UiButton b) { _buttons.Add(b); return b; }

        // ---------------------------------------------------------------- per-frame

        public static void Update()
        {
            if (!_open) return;
            bool focused = AnyFieldFocused();
            if (Input.GetKeyDown(KeyCode.Escape))
            {
                // TMP may already have dropped focus this frame, so the previous frame's state counts too.
                if (LobbyLogic.OnEscape(focused || _wasFocused) == LobbyLogic.EscAction.Unfocus) Unfocus();
                else DoBack();
            }
            _wasFocused = focused;
            if (!_open) return;
            if (_confirm != null && Net.NowMs() > _confirmUntil) _confirm = null;
            if (!_fallback && _root == null) { MpLog.I.Warn(LogCat.STATE, "lobby: its UI was destroyed (scene change?); closing"); Close(); return; }
            if (!_fallback) SyncFromInputs();
            if (_fallback || _root == null) return;

            var b = Buttons();
            _host!.SetEnabled(b.Host); _join!.SetEnabled(b.Join); _leave!.SetEnabled(b.Leave);
            _ready!.SetEnabled(b.Ready); _readyLabelBtn!.SetEnabled(b.Ready);
            if (_readyMark != null) { bool on = MyReady(); if (_readyMark.activeSelf != on) _readyMark.SetActive(on); }
            _ipText!.Set(_addresses.Text);
            _status!.Set(StatusText());
            AskFrame();

            var rows = LobbyLogic.Rows(CurrentPlayers());
            for (int i = 0; i < Rows.Length; i++)
            {
                var m = rows[i]; var r = Rows[i];
                r.Name.Set(m.Occupied ? m.Name : "");
                r.HostTag.Set(m.IsHost && m.Occupied ? "Host" : "");
                if (r.Swatch.activeSelf != m.Occupied) r.Swatch.SetActive(m.Occupied);
                if (r.MarkRoot.activeSelf != m.Occupied) r.MarkRoot.SetActive(m.Occupied);
                if (m.Occupied)
                {
                    var img = r.Swatch.GetComponent<Image>();
                    img.color = new Color(m.Color.r / 255f, m.Color.g / 255f, m.Color.b / 255f, 1f);
                    if (r.Mark.activeSelf != m.Ready) r.Mark.SetActive(m.Ready);
                }
            }
        }

        static void SyncFromInputs()
        {
            if (_fallback || _name == null) return;
            try
            {
                F.Name = _name.Text; F.HostPort = _hostPort!.Text; F.HostPw = _hostPw!.Text;
                F.JoinIp = _joinIp!.Text; F.JoinPort = _joinPort!.Text; F.JoinPw = _joinPw!.Text;
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "lobby: reading inputs failed: " + ex.Message); }
        }

        static void PushToInputs()
        {
            if (_fallback || _name == null) return;
            _name.SetText(F.Name); _hostPort!.SetText(F.HostPort); _hostPw!.SetText(F.HostPw);
            _joinIp!.SetText(F.JoinIp); _joinPort!.SetText(F.JoinPort); _joinPw!.SetText(F.JoinPw);
        }

        static IReadOnlyList<PlayerEntry>? CurrentPlayers()
        {
            var h = Net.Host; if (h != null) return h.Players;
            var j = Net.Join; if (j != null && j.State == JoinState.InLobby) return j.Players;
            return null;
        }

        static bool InSession => Net.Host != null || (Net.Join != null && Net.Join.State == JoinState.InLobby);

        static LobbyButtons Buttons() => LobbyLogic.Buttons(F.Name, F.JoinIp, Net.Active, InSession);

        static bool MyReady()
        {
            var pl = CurrentPlayers(); if (pl == null) return false;
            byte me = Net.Host != null ? (byte)0 : Net.Join!.MyId;
            foreach (var p in pl) if (p.Id == me) return p.Ready;
            return false;
        }

        static string StatusText()
        {
            var h = Net.Host; var j = Net.Join;
            string? prompt = _confirm;
            bool ended = h == null && j != null && (j.State == JoinState.Lost || j.State == JoinState.Refused);   // host-lost / refusal text beats a stale level text
            var line = LobbyLogic.StatusLine(_lastResult, h == null ? j?.StatusText : null, prompt, sessionEnded: ended);
            if (j != null && FusionMP.Mirror.LogicBlocks.Working) line += $"\nGetting your game ready: {FusionMP.Mirror.LogicBlocks.Percent}%";
            return line;
        }

        // ---------------------------------------------------------------- actions (shared by buttons, IMGUI and bot commands)

        public static void DoHost()
        {
            SyncFromInputs();
            if (LobbyLogic.NameIsEmpty(F.Name)) return;
            int? port = LobbyLogic.ParsePort(F.HostPort);
            if (port == null) { _lastResult = UserText.BadPort; return; }
            _confirm = null;
            Prefs.Name = JoinRules.CleanName(F.Name, "Player");
            Prefs.Port = port.Value; Prefs.Password = F.HostPw; Prefs.Save();
            _lastResult = Net.StartHost();
        }

        public static void DoJoin()
        {
            SyncFromInputs();
            if (LobbyLogic.NameIsEmpty(F.Name) || string.IsNullOrWhiteSpace(F.JoinIp)) return;
            int? port = LobbyLogic.ParsePort(F.JoinPort);
            if (port == null) { _lastResult = UserText.BadPort; return; }
            _confirm = null;
            string ip = F.JoinIp.Trim();
            Prefs.Name = JoinRules.CleanName(F.Name, "Player");
            Prefs.JoinPort = port.Value; Prefs.JoinPassword = F.JoinPw; Prefs.LastIp = ip; Prefs.Save();
            _lastResult = Net.StartJoin(ip);
        }

        public static void DoReady()
        {
            if (!InSession) return;
            bool want = !MyReady();
            if (Net.Host != null) Net.Host.SetReady(want);
            else Net.Join?.SetReady(want);
        }

        public static void DoLeave()
        {
            _confirm = null;
            Net.Leave();
            _lastResult = null;
        }

        /// <summary>Back and Esc. Hosting: only closes the screen (the Multiplayer sign reopens it). Joined: the first press asks, the second leaves and closes.</summary>
        public static void DoBack()
        {
            switch (LobbyLogic.BackAction(Net.Host != null, Net.Join != null && Net.Active, _confirm != null))
            {
                case LobbyLogic.BackResult.AskConfirm:
                    _confirm = UserText.LeaveConfirm; _confirmUntil = Net.NowMs() + ConfirmMs;
                    return;
                case LobbyLogic.BackResult.LeaveAndClose:
                    Net.Leave(); _lastResult = null; _confirm = null;
                    break;
                default:
                    _confirm = null;
                    break;
            }
            Close();
        }

        // ---------------------------------------------------------------- bot support

        /// <summary>Test hook: sets one field. Keys: name, hostPort, hostPassword, joinIp, joinPort, joinPassword.</summary>
        public static void SetField(string key, string value)
        {
            if (!_open) throw new BotError("lobby is not open");
            switch (key)
            {
                case "name": F.Name = value; break;
                case "hostPort": F.HostPort = value; break;
                case "hostPassword": F.HostPw = value; break;
                case "allFusions": Prefs.AllFusions = value == "1"; break;
                case "friendsOwn": Prefs.FriendsOwnPlants = value == "1"; break;
                case "cursorColour": Prefs.CursorColour = int.Parse(value); break;
                case "legacyCursors": Prefs.LegacyCursors = value == "1"; break;
                case "joinIp": F.JoinIp = value; break;
                case "joinPort": F.JoinPort = value; break;
                case "joinPassword": F.JoinPw = value; break;
                default: throw new BotError("unknown lobby field " + key);
            }
            PushToInputs();
        }

        public static Dictionary<string, object?> Describe()
        {
            var d = new Dictionary<string, object?> { ["open"] = _open };
            if (!_open) return d;
            SyncFromInputs();
            var b = Buttons();
            d["mode"] = _fallback ? "imgui" : "fusion-ui";
            d["name"] = F.Name; d["hostPort"] = F.HostPort; d["joinIp"] = F.JoinIp; d["joinPort"] = F.JoinPort;
            d["hostPassword"] = F.HostPw; // test copies only (the bot pipe); the scenario checks a join leaves it alone
            d["ipText"] = _addresses.Text;
            d["status"] = StatusText();
            d["hostEnabled"] = b.Host; d["joinEnabled"] = b.Join; d["readyEnabled"] = b.Ready; d["leaveEnabled"] = b.Leave;
            d["ready"] = MyReady();
            return d;
        }

        // ---------------------------------------------------------------- addresses

        static HostAddresses FindAddresses()
        {
            var list = new List<AdapterAddress>();
            try
            {
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    foreach (var ua in nic.GetIPProperties().UnicastAddresses)
                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork)
                            list.Add(new AdapterAddress(nic.Description, ua.Address.ToString()));
                }
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "lobby: listing network adapters failed: " + ex.Message); }
            return LobbyLogic.ChooseAddresses(list);
        }

        // ---------------------------------------------------------------- IMGUI fallback

        public static void OnGUI()
        {
            if (!_open || !_fallback) return;
            // Names and messages from other players are shown as text, not as rich-text tags. The skin is shared: put it back.
            GUIStyle label = GUI.skin.label, field = GUI.skin.textField;
            bool labelRich = label.richText, fieldRich = field.richText;
            label.richText = false; field.richText = false;
            try { DrawFallback(); }
            finally { label.richText = labelRich; field.richText = fieldRich; }
        }

        static void DrawFallback()
        {
            float w = 560, h = 720;
            var r = new Rect((Screen.width - w) / 2, (Screen.height - h) / 2, w, h);
            GUI.Box(r, "Multiplayer (fallback UI: Fusion's menu art was not found)");
            GUILayout.BeginArea(new Rect(r.x + 12, r.y + 28, w - 24, h - 40));
            F.Name = Field("Name", F.Name);
            GUILayout.Label("Host");
            F.HostPort = Field("Port", F.HostPort); F.HostPw = Field("Password", F.HostPw);
            var b = Buttons();
            GUI.enabled = b.Host; if (GUILayout.Button("Host")) DoHost();
            GUI.enabled = true;
            GUILayout.Label(_addresses.Text);
            GUILayout.Label("Join");
            F.JoinIp = Field("IP", F.JoinIp); F.JoinPort = Field("Port", F.JoinPort); F.JoinPw = Field("Password", F.JoinPw);
            GUI.enabled = b.Join; if (GUILayout.Button("Join")) DoJoin();
            GUI.enabled = true;
            GUILayout.Label("Players");
            foreach (var m in LobbyLogic.Rows(CurrentPlayers()))
                if (m.Occupied) GUILayout.Label($"#{m.Id} {m.Name}{(m.IsHost ? " [Host]" : "")}{(m.Ready ? "  READY" : "")}");
            GUILayout.BeginHorizontal();
            GUI.enabled = b.Ready; if (GUILayout.Button(MyReady() ? "Ready: ON" : "Ready: off")) DoReady();
            GUI.enabled = b.Leave; if (GUILayout.Button("Leave")) DoLeave();
            GUI.enabled = true; if (GUILayout.Button("Back")) DoBack();
            GUILayout.EndHorizontal();
            GUILayout.Label(StatusText());
            GUILayout.EndArea();
        }

        static string Field(string label, string value)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, GUILayout.Width(80));
            string v = GUILayout.TextField(value ?? "");
            GUILayout.EndHorizontal();
            return v;
        }
    }
}
