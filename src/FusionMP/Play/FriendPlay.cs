using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using FusionMP.Core.Level;
using FusionMP.Core.Logging;
using FusionMP.Core.Net;
using FusionMP.Core.Play;
using FusionMP.Core.Session;
using FusionMP.Level;
using FusionMP.Mirror;
using HarmonyLib;
using Il2Cpp;
using UnityEngine;

namespace FusionMP.Play
{
    /// <summary>
    /// Plan 3b Task 5, the friend side of playing together. In a started level the friend's mouse works again, but every
    /// lawn action is caught just before the friend's game would act: it goes to the host as a request, and the friend's game
    /// does nothing itself. Packets (cooldowns) come only from the host. Fails closed: if any of these hooks is missing, the
    /// friend keeps watching with a frozen mouse (3a). Main thread.
    /// </summary>
    public static class FriendPlay
    {
        static bool _hooksOk;
        static readonly FriendPending _pending = new FriendPending();
        static uint _seq;
        static PacketState? _packets;
        /// <summary>The host's packets for this friend, as the bot sees them (the card prices check).</summary>
        internal static IReadOnlyList<Packet> PacketsNow => _packets?.Packets ?? (IReadOnlyList<Packet>)Array.Empty<Packet>();
        static float _packetsAt;
        static readonly HashSet<string> _warned = new HashSet<string>();

        /// <summary>The friend plays (mouse on, requests out): a started, mirrored level and every hook in place.</summary>
        public static bool Active => _hooksOk && _seq != 0 && FusionMP.Level.EndingShow.OnScreen == null;   // not under the host's lose or award screen: nothing on the lawn behind it may be clicked
        /// <summary>Every friend-play hook attached: friends play (else they keep watching with a frozen mouse).</summary>
        public static bool HooksOk => _hooksOk;

        public static int RequestsSent { get; private set; }
        public static int RefusedLocal { get; private set; }
        public static readonly Dictionary<Reason, int> Replies = new Dictionary<Reason, int>();
        public static string LastText { get; private set; } = "";

        internal static IEnumerable<bool> Steps(HarmonyLib.Harmony h, Action<string> requiredFailed)
        {
            var failed = new List<string>();
            // Every hook is exclusive: a target whose native code other methods share is refused (the hook would run, and
            // return false, for them too). Required hooks fail friend play closed; a "not yet" hook only logs.
            void Hook(Type t, string m, string? pre, bool required, string? post = null, Type? owner = null)
            {
                string name = t.Name + "." + m + " (friend play)";
                MethodBase? target = null;
                try { target = AccessTools.Method(t, m); } catch (Exception ex) { MpLog.I.Warn(LogCat.PATCH, "lookup " + name + ": " + ex.Message); }
                HarmonyMethod? Hm(string? n) => n == null ? null : new HarmonyMethod((owner ?? typeof(FriendPlay)).GetMethod(n, BindingFlags.Static | BindingFlags.NonPublic));
                if (Patches.TryPatch(h, target, name, Hm(pre), Hm(post), exclusive: true)) return;
                requiredFailed(name);
                if (required) failed.Add(name);
            }
            Hook(typeof(Mouse), "TryToSetPlantByCard", nameof(PlantPre), true); yield return true;
            Hook(typeof(Shovel), "Use", nameof(ShovelPre), true); yield return true;
            Hook(typeof(Board), "UseSun", nameof(SunPre), true); yield return true;
            Hook(typeof(Board), "GetSun", nameof(SunPre), true); yield return true;
            Hook(typeof(CardUI), "CDUpdate", nameof(CdPre), true); yield return true;
            Hook(typeof(Mouse), "TryToSetPlantByGlove", nameof(GlovePre), true); yield return true;
            Hook(typeof(Mouse), "ClickCard", nameof(UpgradePre), true); yield return true;
            Hook(typeof(Mouse), "TryToSetZombieByCard", nameof(ZombiePre), false); yield return true;
            Hook(typeof(Mouse), "HammerClick", nameof(NotYetBoolPre), false); yield return true;
            Hook(typeof(Hammer), "Use", nameof(HammerPre), false); yield return true;
            // The blow of a swing (owner 2026-12-09): on a friend it must not land on the mirrored lawn (its own hammer's
            // swing is the game's Use); on the host a friend's swing copy strikes there (HammerSwings).
            Hook(typeof(Hammer), "AnimCrush", nameof(HammerSwings.CrushPre), false, nameof(HammerSwings.CrushPost), typeof(HammerSwings)); yield return true;
            Hook(typeof(Wheel), "Use", nameof(WheelPre), true, nameof(WheelPost)); yield return true;
            // The glove's and the wheelbarrow's pick: the game's own, by the cell when no ray reaches a mirrored plant.
            Hook(typeof(Mouse), "TryToPickPlant", nameof(PickPre), false, nameof(PickPost)); yield return true;
            Hook(typeof(Mouse), "GetPlantsOnMouse", null, false, nameof(PlantsOnMousePost)); yield return true;
            Hook(typeof(Mouse), "LeftClickWithSomeThing", nameof(LawnClickPre), false); yield return true;
            // Slow mode (key 3 and the slow button) sets the time scale inline (ISIL SlowTrigger Update 053/058,
            // OnMouseUpAsButton 048/055): a friend's time follows the host's (owner 2026-12-09: blocked on friends).
            Hook(typeof(SlowTrigger), "Update", nameof(SlowPre), false); yield return true;
            Hook(typeof(SlowTrigger), "OnMouseUpAsButton", nameof(SlowPre), false); yield return true;
            Hook(typeof(Mouse), "BilliardBall2", nameof(NotYetBoolPre), false); yield return true;
            Hook(typeof(Mouse), "DisassemblePlant", nameof(NotYetBoolPre), false); yield return true;
            Hook(typeof(ScaryPot), "Hitted", nameof(PotPre), false); yield return true;
            Hook(typeof(Mouse), "LeftClickWithNothing", nameof(EmptyHandPre), false); yield return true;
            Hook(typeof(TowerUpgradeMenu), "Select1", nameof(TowerSelect1Pre), false); yield return true;
            Hook(typeof(TowerUpgradeMenu), "Select2", nameof(TowerSelect2Pre), false); yield return true;
            Hook(typeof(TowerUpgradeMenu), "Select3", nameof(TowerSelect3Pre), false); yield return true;
            Hook(typeof(TowerUpgradeMenu), "Shoot", nameof(TowerShootPre), false); yield return true;
            _hooksOk = failed.Count == 0;
            MpLog.I.Info(LogCat.PATCH, _hooksOk ? "friend play hooks applied" : "friend play hooks failed (friends keep watching): " + string.Join(", ", failed));
        }

        // ---------------------------------------------------------------- frame

        public static void Frame()
        {
            var j = Net.Join;
            bool on = _hooksOk && j != null && JoinDriver.Frozen && FriendMirror.On && j.Level.Phase == JoinPhase.Started;
            if (!on)
            {
                if (_seq != 0) End("level over");
                if (j != null) { j.Replies.Clear(); j.Packets.Clear(); j.Belt.Clear(); j.BeltPoses.Clear(); j.Drops.Clear(); j.Upgrades.Clear(); j.Tools.Clear(); }
                return;
            }
            if (_seq != j!.Level.Seq) Begin(j.Level.Seq);

            while (j.Packets.Count > 0) { _packets = j.Packets.Dequeue(); _packetsAt = Time.time; }
            while (j.Belt.Count > 0) FriendBelt.Take(j.Belt.Dequeue());
            while (j.BeltPoses.Count > 0) FriendBelt.TakePose(j.BeltPoses.Dequeue());
            while (j.Upgrades.Count > 0) ShowUpgrades(j.Upgrades.Dequeue());
            while (j.Replies.Count > 0) OnReply(j.Replies.Dequeue());
            while (j.Tools.Count > 0) OnTool(j.Tools.Dequeue());
            HammerSwings.Frame();
            FriendBelt.Frame();
            while (j.Drops.Count > 0) FriendDrops.Take(j.Drops.Dequeue());
            Steer();
            Hotkeys();
            uint picked = FriendDrops.NewlyHeld();
            if (picked != 0) Send(_pending.Take(_seq, picked, Net.NowMs()), $"take card {picked}");

            long now = Net.NowMs();
            // A text is showing only until its time is up (final review: LastText never cleared, so after one refusal the
            // waiting line never showed again).
            bool texting = LastText.Length > 0 && Time.unscaledTime < _textUntil;
            if (_pending.Open().Any(q => _pending.IsSlow(q.ReqId, now)) && !texting) Say(UserText.PlayWaiting, 1f);
        }

        static bool ZombieBattle => Board.Instance is { } b && b != null && b.boardTag.zombieBattle;

        static bool Is2048 => Board.Instance is { } b && b != null && b.boardTag.is2048;

        /// <summary>Zombies vs Zombies and 2048: the friend's W A S D steer the host's game.</summary>
        static void Steer()
        {
            if (!ZombieBattle && !Is2048) return;
            int rows = Input.GetKeyDown(KeyCode.W) ? -1 : Input.GetKeyDown(KeyCode.S) ? 1 : 0;
            int columns = rows != 0 ? 0 : Input.GetKeyDown(KeyCode.A) ? -1 : Input.GetKeyDown(KeyCode.D) ? 1 : 0;
            if (rows != 0 || columns != 0) _steers.Press(rows, columns, Net.NowMs());
            SendSteer();
        }

        static readonly SteerQueue _steers = new SteerQueue();

        // ---------------------------------------------------------------- hotkeys (co-op menus, goal 5)

        /// <summary>The friend hid the HUD with the hide-UI key; the next level or the main menu must not stay hidden.</summary>
        public static bool UiHidden => _uiHidden;
        static bool _uiHidden;

        /// <summary>The Board fields the game compares with zero before it lets W / T work (Board.Update steps 306-320).</summary>
        static readonly int[] _altModeOffsets = { 586, 628, 642, 653, 655, 657, 663, 667 };
        static bool _altNamesLogged;

        static bool AltBoardMode(Board b)
        {
            if (!_altNamesLogged) { _altNamesLogged = true; LogAltModeFields(); }
            foreach (int off in _altModeOffsets)
                if (System.Runtime.InteropServices.Marshal.ReadByte(b.Pointer + off) != 0) return true;
            return false;
        }

        /// <summary>The names of the eight board-mode fields at those offsets, for the log (ISIL names fields only by offset).</summary>
        static void LogAltModeFields()
        {
            try
            {
                IntPtr cls = Il2CppInterop.Runtime.Il2CppClassPointerStore.GetNativeClassPointer(typeof(Board));
                var found = new List<string>();
                IntPtr iter = IntPtr.Zero, f;
                while ((f = Il2CppInterop.Runtime.IL2CPP.il2cpp_class_get_fields(cls, ref iter)) != IntPtr.Zero)
                {
                    int off = (int)Il2CppInterop.Runtime.IL2CPP.il2cpp_field_get_offset(f);
                    if (Array.IndexOf(_altModeOffsets, off) >= 0)
                        found.Add(off + "=" + System.Runtime.InteropServices.Marshal.PtrToStringAnsi(Il2CppInterop.Runtime.IL2CPP.il2cpp_field_get_name(f)));
                }
                MpLog.I.Info(LogCat.INPUT, "friend hotkeys: board-mode fields " + string.Join(", ", found) + (found.Count == _altModeOffsets.Length ? "" : " (some offsets have no field name; read by offset)"));
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.INPUT, "friend hotkeys: field names: " + ex.Message); }
        }

        internal static CanvasGroup? GroupOf(Transform? t)
        {
            if (t == null || (UnityEngine.Object)t == null) return null;
            var g = t.GetComponent<CanvasGroup>();
            return g != null && (UnityEngine.Object)g != null ? g : null;
        }

        /// <summary>The game's own Q / W / T / F1 (Board.Update), which the friend's frozen Board never reaches. Reads and
        /// changes only this copy's Board display fields and the HUD alpha; nothing is saved and nothing is sent.</summary>
        static void Hotkeys()
        {
            try
            {
                var b = Board.Instance;
                if (b == null || (UnityEngine.Object)b == null) return;
                var acts = FriendHotkeys.Step(new HotkeyInput(
                    Input.GetKeyDown(KeyCodeManager.ShowPlantHealth), Input.GetKeyDown(KeyCodeManager.ShowZombieHealth),
                    Input.GetKeyDown(KeyCodeManager.ShowBulletDamage), Input.GetKeyDown(KeyCodeManager.HideUI),
                    Input.GetKeyDown(KeyCode.R), AltBoardMode(b), !Active));
                if (acts == HotkeyActions.None) return;
                if ((acts & HotkeyActions.PlantHealth) != 0) b.ShowPlantHealth();
                if ((acts & HotkeyActions.ZombieHealth) != 0) b.ShowZombieHealth();
                if ((acts & HotkeyActions.BulletDamage) != 0) b.showBulletDamage = !b.showBulletDamage;
                if ((acts & HotkeyActions.HideUi) != 0)
                {
                    var g = GroupOf(GameAPP.canvas);
                    if (g != null)
                    {
                        float a = g.alpha == 1f ? 0f : 1f;
                        g.alpha = a;
                        var up = GroupOf(GameAPP.canvasUp);
                        if (up != null) up.alpha = a;
                        _uiHidden = a == 0f;
                    }
                }
            }
            catch (Exception ex) { if (_hotkeyErrors++ < 5) MpLog.I.Warn(LogCat.INPUT, "friend hotkeys: " + ex.Message); }
        }

        static int _hotkeyErrors;

        static void RestoreUi()
        {
            if (!_uiHidden) return;
            _uiHidden = false;
            try
            {
                var g = GroupOf(GameAPP.canvas); if (g != null) g.alpha = 1f;
                var up = GroupOf(GameAPP.canvasUp); if (up != null) up.alpha = 1f;
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.INPUT, "friend hotkeys: restore the HUD: " + ex.Message); }
        }

        /// <summary>The next waiting tap, once the host has answered the last one.</summary>
        static void SendSteer()
        {
            if (_pending.Open().Any(q => q.Kind == ActionKind.Steer)) return;
            if (_steers.Next(Net.NowMs()) is var (r, c)) Send(_pending.Steer(_seq, r, c, Net.NowMs()), $"steer {r},{c}");
        }

        /// <summary>Test copies: a steering step without the key (keys cannot be injected).</summary>
        public static bool BotSteer(int rows, int columns)
        {
            if (!Active) return false;
            _steers.Press(rows, columns, Net.NowMs());   // goes out with the next frame, as a key would
            return true;
        }

        static void Begin(uint seq)
        {
            _seq = seq; _pickScope = false; _picked = null; _pending.Clear(); _steers.Clear(); _packets = null; _warned.Clear(); FriendBelt.Reset(); FriendDrops.Reset();
            MpLog.I.Info(LogCat.LEVEL, $"friend play: level {seq} on; my clicks go to the host as requests");
        }

        static void End(string why)
        {
            MpLog.I.Info(LogCat.LEVEL, $"friend play: level {_seq} off ({why}); {_pending.Count} request(s) still open dropped; sent {RequestsSent}, replies "
                + string.Join(",", Replies.Select(kv => kv.Key + "=" + kv.Value)) + $", refused here {RefusedLocal}");
            // A card still on the mouse for a request that will now never be answered goes back (final review).
            try
            {
                var m = Mouse.Instance;
                var c = m?.theCardOnMouse;
                if (m != null && c != null) { c.PutDown(); m.ClearItemOnMouse(true); MpLog.I.Info(LogCat.INPUT, $"friend play: card {c.theSeedType} put back at the end"); }
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.INPUT, "friend play: put back at the end: " + ex.Message); }
            _seq = 0; _pickScope = false; _picked = null; _pending.Clear(); _steers.Clear(); _packets = null; FriendBelt.Reset(); FriendDrops.Reset();
            HammerSwings.Reset();
            RestoreUi();
        }

        static void OnReply(ActionReply r)
        {
            var q = _pending.OnReply(r);
            if (q == null) { MpLog.I.Info(LogCat.INPUT, $"friend play: reply {r.ReqId} ({r.Reason}) for no open request (old level or repeated)"); return; }
            Replies[r.Reason] = Replies.TryGetValue(r.Reason, out int n) ? n + 1 : 1;
            MpLog.I.Write(LogCat.INPUT, r.Reason == Reason.Ok ? LogLevel.Info : LogLevel.Warn, $"friend play: reply {r.ReqId} {q.Kind} type={q.PlantType}{(q.Extra ? "x" : "")} cell={q.Row},{q.Col} id={q.EntityId}: {r.Reason}");
            if (q.Kind == ActionKind.Take) { if (r.Reason == Reason.Ok) FriendDrops.Given(q.EntityId); else FriendDrops.Refused(q.EntityId); }
            // Which kind of card it was comes from the request's number, not from whether some card lies on the lawn.
            bool lawnCard = q.Kind == ActionKind.Plant && BeltDeal.IsDropped(q.EntityId), beltCard = q.Kind == ActionKind.Plant && BeltDeal.IsBelt(q.EntityId);
            if (lawnCard)   // a card from a vase
            {
                if (r.Reason == Reason.Ok) FriendDrops.Used(q.EntityId);
                else FriendDrops.SetDownHeld();
            }
            else if (q.Kind == ActionKind.Plant) PutDown(q.PlantType, q.Extra, q.EntityId);
            if (beltCard || q.Kind == ActionKind.Special) { if (r.Reason == Reason.Ok) FriendBelt.Used(q.EntityId); else FriendBelt.Restore(q.EntityId); }
            // The glove's, hammer's and wheelbarrow's recharge come as this player's own ToolState (OnTool).
            if (q.Kind == ActionKind.WheelLoad && r.Reason != Reason.Ok) EmptyBarrow("the host did not lift it: " + r.Reason);   // the game's lift ran here first
            if (q.Kind == ActionKind.WheelUnload && r.Reason == Reason.Ok) EmptyBarrow("set down");
            if (q.Kind == ActionKind.Steer) { _steers.Done(r.Reason == Reason.Ok, Net.NowMs()); return; }   // retried quietly
            if (r.Reason != Reason.Ok)
                Say(r.Reason == Reason.Cooling && q.Kind == ActionKind.Move ? UserText.GloveRecharging
                    : r.Reason == Reason.Cooling && q.Kind == ActionKind.Hammer ? UserText.HammerRecharging : r.Reason == Reason.Cooling && q.Kind == ActionKind.WheelLoad ? UserText.WheelRecharging : UserText.PlayRefused(r.Reason), 2.5f);
            else if (LastText == UserText.PlayWaiting) Say("", 0f);
        }

        /// <summary>The card of this request back in the bank, if the mouse still holds it (a right-click may have dropped it, or
        /// another card is in hand now: only the card of this request, by its number, is put down).</summary>
        static void PutDown(int type, bool extra, uint card)
        {
            try
            {
                var m = Mouse.Instance;
                var c = m?.theCardOnMouse;
                if (m == null || c == null || HostPlay.KeyOf(c) != type || c.isExtra != extra) return;
                uint onMouse = FriendDrops.IdOf(c.Pointer) is uint d && d != 0 ? d : FriendBelt.IdOf(c.Pointer);
                if (!BeltDeal.SameCard(card, onMouse)) return;   // the player has picked up another card since: that one stays in hand
                c.PutDown();
                m.ClearItemOnMouse(true);
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.INPUT, "friend play: put down: " + ex.Message); }
        }

        static float _textUntil;

        static void Say(string text, float seconds)
        {
            LastText = text;
            _textUntil = Time.unscaledTime + seconds;
            LevelUi.ShowPlayText(text, seconds);
        }

        /// <summary>True when the request left for the host.</summary>
        static bool TowerSelect1Pre(TowerUpgradeMenu __instance) => TowerSelect(__instance, 1);
        static bool TowerSelect2Pre(TowerUpgradeMenu __instance) => TowerSelect(__instance, 2);
        static bool TowerSelect3Pre(TowerUpgradeMenu __instance) => TowerSelect(__instance, 3);

        /// <summary>Tower defense: a friend's upgrade button asks the host; nothing is spent or upgraded here. The level and
        /// facing arrive back with the host's tower state.</summary>
        static bool TowerSelect(TowerUpgradeMenu menu, int choice)
        {
            if (!Active) return true;
            try
            {
                var plant = menu.plant;
                if (plant != null && FusionMP.Mirror.FriendMirror.TryId(plant.Pointer, out var id))
                    Send(_pending.TowerUpgrade(_seq, id, choice, Net.NowMs()), $"tower upgrade {choice} on {id}");
                menu.Quit();
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "friend play: tower upgrade: " + ex); }
            return false;
        }

        /// <summary>The menu's Shoot button works the tower itself: the host's towers do the shooting.</summary>
        static bool TowerShootPre() => !Active;

        static bool Send(ActionRequest? q, string what)
        {
            // Tower defense: the friend's own choice of direction goes with what it plants or moves.
            if (q != null && q.Kind is ActionKind.Plant or ActionKind.Card or ActionKind.Move && Board.Instance != null && Board.Instance.boardTag.isTowerDefence && Mouse.Instance != null)
                q = q with { Facing = (byte)((int)Mouse.Instance.plantTowards + 1) };
            var j = Net.Join;
            if (q == null) { MpLog.I.Info(LogCat.INPUT, $"friend play: {what}: a request for it is still open; click ignored"); return false; }
            if (j == null || !j.Request(q))
            {
                _pending.OnReply(new ActionReply(q.LevelSeq, q.ReqId, Reason.Stale, q.EntityId));
                MpLog.I.Warn(LogCat.INPUT, $"friend play: {what}: not sent (no started level)");
                return false;
            }
            RequestsSent++;
            return true;
        }

        // ---------------------------------------------------------------- hooks (prefixes; false = the friend's game does nothing)

        /// <summary>In a session, on a live board, but friend play not (yet) on, e.g. between Let's Rock and the mirror
        /// starting: the friend's own game must not act either (final review: the hook fell through to the game).</summary>
        static bool RefuseOutside(string what)
        {
            if (Net.Join == null || !GameCalls.BoardAlive()) return false;
            RefusedLocal++;
            if (_warned.Add("outside" + what)) MpLog.I.Info(LogCat.INPUT, $"friend play: {what} before friend play is on; refused here");
            return true;
        }

        /// <summary>A click on a vase: the host breaks it.</summary>
        static bool PotPre(ScaryPot __instance)
        {
            if (!Active) return !RefuseOutside("vase");
            if (LogicBlocks.MirrorCall) return true;
            try { Send(_pending.Break(_seq, __instance.theItemRow, __instance.theItemColumn, Net.NowMs()), $"break vase at {__instance.theItemRow},{__instance.theItemColumn}"); }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "friend play: vase: " + ex); }
            return false;
        }

        /// <summary>An empty-handed click on a vase. The game's own break waits on the running lawn, which a friend's copy
        /// does not have, so the click is caught here. A lying card under the pointer is left to the game.</summary>
        static bool EmptyHandPre()
        {
            if (!Active) return true;
            try
            {
                var cam = Camera.main;
                if (cam == null) return true;
                Vector3 w = cam.ScreenToWorldPoint(Input.mousePosition);
                // Zombies vs Zombies: a click on one of your side's zombies takes its form.
                // Zombies vs Zombies: a click on one of your side's zombies takes its form. A mirrored zombie answers no
                // physics query here, so the zombie is found by where it stands (feet at its position, body above).
                if (ZombieBattle)
                {
                    Zombie? best = null; float near = float.MaxValue;
                    foreach (var z in UnityEngine.Object.FindObjectsOfType<Zombie>())
                    {
                        if (z == null || !z.isMindControlled) continue;
                        Vector3 at = z.transform.position;
                        float dx = Math.Abs(w.x - at.x), dy = w.y - at.y;
                        if (dx > 0.8f || dy < -0.4f || dy > 1.7f) continue;
                        float d = dx + Math.Abs(dy - 0.6f);
                        if (d < near) { near = d; best = z; }
                    }
                    if (best != null && FriendMirror.TryId(best.Pointer, out uint id))
                    {
                        Send(_pending.Select(_seq, id, Net.NowMs()), $"take zombie {id}");
                        return false;
                    }
                }
                ScaryPot? pot = null;
                foreach (var hit in Physics2D.OverlapPointAll(new Vector2(w.x, w.y)))
                {
                    if (hit == null) continue;
                    if (hit.GetComponent<DroppedCard>() != null) return true;
                    pot ??= hit.GetComponent<ScaryPot>();
                }
                if (pot == null) return true;
                Send(_pending.Break(_seq, pot.theItemRow, pot.theItemColumn, Net.NowMs()), $"break vase at {pot.theItemRow},{pot.theItemColumn}");
                return false;
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "friend play: vase click: " + ex); return true; }
        }

        /// <summary>A click on a special card of the conveyor belt (Element levels): the host clicks its own card (its effect happens
        /// once, there, and reaches everyone). The card leaves this screen at once and comes back if the host refuses. Never run
        /// here: a copy's own click would change only this belt.</summary>
        internal static void UseSpecial(SpecialCard card)
        {
            uint id = FriendBelt.IdOf(card.Pointer);
            if (id == 0) { RefusedLocal++; Say(UserText.PlayNotYet, 2f); MpLog.I.Info(LogCat.INPUT, $"friend play: a special card not on the host's belt was clicked; refused here"); return; }
            int kind = (int)card.theCardType;
            if (Send(_pending.Special(_seq, id, kind, Net.NowMs()), $"special card {id} ({card.theCardType})")) FriendBelt.Planting(id, card);   // gone from this screen now; back if the host says no
        }

        static bool PlantPre(Mouse __instance)
        {
            if (!Active) return !RefuseOutside("plant");
            try
            {
                var c = __instance.theCardOnMouse;
                if (c == null) { RefusedLocal++; Say(UserText.PlayNotYet, 2f); MpLog.I.Info(LogCat.INPUT, $"friend play: planting without a card (type {(int)__instance.thePlantTypeOnMouse}) refused here"); return false; }
                int row = __instance.theMouseRow, col = __instance.theMouseColumn;
                if (HostPlay.SharedBank)
                {
                    var cards = Level.GameCalls.BankCards();
                    for (int i = 0, n = 0; cards != null && i < cards.Count; i++)
                    {
                        if (cards[i] == null) continue;
                        if (cards[i].Pointer == c.Pointer) { Send(_pending.Card(_seq, n, (int)c.thePlantType, row, col, Net.NowMs()), $"card {n} at {row},{col}"); break; }
                        n++;
                    }
                    c.PutDown(); __instance.ClearItemOnMouse(true);
                    return false;
                }
                bool dropped = FriendDrops.IdOf(c.Pointer) is uint drop && drop != 0;
                uint belt = dropped ? 0 : FriendBelt.IdOf(c.Pointer);
                bool sent = Send(_pending.Plant(_seq, HostPlay.KeyOf(c), c.isExtra, row, col, Net.NowMs(), dropped ? FriendDrops.IdOf(c.Pointer) : belt), $"plant {HostPlay.KeyOf(c)}{(c.isExtra ? "x" : "")} at {row},{col}");
                if (sent && belt != 0) FriendBelt.Planting(belt, c);   // gone from this screen now; back if the host says no
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "friend play: plant click: " + ex); }
            return false;
        }

        static bool ShovelPre(Shovel __instance, Mouse mouse)
        {
            if (!Active) return !RefuseOutside("shovel");
            try
            {
                int row = mouse.theMouseRow, col = mouse.theMouseColumn;
                uint id = 0;
                // The top plant, as the game's shovel takes it (probe 3d: Pumpkin over Peashooter, the Pumpkin went first; the
                // game's list for the cell has the top layer last).
                var cell = HostPlay.CellPlants(row, col);
                for (int i = cell.Count - 1; i >= 0 && id == 0; i--)
                    if (FriendMirror.TryId(cell[i].Pointer, out uint pid)) id = pid;
                if (id == 0) MpLog.I.Info(LogCat.INPUT, $"friend play: shovel at {row},{col}: no plant there");
                else Send(_pending.Shovel(_seq, id, Net.NowMs()), $"shovel plant {id} at {row},{col}");
                // As the game's Shovel.Use starts (Shovel.txt s.053-059): the tool back to its slot, the mouse cleared without
                // destroying the item (play run 3d-1: ClearItemOnMouse(true) destroyed the friend's shovel after one use).
                __instance.PutDown();
                mouse.ClearItemOnMouse(false);
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "friend play: shovel click: " + ex); }
            return false;
        }

        /// <summary>The Gods levels: the friend's click on an upgrade card goes to the host; nothing is upgraded here.</summary>
        static bool UpgradePre(CardUI card, ref bool __result)
        {
            if (!HostPlay.IsGods) return true;   // anywhere else a card click is a normal pick-up
            __result = true;
            if (!Active) return !RefuseOutside("upgrade");
            try
            {
                var cards = Level.GameCalls.BankCards();
                for (int i = 0, n = 0; cards != null && card != null && i < cards.Count; i++)
                {
                    if (cards[i] == null) continue;
                    if (cards[i].Pointer == card.Pointer) { Send(_pending.Upgrade(_seq, n, Net.NowMs()), $"upgrade card {n}"); break; }
                    n++;
                }
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "friend play: upgrade click: " + ex); }
            return false;
        }

        static void ShowUpgrades(UpgradeState s)
        {
            var cards = Level.GameCalls.BankCards();
            if (cards == null) return;
            for (int i = 0, n = 0; i < cards.Count && n < s.Cards.Length; i++)
            {
                var c = cards[i];
                if (c == null) continue;
                var want = s.Cards[n++];
                if ((int)c.thePlantType == want.Plant && c.theSeedCost == want.Cost) continue;
                c.thePlantType = (PlantType)want.Plant;
                c.theSeedCost = want.Cost;
                c.ChangeCardSprite();
                MpLog.I.Info(LogCat.INPUT, $"friend play: upgrade card {n - 1} now shows {want.Plant} for {want.Cost}");
            }
        }

        /// <summary>The friend's glove click: the host moves the plant; the friend's game does nothing but empty its hand.</summary>
        static bool GlovePre(Mouse __instance)
        {
            if (!Active) return !RefuseOutside("glove");
            try
            {
                var p = __instance.thePlantOnGlove;
                int row = __instance.theMouseRow, col = __instance.theMouseColumn;
                if (p == null || !FriendMirror.TryId(p.Pointer, out uint id)) { RefusedLocal++; Say(UserText.PlayNotYet, 2f); MpLog.I.Info(LogCat.INPUT, "friend play: glove without a known plant refused here"); }
                else if (p.thePlantRow != row || p.thePlantColumn != col) Send(_pending.Move(_seq, id, row, col, Net.NowMs()), $"glove plant {id} to {row},{col}");
                __instance.ClearItemOnMouse(true);   // as the game ends a glove placement
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "friend play: glove click: " + ex); }
            return false;
        }

        // ---------------------------------------------------------------- the tools (owner 2026-12-09)

        /// <summary>Inside the game's own pick of the glove or the wheelbarrow on this copy: GetPlantsOnMouse may take the
        /// cell's plants (<see cref="PlantsOnMousePost"/>).</summary>
        static bool _pickScope;
        /// <summary>The list the game picked from during that pick (Wheel.Use filters it in place: its first is the lifted plant).</summary>
        static Il2CppSystem.Collections.Generic.List<Plant>? _picked;

        /// <summary>Mouse.TryToPickPlant, the glove's first use: on a friend the game's own pick runs here, on the mirrored
        /// lawn (the plant goes on the glove with its picture following the mouse, the game's refusals show); the placing is
        /// then caught in <see cref="GlovePre"/> and sent to the host.</summary>
        static void PickPre() { if (Active) { _pickScope = true; _picked = null; } }
        static void PickPost() { _pickScope = false; _picked = null; }

        /// <summary>GetPlantsOnMouse inside a friend's pick: a mirrored plant may answer no ray on this copy (as mirrored
        /// zombies do not, <see cref="EmptyHandPre"/>; tools run 2026-12-09: the friend's glove picked nothing), so with no
        /// plant under the pointer the plants of the pointer's cell are taken, top first as the game's list has them; the
        /// game's own filters then choose among them.</summary>
        static void PlantsOnMousePost(Mouse __instance, ref Il2CppSystem.Collections.Generic.List<Plant> __result)
        {
            if (!_pickScope || !Active) return;
            try
            {
                if (__result == null || __result.Count == 0)
                {
                    int row = __instance.theMouseRow, col = __instance.theMouseColumn;
                    var cell = HostPlay.CellPlants(row, col);
                    var l = new Il2CppSystem.Collections.Generic.List<Plant>();
                    for (int i = cell.Count - 1; i >= 0; i--) if (FriendMirror.TryId(cell[i].Pointer, out _)) l.Add(cell[i]);
                    if (l.Count > 0)
                    {
                        __result = l;
                        MpLog.I.Info(LogCat.INPUT, $"friend play: no ray hit a plant at {row},{col}; the cell's {l.Count} plant(s) offered to the game's pick");
                    }
                }
                _picked = __result;
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "friend play: plants under the pointer: " + ex); }
        }

        /// <summary>4.2's wheelbarrow, two uses as in the game (owner 2026-12-09). Empty: the game's own lift runs on this
        /// copy (its pick and filter and the picture on this barrow; the mirrored plant's death is blocked here) and the host
        /// is asked to lift that plant into this player's own barrow (<see cref="WheelPost"/>). Loaded: the host is asked to
        /// set it down on the cell; this copy places nothing (the barrow keeps its picture until the host answers). No time
        /// limit; a right-click put-down keeps the load, as in the game.</summary>
        static bool WheelPre(Wheel __instance, Mouse mouse)
        {
            if (!Active) return !RefuseOutside("wheelbarrow");
            try
            {
                int row = mouse.theMouseRow, col = mouse.theMouseColumn;
                if (_pending.WheelOpen) { MpLog.I.Info(LogCat.INPUT, "friend play: wheelbarrow: the last use is not answered yet; click ignored"); Say(UserText.PlayWaiting, 1f); }
                else if (__instance.thePlantType != PlantType.Nothing) Send(_pending.WheelUnload(_seq, row, col, Net.NowMs()), $"wheelbarrow: set {__instance.thePlantType} down on {row},{col}");
                else { _pickScope = true; _picked = null; return true; }   // the game's own lift, here
                // As the game's Use starts (Wheel.txt 066-072): the tool back to its slot, the mouse cleared.
                __instance.PutDown();
                mouse.ClearItemOnMouse(false);
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "friend play: wheelbarrow: " + ex); }
            return false;
        }

        /// <summary>After the game's own lift on this copy: the host is asked to lift the same plant (by its mirror id).</summary>
        static void WheelPost(Wheel __instance, Mouse mouse)
        {
            if (!_pickScope) return;
            var picked = _picked;
            _pickScope = false; _picked = null;
            if (!Active) return;
            try
            {
                if (__instance.thePlantType == PlantType.Nothing)
                {
                    MpLog.I.Info(LogCat.INPUT, $"friend play: wheelbarrow at {mouse.theMouseRow},{mouse.theMouseColumn}: the game lifted no plant");
                    return;
                }
                // Wheel.Use filtered the list in place and lifted its first plant (ISIL Wheel.txt Use 117-123).
                var p = picked != null && picked.Count > 0 ? picked[0] : null;
                uint id = 0;
                if (p == null || !FriendMirror.TryId(p.Pointer, out id)) { RefusedLocal++; EmptyBarrow("the lifted plant is not one of the host's"); return; }
                int row = p.thePlantRow, col = p.thePlantColumn;
                Send(_pending.WheelLoad(_seq, id, row, col, Net.NowMs()), $"wheelbarrow: lift plant {id} ({__instance.thePlantType}) at {row},{col}");
                if (!_pending.WheelOpen) EmptyBarrow("the lift was not sent");
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "friend play: wheelbarrow lift: " + ex); }
        }

        /// <summary>This copy's barrow empty again (the host set the load down, or did not lift it): the game's picture goes.</summary>
        static void EmptyBarrow(string why)
        {
            try
            {
                var w = HostTools.Own<Wheel>();
                if (w == null || w.thePlantType == PlantType.Nothing) return;
                if (w.plant != null) UnityEngine.Object.Destroy(w.plant);
                w.plant = null; w.savedData = null; w.thePlantType = PlantType.Nothing;
                MpLog.I.Info(LogCat.INPUT, "friend play: wheelbarrow empty (" + why + ")");
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "friend play: empty the wheelbarrow: " + ex); }
        }

        /// <summary>The host's barrow for this player carries another plant than this copy lifted (the host's put-back of a
        /// wrong lift failed): the barrow takes the host's type, so the next use sets that plant down. The picture this copy
        /// made is of the wrong plant and goes (the game's picture needs the live plant: CreatePlantPreview in Wheel.Use).</summary>
        static void CarryAsHost(Wheel w, int carried)
        {
            MpLog.I.Warn(LogCat.INPUT, $"friend play: wheelbarrow shows {w.thePlantType}, the host says it carries {(PlantType)carried}");
            if (w.plant != null) UnityEngine.Object.Destroy(w.plant);
            w.plant = null; w.savedData = null; w.thePlantType = (PlantType)carried;
        }

        /// <summary>The friend's hammer swing: the host swings at the pointed spot with a copy of its hammer (HammerSwings). On
        /// ordinary lawns this copy's own hammer swings there too, with the game's own Use (its blow, AnimCrush, is blocked
        /// on a friend); on the hammer levels Use strikes at once, so there this copy only puts its hammer back.</summary>
        /// <summary>A friend's slow mode: off (its time is the host's, FriendMirror sets it).</summary>
        static bool SlowPre()
        {
            if (Net.Join == null) return true;
            SlowBlocked++;
            return false;
        }
        /// <summary>Slow-mode presses or frames refused on this friend (bot).</summary>
        public static int SlowBlocked { get; private set; }

        static bool HammerPre(Hammer __instance, Mouse mouse)
        {
            if (!Active) return !RefuseOutside("hammer");
            try
            {
                var cam = Camera.main;
                int before = RequestsSent;
                if (cam != null)
                {
                    var w = cam.ScreenToWorldPoint(Input.mousePosition);
                    Send(_pending.Hammer(_seq, w.x, w.y, Net.NowMs()), $"hammer at ({w.x:0.00},{w.y:0.00})");
                }
                bool hammerLevel = Board.Instance != null && Board.Instance.boardTag.isHammerZombie;
                if (RequestsSent > before && !hammerLevel) { HammerSwings.OwnSwing(); return true; }
                __instance.PutDown();
                mouse.ClearItemOnMouse(false);
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "friend play: hammer: " + ex); }
            return false;
        }

        /// <summary>This player's own recharge of a tool, from the host (owner 2026-12-09): its slot shows it (the game's own
        /// CDUpdate moves it on here) and the game's own OnClick refuses a pick-up while it runs.</summary>
        static void OnTool(ToolState t)
        {
            try
            {
                InGameTool? tool = t.Tool switch
                {
                    ToolKind.Glove => HostTools.Own<Glove>(), ToolKind.Hammer => HammerSwings.Own(),
                    ToolKind.Wheel => HostTools.Own<Wheel>(), _ => HostTools.Own<Shovel>(),
                };
                if (tool == null) { if (_warned.Add("tool" + t.Tool)) MpLog.I.Warn(LogCat.INPUT, $"friend play: no {t.Tool} here for its recharge"); return; }
                tool.fullCD = t.FullCd;
                tool.CD = Math.Min(t.Cd, t.FullCd);
                tool.avaliable = t.Cd >= t.FullCd;
                MpLog.I.Info(LogCat.INPUT, $"friend play: my {t.Tool}: {t.Cd:0.##} of {t.FullCd:0.##}" + (t.Tool == ToolKind.Wheel ? $", carries {t.Carried}" : ""));
                if (t.Tool == ToolKind.Wheel && t.Carried < 0 && !_pending.WheelOpen) EmptyBarrow("the host says my barrow is empty");
                else if (t.Tool == ToolKind.Wheel && t.Carried >= 0 && tool is Wheel w && (int)w.thePlantType != t.Carried) CarryAsHost(w, t.Carried);
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "friend play: tool recharge: " + ex); }
        }

        /// <summary>I, Zombie: the friend's zombie card on a row; the host sends the zombie. Outside I, Zombie it stays
        /// "not yet".</summary>
        static bool ZombiePre(Mouse __instance)
        {
            if (!Active) return !RefuseOutside("zombie card");
            try
            {
                var c = __instance.theCardOnMouse;
                var ps = _packets;
                if (c == null || ps == null || !ps.Packets.Any(x => x.Type == PacketBank.ZombieKey((int)c.theZombieType)))
                { RefusedLocal++; Say(UserText.PlayNotYet, 2f); }
                else Send(_pending.Zombie(_seq, (int)c.theZombieType, __instance.theMouseRow, Net.NowMs(), __instance.theMouseColumn), $"zombie {c.theZombieType} into row {__instance.theMouseRow} col {__instance.theMouseColumn}");
                if (c != null) c.PutDown();
                __instance.ClearItemOnMouse(true);
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "friend play: zombie card: " + ex); }
            return false;
        }

        /// <summary>Test copies: a zombie request without the card click (the click harness is unreliable on zombie cards).</summary>
        public static bool BotZombie(int type, int row, int col = 0)
        {
            if (!Active) return false;
            int before = RequestsSent;
            Send(_pending.Zombie(_seq, type, row, Net.NowMs(), col), $"zombie {type} into row {row} col {col} (bot)");
            return RequestsSent > before;
        }

        /// <summary>I, Zombie: a lawn click with a zombie card in hand. The game's own dispatch does not reach
        /// TryToSetZombieByCard on a friend (owner's real clicks 2026-12-03: card followed the pointer, nothing happened),
        /// so the click is caught here, one step earlier.</summary>
        static bool LawnClickPre(Mouse __instance)
        {
            if (!Active) return true;
            var ps = _packets;
            if (ps == null || !ps.Packets.Any(x => x.Type < 0)) return true;   // not I, Zombie
            try
            {
                CardUI? c = __instance.theCardOnMouse;
                if (c == null) c = __instance.theIZECardOnMouse;
                var item = __instance.theItemOnMouse;
                MpLog.I.Info(LogCat.INPUT, $"friend play: I, Zombie click: card {(c == null ? "none" : ((int)c.theZombieType).ToString())} zombieOnMouse {(int)__instance.theZombieTypeOnMouse} item {(item == null ? "none" : item.name)} row {__instance.theMouseRow} col {__instance.theMouseColumn}");
                if (c == null || __instance.theMouseRow < 0) return true;
                if (!ps.Packets.Any(x => x.Type == PacketBank.ZombieKey((int)c.theZombieType))) return true;
                Send(_pending.Zombie(_seq, (int)c.theZombieType, __instance.theMouseRow, Net.NowMs(), __instance.theMouseColumn), $"zombie {c.theZombieType} into row {__instance.theMouseRow} col {__instance.theMouseColumn}");
                c.PutDown();
                __instance.ClearItemOnMouse(true);
                return false;
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "friend play: I, Zombie click: " + ex); return true; }
        }

        /// <summary>Test copies: the glove request without the pick-up clicks (the click harness cannot drive the pick).</summary>
        public static bool BotMove(uint id, int row, int col)
        {
            if (!Active) return false;
            int before = RequestsSent;
            Send(_pending.Move(_seq, id, row, col, Net.NowMs()), $"glove plant {id} to {row},{col} (bot)");
            return RequestsSent > before;
        }

        static void Refuse(MethodBase m)
        {
            RefusedLocal++;
            string n = m.DeclaringType?.Name + "." + m.Name;
            if (_warned.Add(n)) MpLog.I.Info(LogCat.INPUT, $"friend play: {n} refused here (not in multiplayer yet)");
            Say(UserText.PlayNotYet, 2f);
        }

        static bool NotYetPre(MethodBase __originalMethod) { if (!Active) return true; Refuse(__originalMethod); return false; }
        static bool NotYetBoolPre(MethodBase __originalMethod, ref bool __result) { if (!Active) return true; Refuse(__originalMethod); __result = false; return false; }

        /// <summary>Sun moves only on the host; the friend's counter is the host's (3a). A friend's own coin arriving or a
        /// plant spending would otherwise change it (and GetSun's save flag counts it in the friend's records).</summary>
        static bool SunPre(MethodBase __originalMethod)
        {
            if (!Active || LogicBlocks.MirrorCall) return true;
            string n = "Board." + __originalMethod.Name;
            if (_warned.Add(n)) MpLog.I.Info(LogCat.INPUT, $"friend play: {n} skipped here (the sun is the host's)");
            return false;
        }

        /// <summary>The friend's cooldowns are the host's: before the game's own update, the card takes the host's numbers
        /// (moved on by the time since they came); the game then decides availability with the friend's (= host's) sun.</summary>
        static void CdPre(CardUI __instance)
        {
            var ps = _packets;
            if (!Active || ps == null || __instance == null || HostPlay.IsGods || HostPlay.SharedBank || FriendBelt.IdOf(__instance.Pointer) != 0 || FriendDrops.IdOf(__instance.Pointer) != 0) return;
            try
            {
                Packet? p = null;
                int zkey = PacketBank.ZombieKey((int)__instance.theZombieType);
                bool zombies = ps.Packets.Any(x => x.Type < 0);
                foreach (var x in ps.Packets) if (x.Type == (zombies ? zkey : HostPlay.KeyOf(__instance)) && x.Extra == __instance.isExtra) { p = x; break; }
                if (p == null)
                {
                    string k = "nopacket" + HostPlay.KeyOf(__instance) + (__instance.isExtra ? "x" : "");
                    if (_warned.Add(k)) MpLog.I.Warn(LogCat.INPUT, $"friend play: card {HostPlay.KeyOf(__instance)}{(__instance.isExtra ? "x" : "")} has no packet on the host");
                    return;
                }
                __instance.fullCD = p.FullCd;
                __instance.CD = Math.Min(p.FullCd, p.Cd + Math.Max(0f, Time.time - _packetsAt));
                __instance.usedTimes = p.Uses;
                // The price is the host's too (Challenge mode raises it on the host's game only; the friend's game shows the
                // plain price). The host's packet carries the price it charges; the card shows that, and the friend's sun check
                // uses it, as the host's does (owner 2026-12-11).
                if (p.Type >= 0 && p.Cost >= 0 && __instance.theSeedCost != p.Cost)
                {
                    __instance.theSeedCost = p.Cost;
                    foreach (var t in __instance.GetComponentsInChildren<Il2CppTMPro.TMP_Text>(true))
                        if (t != null && int.TryParse(t.text, out _)) t.text = p.Cost.ToString();
                }
            }
            catch (Exception ex) { if (_warned.Add("cd")) MpLog.I.Warn(LogCat.INPUT, "friend play: cooldown: " + ex.Message); }
        }
    }
}
