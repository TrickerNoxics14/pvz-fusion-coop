using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using FusionMP.Core.Logging;
using FusionMP.Core.Session;
using FusionMP.Ui;
using UnityEngine;

namespace FusionMP.TestMode
{
    public sealed class BotError : Exception { public BotError(string m) : base(m) { } }

    /// <summary>Executes bot commands. Execute runs on the pipe thread; everything touching the game goes through OnMain.</summary>
    public static class BotCommands
    {
        static float _fps;

        /// <summary>Main thread, every frame.</summary>
        public static void Frame()
        {
            float dt = Time.unscaledDeltaTime;
            if (dt <= 0f) return;
            float inst = 1f / dt;
            _fps = _fps <= 0f ? inst : _fps + (inst - _fps) * 0.1f;
        }

        /// <summary>Runs f on the main thread and waits for it. On timeout the queued action is cancelled so it can never run late.</summary>
        static T OnMain<T>(Func<T> f, int timeoutMs = 15000)
        {
            T result = default!; Exception? err = null;
            int state = 0; // 0 = queued, 1 = running/finished, 2 = cancelled
            using var done = new ManualResetEventSlim(false);
            MainThread.Post(() =>
            {
                if (Interlocked.CompareExchange(ref state, 1, 0) != 0) return; // cancelled before it ran
                try { result = f(); } catch (Exception ex) { err = ex; }
                finally { done.Set(); }
            });
            if (!done.Wait(timeoutMs))
            {
                if (Interlocked.CompareExchange(ref state, 2, 0) == 0) throw new BotError("timed out waiting for the main thread (action cancelled)");
                done.Wait(); // it already started: wait for it so result/err are valid
            }
            if (err != null) throw err is BotError ? err : new BotError(err.GetType().Name + ": " + err.Message);
            return result;
        }

        /// <summary>Returns the data object; throws BotError for ok:false.</summary>
        public static object? Execute(string cmd, JsonElement args, out bool quit)
        {
            quit = false;
            switch (cmd)
            {
                case "status": return OnMain(Status);
                case "host":
                {
                    int? port = Int(args, "port"); string? pw = Str(args, "password");
                    return OnMain(() =>
                    {
                        if (port.HasValue) Prefs.Port = port.Value;
                        if (pw != null) Prefs.Password = pw;
                        string? e = Net.StartHost();
                        if (e != null) throw new BotError(e);
                        return (object?)Status();
                    });
                }
                case "join":
                {
                    string ip = Str(args, "ip") ?? throw new BotError("join needs ip");
                    int? port = Int(args, "port"); string? pw = Str(args, "password");
                    return OnMain(() =>
                    {
                        if (port.HasValue) Prefs.JoinPort = port.Value;
                        if (pw != null) Prefs.JoinPassword = pw;
                        string? e = Net.StartJoin(ip);
                        if (e != null) throw new BotError(e);
                        return (object?)Status();
                    });
                }
                case "leave": return OnMain(() => { Net.Leave(); return (object?)Status(); });
                case "ready":
                {
                    bool v = Bool(args, "value") ?? throw new BotError("ready needs value");
                    return OnMain(() =>
                    {
                        if (Net.Host != null) Net.Host.SetReady(v);
                        else if (Net.Join != null && Net.Join.State == JoinState.InLobby) Net.Join.SetReady(v);
                        else throw new BotError("not in a lobby");
                        return (object?)Status();
                    });
                }
                case "setname":
                {
                    string n = Str(args, "name") ?? throw new BotError("setname needs name");
                    return OnMain(() =>
                    {
                        Prefs.Name = n; Prefs.Save();
                        MpLog.I.SetPlayer(Net.SessionName()); // later log lines carry the new name
                        return (object?)new Dictionary<string, object?> { ["name"] = Net.SessionName() };
                    });
                }
                case "screenshot":
                {
                    string path = Str(args, "path") ?? throw new BotError("screenshot needs path");
                    if (!System.IO.Path.IsPathRooted(path)) throw new BotError("screenshot path must be absolute");
                    OnMain(() => { Screenshot.Begin(path); return true; });
                    if (!Screenshot.WaitForFile(path, 5000)) throw new BotError("screenshot file did not appear within 5 s");
                    return new Dictionary<string, object?> { ["path"] = path };
                }
                case "dump-ui":
                {
                    string path = Str(args, "path") ?? throw new BotError("dump-ui needs path");
                    return OnMain(() => (object?)UiDump.Run(path));
                }
                case "click":
                {
                    string path = Str(args, "path") ?? throw new BotError("click needs path");
                    return OnMain(() => (object?)UiClick.Run(path));
                }
                case "send-message":   // test copies: Unity's SendMessage(method) on the object at a dump-ui path (a mod's own button that reads the raw mouse)
                {
                    string path = Str(args, "path") ?? throw new BotError("send-message needs path");
                    string method = Str(args, "method") ?? throw new BotError("send-message needs method");
                    return OnMain(() =>
                    {
                        var go = UiClick.Find(path) ?? throw new BotError("no object at " + path);
                        go.SendMessage(method, UnityEngine.SendMessageOptions.RequireReceiver);
                        return (object?)new Dictionary<string, object?> { ["path"] = path, ["method"] = method };
                    });
                }
                case "lobby-open": return OnMain(() => { LobbyScreen.Open(); return (object?)Status(); });
                case "lobby-close": return OnMain(() => { LobbyScreen.Close(); return (object?)Status(); });
                case "lobby-set":
                {
                    // {"name":..,"hostPort":..,"hostPassword":..,"joinIp":..,"joinPort":..,"joinPassword":..}; any subset.
                    var kv = new List<(string, string)>();
                    foreach (var k in new[] { "name", "hostPort", "hostPassword", "joinIp", "joinPort", "joinPassword", "allFusions", "friendsOwn", "cursorColour" })
                    {
                        string? v = Str(args, k) ?? (Int(args, k) is int n ? n.ToString() : null);
                        if (v != null) kv.Add((k, v));
                    }
                    if (kv.Count == 0) throw new BotError("lobby-set needs at least one of name, hostPort, hostPassword, joinIp, joinPort, joinPassword");
                    return OnMain(() => { foreach (var (k, v) in kv) LobbyScreen.SetField(k, v); return (object?)Status(); });
                }
                case "hooks":
                    return OnMain(() =>
                    {
                        FusionMP.Level.GameHooks.FinishLater("the bot");
                        return (object?)new Dictionary<string, object?> { ["fired"] = FusionMP.Level.GameHooks.Fired, ["failed"] = FusionMP.Level.GameHooks.Failed };
                    });
                case "level-info": return OnMain(() => (object?)FusionMP.Level.GameCalls.ReadLevelInfo());
                case "enter-level":
                {
                    int type = Int(args, "type") ?? 0;
                    int number = Int(args, "number") ?? throw new BotError("enter-level needs number");
                    // Classic Adventure 1..45, challenge (1) and I-Zombie (2) levels (stage 3f probes).
                    if (type == 0 ? number < 1 || number > 45 : (type != 1 && type != 2 && type != 3) || number < 0 || number > 400)
                        throw new BotError("enter-level: type 0 with 1..45, or type 1/2 with 0..400");
                    if (Volatile.Read(ref _probeRunning) == 1) throw new BotError("a probe is running");
                    return EnterLevel(type, number);
                }
                case "to-menu":
                    if (Volatile.Read(ref _probeRunning) == 1) throw new BotError("a probe is running");
                    return ToMenu();
                case "probe-levels":
                {
                    int from = Int(args, "from") ?? 1, to = Int(args, "to") ?? 45;
                    string path = Str(args, "path") ?? throw new BotError("probe-levels needs path");
                    if (!System.IO.Path.IsPathRooted(path)) throw new BotError("probe-levels path must be absolute");
                    if (from < 1 || to > 45 || from > to) throw new BotError("probe-levels range must be within 1..45");
                    if (Interlocked.CompareExchange(ref _probeRunning, 1, 0) != 0) throw new BotError("a probe is already running");
                    _probeDone = 0; _probeTotal = to - from + 1; _probeError = null;
                    new Thread(() => ProbeLevels(from, to, path)) { IsBackground = true, Name = "FusionMP-probe" }.Start();
                    return ProbeStatus();
                }
                case "probe-status": return ProbeStatus();
                case "levels": { int lt = Int(args, "type") ?? 1; return OnMain(() => (object?)MenuProbe.Levels(lt)); }
                case "newpvz":   // test copies with FUSIONMP_NEWPVZ=1: open the mode, or read what the watcher last saw
                    return OnMain(() =>
                    {
                        if (Str(args, "op") == "open") UnityEngine.Object.FindObjectOfType<Il2Cpp.MainMenu>()?.ToNewPvz();
                        if (Str(args, "op") == "plant" && Il2CppNewPVZ.Board.Instance is { } nb && nb != null)   // the mode's own creation
                        {
                            var made = Il2CppNewPVZ.EntityManager.Instance?.CreatePlant(nb, (Il2CppNewPVZ.PlantType)(Int(args, "type") ?? 0), Int(args, "col") ?? 2, Int(args, "row") ?? 2);
                            if (made == null) throw new BotError("the mode did not make the plant");
                        }
                        return (object?)new Dictionary<string, object?> { ["last"] = FusionMP.Mirror.NewPvzWatch.Last };
                    });
                case "button-state":   // test copies: can a real click reach this button? (its Button, the menu that owns it)
                    return OnMain(() =>
                    {
                        string path = Str(args, "path") ?? throw new BotError("button-state needs path");
                        var go = UiClick.Find(path) ?? throw new BotError("no object at " + path);
                        var b = go.GetComponent<UnityEngine.UI.Button>();
                        var menu = UnityEngine.Object.FindObjectOfType<Il2Cpp.MainMenu>();
                        var cg = go.GetComponentInParent<UnityEngine.CanvasGroup>();
                        var img = go.GetComponent<UnityEngine.UI.Image>();
                        return (object?)new Dictionary<string, object?> { ["buttonInteractable"] = b?.interactable, ["menuInteractable"] = menu?.Interactable, ["canvasGroup"] = cg == null ? null : $"{cg.name} interactable={cg.interactable} blocks={cg.blocksRaycasts}",
                            ["raycastTarget"] = img?.raycastTarget, ["active"] = go.activeInHierarchy, ["pointerHits"] = HitsAt(go) };
                    });
                case "menu-stack":   // test copies: the game's screens, top first, and the volume settings
                    return OnMain(() =>
                    {
                        var layers = new List<object?>();
                        var stack = Il2Cpp.GameAPP.UIManager?.menuStack;
                        if (stack != null)
                        {
                            var e = stack.GetEnumerator();
                            while (e.MoveNext())
                            {
                                var names = new List<string>();
                                for (int i = 0; e.Current != null && i < e.Current.Count; i++)
                                    if (e.Current[i] != null) names.Add($"{e.Current[i].uIType}:{e.Current[i].name}:{e.Current[i].gameObject.activeInHierarchy}");
                                layers.Add(string.Join("+", names));
                            }
                        }
                        if (Str(args, "set") is string target)   // "MusicValue=0.8": as a drag would set it
                        {
                            var part = target.Split('=');
                            foreach (var x in UnityEngine.Object.FindObjectsOfType<UnityEngine.UI.Slider>())
                                if (x.name == part[0]) x.value = float.Parse(part[1], System.Globalization.CultureInfo.InvariantCulture);
                        }
                        var sliders = UnityEngine.Object.FindObjectsOfType<UnityEngine.UI.Slider>().Select(x => (object?)$"{x.transform.parent?.name}/{x.name}={x.value:0.00}").ToList();
                        var audio = UnityEngine.Object.FindObjectsOfType<UnityEngine.AudioSource>().Where(x => x.isPlaying).Select(x => (object?)$"{x.name}:{x.clip?.name}:{x.volume:0.00}").Take(12).ToList();
                        return (object?)new Dictionary<string, object?> { ["layers"] = layers, ["sliders"] = sliders, ["audio"] = audio, ["timeScale"] = UnityEngine.Time.timeScale, ["config"] = Il2Cpp.GameAPP.config is { } c ? $"music {c.gameMusicVolume:0.00} sound {c.gameSoundVolume:0.00} difficulty {c.difficulty} speed {c.gameSpeed:0.00}" : null };
                    });
                case "menu-buttons": return OnMain(() => (object?)MenuProbe.Buttons());
                case "break-pot":
                {
                    int row = Int(args, "row") ?? throw new BotError("break-pot needs row"), col = Int(args, "col") ?? throw new BotError("break-pot needs col");
                    return OnMain(() =>
                    {
                        foreach (var pot in UnityEngine.Object.FindObjectsOfType<Il2Cpp.ScaryPot>())
                            if (pot.theItemRow == row && pot.theItemColumn == col) { pot.Hitted(); return (object?)new Dictionary<string, object?> { ["plant"] = (int)pot.thePlantType, ["zombie"] = (int)pot.theZombieType }; }
                        throw new BotError($"no pot at {row},{col}");
                    });
                }
                case "take-drop":   // the card's own click handler (an injected click does not reach OnMouseDown)
                    return OnMain(() =>
                    {
                        var all = UnityEngine.Object.FindObjectsOfType<Il2Cpp.DroppedCard>();
                        int index = Int(args, "index") ?? 0;
                        if (index < 0 || index >= all.Length) throw new BotError("no dropped card " + index);
                        all[index].OnMouseDown();
                        var held = Il2Cpp.Mouse.Instance != null ? Il2Cpp.Mouse.Instance.theCardOnMouse : null;
                        return (object?)new Dictionary<string, object?> { ["held"] = held != null, ["heldPlant"] = held != null ? FusionMP.Core.Play.PacketBank.CardKey((int)held.theSeedType, (int)held.thePlantType) : -1 };
                    });
                case "kill-zombies":   // test copies: clears the lawn so a level can be played to its trophy
                    return OnMain(() =>
                    {
                        int n = 0;
                        foreach (var z in UnityEngine.Object.FindObjectsOfType<Il2Cpp.Zombie>())
                            if (z != null && z.theStatus != Il2Cpp.ZombieStatus.Dying && !z.isMindControlled) { z.Die(); n++; }   // not your own side's
                        return (object?)new Dictionary<string, object?> { ["killed"] = n };
                    });
                case "survival-menu": return OnMain(() => { Il2Cpp.UIMgr.EnterSurvivalEMenu(); return (object?)Status(); });
                case "library":   // every card on the card screen that is not in the bank: what a player can see and click
                    return OnMain(() =>
                    {
                        var bank = new HashSet<IntPtr>();
                        var cards = Il2Cpp.InGameUI.Instance?.Cards;
                        if (cards != null) for (int i = 0; i < cards.Count; i++) if (cards[i] != null) bank.Add(cards[i].Pointer);
                        var list = new List<object?>();
                        foreach (var c in UnityEngine.Resources.FindObjectsOfTypeAll<Il2Cpp.CardUI>())
                        {
                            if (c == null || bank.Contains(c.Pointer) || !c.gameObject.scene.IsValid()) continue;
                            if (Int(args, "plant") is int want && (int)c.theSeedType != want) continue;
                            list.Add(new Dictionary<string, object?> { ["type"] = (int)c.theSeedType, ["extra"] = c.isExtra, ["active"] = c.gameObject.activeInHierarchy,
                                ["x"] = Math.Round(c.transform.position.x, 3), ["y"] = Math.Round(c.transform.position.y, 3), ["parent"] = c.transform.parent?.name, ["sibling"] = c.transform.GetSiblingIndex() });
                        }
                        return (object?)new Dictionary<string, object?> { ["cards"] = list };
                    });
                case "library-peek":
                case "library-click":   // the click a player makes on a plant's library slot: the card on top there gets it
                    return OnMain(() =>
                    {
                        int plant = Int(args, "plant") ?? throw new BotError("library-click needs plant");
                        var bank = new HashSet<IntPtr>();
                        var cards = Il2Cpp.InGameUI.Instance?.Cards;
                        if (cards != null) for (int i = 0; i < cards.Count; i++) if (cards[i] != null) bank.Add(cards[i].Pointer);
                        Il2Cpp.CardUI? top = null;
                        foreach (var c in UnityEngine.Resources.FindObjectsOfTypeAll<Il2Cpp.CardUI>())
                            if (c != null && !bank.Contains(c.Pointer) && c.gameObject.scene.IsValid() && c.gameObject.activeInHierarchy && (int)c.theSeedType == plant
                                && (top == null || c.transform.GetSiblingIndex() > top.transform.GetSiblingIndex())) top = c;
                        if (top == null) throw new BotError("no library card for " + plant);
                        bool extra = top.isExtra;
                        if (cmd == "library-peek") return (object?)new Dictionary<string, object?> { ["extra"] = extra };
                        top.OnMouseDown();
                        return (object?)new Dictionary<string, object?> { ["extra"] = extra };
                    });
                case "stall":   // test copies: holds the game's frames, as a freeze would
                {
                    int seconds = Int(args, "seconds") ?? 20;
                    return OnMain(() => { System.Threading.Thread.Sleep(seconds * 1000); return (object?)new Dictionary<string, object?> { ["slept"] = seconds }; }, timeoutMs: (seconds + 10) * 1000);
                }
                case "steer": return OnMain(() => (object?)new Dictionary<string, object?> { ["sent"] = FusionMP.Play.FriendPlay.BotSteer(Int(args, "rows") ?? 0, Int(args, "columns") ?? 0) });
                case "battle":
                    return OnMain(() =>
                    {
                        var zs = UnityEngine.Object.FindObjectsOfType<Il2Cpp.Zombie>().Where(z => z != null && z.theHealth > 0).Select(z => new Dictionary<string, object?>
                            { ["type"] = (int)z.theZombieType, ["row"] = z.theZombieRow, ["x"] = Math.Round(z.transform.position.x, 2), ["y"] = Math.Round(z.transform.position.y, 2), ["mine"] = z.isMindControlled }).ToList();
                        var m = Il2Cpp.GameAPP.board != null ? Il2Cpp.ZombieBattleManager.Instance : null;
                        var c = m != null ? m.controlledZombie : null;
                        return (object?)new Dictionary<string, object?> { ["zombies"] = zs, ["box"] = m != null ? new[] { m.zombieBox.x, m.zombieBox.y } : null,
                            ["controlled"] = c != null ? new Dictionary<string, object?> { ["type"] = (int)c.theZombieType, ["x"] = Math.Round(c.transform.position.x, 2), ["y"] = Math.Round(c.transform.position.y, 2) } : null };
                    });
                case "puzzle-menu": return OnMain(() => { Il2Cpp.UIMgr.EnterIZMenu(); return (object?)Status(); });
                case "puzzle-click":
                {
                    int index = Int(args, "index") ?? throw new BotError("puzzle-click needs index");
                    return OnMain(() =>
                    {
                        var content = UiClick.Find("Canvas/IZMenu(Clone)/Level/Scroll View/Viewport/Content") ?? throw new BotError("the puzzle menu is not open");
                        if (index < 0 || index >= content.transform.childCount) throw new BotError("puzzle-click: 0.." + (content.transform.childCount - 1));
                        var button = content.transform.GetChild(index).GetComponentInChildren<Il2Cpp.TheButton>() ?? throw new BotError("no button there");
                        button.theEvent?.Invoke(); button.theEvent_up?.Invoke();   // the tile's own handlers
                        return (object?)Status();
                    });
                }
                case "level": return OnMain(() => (object?)BotLevel.Status());
                case "lawn": return OnMain(() => (object?)FusionMP.Mirror.MirrorProbe.Lawn());
                case "positions": return OnMain(() => (object?)new Dictionary<string, object?> { ["objects"] = FusionMP.Mirror.MirrorProbe.Positions(), ["strays"] = FusionMP.Mirror.MirrorProbe.Strays() });
                case "bank": return OnMain(() => (object?)FusionMP.Play.PlayProbe.Bank());
                case "belt":
                {
                    bool make = (Int(args, "make") ?? 0) != 0;
                    int type = Int(args, "type") ?? -1;
                    return OnMain(() => (object?)FusionMP.Play.PlayProbe.Belt(make, type));
                }
                case "point":
                {
                    double px = Dbl(args, "x") ?? throw new BotError("point needs x"), py = Dbl(args, "y") ?? throw new BotError("point needs y");
                    return OnMain(() => { FusionMP.Play.PlayProbe.Hover((float)px, (float)py, stay: true); return (object?)new Dictionary<string, object?> { ["ok"] = true }; });
                }
                case "cursors": return OnMain(() => (object?)new Dictionary<string, object?> { ["cursors"] = FusionMP.Play.CursorView.Listing() });
                case "fake-click":
                {
                    double wx = Dbl(args, "x") ?? throw new BotError("fake-click needs x"), wy = Dbl(args, "y") ?? throw new BotError("fake-click needs y");
                    return OnMain(() => (object?)FusionMP.Play.PlayProbe.Click((float)wx, (float)wy));
                }
                case "list-hover": return OnMain(() => { FusionMP.Level.PlayerListView.BotHover = Int(args, "row") ?? -1; return (object?)new Dictionary<string, object?> { ["row"] = FusionMP.Level.PlayerListView.BotHover }; });
                case "play": return OnMain(() => (object?)FusionMP.Play.PlayStatus.Now());
                case "cell":
                {
                    int row = Int(args, "row") ?? throw new BotError("cell needs row"), col = Int(args, "col") ?? throw new BotError("cell needs col");
                    return OnMain(() => (object?)FusionMP.Play.PlayProbe.Cell(row, col));
                }
                case "column":
                {
                    bool on = (Int(args, "on") ?? 1) != 0;
                    if (Net.Join != null) throw new BotError("column is a host probe");
                    return OnMain(() => (object?)FusionMP.Play.PlayProbe.Column(on));
                }
                case "hurt":
                {
                    int row = Int(args, "row") ?? throw new BotError("hurt needs row"), col = Int(args, "col") ?? throw new BotError("hurt needs col");
                    int type = Int(args, "type") ?? throw new BotError("hurt needs type"), hp = Int(args, "hp") ?? throw new BotError("hurt needs hp");
                    if (Net.Join != null) throw new BotError("hurt is a host probe");
                    return OnMain(() => (object?)FusionMP.Play.PlayProbe.Hurt(row, col, type, hp));
                }
                case "disassemble":
                {
                    int row = Int(args, "row") ?? throw new BotError("disassemble needs row"), col = Int(args, "col") ?? throw new BotError("disassemble needs col");
                    if (Net.Join != null) throw new BotError("disassemble is a host probe");
                    return OnMain(() => (object?)FusionMP.Play.PlayProbe.Disassemble(row, col));
                }
                case "glove-move":
                {
                    int row = Int(args, "row") ?? throw new BotError("glove-move needs row"), col = Int(args, "col") ?? throw new BotError("glove-move needs col");
                    int tr = Int(args, "torow") ?? throw new BotError("glove-move needs torow"), tc = Int(args, "tocol") ?? throw new BotError("glove-move needs tocol");
                    if (Net.Join != null) throw new BotError("glove-move is a host probe");
                    return OnMain(() => (object?)FusionMP.Play.PlayProbe.GloveMove(row, col, tr, tc));
                }
                case "play-move":
                {
                    int id = Int(args, "id") ?? throw new BotError("play-move needs id"), row = Int(args, "row") ?? throw new BotError("play-move needs row"), col = Int(args, "col") ?? throw new BotError("play-move needs col");
                    return OnMain(() => (object?)new Dictionary<string, object?> { ["sent"] = FusionMP.Play.FriendPlay.BotMove((uint)id, row, col) });
                }
                case "continue-without": return OnMain(() => { var hs = Net.Host ?? throw new BotError("not hosting"); hs.ContinueWithout(); return (object?)new Dictionary<string, object?> { ["ok"] = true }; });
                case "waiting": return OnMain(() => (object?)new Dictionary<string, object?> { ["for"] = Net.Host?.WaitingFor.ToArray() ?? Array.Empty<string>(), ["timeScale"] = UnityEngine.Time.timeScale });
                case "play-zombie":
                {
                    int type = Int(args, "type") ?? throw new BotError("play-zombie needs type"), row = Int(args, "row") ?? throw new BotError("play-zombie needs row");
                    return OnMain(() => (object?)new Dictionary<string, object?> { ["sent"] = FusionMP.Play.FriendPlay.BotZombie(type, row, Int(args, "col") ?? 0) });
                }
                case "timescale":
                {
                    double v = Dbl(args, "value") ?? throw new BotError("timescale needs value");
                    return OnMain(() => { UnityEngine.Time.timeScale = (float)v; return (object?)new Dictionary<string, object?> { ["timeScale"] = UnityEngine.Time.timeScale }; });
                }
                case "mixes-to":
                {
                    int result = Int(args, "result") ?? throw new BotError("mixes-to needs result");
                    return OnMain(() => (object?)FusionMP.Play.PlayProbe.MixesTo(result));
                }
                case "drop":
                {
                    string kind = Str(args, "kind") ?? "state";
                    int type = Int(args, "type") ?? -1, row = Int(args, "row") ?? 2, col = Int(args, "col") ?? 4;
                    return OnMain(() => (object?)FusionMP.Play.DropProbe.Run(kind, type, row, col));
                }
                case "pause":
                    return OnMain(() =>
                    {
                        var ui = Il2Cpp.InGameUI.Instance ?? throw new BotError("no level");
                        if (Net.Join != null) throw new BotError("pause is for the host");
                        ui.PauseGame();   // as the host's own menu button; again resumes
                        return (object?)new Dictionary<string, object?> { ["status"] = Il2Cpp.GameAPP.theGameStatus.ToString(), ["timeScale"] = UnityEngine.Time.timeScale };
                    });
                case "travel-limited": return OnMain(() => (object?)FusionMP.Play.PlayProbe.TravelLimited());
                case "recipes":
                {
                    var types = (Str(args, "types") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray();
                    return OnMain(() => (object?)FusionMP.Play.PlayProbe.Recipes(types));
                }
                case "set-sun":
                {
                    int sun = Int(args, "sun") ?? throw new BotError("set-sun needs sun");
                    return OnMain(() =>
                    {
                        var b = Il2Cpp.Board.Instance ?? throw new BotError("no board");
                        if (Net.Join != null) throw new BotError("set-sun is for the host (a friend's sun is the host's)");
                        b.theSun = sun;
                        FusionMP.Core.Logging.MpLog.I.Info(FusionMP.Core.Logging.LogCat.STATE, "bot: host sun set to " + sun);
                        return (object?)new Dictionary<string, object?> { ["sun"] = b.theSun };
                    });
                }
                case "play-hold":
                {
                    bool on = (Int(args, "on") ?? 0) != 0;
                    return OnMain(() => { FusionMP.Play.HostPlay.Hold = on; return (object?)new Dictionary<string, object?> { ["hold"] = on }; });
                }
                case "checkbox":
                {
                    int row = Int(args, "row") ?? throw new BotError("checkbox needs row"), col = Int(args, "col") ?? throw new BotError("checkbox needs col"), type = Int(args, "type") ?? 0;
                    return OnMain(() => (object?)FusionMP.Play.PlayProbe.CheckBox(row, col, type));
                }
                case "host-time": return OnMain(() => (object?)new Dictionary<string, object?> { ["hostMs"] = FusionMP.Mirror.AnimTrace.Now() });
                case "shots-at":
                {
                    double start = Int(args, "startHostMs") ?? throw new BotError("shots-at needs startHostMs");
                    int count = Int(args, "count") ?? 10, gap = Int(args, "gapMs") ?? 80;
                    string dir = Str(args, "dir") ?? throw new BotError("shots-at needs dir");
                    return OnMain(() => (object?)new Dictionary<string, object?> { ["scheduled"] = FusionMP.Mirror.AnimTrace.ScheduleShots(start, count, gap, dir) });
                }
                case "anim-trace":
                {
                    double secs = Int(args, "seconds") ?? 8;
                    string path = Str(args, "path") ?? throw new BotError("anim-trace needs path");
                    return OnMain(() => (object?)new Dictionary<string, object?> { ["path"] = FusionMP.Mirror.AnimTrace.Start(secs, path) });
                }
                case "mirror-test-spawn":
                {
                    string kind = Str(args, "kind") ?? throw new BotError("mirror-test-spawn needs kind (plant or zombie)");
                    int type = Int(args, "type") ?? throw new BotError("mirror-test-spawn needs type");
                    int row = Int(args, "row") ?? 2, col = Int(args, "col") ?? 1;
                    return OnMain(() => (object?)FusionMP.Mirror.MirrorProbe.TestSpawn(kind, type, row, col, 9.9f));
                }
                case "pick":
                case "unpick":
                {
                    int plant = Int(args, "plant") ?? throw new BotError(cmd + " needs plant");
                    bool extra = Bool(args, "extra") ?? false;
                    return OnMain(() => (object?)(cmd == "pick" ? BotLevel.Pick(plant, extra) : BotLevel.Unpick(plant, extra)));
                }
                case "start": return OnMain(BotLevel.Start);
                case "plant":
                {
                    int type = Int(args, "type") ?? throw new BotError("plant needs type");
                    int row = Int(args, "row") ?? throw new BotError("plant needs row");
                    int col = Int(args, "col") ?? throw new BotError("plant needs col");
                    bool free = (Int(args, "free") ?? 1) != 0;
                    return OnMain(() => (object?)BotLevel.Plant(type, row, col, free));
                }
                case "look-lawn": return OnMain(BotLevel.LookLawn);
                case "can-plant":   // Floating Pot: the game's own placement answer (CreatePlant.CheckBox), nothing placed
                {
                    int type = Int(args, "type") ?? throw new BotError("can-plant needs type");
                    int row = Int(args, "row") ?? throw new BotError("can-plant needs row");
                    int col = Int(args, "col") ?? throw new BotError("can-plant needs col");
                    return OnMain(() => (object?)BotLevel.CanPlant(type, row, col));
                }
                case "plant-info": { int type = Int(args, "type") ?? throw new BotError("plant-info needs type"); return OnMain(() => (object?)BotLevel.PlantInfo(type)); }
                case "box-world":   // Floating Pot: a tile's world position (Mouse.GetBoxX/YFromColumn/Row), for clicks
                {
                    int row = Int(args, "row") ?? throw new BotError("box-world needs row"), col = Int(args, "col") ?? throw new BotError("box-world needs col");
                    return OnMain(() => { var m = Il2Cpp.Mouse.Instance ?? throw new BotError("no mouse"); return (object?)new Dictionary<string, object?> { ["x"] = m.GetBoxXFromColumn(col), ["y"] = m.GetBoxYFromRow(row) }; });
                }
                case "plant-kinds": { int from = Int(args, "from") ?? 2000; return OnMain(() => (object?)BotLevel.PlantKinds(from)); }
                case "progress": return OnMain(() => (object?)ProgressProbe.Read());
                case "progress-set":
                {
                    int round = Int(args, "round") ?? 1, current = Int(args, "current") ?? throw new BotError("progress-set needs current");
                    string done = Str(args, "done") ?? "";
                    return OnMain(() => (object?)ProgressProbe.Set(round, current, done));
                }
                case "progress-save": return OnMain(() => (object?)ProgressProbe.Save());
                case "progress-load": return OnMain(() => (object?)ProgressProbe.Load());
                case "catchup":   // test copies: see or answer the question; fail / die = what goes wrong after the save
                {
                    int? answer = Int(args, "answer");
                    bool fail = (Int(args, "fail") ?? 0) != 0, die = (Int(args, "die") ?? 0) != 0;
                    return OnMain(() =>
                    {
                        FusionMP.Level.CatchUpApply.FailAfterSave = fail;
                        FusionMP.Level.CatchUpApply.DieAfterSave = die;
                        bool asking = FusionMP.Ui.LobbyScreen.Asking;
                        if (answer != null) { if (!asking) throw new BotError("no question on screen"); FusionMP.Ui.LobbyScreen.AnswerAsk(answer != 0); }
                        return (object?)new Dictionary<string, object?> { ["asking"] = asking, ["line"] = FusionMP.Ui.LobbyScreen.LastLine,
                            ["standing"] = FusionMP.Level.CatchUpAsk.Standing(Net.Join?.HostProgress).ToString() };
                    });
                }
                case "profile":   // test copies: use a profile folder of the test save
                {
                    string name = Str(args, "name") ?? "";
                    if (name.Any(c => !char.IsLetterOrDigit(c))) throw new BotError("profile name: letters and digits only");
                    return OnMain(() => { SaveIsolation.Profile = name.Length == 0 ? null : name;
                        return (object?)new Dictionary<string, object?> { ["path"] = Il2Cpp.SaveInfo.GetDataPath() }; });
                }
                case "travel-pick":   // test copies: take the first modifier offered between Travel rounds
                    return OnMain(() =>
                    {
                        var menu = UnityEngine.Object.FindObjectOfType<Il2Cpp.TravelBuffMenu>();
                        var option = menu != null ? UnityEngine.Object.FindObjectOfType<Il2Cpp.TravelBuffOptionButton>() : null;
                        bool close = (Int(args, "close") ?? 0) != 0;   // a Rush shop: leave it
                        if (menu != null && close) menu.Quit();
                        else if (menu != null && option != null) menu.SelectBuff(option);
                        return (object?)new Dictionary<string, object?> { ["picked"] = menu != null && option != null, ["points"] = Il2Cpp.Board.Instance != null ? (int)Il2Cpp.Board.Instance.thePoints : -1 };
                    });
                case "travel-options":   // test copies: what each modifier card shows
                    return OnMain(() =>
                    {
                        var list = UnityEngine.Object.FindObjectsOfType<Il2Cpp.TravelBuffOptionButton>().Select(o => (object?)new Dictionary<string, object?>
                        {
                            ["x"] = o.transform.position.x, ["y"] = o.transform.position.y,
                            ["texts"] = o.transform.parent != null ? o.GetComponentsInChildren<Il2CppTMPro.TMP_Text>(true).Select(t => t.text).ToArray() : new string[0],
                            ["parent"] = o.transform.parent != null ? o.transform.parent.name : "", ["name"] = o.name,
                        }).ToList();
                        return (object?)new Dictionary<string, object?> { ["options"] = list };
                    });
                case "scratch":   // test copies: the Scratch Off card, through the same methods as clicks
                    return OnMain(() => (object?)FusionMP.Play.ScratchUi.Bot(Str(args, "op") ?? "", Int(args, "index") ?? 0));
                case "vote":   // test copies: a friend votes through its box's own path; the host through the card click
                    return OnMain(() =>
                    {
                        int option = Int(args, "option") ?? 0;
                        if (Net.Join != null) return (object?)new Dictionary<string, object?> { ["sent"] = FusionMP.Play.VoteUi.Choose(option), ["ballot"] = Net.Join.Ballot?.Options.Length ?? 0 };
                        var choice = UnityEngine.Object.FindObjectOfType<Il2Cpp.MultipleChoiceMenu>();   // the game's multiple-choice screen (Blessings and Curses)
                        if (choice != null && choice.gameObject.activeInHierarchy)
                        {
                            var shown = Enumerable.Range(0, choice.windows.Count).Where(i => choice.windows[i] != null && choice.windows[i].gameObject.activeInHierarchy && choice.windows[i].title != null && !string.IsNullOrWhiteSpace(choice.windows[i].title.text))
                                .OrderBy(i => choice.windows[i].transform.position.x).ToArray();
                            if (option < shown.Length) choice.SelectWindow(shown[option]);
                            return (object?)new Dictionary<string, object?> { ["sent"] = option < shown.Length, ["options"] = shown.Length };
                        }
                        var menu = UnityEngine.Object.FindObjectOfType<Il2Cpp.TravelBuffMenu>();
                        var cards = UnityEngine.Object.FindObjectsOfType<Il2Cpp.TravelBuffOptionButton>().OrderBy(c => c.transform.position.x).ToArray();
                        if (menu != null && option < cards.Length) menu.SelectBuff(cards[option]);
                        else if (menu != null) menu.GiveUpBuff();
                        return (object?)new Dictionary<string, object?> { ["sent"] = menu != null };
                    });
                case "drop-card":   // test copies: a seed packet lying on the host's lawn, by the game's own call
                {
                    int type = Int(args, "type") ?? 0;
                    double x = Dbl(args, "x") ?? 0, y = Dbl(args, "y") ?? 0;
                    return OnMain(() => (object?)new Dictionary<string, object?> { ["made"] = Il2Cpp.Lawnf.SetDroppedCard(new UnityEngine.Vector2((float)x, (float)y), (Il2Cpp.PlantType)type, 0) != null });
                }
                case "shop":   // test copies: vote in the Rush shop; option -1 = close
                    return OnMain(() =>
                    {
                        int option = Int(args, "option") ?? -1;
                        if (Net.Join != null)
                        {
                            var open = Net.Join.Ballot;
                            return (object?)new Dictionary<string, object?> { ["sent"] = open != null && FusionMP.Play.VoteUi.Choose(option < 0 ? open.Options.Length - 1 : option), ["options"] = open?.Options.Length ?? 0 };
                        }
                        var store = Il2Cpp.TravelStore.Instance;
                        bool up = store != null && store.gameObject.activeInHierarchy;
                        if (up && Int(args, "look") == null)
                        {
                            if (option < 0) store!.Exit();
                            else
                            {
                                var slots = new List<Il2Cpp.TravelStoreWindow>();
                                foreach (var list in new[] { store!.buyPlantWindows, store.buyBuffWindows })
                                    for (int i = 0; list != null && i < list.Count; i++)
                                        if (list[i] != null && list[i].set && list[i].gameObject.activeInHierarchy) slots.Add(list[i]);
                                if (option < slots.Count) store.SelectBuff(slots[option]);
                            }
                        }
                        return (object?)new Dictionary<string, object?> { ["open"] = up };
                    });
                case "mark":
                {
                    string t = Str(args, "text") ?? "";
                    MpLog.I.Info(LogCat.LEVEL, "MARK " + t);
                    return new Dictionary<string, object?> { ["marked"] = t };
                }
                case "quit":
                    quit = true;
                    return new Dictionary<string, object?> { ["quitting"] = true };
                default:
                    throw new BotError("unknown command");
            }
        }

        static int _probeRunning, _probeDone, _probeTotal;
        static string? _probeError;

        static Dictionary<string, object?> ProbeStatus() => new Dictionary<string, object?>
        {
            ["running"] = Volatile.Read(ref _probeRunning) == 1, ["done"] = Volatile.Read(ref _probeDone),
            ["total"] = _probeTotal, ["error"] = _probeError,
        };

        static string GameStatusNow() => OnMain(() => Il2Cpp.GameAPP.theGameStatus.ToString());

        /// <summary>Pipe thread: enters from the menu, then polls until the card screen or the running level (30 s cap).</summary>
        static Dictionary<string, object?> EnterLevel(int type, int number)
        {
            OnMain(() =>
            {
                if (!FusionMP.Level.GameCalls.AtMenu())
                    throw new BotError("not at the main menu (" + FusionMP.Level.GameCalls.Brief() + ")");
                if (LobbyScreen.IsOpen) LobbyScreen.Close();
                FusionMP.Level.GameCalls.EnterGame(type, number);
                return true;
            });
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 30000)
            {
                Thread.Sleep(250);
                string s;
                try { s = GameStatusNow(); } catch (BotError) { continue; } // main thread busy loading
                if (s == "Selecting" || s == "InGame") return OnMain(FusionMP.Level.GameCalls.ReadLevelInfo);
            }
            var info = OnMain(FusionMP.Level.GameCalls.ReadLevelInfo);
            info["timedOut"] = true;
            return info;
        }

        static Dictionary<string, object?> ToMenu()
        {
            string? err = OnMain(FusionMP.Level.GameCalls.TeardownOwnBoard);
            if (err != null) throw new BotError("to-menu: " + err);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 15000)
            {
                Thread.Sleep(250);
                try { if (OnMain(FusionMP.Level.GameCalls.AtMenu)) return OnMain(Status); } catch (BotError) { }
            }
            throw new BotError("to-menu: not back at the menu after 15 s");
        }

        static void ProbeLevels(int from, int to, string path)
        {
            var rows = new List<Dictionary<string, object?>>();
            try
            {
                for (int n = from; n <= to; n++)
                {
                    Dictionary<string, object?> row;
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    try { row = EnterLevel(0, n); }
                    catch (Exception ex) { row = new Dictionary<string, object?> { ["error"] = ex.Message }; }
                    row["level"] = n;
                    row["loadMs"] = sw.ElapsedMilliseconds;
                    try { ToMenu(); } catch (Exception ex) { row["teardownError"] = ex.Message; rows.Add(row); throw new BotError("stopped at level " + n + ": " + ex.Message); }
                    rows.Add(row);
                    MpLog.I.Info(LogCat.LEVEL, "probe level " + n + " done in " + sw.ElapsedMilliseconds + " ms");
                    Interlocked.Increment(ref _probeDone);
                }
            }
            catch (Exception ex) { _probeError = ex.Message; }
            finally
            {
                try { System.IO.File.WriteAllText(path, JsonSerializer.Serialize(rows, new JsonSerializerOptions { WriteIndented = true })); }
                catch (Exception ex) { _probeError = (_probeError ?? "") + " | write failed: " + ex.Message; }
                Volatile.Write(ref _probeRunning, 0);
            }
        }

        static Dictionary<string, object?> Status()
        {
            var h = Net.Host; var j = Net.Join;
            string role = h != null ? "host" : j != null ? "join" : "none";
            string state = h != null ? "hosting" : j != null ? j.State.ToString() : "idle";
            string sid = h?.SessionId ?? j?.SessionId ?? "";
            int myId = h != null ? 0 : j != null && j.State == JoinState.InLobby ? j.MyId : -1;
            IReadOnlyList<PlayerEntry> pl = h?.Players ?? j?.Players ?? Array.Empty<PlayerEntry>();
            string scene = "";
            try { scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name ?? ""; } catch { }
            return new Dictionary<string, object?>
            {
                ["copy"] = TestCopy.Id,
                ["scene"] = scene,
                ["buildHash"] = GameInfo.BuildOk ? GameInfo.Build.Hash : "",
                ["role"] = role,
                ["state"] = state,
                ["sessionId"] = sid,
                ["myId"] = myId,
                ["players"] = pl.Select(p => new Dictionary<string, object?> { ["id"] = (int)p.Id, ["name"] = p.Name, ["ready"] = p.Ready }).ToList(),
                ["fps"] = Math.Round(_fps, 1),
                ["isolation"] = Isolation(),
                ["lobby"] = LobbyScreen.Describe(),
                ["menuEntryInstalled"] = MenuEntry.Installed,
                ["failedPatches"] = Patches.Results.Where(kv => !kv.Value).Select(kv => kv.Key).ToList(),
                ["saveBlocks"] = FusionMP.Level.GameHooks.SaveBlocks,
            };
        }

        static Dictionary<string, object?> Isolation()
        {
            string path = "";
            bool ok = false;
            try { path = SaveIsolation.ReadDataPath() ?? ""; ok = SaveIsolation.Applied && SaveIsolation.SamePath(path, TestCopy.SaveDir); }
            catch (Exception ex) { path = "ERROR: " + ex.Message; }
            return new Dictionary<string, object?> { ["applied"] = ok, ["dataPath"] = path, ["alarms"] = SaveIsolation.Alarms, ["blockedWrites"] = SaveWriteBlocks.Blocked };
        }


        /// <summary>What a pointer on this object's middle would meet, top first (the interface's own ray).</summary>
        static string HitsAt(GameObject go)
        {
            try
            {
                var es = UnityEngine.EventSystems.EventSystem.current;
                var rt = go.GetComponent<UnityEngine.RectTransform>();
                var canvas = go.GetComponentInParent<UnityEngine.Canvas>();
                var cam = canvas != null && canvas.renderMode != UnityEngine.RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
                var screen = UnityEngine.RectTransformUtility.WorldToScreenPoint(cam, rt.position);
                var ev = new UnityEngine.EventSystems.PointerEventData(es) { position = screen };
                var list = new Il2CppSystem.Collections.Generic.List<UnityEngine.EventSystems.RaycastResult>();
                es.RaycastAll(ev, list);
                var top = new List<string>();
                for (int i = 0; i < list.Count && i < 4; i++) top.Add(list[i].gameObject.transform.parent?.name + "/" + list[i].gameObject.name);
                return string.Join(" > ", top);
            }
            catch (Exception ex) { return "?" + ex.Message; }
        }
        static string? Str(JsonElement a, string k) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        static int? Int(JsonElement a, string k) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int i) ? i : (int?)null;
        static double? Dbl(JsonElement a, string k) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double d) ? d : (double?)null;
        static bool? Bool(JsonElement a, string k) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(k, out var v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False) ? v.GetBoolean() : (bool?)null;
    }
}
