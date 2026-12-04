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
        public static byte PlacingOwner { get; private set; }

        /// <summary>The game's special placing helpers (Mouse.TryToSetPlantByCard) read the host's own mouse, so they are
        /// refused for friends; but they run only when the cell holds their target plant (research m3d, Mouse.txt:6098-7444).
        /// 3b refused these five types everywhere, so a friend could not plant a plain Wall-nut or Chomper: now only the
        /// special case is refused and everything else is a normal planting. Returns what the special case is, or null.</summary>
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
        /// helper pattern, not probed: a false from it refuses); Unsupported = a special case still refused.</summary>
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
                if (type == (int)PlantType.Pumpkin && TypeMgr.IsPumpkin(t)) return (null, "Pumpkin repair");
                if (type == (int)PlantType.SeaShroom) return (null, "Sea-shroom onto " + t);   // the game's eat path; its family list is unread
            }
            return (null, null);
        }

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
        static readonly Dictionary<int, float> _gloveReadyAt = new Dictionary<int, float>();   // per friend, game time

        public static void Frame()
        {
            var h = Net.Host;
            if (h == null || !h.LevelStarted || h.Level == null || !HostCapture.On || HostCapture.LevelSeq != h.LevelSeq)
            {
                if (_seq != 0) End(h);
                return;
            }
            if (_seq != h.LevelSeq) Begin(h.Level);
            HostBelt.Frame(_seq);
            HostDrops.Frame(_seq, _banks.Keys);

            float dt = Time.deltaTime;   // scaled game time: 0 while paused
            foreach (var b in _banks.Values) b.Tick(dt);

            var changed = new HashSet<byte>();
            if (Hold && h.Actions.Count > 0) { HeldMax = Math.Max(HeldMax, h.Actions.Count); }
            while (!Hold && h.Actions.Count > 0)
            {
                var (who, q) = h.Actions.Dequeue();
                var reply = Handle(who, q);
                h.Reply(who, reply);
                MpLog.I.Write(LogCat.INPUT, reply.Reason == Reason.Ok ? LogLevel.Info : LogLevel.Warn,
                    $"level {q.LevelSeq}: player {who} request {q.ReqId} {q.Kind} type={q.PlantType}{(q.Extra ? "x" : "")} cell={q.Row},{q.Col} id={q.EntityId} -> {reply.Reason} (sun {_board.Sun})");
                if (q.Kind == ActionKind.Plant) changed.Add(who);
                if (Handled.Count < 1000) Handled.Add($"{who}:{q.ReqId}:{q.Kind}:{reply.Reason}");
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

        static ActionReply Handle(byte who, ActionRequest q)
        {
            if (!_banks.TryGetValue(who, out var bank)) return new ActionReply(q.LevelSeq, q.ReqId, Reason.Stale, q.EntityId);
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
            // A vase card is named by its number; any other card is the player's own packet.
            var belt = HostDrops.Deal != null && (q.Kind == ActionKind.Take || q.EntityId != 0) ? HostDrops.Deal : HostBelt.Deal;
            try { return PlayRules.Handle(bank, _board, q, who, belt); }
            catch (Exception ex)
            {
                MpLog.I.Error(LogCat.ERROR, $"play: request {q.ReqId} of player {who} threw: {ex}");
                return new ActionReply(q.LevelSeq, q.ReqId, Reason.Refused, q.EntityId);
            }
        }

        static void Begin(HostLevel level)
        {
            _seq = level.Seq;
            _banks.Clear(); _nextPackets.Clear(); _collected.Clear(); _shovelled.Clear(); _gloveReadyAt.Clear(); _hammerAt.Clear(); _byName.Clear(); Handled.Clear(); HeldMax = 0;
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
            MpLog.I.Info(LogCat.LEVEL, $"level {_seq}: play over; {_banks.Count} friend bank(s) forgotten");
            _seq = 0; _banks.Clear(); _nextPackets.Clear(); _collected.Clear(); _shovelled.Clear();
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
                if (target != null)
                {
                    // The game's own upgrade on the target plant, as its click helper does (no new plant).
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
                    }
                    else if (burger != null) { if (!burger.AddStage((PlantType)type)) return false; }
                    else return false;
                    Board.Instance.UseSun(cost);
                    MpLog.I.Info(LogCat.INPUT, $"play: player {owner}'s {(PlantType)type} upgraded the {target.thePlantType} at {row},{col}");
                    return true;
                }
                Plant? p;
                PlacingOwner = (byte)owner;
                try { p = CreatePlant.Instance.SetPlant(col, row, (PlantType)type, null, default, false, true, null); }
                finally { PlacingOwner = 0; }
                if (p == null) return false;   // the game refused; nothing changed
                // Column and mirror levels: the same planting fills the other rows, free, where the game allows it.
                var board = Board.Instance;
                if (board != null)
                    foreach (int other in FusionMP.Core.Play.PlayRules.RuleRows(row, board.rowNum, board.boardTag.isColumn, board.boardTag.isMirror))
                    {
                        // A special upgrade target is only upgraded where it was clicked; it gets no extra plant.
                        if (Occupied(other, col, type) || Special(type, other, col).Supported != null) continue;
                        PlacingOwner = (byte)owner;
                        try
                        {
                            var copy = CreatePlant.Instance.SetPlant(col, other, (PlantType)type, null, default, false, true, null);
                            Face(copy);
                        }
                        finally { PlacingOwner = 0; }
                    }
                if ((int)p.thePlantType != type) MpLog.I.Info(LogCat.INPUT, $"play: player {owner}'s {(PlantType)type} fused into {p.thePlantType} at {row},{col}");
                Board.Instance.UseSun(cost);
                Face(p);
                return true;
            }

            static void Face(Plant? p)
            {
                var tower = p?.TryCast<TowerPlant>();
                if (tower != null && InGameUI.Instance != null) tower.SetTowards(InGameUI.Instance.towards);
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
                var z = CreateZombie.Instance.SetZombie(row, (ZombieType)type, x, false);
                if (z == null) return false;
                b.UseSun(cost);
                MpLog.I.Info(LogCat.INPUT, $"play: player {owner} sends {(ZombieType)type} into row {row} (cost {cost})");
                return true;
            }

            public Reason Hammer(float x, float y, int owner)
            {
                var hammer = UnityEngine.Object.FindObjectOfType<Hammer>();
                if (hammer == null || !hammer.gameObject.activeInHierarchy) return Reason.Unsupported;
                var m = Mouse.Instance;
                if (m == null || m.theItemOnMouse != null || m.theCardOnMouse != null || m.thePlantOnGlove != null) return Reason.Cooling;   // the host is holding something
                if (_hammerAt.TryGetValue(owner, out float last) && Time.time - last < HammerGap) return Reason.Busy;
                _hammerAt[owner] = Time.time;
                // The game's own swing (the damage is inside Hammer.Use, which reads the pointer): the pointer is the
                // friend's spot for this one call (owner 2026-12-03). The host holds nothing, so Use's tidying drops nothing.
                float cd = hammer.CD, full = hammer.fullCD;
                string near = string.Join(" ", UnityEngine.Object.FindObjectsOfType<Zombie>().Select(z => z.GetComponent<Collider2D>()).Where(c => c != null)
                    .Select(c => $"[{c.bounds.min.x:0.00},{c.bounds.min.y:0.00}..{c.bounds.max.x:0.00},{c.bounds.max.y:0.00}]").Take(4));
                if (!HostPointer.At(x, y, () => hammer.Use(m))) return Reason.Unsupported;
                MpLog.I.Info(LogCat.INPUT, $"play: hammer cd {cd:0.##}/{full:0.##} -> {hammer.CD:0.##} avail {hammer.avaliable}; zombie boxes {near}");
                MpLog.I.Info(LogCat.INPUT, $"play: player {owner} hammers at ({x:0.00},{y:0.00})");
                return Reason.Ok;
            }

            public Reason Move(uint id, int row, int col, int owner)
            {
                var src = HostCapture.ObjOf(id)?.TryCast<Plant>();
                if (src == null || _shovelled.Contains(id) || !OnLawn(row, col)) return Reason.Refused;
                var glove = UnityEngine.Object.FindObjectOfType<Glove>();
                if (glove == null || !glove.gameObject.activeInHierarchy) return Reason.Unsupported;
                if (_gloveReadyAt.TryGetValue(owner, out float ready) && Time.time < ready) return Reason.Cooling;
                if (src.thePlantRow == row && src.thePlantColumn == col) return Reason.Unsupported;   // the game's un-fuse path
                var type = src.thePlantType;
                if (!CreatePlant.Instance.CheckBox(col, row, type) && FusesWith(row, col, (int)type) == null) return Reason.Occupied;
                var before = src.Pointer;
                Plant? made;
                PlacingOwner = HostCapture.OwnerOf(id);   // a moved plant stays its placer's
                try { made = CreatePlant.Instance.SetPlant(col, row, type, src, default, false, true, null); }   // as TryToSetPlantByGlove
                finally { PlacingOwner = 0; }
                if (made == null) return Reason.Refused;
                _gloveReadyAt[owner] = Time.time + glove.fullCD;
                MpLog.I.Info(LogCat.INPUT, $"play: player {owner}'s glove: {type} -> {row},{col} " + (made.Pointer == before ? "moved" : $"fused into {made.thePlantType}") + $" (glove ready in {glove.fullCD:0.#} s)");
                return Reason.Ok;
            }

            public bool Remove(uint id)
            {
                if (_shovelled.Contains(id)) return false;   // already shovelled this frame (the object lives until the frame ends)
                var p = HostCapture.ObjOf(id)?.TryCast<Plant>();
                if (p == null) return false;
                _shovelled.Add(id);
                // The game's shovel: Plant.Die(ByShovel). No refund: probe 3b (b) saw none in a normal level (ledgered).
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
