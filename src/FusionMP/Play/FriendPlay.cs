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
        static float _packetsAt;
        static readonly HashSet<string> _warned = new HashSet<string>();

        /// <summary>The friend plays (mouse on, requests out): a started, mirrored level and every hook in place.</summary>
        public static bool Active => _hooksOk && _seq != 0;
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
            void Hook(Type t, string m, string pre, bool required)
            {
                string name = t.Name + "." + m + " (friend play)";
                MethodBase? target = null;
                try { target = AccessTools.Method(t, m); } catch (Exception ex) { MpLog.I.Warn(LogCat.PATCH, "lookup " + name + ": " + ex.Message); }
                var hm = new HarmonyMethod(typeof(FriendPlay).GetMethod(pre, BindingFlags.Static | BindingFlags.NonPublic));
                if (Patches.TryPatch(h, target, name, hm, exclusive: true)) return;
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
            Hook(typeof(Wheel), "Use", nameof(WheelPre), true); yield return true;
            Hook(typeof(Mouse), "LeftClickWithSomeThing", nameof(LawnClickPre), false); yield return true;
            Hook(typeof(Mouse), "BilliardBall2", nameof(NotYetBoolPre), false); yield return true;
            Hook(typeof(Mouse), "DisassemblePlant", nameof(NotYetBoolPre), false); yield return true;
            Hook(typeof(ScaryPot), "Hitted", nameof(PotPre), false); yield return true;
            Hook(typeof(Mouse), "LeftClickWithNothing", nameof(EmptyHandPre), false); yield return true;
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
                if (j != null) { j.Replies.Clear(); j.Packets.Clear(); j.Belt.Clear(); j.Drops.Clear(); j.Upgrades.Clear(); }
                return;
            }
            if (_seq != j!.Level.Seq) Begin(j.Level.Seq);

            while (j.Packets.Count > 0) { _packets = j.Packets.Dequeue(); _packetsAt = Time.time; }
            while (j.Belt.Count > 0) FriendBelt.Take(j.Belt.Dequeue());
            while (j.Upgrades.Count > 0) ShowUpgrades(j.Upgrades.Dequeue());
            while (j.Replies.Count > 0) OnReply(j.Replies.Dequeue());
            FriendBelt.Frame();
            while (j.Drops.Count > 0) FriendDrops.Take(j.Drops.Dequeue());
            Steer();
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
            _seq = seq; _wheelFrom = 0; _pending.Clear(); _steers.Clear(); _packets = null; _warned.Clear(); FriendBelt.Reset(); FriendDrops.Reset();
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
            _seq = 0; _wheelFrom = 0; _pending.Clear(); _steers.Clear(); _packets = null; FriendBelt.Reset(); FriendDrops.Reset();
        }

        static void OnReply(ActionReply r)
        {
            var q = _pending.OnReply(r);
            if (q == null) { MpLog.I.Info(LogCat.INPUT, $"friend play: reply {r.ReqId} ({r.Reason}) for no open request (old level or repeated)"); return; }
            Replies[r.Reason] = Replies.TryGetValue(r.Reason, out int n) ? n + 1 : 1;
            MpLog.I.Write(LogCat.INPUT, r.Reason == Reason.Ok ? LogLevel.Info : LogLevel.Warn, $"friend play: reply {r.ReqId} {q.Kind} type={q.PlantType}{(q.Extra ? "x" : "")} cell={q.Row},{q.Col} id={q.EntityId}: {r.Reason}");
            if (q.Kind == ActionKind.Take) { if (r.Reason == Reason.Ok) FriendDrops.Given(q.EntityId); else FriendDrops.Refused(q.EntityId); }
            if (q.Kind == ActionKind.Plant && q.EntityId != 0 && FriendDrops.Count > 0)   // a card from a vase
            {
                if (r.Reason == Reason.Ok) FriendDrops.Used(q.EntityId);
                else FriendDrops.SetDownHeld();
            }
            else if (q.Kind == ActionKind.Plant) PutDown(q.PlantType, q.Extra);
            if (q.Kind == ActionKind.Plant && q.EntityId != 0 && r.Reason == Reason.Ok && FriendDrops.Count == 0) FriendBelt.Used(q.EntityId);
            if (q.Kind == ActionKind.Move && r.Reason == Reason.Ok) StartGloveCooldown();
            if (q.Kind == ActionKind.Steer) { _steers.Done(r.Reason == Reason.Ok, Net.NowMs()); return; }   // retried quietly
            if (r.Reason != Reason.Ok)
                Say(r.Reason == Reason.Cooling && q.Kind == ActionKind.Move ? UserText.GloveRecharging
                    : r.Reason == Reason.Cooling && q.Kind == ActionKind.Hammer ? UserText.HammerRecharging : r.Reason == Reason.Cooling && q.Kind == ActionKind.Wheel ? UserText.WheelRecharging : UserText.PlayRefused(r.Reason), 2.5f);
            else if (LastText == UserText.PlayWaiting) Say("", 0f);
        }

        /// <summary>The card of this request back in the bank, if the mouse still holds it (a right-click may have dropped it).</summary>
        static void PutDown(int type, bool extra)
        {
            try
            {
                var m = Mouse.Instance;
                var c = m?.theCardOnMouse;
                if (m == null || c == null || HostPlay.KeyOf(c) != type || c.isExtra != extra) return;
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

        static void Send(ActionRequest? q, string what)
        {
            var j = Net.Join;
            if (q == null) { MpLog.I.Info(LogCat.INPUT, $"friend play: {what}: a request for it is still open; click ignored"); return; }
            if (j == null || !j.Request(q))
            {
                _pending.OnReply(new ActionReply(q.LevelSeq, q.ReqId, Reason.Stale, q.EntityId));
                MpLog.I.Warn(LogCat.INPUT, $"friend play: {what}: not sent (no started level)");
                return;
            }
            RequestsSent++;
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
                Send(_pending.Plant(_seq, HostPlay.KeyOf(c), c.isExtra, row, col, Net.NowMs(), FriendDrops.IdOf(c.Pointer) is uint drop && drop != 0 ? drop : FriendBelt.IdOf(c.Pointer)), $"plant {HostPlay.KeyOf(c)}{(c.isExtra ? "x" : "")} at {row},{col}");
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

        static float _wheelUntil;   // a choice left standing is forgotten with its prompt
        static uint _wheelFrom;   // the plant this friend chose for the wheelbarrow (0 = none)

        /// <summary>4.2's wheelbarrow, used as the game uses it: first on a plant, then on the cell to take it to. The
        /// host does both; nothing moves here until it has.</summary>
        static bool WheelPre(Wheel __instance, Mouse mouse)
        {
            if (!Active) return !RefuseOutside("wheelbarrow");
            try
            {
                int row = mouse.theMouseRow, col = mouse.theMouseColumn;
                uint chosen = Time.unscaledTime < _wheelUntil ? _wheelFrom : 0; _wheelFrom = 0;
                if (chosen == 0)
                {
                    foreach (var p in UnityEngine.Object.FindObjectsOfType<Plant>())
                        if (p != null && p.thePlantRow == row && p.thePlantColumn == col && FriendMirror.TryId(p.Pointer, out uint id)) { _wheelFrom = id; break; }
                    if (_wheelFrom != 0) { _wheelUntil = Time.unscaledTime + 8f; Say(UserText.WheelWhere, 8f); }
                }
                else { Say("", 0f); Send(_pending.Wheel(_seq, chosen, row, col, Net.NowMs()), $"wheelbarrow plant {chosen} to {row},{col}"); }
                __instance.PutDown();
                mouse.ClearItemOnMouse(false);
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "friend play: wheelbarrow: " + ex); }
            return false;
        }

        /// <summary>The friend's hammer swing: the host swings at the pointed spot; the friend puts its hammer back.</summary>
        static bool HammerPre(Hammer __instance, Mouse mouse)
        {
            if (!Active) return !RefuseOutside("hammer");
            try
            {
                var cam = Camera.main;
                if (cam != null)
                {
                    var w = cam.ScreenToWorldPoint(Input.mousePosition);
                    Send(_pending.Hammer(_seq, w.x, w.y, Net.NowMs()), $"hammer at ({w.x:0.00},{w.y:0.00})");
                }
                __instance.PutDown();
                mouse.ClearItemOnMouse(false);
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "friend play: hammer: " + ex); }
            return false;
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

        static void StartGloveCooldown()
        {
            try { var g = UnityEngine.Object.FindObjectOfType<Glove>(); if (g != null) g.CD = 0f; }
            catch (Exception ex) { MpLog.I.Warn(LogCat.INPUT, "friend play: glove cooldown: " + ex.Message); }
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
            }
            catch (Exception ex) { if (_warned.Add("cd")) MpLog.I.Warn(LogCat.INPUT, "friend play: cooldown: " + ex.Message); }
        }
    }
}
