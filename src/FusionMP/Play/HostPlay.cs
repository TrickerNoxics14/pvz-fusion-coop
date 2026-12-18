using System;
using System.Collections.Generic;
using System.Linq;
using FusionMP.Core.Level;
using FusionMP.Core.Logging;
using FusionMP.Core.Net;
using FusionMP.Core.Play;
using FusionMP.Mirror;
using Il2Cpp;
using UnityEngine;

namespace FusionMP.Play
{
    /// <summary>
    /// Plan 3b Task 4, the host side of playing together: each friend's seed packets (PacketBank), and their plant, shovel
    /// and collect requests done through the host's game as a local click would, without the host's own Mouse. Main thread.
    /// </summary>
    public static class HostPlay
    {
        /// <summary>Set while the host places a plant for a friend: HostCapture stores it as the plant's owner.</summary>
        public static byte PlacingOwner { get; internal set; }

        /// <summary>The game's special placing helpers (Mouse.TryToSetPlantByCard) run only when the cell holds their target
        /// plant (research m3d, Mouse.txt:6098-7444). The host runs them for a friend with the game's own calls (Special:
        /// Supported); only the Chomper on an Ultimate Big Chomper is still refused. Everything else is a normal planting.
        /// Returns what the refused special case is, or null.</summary>
        static string? SpecialCase(int type, int row, int col) => Special(type, row, col).Unsupported;

        /// <summary>The plants on a cell, in the game's own order (Lawnf.Get1x1Plants; the last one is the top layer).</summary>
        internal static List<Plant> CellPlants(int row, int col)
        {
            var r = new List<Plant>();
            var ps = Lawnf.Get1x1Plants(col, row);
            if (ps != null) for (int i = 0; i < ps.Count; i++) if (ps[i] != null) r.Add(ps[i]);
            return r;
        }

        /// <summary>The game's special placing on this cell: Supported = a target plant the host can upgrade for a friend
        /// with the game's own call (probe 3d: a Wall-nut on a Super Machine Nut runs SuperMachineNut.Summon, spends the
        /// Wall-nut's cost and starts its cooldown, no new plant; a Cactus on a Hamburger is Hamburger.AddStage, by the same
        /// helper pattern, not probed: a false from it refuses; a Pumpkin on a worn pumpkin is Mouse.TryRepairPlant and a
        /// Sea-shroom on the sea-shroom family is Mouse.TryEatSeashroom, run in two game copies 2026-12-08: no new plant, the
        /// card's cost paid); Unsupported = a special case still refused.</summary>
        static (Plant? Supported, string? Unsupported) Special(int type, int row, int col)
        {
            if (type != (int)PlantType.Cactus && type != (int)PlantType.WallNut && type != (int)PlantType.Chomper
                && type != (int)PlantType.Pumpkin && type != (int)PlantType.SeaShroom) return (null, null);
            foreach (var p in CellPlants(row, col))
            {
                var t = p.thePlantType;
                if (type == (int)PlantType.Cactus && t == PlantType.Hamburger) return (p, null);
                if (type == (int)PlantType.WallNut && t == PlantType.SuperMachineNut) return (p, null);
                if (type == (int)PlantType.Chomper && t == PlantType.UltimateBigChomper) return (null, "Chomper on an Ultimate Big Chomper");
                // Mouse.TryRepairPlant: a pumpkin under two thirds of its health is healed; a healthier one is a normal
                // planting (level 36, 2026-12-08: refused 38 times as Unsupported before this).
                if (type == (int)PlantType.Pumpkin && TypeMgr.IsPumpkin(t) && CardTargets.PumpkinRepairs(p.thePlantHealth, p.thePlantMaxHealth)) return (p, null);
                // Mouse.TryEatSeashroom (Mouse.txt:6677): the sea-shroom family grows; on any other plant it is a normal planting.
                if (type == (int)PlantType.SeaShroom && EatsSeaShroom(p)) return (p, null);
            }
            return (null, null);
        }

        /// <summary>The plants Mouse.TryEatSeashroom feeds a Sea-shroom to, in its order (class checks, so their subclasses
        /// too): a Scaredy Sea-shroom only while it is not already raised, and the Sea Pumpkin by type.</summary>
        static bool EatsSeaShroom(Plant p)
            => p.TryCast<SeaFume>() != null
            || (p.TryCast<SeaScaedyshroom>() != null && p.theStatus == PlantStatus.Default)
            || p.TryCast<IceSeaShroom>() != null
            || p.TryCast<DoomSeaShroom>() != null
            || p.TryCast<SeaHypno>() != null
            || p.TryCast<UltimateSeaShroom>() != null
            || p.thePlantType == PlantType.SeaPumpkin;

        const long PacketsCoolingMs = 250, PacketsIdleMs = 1000;

        /// <summary>Test copies (bot play-hold): requests wait in the session queue and go together when released, so a
        /// scenario can make two players aim at one cell in the same frame (plan 3b Review Focus 1).</summary>
        public static bool Hold;
        public static int HeldMax { get; private set; }
        public static readonly List<string> Handled = new List<string>();   // "player:req:kind:reason", for the bot
        public static IReadOnlyDictionary<byte, PacketBank> Banks => _banks;

        static uint _seq;   // the level the banks belong to; 0 = none
        static readonly Dictionary<byte, PacketBank> _banks = new Dictionary<byte, PacketBank>();
        static readonly Dictionary<byte, long> _nextPackets = new Dictionary<byte, long>();
        static readonly HashSet<uint> _collected = new HashSet<uint>();
        static readonly HashSet<uint> _shovelled = new HashSet<uint>();   // final review: two shovels on one plant in a frame
        static readonly GameBoard _board = new GameBoard();
        // Stage 3e: each friend's packets by name too, so a dropped player gets the same ones back.
        static readonly Dictionary<string, PacketBank> _byName = new Dictionary<string, PacketBank>(StringComparer.OrdinalIgnoreCase);
        const float HammerGap = 0.3f;   // game seconds between one friend's swings
        static readonly Dictionary<int, float> _hammerAt = new Dictionary<int, float>();

        /// <summary>A plant a friend's tool took this frame (shovel, wheelbarrow): nothing else may act on it.</summary>
        internal static void Gone(uint id) => _shovelled.Add(id);

        public static void Frame()
        {
            var h = Net.Host;
            if (h == null || !h.LevelStarted || h.Level == null || !HostCapture.On || HostCapture.LevelSeq != h.LevelSeq)
            {
                if (_seq != 0) End(h);
                return;
            }
            if (_seq != h.LevelSeq) Begin(h.Level);
            // Under the host's lose or award screen nothing is dealt, dropped or carried out; requests are refused at the door.
            if (FusionMP.Level.HostDriver.EndScreenUp) return;
            HostBelt.Frame(_seq);
            HostDrops.Frame(_seq, _banks.Keys);
            SendUpgradeCards(h);

            float dt = Time.deltaTime;   // scaled game time: 0 while paused
            var seated = new HashSet<byte>(h.Players.Select(x => x.Id));   // a friend who left keeps frozen packets for a rejoin
            foreach (var kv in _banks) if (seated.Contains(kv.Key)) kv.Value.Tick(dt);
            HostTools.Frame(id => seated.Contains(id) && h.Level.InLevel.Contains(id));

            var changed = new HashSet<byte>();
            if (Hold && h.Actions.Count > 0) { HeldMax = Math.Max(HeldMax, h.Actions.Count); }
            long frameMs = Net.NowMs();
            // Requests that found the host's hand full are tried again first (up to 3 s): the host plays too.
            if (_retry.Count > 0) { var here = new HashSet<byte>(h.Players.Select(x => x.Id)); _retry.DropPlayers(w => !here.Contains(w)); }
            _retry.Pump(frameMs, Handle, (who, q, reply) => Deliver(h, who, q, reply, changed));
            while (!Hold && h.Actions.Count > 0)
            {
                var (who, q) = h.Actions.Dequeue();
                var reply = Handle(who, q);
                if (reply.Reason == Reason.HostBusy) { _retry.Hold(who, q, frameMs); continue; }
                Deliver(h, who, q, reply, changed);
            }

            long now = Net.NowMs();
            foreach (var (id, bank) in _banks)
            {
                _nextPackets.TryGetValue(id, out long due);
                if (!changed.Contains(id) && now < due) continue;
                h.SendPackets(id, new PacketState(_seq, bank.All.ToArray()));
                _nextPackets[id] = now + (bank.All.Any(p => !p.Ready) ? PacketsCoolingMs : PacketsIdleMs);
            }
        }

        static readonly PlayRetry _retry = new PlayRetry();

        static void Deliver(FusionMP.Core.Session.HostSession h, byte who, ActionRequest q, ActionReply reply, HashSet<byte> changed)
        {
            {
                h.Reply(who, reply);
                MpLog.I.Write(LogCat.INPUT, reply.Reason == Reason.Ok ? LogLevel.Info : LogLevel.Warn,
                    $"level {q.LevelSeq}: player {who} request {q.ReqId} {q.Kind} type={q.PlantType}{(q.Extra ? "x" : "")} cell={q.Row},{q.Col} id={q.EntityId} -> {reply.Reason} (sun {_board.Sun})");
                if (q.Kind == ActionKind.Plant) changed.Add(who);
                if (Handled.Count < 1000) Handled.Add($"{who}:{q.ReqId}:{q.Kind}:{reply.Reason}");
            }
        }

        static long _upgradesAt;

        /// <summary>Mouse.MousePosition is read only and the game reads its field directly (offset 152 in this build,
        /// ISIL of get_MousePosition). Written, then read back: false when it is not where we think.</summary>
        internal static bool SetMouseAt(Mouse m, Vector2 at)
        {
            System.Runtime.InteropServices.Marshal.WriteInt32(m.Pointer + 152, BitConverter.SingleToInt32Bits(at.x));
            System.Runtime.InteropServices.Marshal.WriteInt32(m.Pointer + 156, BitConverter.SingleToInt32Bits(at.y));
            var now = m.MousePosition;
            return now.x == at.x && now.y == at.y;
        }

        /// <summary>The Gods levels: the cards are upgrade buttons; friends show the host's plant and price on each.</summary>
        static void SendUpgradeCards(FusionMP.Core.Session.HostSession h)
        {
            if (!IsGods && !SharedBank || Net.NowMs() < _upgradesAt) return;
            _upgradesAt = Net.NowMs() + 250;
            var cards = Level.GameCalls.BankCards();
            if (cards == null) return;
            var list = new List<UpgradeCard>();
            for (int i = 0; i < cards.Count && list.Count < PlayCaps.MaxPackets; i++)
                if (cards[i] != null) list.Add(new UpgradeCard((int)cards[i].thePlantType, cards[i].theSeedCost));
            var state = new UpgradeState(_seq, list.ToArray());
            foreach (var id in _banks.Keys) h.SendUpgrades(id, state);
        }

        internal static bool IsGods => Board.Instance is { } b && b != null && (b.boardTag.isShooting || b.boardTag.isSingle);   // isSingle: Solitary Spear

        /// <summary>This level's cards are the host's, on every screen.</summary>
        internal static bool SharedBank
        {
            get
            {
                var e = Net.Host?.Level?.Enter ?? Net.Join?.Level.Enter;
                return e != null && Core.Level.LevelEligibility.SharedCards(e.LevelType, e.LevelNumber);
            }
        }

        static ActionReply Handle(byte who, ActionRequest q)
        {
            if (!_banks.TryGetValue(who, out var bank)) return new ActionReply(q.LevelSeq, q.ReqId, Reason.Stale, q.EntityId);
            // Chinese Chess: friends move pieces; the shop (a changing set of cards) is the host's.
            if (q.Kind == ActionKind.Plant && Board.Instance != null && Board.Instance.boardTag.isChess)
                return new ActionReply(q.LevelSeq, q.ReqId, Reason.Unsupported, q.EntityId);
            if (q.Kind == ActionKind.Plant)
            {
                string? special = null;
                try { special = SpecialCase(q.PlantType, q.Row, q.Col); }
                catch (Exception ex) { MpLog.I.Warn(LogCat.INPUT, $"play: special check: {ex.Message}"); special = "unknown (check failed)"; }
                if (special != null)
                {
                    MpLog.I.Info(LogCat.INPUT, $"play: player {who} request {q.ReqId}: {special} is not supported yet");
                    return new ActionReply(q.LevelSeq, q.ReqId, Reason.Unsupported, q.EntityId);
                }
            }
            // Two players picked one belt card in the same moment: only the one who keeps it may plant it.
            if (q.Kind == ActionKind.Plant && BeltDeal.IsBelt(q.EntityId) && !HostBelt.MayPlant(q.EntityId, who))
            {
                MpLog.I.Info(LogCat.INPUT, $"play: player {who} request {q.ReqId}: belt card {q.EntityId} is held by another player");
                return new ActionReply(q.LevelSeq, q.ReqId, Reason.Refused, q.EntityId);
            }
            // A vase card is named by its number; any other card is the player's own packet.
            var belt = q.Kind == ActionKind.Take || BeltDeal.IsDropped(q.EntityId) ? HostDrops.Deal : HostBelt.Deal;
            if (belt != null && belt == HostBelt.Deal) HostBelt.Refresh();
            try
            {
                var reply = PlayRules.Handle(bank, _board, q, who, belt, HostTools.Timers);
                // Still recharging for this player: its slot is told again how long (it may have drifted from the host's).
                if (reply.Reason == Reason.Cooling && PlayRules.ToolOf(q.Kind) is ToolKind tool) HostTools.Tell(who, tool);
                return reply;
            }
            catch (Exception ex)
            {
                MpLog.I.Error(LogCat.ERROR, $"play: request {q.ReqId} of player {who} threw: {ex}");
                return new ActionReply(q.LevelSeq, q.ReqId, Reason.Refused, q.EntityId);
            }
        }

        static void Begin(HostLevel level)
        {
            _retry.Clear();
            _seq = level.Seq;
            _banks.Clear(); _nextPackets.Clear(); _collected.Clear(); _shovelled.Clear(); _hammerAt.Clear(); _byName.Clear(); Handled.Clear(); HeldMax = 0;
            HostTools.Reset("a new level");
            HostBelt.Reset();
            foreach (var id in level.InLevel)
            {
                var cards = level.Cards(id);
                if (cards == null) continue;
                var (picks, forced, unlocked) = cards.Value;
                var bank = Level.HostDriver.NoPick ? LevelCards() : PacketBank.Build(picks, forced, unlocked, Data);
                _banks[id] = bank;
                _byName[NameOf(id)] = bank;
                MpLog.I.Info(LogCat.LEVEL, $"level {_seq}: player {id} packets "
                    + string.Join(", ", bank.All.Select(p => $"{p.Type}{(p.Extra ? "x" : "")} cost {p.Cost} cd {p.FullCd:0.#} uses {Math.Max(1, p.MaxUses)}"))
                    + (forced.Length > 0 ? $"; forced {string.Join(",", forced)} (locked: {string.Join(",", forced.Where(f => !unlocked.Contains(f)))})" : ""));
            }
        }

        static string NameOf(byte id) => Net.Host?.Players.FirstOrDefault(p => p.Id == id)?.Name ?? ("player " + id);

        /// <summary>A late player started: its old packets when it was in this level before (frozen while away), else
        /// new ones from what it picked.</summary>
        public static void LateStart(byte id)
        {
            var level = Net.Host?.Level;
            if (level == null || _seq != level.Seq) return;   // Begin builds every bank when the level starts
            string name = NameOf(id);
            if (!_byName.TryGetValue(name, out var bank))
            {
                var cards = level.Cards(id);
                if (cards == null) return;
                var (picks, forced, unlocked) = cards.Value;
                bank = Level.HostDriver.NoPick ? LevelCards() : PacketBank.Build(picks, forced, unlocked, Data);
                _byName[name] = bank;
            }
            foreach (var old in _banks.Where(kv => ReferenceEquals(kv.Value, bank)).Select(kv => kv.Key).ToList()) _banks.Remove(old);
            _banks[id] = bank;
            _nextPackets[id] = 0;
            MpLog.I.Info(LogCat.LEVEL, $"level {_seq}: player {id} ({name}) late packets " + string.Join(", ", bank.All.Select(p => $"{p.Type}{(p.Extra ? "x" : "")}")));
        }

        /// <summary>A plant card's packet type (PacketBank.CardKey), on the host and on a friend.</summary>
        internal static int KeyOf(CardUI c) => PacketBank.CardKey((int)c.theSeedType, (int)c.thePlantType);

        /// <summary>A level without a card pick: every player gets the level's own cards (the host's bank), each with its
        /// own recharge (owner 2026-12-03: "all 3 cards").</summary>
        static PacketBank LevelCards()
        {
            var picks = new List<Pick>();
            var cards = Level.GameCalls.BankCards();
            if (cards != null)
                for (int i = 0; i < cards.Count; i++)
                {
                    var c = cards[i];
                    if (c == null) continue;
                    int type = Level.HostDriver.ZombieCards ? PacketBank.ZombieKey((int)c.theZombieType) : KeyOf(c);
                    if (!picks.Any(p => p.Plant == type && p.IsExtra == c.isExtra)) picks.Add(new Pick(type, c.isExtra));
                }
            return PacketBank.Build(picks, Array.Empty<int>(), new HashSet<int>(), Data);
        }

        static void End(FusionMP.Core.Session.HostSession? h)
        {
            _retry.Clear();
            MpLog.I.Info(LogCat.LEVEL, $"level {_seq}: play over; {_banks.Count} friend bank(s) forgotten");
            _seq = 0; _banks.Clear(); _nextPackets.Clear(); _collected.Clear(); _shovelled.Clear();
            HostTools.Reset("level over");
            HostBelt.Reset();
            HostDrops.Reset();
        }

        /// <summary>A packet's cost, full cooldown and plantings per cooldown. The host's own card of the same (type, extra)
        /// gives the game's exact values (level and travel rules included); otherwise the plant's base data, one planting
        /// per cooldown; the expensive extra copy at twice the price.</summary>
        static (int cost, float cd, int maxUses) Data(int type, bool extra)
        {
            if (type < 0)   // a zombie card (I, Zombie): its values come from the host's own card; the cost may be negative
            {
                var zcards = Level.GameCalls.BankCards();
                if (zcards != null)
                    for (int i = 0; i < zcards.Count; i++)
                    {
                        var c = zcards[i];
                        if (c != null && PacketBank.ZombieKey((int)c.theZombieType) == type) return (c.theSeedCost, c.fullCD, c.maxUsedTimes);
                    }
                return (-1, -1f, 1);   // not read: no packet (a puzzle card that is read has no recharge)
            }
            try
            {
                var ui = InGameUI.Instance;
                if (ui != null && ui.Cards != null)
                    for (int i = 0; i < ui.Cards.Count; i++)
                    {
                        var c = ui.Cards[i];
                        if (c != null && KeyOf(c) == type && c.isExtra == extra) return (c.theSeedCost, c.fullCD, c.maxUsedTimes);
                    }
                if (extra && ui != null && ui.Cards != null)   // the host holds the normal card: twice its price
                    for (int i = 0; i < ui.Cards.Count; i++)
                    {
                        var c = ui.Cards[i];
                        if (c != null && KeyOf(c) == type && !c.isExtra) return (PacketBank.CardCost(c.theSeedCost, true), c.fullCD, c.maxUsedTimes);
                    }
                var d = PlantDataManager.GetPlantData((PlantType)type);
                if (d != null) return (PacketBank.CardCost(d.cost, extra), d.cd, 1);
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, $"play: data for {type}: {ex.Message}"); }
            MpLog.I.Warn(LogCat.LEVEL, $"play: no data for plant {type}{(extra ? "x" : "")}; no packet (the friend's clicks on it are answered Unsupported)");
            return (-1, 0f, 1);   // fail closed (final review): never a free, always-ready packet
        }

        /// <summary>The host's lawn through the game's own calls (never the host's Mouse).</summary>
        sealed class GameBoard : IPlayBoard
        {
            public int Sun => Board.Instance != null ? Board.Instance.theSun : 0;

            static bool OnLawn(int row, int col)
            {
                var b = Board.Instance;
                return b != null && row >= 0 && col >= 0 && row < b.rowNum && col < b.columnNum;
            }

            // Off the lawn is not "occupied": Place refuses it, so the friend gets Refused.
            // Fusion (probe 3c): the game's cell check refuses an occupied cell, and a local click still goes on to SetPlant,
            // whose CheckMix fuses when the recipe table has the pair (MixFail can still say no: SetPlant then returns null
            // and the friend gets Refused). So a taken cell is "occupied" only when no plant there fuses with this one.
            public bool Occupied(int row, int col, int type)
            {
                if (!OnLawn(row, col) || CreatePlant.Instance.CheckBox(col, row, (PlantType)type)) return false;
                if (Special(type, row, col).Supported != null) return false;   // a special upgrade target (Place does it)
                return FusesWith(row, col, type) == null;
            }

            /// <summary>The plant at this cell the game's recipe table fuses with this type (either order), or null.</summary>
            static Plant? FusesWith(int row, int col, int type)
            {
                foreach (var p in CellPlants(row, col))
                {
                    try { if (MixData.TryGetMix(p.thePlantType, (PlantType)type, out _, false)) return p; }
                    catch (Exception ex) { MpLog.I.Warn(LogCat.INPUT, $"play: recipe check {p.thePlantType}+{type}: {ex.Message}"); }
                }
                return null;
            }

            public bool Place(int row, int col, int type, int owner, int cost)
            {
                if (!OnLawn(row, col) || Board.Instance == null) return false;
                var target = Special(type, row, col).Supported;
                Plant? p = null;
                if (target != null)
                {
                    if (!UseOnTarget(target, type, row, col)) return false;
                    MpLog.I.Info(LogCat.INPUT, $"play: player {owner}'s {(PlantType)type} upgraded the {target.thePlantType} at {row},{col}");
                }
                else
                {
                    PlacingOwner = (byte)owner;
                    try { p = CreatePlant.Instance.SetPlant(col, row, (PlantType)type, null, default, false, true, null); }
                    finally { PlacingOwner = 0; }
                    if (p == null) return false;   // the game refused; nothing changed
                }
                // Column and mirror levels: the same card fills the other rows, free, where the game allows it. The game does
                // this after its click helpers too, with a plain planting in each other row and no helper there
                // (Mouse.TryToSetPlantByCard, Mouse.txt:595-668; review 2026-12-08).
                var board = Board.Instance;
                if (board != null)
                    foreach (int other in FusionMP.Core.Play.PlayRules.RuleRows(row, board.rowNum, board.boardTag.isColumn, board.boardTag.isMirror))
                    {
                        if (Occupied(other, col, type)) continue;
                        PlacingOwner = (byte)owner;
                        try
                        {
                            var copy = CreatePlant.Instance.SetPlant(col, other, (PlantType)type, null, default, false, true, null);
                            Face(copy);
                        }
                        finally { PlacingOwner = 0; }
                    }
                if (p != null && (int)p.thePlantType != type) MpLog.I.Info(LogCat.INPUT, $"play: player {owner}'s {(PlantType)type} fused into {p.thePlantType} at {row},{col}");
                Board.Instance.UseSun(cost);
                Face(p);
                return true;
            }

            /// <summary>The game's own use of a card on its target plant, as its click helper does (no new plant). False when
            /// the game said no.</summary>
            static bool UseOnTarget(Plant target, int type, int row, int col)
            {
                var machine = target.TryCast<SuperMachineNut>();
                var burger = target.TryCast<Hamburger>();
                if (machine != null)
                {
                    // Mouse.TrySubmarinePlant (Mouse.txt:7121, s.103-114): Summon, then the plant's virtual Recover with
                    // the float the game reads at [plant+228], Normal, particle true, not continuous (play run 3d-1:
                    // Summon alone left the health at 64000; the host's own click gave +8000).
                    machine.Summon();
                    // An int field converted to float (play run 3d-2 read it as float bits: 1.121E-41 = the int 8000;
                    // the host's own click healed +8000).
                    float heal = System.Runtime.InteropServices.Marshal.ReadInt32(target.Pointer + 228);
                    if (float.IsFinite(heal) && heal > 0f) target.Recover(heal, DamageType.Normal, true, false);
                    MpLog.I.Info(LogCat.INPUT, $"play: Super Machine Nut summon, heal {heal}");
                    return true;
                }
                if (burger != null) return burger.AddStage((PlantType)type);
                if (type == (int)PlantType.Pumpkin) return AtCell(row, col, m => m.TryRepairPlant());
                if (type == (int)PlantType.SeaShroom) return Mouse.Instance != null && Mouse.Instance.TryEatSeashroom(col, row) != null;
                return false;
            }

            /// <summary>Runs a game helper that reads the mouse's cell (Mouse.TryRepairPlant) on this cell, then puts the host's
            /// own mouse cell back. True when it returned a plant (the game's sign that the card was used).</summary>
            static bool AtCell(int row, int col, Func<Mouse, Plant?> helper)
            {
                var m = Mouse.Instance;
                if (m == null) return false;
                int wasRow = m.theMouseRow, wasCol = m.theMouseColumn;
                try { m.theMouseRow = row; m.theMouseColumn = col; return helper(m) != null; }
                finally { m.theMouseRow = wasRow; m.theMouseColumn = wasCol; }
            }

            /// <summary>The facing the friend sent with the request being handled (Towards + 1; 0 = none: the host's).</summary>
            static byte _facing;

            public void SetFacing(byte facing) => _facing = facing;

            static void Face(Plant? p)
            {
                var tower = p?.TryCast<TowerPlant>();
                if (tower == null) return;
                if (_facing > 0) tower.SetTowards((Towards)(_facing - 1));
                else if (InGameUI.Instance != null) tower.SetTowards(InGameUI.Instance.towards);
            }

            /// <summary>Tower defense: a friend's upgrade button, done by the game's own upgrade menu code (its price, its sun,
            /// its upgrade) on a menu object that is never shown.</summary>
            public Reason TowerUpgrade(uint id, int choice, int owner)
            {
                var tower = HostCapture.ObjOf(id)?.TryCast<TowerPlant>();
                if (tower == null || Board.Instance == null || _shovelled.Contains(id)) return Reason.Refused;
                var was = tower.upgradeType;
                if (choice == 1 ? was != TowerUpgradeType.Default : was != TowerUpgradeType.Upgraded) return Reason.Refused;
                var data = PlantDataManager.GetPlantData(tower.thePlantType);
                if (data == null) return Reason.Refused;
                int sun = Board.Instance.theSun;
                var go = new GameObject("FusionMP_TowerUpgrade");
                go.SetActive(false);
                try
                {
                    var menu = go.AddComponent<TowerUpgradeMenu>();
                    menu.plant = tower;
                    menu.basicCost = data.cost;
                    // The last step of each button redraws the menu's texts, which this unshown one does not have.
                    try { if (choice == 1) menu.Select1(); else if (choice == 2) menu.Select2(); else menu.Select3(); }
                    catch (Exception ex) { MpLog.I.Debug(LogCat.INPUT, "tower upgrade, menu text: " + ex.Message); }
                }
                finally { UnityEngine.Object.Destroy(go); }
                if (tower.upgradeType == was) return Board.Instance.theSun < data.cost ? Reason.NoSun : Reason.Refused;
                MpLog.I.Info(LogCat.INPUT, $"play: player {owner} upgrades tower {tower.thePlantType}: {was} -> {tower.upgradeType} (sun {sun} -> {Board.Instance.theSun})");
                return Reason.Ok;
            }

            static ZombieBattleManager? Battle => GameAPP.board != null && Board.Instance != null && Board.Instance.boardTag.zombieBattle ? ZombieBattleManager.Instance : null;

            /// <summary>2048: one slide, as the host's own key (ignored while the last one still moves).</summary>
            static bool Slide(int rows, int columns)
            {
                var g = UnityEngine.Object.FindObjectOfType<Game2048Manager>();
                // The game's own keys work only while playing: no slide while paused or in a menu.
                if (g == null || g.isAnimating || GameAPP.theGameStatus != GameStatus.InGame) return false;
                g.StartCoroutine(rows < 0 ? g.MoveUpWithAnimation() : rows > 0 ? g.MoveDownWithAnimation()
                    : columns < 0 ? g.MoveLeftWithAnimation() : g.MoveRightWithAnimation());
                return true;
            }

            public bool Steer(int rows, int columns)
            {
                if (Board.Instance != null && Board.Instance.boardTag.is2048) return Slide(rows, columns);
                var m = Battle;
                if (m == null || m.controlledZombie == null) return false;
                m.MoveBox(m.zombieBox.x + columns, m.zombieBox.y + rows);   // as the host's own W A S D
                return true;
            }

            public bool Select(uint id)
            {
                var m = Battle;
                var z = HostCapture.ObjOf(id)?.TryCast<Zombie>();
                if (m == null || z == null || !z.isMindControlled) return false;
                m.SelectZombie(z);
                return true;
            }

            public bool Break(int row, int col) => HostDrops.Deal != null && HostDrops.Break(row, col);
            public int TakeDrop(uint id) => HostDrops.Deal != null ? HostDrops.Take(id) : -1;

            public bool PlaceZombie(int row, int col, int type, int owner, int cost)
            {
                var b = Board.Instance;
                if (b == null || row < 0 || row >= b.rowNum) return false;
                // As TryToSetZombieByCard: a puzzle puts the zombie in the clicked column, behind its red line; the challenge
                // against the computer sends it in at the right edge.
                float x = 9.9f;
                if (GameAPP.theBoardType == LevelType.IZ)
                {
                    // Without the line or a column the request is refused (nothing charged), never moved elsewhere.
                    if (PuzzleLine.Column is not int first || Mouse.Instance == null || col < 0 || col >= b.columnNum)
                    {
                        MpLog.I.Warn(LogCat.INPUT, $"play: puzzle zombie refused: column {col}, line {PuzzleLine.Column?.ToString() ?? "unknown"}");
                        return false;
                    }
                    x = Mouse.Instance.GetBoxXFromColumn(Math.Max(col, first));
                }
                // Zombies vs Zombies: the card's zombie fights on the players' side, in the clicked column.
                bool battle = b.boardTag.zombieBattle;
                if (battle)
                {
                    if (col < 0 || col >= b.columnNum || Mouse.Instance == null) return false;
                    x = Mouse.Instance.GetBoxXFromColumn(col);
                }
                var z = battle ? CreateZombie.Instance.SetZombieWithMindControl(row, (ZombieType)type, x, false)
                    : CreateZombie.Instance.SetZombie(row, (ZombieType)type, x, false);
                if (z == null) return false;
                b.UseSun(cost);
                MpLog.I.Info(LogCat.INPUT, $"play: player {owner} sends {(ZombieType)type} into row {row} (cost {cost})");
                return true;
            }

            public Reason Hammer(float x, float y, int owner)
            {
                // Its own recharge was checked (PlayRules, the player's own timer); a second swing from one friend within
                // a moment is a double click.
                if (_hammerAt.TryGetValue(owner, out float last) && Time.time - last < HammerGap) return Reason.Busy;
                var r = HostTools.Hammer(x, y, owner);
                if (r == Reason.Ok)
                {
                    _hammerAt[owner] = Time.time;
                    string near = string.Join(" ", UnityEngine.Object.FindObjectsOfType<Zombie>().Select(z => z.GetComponent<Collider2D>()).Where(c => c != null)
                        .Select(c => $"[{c.bounds.min.x:0.00},{c.bounds.min.y:0.00}..{c.bounds.max.x:0.00},{c.bounds.max.y:0.00}]").Take(4));
                    MpLog.I.Info(LogCat.INPUT, $"play: player {owner} hammers at ({x:0.00},{y:0.00}); zombie boxes {near}");
                }
                return r;
            }

            public Reason UseCard(int card, int type, int row, int col, int owner)
            {
                var cards = Level.GameCalls.BankCards();
                var m = Mouse.Instance;
                if (!SharedBank || cards == null || m == null || !OnLawn(row, col)) return Reason.Unsupported;
                CardUI? c = null;
                for (int i = 0, n = 0; i < cards.Count; i++)
                    if (cards[i] != null && n++ == card) { c = cards[i]; break; }
                if (c == null || (int)c.thePlantType != type) return Reason.NotYours;   // the card changed meanwhile
                if (Board.Instance.theSun < c.theSeedCost) return Reason.NoSun;
                if (!c.isAvailable) return Reason.Cooling;
                if (m.theItemOnMouse != null || m.theCardOnMouse != null || m.thePlantOnGlove != null) return Reason.HostBusy;   // the host is holding something
                int wasRow = m.theMouseRow, wasCol = m.theMouseColumn, sun = Board.Instance.theSun;
                float x = m.GetBoxXFromColumn(col), y = Lawnf.GetBoxYFromRow(row);
                var wasFacing = m.plantTowards;
                PlacingOwner = (byte)owner;
                try
                {
                    // The game's own click on the card, then on the cell, so whatever the card does here happens.
                    m.ClickOnCard(c);
                    if (m.theCardOnMouse == null) return Reason.Refused;
                    // Tower defense: the card faces the friend's way (the game plants with the mouse's direction).
                    if (_facing > 0) m.plantTowards = (Towards)(_facing - 1);
                    m.theMouseColumn = col; m.theMouseRow = row;
                    if (!HostPointer.At(x, y, () => m.TryToSetPlantByCard())) return Reason.Unsupported;
                    bool used = m.theCardOnMouse == null;
                    MpLog.I.Info(LogCat.INPUT, $"play: player {owner} plants from card {card} ({(PlantType)type}) at {row},{col} facing {_facing}: {(used ? "done" : "refused by the game")} (sun {sun} -> {Board.Instance.theSun})");
                    return used ? Reason.Ok : Reason.Occupied;
                }
                finally
                {
                    if (m.theCardOnMouse != null) { m.theCardOnMouse.PutDown(); m.ClearItemOnMouse(true); }
                    m.theMouseRow = wasRow; m.theMouseColumn = wasCol; PlacingOwner = 0;
                    m.plantTowards = wasFacing;
                }
            }

            public Reason Upgrade(int card, int owner)
            {
                var cards = Level.GameCalls.BankCards();
                if (!IsGods || cards == null) return Reason.Unsupported;
                CardUI? c = null;
                for (int i = 0, n = 0; i < cards.Count; i++)
                    if (cards[i] != null && n++ == card) { c = cards[i]; break; }
                if (c == null) return Reason.Refused;
                if (Board.Instance.theSun < c.theSeedCost) return Reason.NoSun;
                if (!c.isAvailable) return Reason.Cooling;
                int type = (int)c.thePlantType, sun = Board.Instance.theSun;
                var m = Mouse.Instance;
                if (m == null || m.theItemOnMouse != null || m.theCardOnMouse != null) return Reason.HostBusy;   // the host is holding something
                m.ClickCard(c);   // as the host's own click: every Gods level's upgrade goes through it
                if ((int)c.thePlantType == type && Board.Instance.theSun == sun) return Reason.Refused;
                MpLog.I.Info(LogCat.INPUT, $"play: player {owner} upgrades card {card}: {type} -> {c.thePlantType} (sun {sun} -> {Board.Instance.theSun})");
                return Reason.Ok;
            }


            public Reason WheelLoad(uint id, int owner)
            {
                var src = HostCapture.ObjOf(id)?.TryCast<Plant>();
                if (src == null || _shovelled.Contains(id)) return Reason.Refused;
                return HostTools.WheelLoad(src, id, owner);
            }

            public Reason UseSpecial(uint id, int kind, int owner) => HostBelt.UseSpecial(id, kind, owner);

            public Reason WheelUnload(int row, int col, int owner) => !OnLawn(row, col) ? Reason.Refused : HostTools.WheelUnload(row, col, owner);

            public Reason Move(uint id, int row, int col, int owner)
            {
                var src = HostCapture.ObjOf(id)?.TryCast<Plant>();
                if (src == null || _shovelled.Contains(id) || !OnLawn(row, col)) return Reason.Refused;
                if (Board.Instance != null && Board.Instance.boardTag.isChess) return ChessMove(src, row, col, owner);
                var glove = HostTools.Own<Glove>();
                if (glove == null || !glove.gameObject.activeInHierarchy) return Reason.Unsupported;
                if (src.thePlantRow == row && src.thePlantColumn == col) return Reason.Unsupported;   // the game's un-fuse path
                if (Mouse.Instance != null && MouseHand.HoldsPlant(Mouse.Instance, src)) return Reason.HostBusy;   // on the host's glove
                var type = src.thePlantType;
                if (!CreatePlant.Instance.CheckBox(col, row, type) && FusesWith(row, col, (int)type) == null) return Reason.Occupied;
                var before = src.Pointer;
                Plant? made;
                PlacingOwner = HostCapture.OwnerOf(id);   // a moved plant stays its placer's
                try { made = CreatePlant.Instance.SetPlant(col, row, type, src, default, false, true, null); }   // as TryToSetPlantByGlove
                finally { PlacingOwner = 0; }
                if (made == null) return Reason.Refused;
                if (_facing > 0) Face(made);
                // The game's own recharge after a glove move (TryToSetPlantByGlove -> StartPlantGloveCooldown of the held
                // type), this player's own (owner 2026-12-09); the host's glove keeps its own.
                var cd = HostTools.GloveCooldown(type);
                if (cd is { } started) HostTools.StartTool((byte)owner, ToolKind.Glove, started.Full, started.Cd);
                MpLog.I.Info(LogCat.INPUT, $"play: player {owner}'s glove: {type} -> {row},{col} " + (made.Pointer == before ? "moved" : $"fused into {made.thePlantType}")
                    + (cd is { } g ? $" (its glove recharges from {g.Cd:0.#} of {g.Full:0.#} s)" : " (no glove recharge here)"));
                return Reason.Ok;
            }

            /// <summary>Chinese Chess: the game's own glove placing, which checks the piece's rule, captures and counts the turn.
            /// It reads the mouse, so the friend's square is the pointer for this one call; the host holds nothing.</summary>
            Reason ChessMove(Plant piece, int row, int col, int owner)
            {
                var m = Mouse.Instance;
                if (m == null) return Reason.Unsupported;
                if (m.theItemOnMouse != null || m.theCardOnMouse != null || m.thePlantOnGlove != null) return Reason.HostBusy;   // the host is holding something
                if (piece.thePlantRow == row && piece.thePlantColumn == col) return Reason.Unsupported;
                (float Full, float Cd)? recharge = null;
                float x = m.GetBoxXFromColumn(col), y = Lawnf.GetBoxYFromRow(row);
                int from = piece.thePlantRow * 100 + piece.thePlantColumn;
                var heldType = m.thePlantTypeOnMouse;
                try
                {
                    m.thePlantOnGlove = piece;
                    m.thePlantTypeOnMouse = piece.thePlantType;
                    m.theMouseColumn = col; m.theMouseRow = row;
                    bool ran = false;
                    // The game's placing starts the glove's recharge on the host's glove: it is this player's own.
                    recharge = HostTools.WithGloveKept(() => ran = HostPointer.At(x, y, () => m.TryToSetPlantByGlove()));
                    if (!ran) return Reason.Unsupported;
                }
                finally { m.thePlantOnGlove = null; m.thePlantTypeOnMouse = heldType; }
                if (recharge is { } r) HostTools.StartTool((byte)owner, ToolKind.Glove, r.Full, r.Cd);
                bool moved = piece != null && piece.thePlantRow == row && piece.thePlantColumn == col;
                MpLog.I.Info(LogCat.INPUT, $"play: player {owner}'s chess move to {row},{col}: {(moved ? "done" : "refused by the game")} (from {from})");
                return moved ? Reason.Ok : Reason.Refused;
            }

            public bool Remove(uint id)
            {
                if (Board.Instance != null && Board.Instance.boardTag.isChess) return false;   // chess pieces are never shovelled
                if (_shovelled.Contains(id)) return false;   // already shovelled this frame (the object lives until the frame ends)
                var p = HostCapture.ObjOf(id)?.TryCast<Plant>();
                if (p == null) return false;
                // The host holds this plant on its glove (the game's pick leaves it on the lawn): not shovelled under its hand.
                if (Mouse.Instance != null && MouseHand.HoldsPlant(Mouse.Instance, p))
                {
                    MpLog.I.Info(LogCat.INPUT, $"play: shovel on {id} refused: the host holds it");
                    return false;
                }
                // The game's own shovel at the plant (its gates, the garden, its refunds), the host's hand as it was after.
                bool? used = HostTools.Shovel(p);
                if (used != null)
                {
                    MpLog.I.Info(LogCat.INPUT, $"play: the game's shovel on {id}: {(used.Value ? "a plant went" : "the game kept it")}");
                    return used.Value;
                }
                // The game's shovel cannot serve now (the host holds it, the Hover Garden with a full hand, no ray hits the
                // plant): Plant.Die(ByShovel), as before.
                _shovelled.Add(id);
                MpLog.I.Info(LogCat.INPUT, $"play: shovel on {id} without the game's shovel (Die ByShovel)");
                p.Die(Plant.DieReason.ByShovel);
                return true;
            }

            public bool Collect(uint id)
            {
                if (_collected.Contains(id)) return false;   // a second click on a coin already on its way
                var o = HostCapture.ObjOf(id);
                var sun = o?.TryCast<CoinSun>() ?? (o?.TryCast<GameObject>()?.GetComponent<CoinSun>());
                if (sun == null) return false;   // money coins: no collect path known yet (probe c)
                _collected.Add(id);
                sun.SetTarget();                 // what the game's own auto-collect calls (probe c); it pays on arrival
                return true;
            }
        }
    }
}
