using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using FusionMP.Core.Logging;
using FusionMP.Core.Net;
using FusionMP.Core.Play;
using FusionMP.Mirror;
using Il2Cpp;
using UnityEngine;

namespace FusionMP.Play
{
    /// <summary>
    /// The host's side of the friends' tools (owner 2026-12-09: "make them all functional ... synchronized, but ... make
    /// each player have their own cooldown"). The game's own tool calls run for a friend (Shovel.Use, Wheel.Use, the glove's
    /// SetPlant and StartPlantGloveCooldown, a copy of the hammer: <see cref="HammerSwings"/>); what they would change on
    /// the host's own tool (its recharge, its load, its place) is put back right after, and the friend's own recharge is
    /// kept here per player (<see cref="ToolTimers"/>) and sent to that friend (ToolState). Main thread.
    /// </summary>
    public static class HostTools
    {
        /// <summary>The game's saved state of a plant in a friend's barrow, and the barrow picture the game made of it (kept
        /// hidden on the host's own barrow).</summary>
        public sealed record Load(SavePlantData? Saved, GameObject? Picture);

        static readonly ToolTimers _timers = new ToolTimers();
        static readonly WheelStore<Load> _wheels = new WheelStore<Load>();

        public static ToolTimers Timers => _timers;
        public static int WheelLoads => _wheels.Count;

        /// <summary>The player's own tool (not a hammer swing copy).</summary>
        internal static T? Own<T>() where T : InGameTool
        {
            T? any = null;
            foreach (var t in UnityEngine.Object.FindObjectsOfType<T>())
            {
                if (t == null || !t.enabled) continue;
                if (t.gameObject.activeInHierarchy) return t;
                any ??= t;
            }
            return any;
        }

        // ---------------------------------------------------------------- timers

        /// <summary>The level started or ended: no friend's timer, load or swing is left (a load's plant goes with the level).</summary>
        public static void Reset(string why)
        {
            _timers.Clear();
            foreach (var (p, c) in _wheels.TakeAll())
            {
                MpLog.I.Info(LogCat.INPUT, $"play: player {p}'s wheelbarrow still carried {(PlantType)c.Type} ({why})");
                if (c.Data.Picture != null) UnityEngine.Object.Destroy(c.Data.Picture);
            }
            HammerSwings.Reset();
        }

        /// <summary>Every frame of a running level: each friend's timers move on as the game moves the host's tools (the same
        /// gain: the time, the tool's speed and the game's own extra gain of the tool, UpdateCDTimer); friends who left get
        /// their carried plant back on its cell.</summary>
        public static void Frame(Func<byte, bool> present)
        {
            HammerSwings.Frame();
            // A friend who left gets its load back on the cell, but only while the host's barrow is free: the game's Use
            // would put the host's held barrow down under its hand. Until then the load stays in the store.
            foreach (var (p, c) in _wheels.Gone(present, CanPutBack)) PutBack(p, c);
            if (_timers.Count == 0 || GameAPP.theGameStatus != GameStatus.InGame) return;   // InGameTool.Update: only in game
            float dt = Time.deltaTime;
            if (dt <= 0f) return;
            var board = Board.Instance;
            bool instant = board != null && (Marshal.ReadByte(board.Pointer + 461) != 0 || Marshal.ReadByte(board.Pointer + 583) != 0);   // CDUpdate 013-019
            _timers.Tick((k, cd) => Gain(k, cd, dt), _ => instant);
        }

        static float Gain(ToolKind k, float cd, float dt)
        {
            InGameTool? t = k switch { ToolKind.Glove => Own<Glove>(), ToolKind.Hammer => HammerSwings.Own(), ToolKind.Wheel => Own<Wheel>(), _ => Own<Shovel>() };
            if (t == null) return cd + dt;
            float next = cd + dt * t.coolSpeed;   // CDUpdate 068-076
            float was = t.CD;
            try { t.CD = next; t.UpdateCDTimer(); next = t.CD; }   // the tool's own extra gain (travel upgrades)
            finally { t.CD = was; }
            return next;
        }

        /// <summary>The game started this friend's recharge of a tool: kept, and told to that friend.</summary>
        public static void StartTool(byte owner, ToolKind tool, float fullCd, float cd)
        {
            _timers.Start(owner, tool, fullCd, cd);
            Tell(owner, tool);
        }

        /// <summary>This friend's own state of a tool, to that friend: its recharge (ready = full) and its barrow's load.</summary>
        public static void Tell(byte owner, ToolKind tool)
        {
            var h = Net.Host;
            if (h == null || h.Level == null) return;
            float cd, full;
            if (!_timers.TryGet(owner, tool, out cd, out full))
            {
                InGameTool? t = tool switch { ToolKind.Glove => Own<Glove>(), ToolKind.Hammer => HammerSwings.Own(), ToolKind.Wheel => Own<Wheel>(), _ => Own<Shovel>() };
                full = t != null ? Math.Max(0f, t.fullCD) : 0f; cd = full;
            }
            int carried = tool == ToolKind.Wheel && _wheels.TryGet(owner, out var c) ? c.Type : -1;
            h.SendTools(owner, new ToolState(h.LevelSeq, tool, full, Math.Max(0f, cd), carried));
        }

        // ---------------------------------------------------------------- the glove

        /// <summary>The game's own glove recharge for a moved plant of this type (Mouse.StartPlantGloveCooldown: the board mode
        /// without it, the type's time, the partial start for puffs, pots, lilies and flying plants), read from the host's
        /// glove and the host's own recharge put back. Null: no recharge in this mode.</summary>
        public static (float Full, float Cd)? GloveCooldown(PlantType type)
        {
            var g = Glove.Instance ?? Own<Glove>();
            if (g == null) return null;
            float cd = g.CD, full = g.fullCD; bool ready = g.avaliable;
            try
            {
                g.CD = -1f;   // StartPlantGloveCooldown writes 0 or a share of the full time; -1 left = it skipped (Board +595)
                Mouse.StartPlantGloveCooldown(type);
                return g.CD == -1f ? null : (g.fullCD, Math.Max(0f, g.CD));
            }
            finally { g.CD = cd; g.fullCD = full; g.avaliable = ready; }
        }

        /// <summary>Runs a game call that may start the host's own glove recharge for a friend (the chess move), puts the host's
        /// glove back, and returns the recharge the call started (null: none).</summary>
        public static (float Full, float Cd)? WithGloveKept(Action call)
        {
            var g = Glove.Instance ?? Own<Glove>();
            if (g == null) { call(); return null; }
            float cd = g.CD, full = g.fullCD; bool ready = g.avaliable;
            try
            {
                g.CD = -1f;
                call();
                return g.CD == -1f ? null : (g.fullCD, Math.Max(0f, g.CD));
            }
            finally { g.CD = cd; g.fullCD = full; g.avaliable = ready; }
        }

        // ---------------------------------------------------------------- the shovel

        /// <summary>The game's own shovel (Shovel.Use: its gates, the garden, the refunds) for a friend on this plant: the
        /// pointer on the plant for that one call, the host's hand and shovel as they were afterwards. Null when the game's
        /// shovel cannot be used here (no shovel, the host holds it, no ray hits the plant); true when a plant went.</summary>
        public static bool? Shovel(Plant p)
        {
            var shovel = Own<Shovel>();
            var m = Mouse.Instance;
            if (shovel == null || m == null || !shovel.gameObject.activeInHierarchy || !MouseHand.Borrowable(m, shovel)) return null;
            var hand = MouseHand.Save(m);
            try
            {
                m.theMouseRow = p.thePlantRow; m.theMouseColumn = p.thePlantColumn;
                if (!HostPlay.SetMouseAt(m, PlantPoint(p))) return null;
                var hit = Ids(m.GetPlantsOnMouse());
                if (!HostCapture.TryId(p.Pointer, out uint want) || !hit.Contains(want)) return null;
                if (HeldByHost(m, hit)) return false;   // the host's glove holds one of them: the game keeps it
                shovel.PickUp(); shovel.Use(m);   // Use puts the shovel back in its slot first (Shovel.txt 053)
                var gone = hit.Where(id => HostCapture.ObjOf(id) == null).ToList();
                foreach (var id in gone) HostPlay.Gone(id);   // gone this frame: nothing else may act on it
                return gone.Count > 0;
            }
            finally { hand.Restore(m); if (shovel.isPickUp) shovel.PutDown(); }
        }

        /// <summary>Where a click hits a plant (the plant's body above its feet; HostPlay.Wheel's ray, seen working 2026-12-09).</summary>
        static Vector2 PlantPoint(Plant p) => (Vector2)p.transform.position + new Vector2(0f, 0.4f);

        /// <summary>One of these plants is referenced by the host's hand (its glove, its cannon aim).</summary>
        static bool HeldByHost(Mouse m, List<uint> ids) => ids.Any(x => MouseHand.HoldsPlant(m, HostCapture.ObjOf(x)?.TryCast<Plant>()));

        static List<uint> Ids(Il2CppSystem.Collections.Generic.List<Plant>? l)
        {
            var r = new List<uint>();
            if (l != null) for (int i = 0; i < l.Count; i++) if (l[i] != null && HostCapture.TryId(l[i].Pointer, out uint id)) r.Add(id);
            return r;
        }

        // ---------------------------------------------------------------- the wheelbarrow

        /// <summary>The host's barrow as it is: its load, its picture, its recharge, its place.</summary>
        readonly struct BarrowKept
        {
            readonly PlantType _type; readonly SavePlantData? _saved; readonly GameObject? _picture;
            readonly float _cd, _full; readonly bool _ready, _picked;
            public BarrowKept(Wheel w) { _type = w.thePlantType; _saved = w.savedData; _picture = w.plant; _cd = w.CD; _full = w.fullCD; _ready = w.avaliable; _picked = w.isPickUp; }
            public void Restore(Wheel w)
            {
                w.thePlantType = _type; w.savedData = _saved; w.plant = _picture; w.CD = _cd; w.fullCD = _full; w.avaliable = _ready;
                if (w.isPickUp && !_picked) w.PutDown();
                else if (!w.isPickUp && _picked) w.PickUp();   // Use put the host's held barrow down first (Wheel.txt 066)
            }
        }

        /// <summary>First use for a friend: the game's Wheel.Use lifts the plant into that friend's own barrow (the plant
        /// dies on the host, so it leaves every lawn; the barrow's picture is kept hidden for the set-down).</summary>
        public static Reason WheelLoad(Plant src, uint id, int owner)
        {
            var wheel = Own<Wheel>();
            var m = Mouse.Instance;
            if (wheel == null || m == null || !wheel.gameObject.activeInHierarchy) return Reason.Unsupported;
            if (_wheels.Loaded((byte)owner)) return Reason.Refused;   // its barrow carries one already
            if (!MouseHand.Borrowable(m, wheel) || MouseHand.HoldsPlant(m, src)) return Reason.HostBusy;
            int fromRow = src.thePlantRow, fromCol = src.thePlantColumn;
            WheelCarry<Load>? other = null;   // the game lifted another plant of the cell than the friend's
            var hand = MouseHand.Save(m);
            var kept = new BarrowKept(wheel);
            try
            {
                wheel.thePlantType = PlantType.Nothing; wheel.savedData = null; wheel.plant = null;
                m.theMouseRow = fromRow; m.theMouseColumn = fromCol;
                if (!HostPlay.SetMouseAt(m, PlantPoint(src))) return Reason.Unsupported;
                var hit = Ids(m.GetPlantsOnMouse());
                if (HeldByHost(m, hit)) return Reason.HostBusy;   // the host's glove holds one of them
                var owners = hit.Distinct().ToDictionary(x => x, x => HostCapture.OwnerOf(x));
                wheel.PickUp(); wheel.Use(m);   // the game's own lift: its filter, the saved state, the plant's death, the picture
                if (wheel.thePlantType == PlantType.Nothing)
                {
                    MpLog.I.Warn(LogCat.INPUT, $"play: player {owner}'s wheelbarrow took no plant at {fromRow},{fromCol}");
                    return Reason.Refused;
                }
                var carried = wheel.thePlantType;
                var picture = wheel.plant;
                if (picture != null) picture.SetActive(false);   // the friend's load, not the host's: not on the host's barrow
                uint taken = owners.Keys.FirstOrDefault(x => HostCapture.ObjOf(x) == null);
                byte placer = taken != 0 ? owners[taken] : (byte)0;
                var load = new WheelCarry<Load>((int)carried, fromRow, fromCol, placer, new Load(wheel.savedData, picture));
                if (taken != 0) HostPlay.Gone(taken);
                if (taken != id)
                {
                    // A stacked cell (a pumpkin, a pot, a lily ...): the host's ray and the game's filter chose another plant
                    // than the one the friend's copy lifted. It goes back on its cell below (the host's barrow restored first).
                    MpLog.I.Warn(LogCat.INPUT, $"play: player {owner}'s wheelbarrow: the game lifted {carried} (id {taken}), not plant {id}, at {fromRow},{fromCol}; it goes back");
                    other = load;
                }
                else
                {
                    _wheels.Load((byte)owner, load);
                    MpLog.I.Info(LogCat.INPUT, $"play: player {owner}'s wheelbarrow lifted {carried} at {fromRow},{fromCol} (placed by {placer})");
                }
            }
            finally { kept.Restore(wheel); hand.Restore(m); }
            if (other != null)
            {
                if (SetDown(wheel, m, other, fromRow, fromCol).Placed) return Reason.Refused;
                // It could not go back: rather than lose it, it is this friend's load (the friend's copy is told what it carries).
                MpLog.I.Error(LogCat.INPUT, $"play: {(PlantType)other.Type} could not go back on {fromRow},{fromCol}; it stays in player {owner}'s wheelbarrow");
                _wheels.Load((byte)owner, other);
            }
            Tell((byte)owner, ToolKind.Wheel);
            return Reason.Ok;
        }

        /// <summary>Second use for a friend: the game's Wheel.Use sets that friend's load down on the cell (its SetPlant, the
        /// saved state loaded into the new plant, the recharge: the friend's own).</summary>
        public static Reason WheelUnload(int row, int col, int owner)
        {
            if (!_wheels.TryGet((byte)owner, out var c)) return Reason.Refused;
            var wheel = Own<Wheel>();
            var m = Mouse.Instance;
            if (wheel == null || m == null || !wheel.gameObject.activeInHierarchy) return Reason.Unsupported;
            if (!MouseHand.Borrowable(m, wheel)) return Reason.HostBusy;
            var (placed, full, cd) = SetDown(wheel, m, c, row, col);
            if (!placed) return Reason.Occupied;   // the game kept it in the barrow
            _wheels.Unload((byte)owner);
            MpLog.I.Info(LogCat.INPUT, $"play: player {owner}'s wheelbarrow: {(PlantType)c.Type} {c.FromRow},{c.FromCol} -> {row},{col}");
            StartTool((byte)owner, ToolKind.Wheel, full, cd);
            return Reason.Ok;
        }

        static (bool Placed, float Full, float Cd) SetDown(Wheel wheel, Mouse m, WheelCarry<Load> c, int row, int col)
        {
            var hand = MouseHand.Save(m);
            var kept = new BarrowKept(wheel);
            try
            {
                wheel.thePlantType = (PlantType)c.Type; wheel.savedData = c.Data.Saved; wheel.plant = c.Data.Picture;
                m.theMouseRow = row; m.theMouseColumn = col;
                if (!HostPlay.SetMouseAt(m, new Vector2(m.GetBoxXFromColumn(col), m.GetBoxYFromRow(row) + 0.4f))) return (false, 0f, 0f);
                HostPlay.PlacingOwner = c.Placer;
                wheel.PickUp(); wheel.Use(m);
                bool placed = wheel.thePlantType == PlantType.Nothing;
                return (placed, wheel.fullCD, wheel.CD);   // on a set-down the game set CD 0 and its full time (travel upgrade)
            }
            finally { HostPlay.PlacingOwner = 0; kept.Restore(wheel); hand.Restore(m); }
        }

        /// <summary>The host's barrow can serve a put-back now (it is not in the host's hand; Hover Garden: the hand is empty).
        /// No barrow or mouse: <see cref="PutBack"/> says the load is lost, as there is no game path for it.</summary>
        static bool CanPutBack()
        {
            var wheel = Own<Wheel>();
            var m = Mouse.Instance;
            return wheel == null || m == null || MouseHand.Borrowable(m, wheel);
        }

        /// <summary>A friend left the level carrying a plant: it goes back on the cell it came from.</summary>
        static void PutBack(byte player, WheelCarry<Load> c)
        {
            var wheel = Own<Wheel>();
            var m = Mouse.Instance;
            bool placed = false;
            try { if (wheel != null && m != null) placed = SetDown(wheel, m, c, c.FromRow, c.FromCol).Placed; }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, $"play: put back player {player}'s wheelbarrow load: {ex}"); }
            if (!placed)
            {
                MpLog.I.Error(LogCat.INPUT, $"play: player {player} left carrying {(PlantType)c.Type}; it could not go back on {c.FromRow},{c.FromCol} (lost)");
                if (c.Data.Picture != null) UnityEngine.Object.Destroy(c.Data.Picture);
            }
            else MpLog.I.Info(LogCat.INPUT, $"play: player {player} left carrying {(PlantType)c.Type}; put back on {c.FromRow},{c.FromCol}");
        }

        // ---------------------------------------------------------------- the hammer

        /// <summary>A friend's swing (<see cref="HammerSwings"/>): a copy of the host's hammer swings at the spot.</summary>
        public static Reason Hammer(float x, float y, int owner)
        {
            var hammer = HammerSwings.Own();
            var m = Mouse.Instance;
            if (hammer == null || m == null || !hammer.gameObject.activeInHierarchy) return Reason.Unsupported;
            if (!MouseHand.Borrowable(m, null)) return Reason.HostBusy;
            if (HammerSwings.Swinging((byte)owner)) return Reason.HostBusy;   // its last swing is still in the air: it waits
            return HammerSwings.HostSwing(hammer, m, (byte)owner, x, y) ? Reason.Ok : Reason.Unsupported;
        }
    }
}
