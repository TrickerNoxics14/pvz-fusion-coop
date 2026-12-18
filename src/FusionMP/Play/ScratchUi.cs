using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using FusionMP.Core.Logging;
using FusionMP.Core.Net;
using HarmonyLib;
using Il2Cpp;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace FusionMP.Play
{
    /// <summary>
    /// Scratch Off: one scratch card for everyone (owner 2026-12-06: shared popup). The host's game owns it: it pays, rolls
    /// the prizes and gives the awards. Friends see the same card; their buying, rerolling and finishing are sent to the
    /// host, and scratch strokes go both ways. Main thread.
    /// </summary>
    public static class ScratchUi
    {
        static ScratchOffMenu? _menu;   // the host's open card, or the friend's copy of it
        static ushort _menuId;
        static float _next, _nextStrokes, _since;
        static string _sent = "";
        static bool _replaying, _applying, _failed;
        static bool _copy;   // _menu is our copy of the host's card (we opened it, we close it)
        /// <summary>A scratch card is up on this copy (a friend's pause menu never opens over it).</summary>
        internal static bool CardUp => _menu != null;
        /// <summary>Without these hooks the level is not shared.</summary>
        public static bool HooksOk { get; private set; }
        static float _timeScaleBefore;
        static readonly Dictionary<byte, List<ushort>> _drawn = new Dictionary<byte, List<ushort>>();   // cell -> my strokes not yet sent
        static readonly List<ScratchInput> _waiting = new List<ScratchInput>();   // strokes that came before the card was up
        const float Revealed = 0.1f;   // the game's own line for a scratched cell

        static bool Level195 => (Net.Host?.Level?.Enter ?? Net.Join?.Level.Enter) is { } e && Core.Level.LevelEligibility.ScratchCards(e.LevelType, e.LevelNumber);

        public static void Apply(HarmonyLib.Harmony h, Action<string> failed)
        {
            void Hook(Type type, string method, string? pre, string? post)
            {
                string name = type.Name + "." + method + " (scratch)";
                MethodBase? target = null;
                try { target = AccessTools.Method(type, method); } catch (Exception ex) { MpLog.I.Warn(LogCat.PATCH, "lookup " + name + ": " + ex.Message); }
                HarmonyMethod? Of(string? n) => n == null ? null : new HarmonyMethod(typeof(ScratchUi).GetMethod(n, BindingFlags.Static | BindingFlags.NonPublic));
                if (!Patches.TryPatch(h, target, name, Of(pre), Of(post))) { HooksOk = false; failed(name); }
            }
            HooksOk = true;
            Hook(typeof(SpecialCard), "ClickedEvent", nameof(BuyPre), null);
            Hook(typeof(ScratchOffMenu), "Refresh", nameof(RerollPre), null);
            Hook(typeof(ScratchOffMenu), "CloseMenu", nameof(FinishPre), null);
            Hook(typeof(ScratchCell), "DrawAtUV", null, nameof(DrawPost));
        }

        // ---------------------------------------------------------------- hooks

        /// <summary>A friend's click on a card of the bank buys on the host.</summary>
        static bool BuyPre(SpecialCard __instance)
        {
            var j = Net.Join;
            if (j == null || !Level195) return true;
            try
            {
                var cards = Level.GameCalls.BankCards();
                for (int i = 0, n = 0; cards != null && i < cards.Count; i++)
                {
                    if (cards[i] == null) continue;
                    if (cards[i].Pointer == __instance.Pointer) { Send(ScratchKind.Buy, (byte)n, 0); break; }
                    n++;
                }
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.INPUT, "scratch: buy: " + ex.Message); }
            return false;
        }

        static bool RerollPre(int row)
        {
            if (Net.Join == null || _applying) return true;
            Send(ScratchKind.Reroll, (byte)row, _menuId);
            return false;
        }

        /// <summary>A friend's Finish: with cells left unscratched the game's own check says so and does nothing else; a
        /// finished card is settled by the host only.</summary>
        static bool FinishPre(ScratchOffMenu __instance)
        {
            if (Net.Join == null) return true;
            try
            {
                foreach (var c in Cells(__instance))
                    if (c.Unlocked && c.scratchProgress < Revealed) return true;
                Send(ScratchKind.Finish, 0, _menuId);
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.INPUT, "scratch: finish: " + ex.Message); }
            return false;
        }

        static void DrawPost(ScratchCell __instance, Vector2 uv)
        {
            if (_replaying || _menu == null || Net.Host == null && Net.Join == null) return;
            try
            {
                int i = Cells(_menu).FindIndex(c => c.Pointer == __instance.Pointer);
                if (i < 0 || !__instance.Unlocked) return;
                if (!_drawn.TryGetValue((byte)i, out var list)) _drawn[(byte)i] = list = new List<ushort>();
                if (list.Count >= 2048) return;
                list.Add((ushort)(Mathf.Clamp01(uv.x) * 65535f)); list.Add((ushort)(Mathf.Clamp01(uv.y) * 65535f));
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.INPUT, "scratch: stroke: " + ex.Message); }
        }

        static void Send(ScratchKind kind, byte index, ushort menu)
        {
            var j = Net.Join;
            if (j == null) return;
            j.SendScratch(new ScratchInput(j.Level.Seq, menu, 0, kind, index, Array.Empty<ushort>()));
            MpLog.I.Info(LogCat.INPUT, $"scratch: I ask to {kind} {index}");
        }

        // ---------------------------------------------------------------- every frame

        public static void Frame()
        {
            try
            {
                if (Net.Host != null) HostFrame();
                else if (Net.Join != null) FriendFrame();
                else { if (_copy) Close(); Forget(); }
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, "scratch: " + ex.ToString().Replace((char)10, (char)32)); }
        }

        static void Forget() { _copy = false; _menu = null; _drawn.Clear(); _waiting.Clear(); _sent = ""; _failed = false; }

        static List<ScratchCell> Cells(ScratchOffMenu menu)
        {
            var list = new List<ScratchCell>();
            var cells = menu.cells;
            for (int i = 0; cells != null && i < cells.Count && i < ScratchState.MaxCells; i++) list.Add(cells[i]);
            return list;
        }

        static void HostFrame()
        {
            var h = Net.Host!;
            if (h.Level == null || !h.LevelStarted || Board.Instance == null || !Level195) { h.Scratches.Clear(); Forget(); return; }
            while (h.Scratches.Count > 0)
            {
                var (player, input) = h.Scratches.Dequeue();
                if (input.LevelSeq == h.LevelSeq) HostInput(h, player, input);
            }
            if (Time.unscaledTime >= _nextStrokes) { _nextStrokes = Time.unscaledTime + 0.1f; Flush(h.SendMirror, h.LevelSeq, 0); }
            if (Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 0.2f;
            var open = UnityEngine.Object.FindObjectOfType<ScratchOffMenu>();
            if (open != null && (open.poped || !open.gameObject.activeInHierarchy)) open = null;
            if (open != null && (_menu == null || _menu.Pointer != open.Pointer))
            {
                _menu = open; _menuId++; _drawn.Clear(); _sent = "";
                MpLog.I.Info(LogCat.LEVEL, $"scratch {_menuId}: the host's card {open.level} is open");
            }
            else if (open == null && _menu is not null)   // "== null" is also true of a destroyed card
            {
                _menu = null; _drawn.Clear(); _sent = "";
                h.SendMirror(new ScratchState(h.LevelSeq, _menuId, 0, 0, 0, Array.Empty<(byte, int)>()));
                MpLog.I.Info(LogCat.LEVEL, $"scratch {_menuId}: closed");
            }
            if (_menu == null) return;
            var cells = Cells(_menu).Select(Describe).ToArray();
            var state = new ScratchState(h.LevelSeq, _menuId, (byte)_menu.level, _menu.cost, _menu.firstCost, cells);
            // Who can see it is part of the state, so a friend who arrives late gets the card too.
            string key = $"{_menuId}:{state.Card}:{state.Cost}:{string.Join(",", cells)}:{string.Join(",", h.Players.Select(p => p.Id).Where(h.MirrorsTo))}";
            if (key != _sent) { _sent = key; h.SendMirror(state); }
        }

        static (byte Flags, int Type) Describe(ScratchCell c)
        {
            byte flags = 0; int type = 0;
            if (c.Unlocked) flags |= ScratchState.Unlocked;
            if (c.scratchProgress >= Revealed) flags |= ScratchState.Revealed;
            if (Held<ZombieType>(c, "theZombieType") is int zombie) { flags |= ScratchState.Zombie; type = zombie; }
            else if (Held<PlantType>(c, "thePlantType") is int plant) type = plant;
            else flags |= ScratchState.Empty;
            return (flags, type);
        }

        /// <summary>An optional enum field of a cell. Read by hand: the generated property throws on an empty one, and
        /// boxing an optional gives the bare value (or nothing).</summary>
        static int? Held<T>(ScratchCell cell, string field) where T : unmanaged
        {
            IntPtr f = IL2CPP.GetIl2CppField(Il2CppClassPointerStore<ScratchCell>.NativeClassPtr, field);
            IntPtr boxed = IL2CPP.il2cpp_value_box(Il2CppClassPointerStore<Il2CppSystem.Nullable<T>>.NativeClassPtr, cell.Pointer + (int)IL2CPP.il2cpp_field_get_offset(f));
            return boxed == IntPtr.Zero ? null : Marshal.ReadInt32(IL2CPP.il2cpp_object_unbox(boxed));
        }

        /// <summary>Empties an optional field (the cell's setters leave the other one as it was).</summary>
        static void Drop<T>(ScratchCell cell, string field) where T : unmanaged
        {
            IntPtr f = IL2CPP.GetIl2CppField(Il2CppClassPointerStore<ScratchCell>.NativeClassPtr, field);
            uint align = 0;
            int size = IL2CPP.il2cpp_class_value_size(Il2CppClassPointerStore<Il2CppSystem.Nullable<T>>.NativeClassPtr, ref align);
            for (int i = 0; i < size; i++) Marshal.WriteByte(cell.Pointer + (int)IL2CPP.il2cpp_field_get_offset(f) + i, 0);
        }

        static void HostInput(Core.Session.HostSession h, byte player, ScratchInput input)
        {
            if (input.Kind == ScratchKind.Buy)
            {
                if (_menu != null || UnityEngine.Object.FindObjectOfType<ScratchOffMenu>() != null || Time.timeScale == 0f) return;   // one card at a time, never while paused
                var cards = Level.GameCalls.BankCards();
                for (int i = 0, n = 0; cards != null && i < cards.Count; i++)
                {
                    if (cards[i] == null || n++ != input.Index) continue;
                    var special = cards[i].TryCast<SpecialCard>();
                    if (special == null) return;
                    MpLog.I.Info(LogCat.INPUT, $"scratch: player {player} buys card {input.Index} (sun {Board.Instance.theSun})");
                    special.ClickedEvent();   // the game's own click: it checks the sun and says so itself
                    _next = 0;
                    return;
                }
                return;
            }
            if (_menu == null || input.MenuId != _menuId) return;
            switch (input.Kind)
            {
                case ScratchKind.Stroke:
                    Draw(input);
                    h.SendMirror(input with { Player = player });
                    break;
                case ScratchKind.Reroll:
                    if (input.Index > 3) return;
                    MpLog.I.Info(LogCat.INPUT, $"scratch: player {player} rerolls row {input.Index} (sun {Board.Instance.theSun}, cost {_menu.cost})");
                    _menu.Refresh(input.Index);
                    _next = 0;
                    break;
                case ScratchKind.Finish:
                    MpLog.I.Info(LogCat.INPUT, $"scratch: player {player} finishes the card");
                    Flush(h.SendMirror, h.LevelSeq, 0);
                    // Won cards drop at the pointer: the middle of the lawn, not wherever the host's mouse happens to be.
                    var m = Mouse.Instance;
                    var menu = _menu;
                    if (m == null || !HostPointer.At(m.GetBoxXFromColumn(4), Lawnf.GetBoxYFromRow(2), () => menu.CloseMenu())) menu.CloseMenu();
                    _next = 0;
                    break;
            }
        }

        /// <summary>Someone else's stroke on my card.</summary>
        static void Draw(ScratchInput input)
        {
            var cells = Cells(_menu!);
            if (input.Index >= cells.Count || !cells[input.Index].Unlocked) return;
            var cell = cells[input.Index];
            _replaying = true;
            try
            {
                for (int i = 0; i + 1 < input.Points.Length; i += 2) cell.DrawAtUV(new Vector2(input.Points[i] / 65535f, input.Points[i + 1] / 65535f));
                cell.scratchProgress = cell.GetScratchProgressSync();   // the game measures only on its own button release
            }
            finally { _replaying = false; }
        }

        static void Flush(Action<IMessage> send, uint seq, byte me)
        {
            if (_drawn.Count == 0) return;
            foreach (var (cell, points) in _drawn)
                for (int at = 0; at < points.Count; at += ScratchInput.MaxValues)
                    send(new ScratchInput(seq, _menuId, me, ScratchKind.Stroke, cell, points.Skip(at).Take(ScratchInput.MaxValues).ToArray()));
            _drawn.Clear();
        }

        // ---------------------------------------------------------------- friend

        static void FriendFrame()
        {
            var j = Net.Join!;
            var s = j.Scratch;
            if (s == null || InGameUI.Instance == null || j.Level.Phase != Core.Level.JoinPhase.Started)
            {
                Close(); j.Strokes.Clear(); _waiting.Clear(); _failed = false;
                return;
            }
            while (j.Strokes.Count > 0)
            {
                var stroke = j.Strokes.Dequeue();
                if (stroke.Player != j.MyId && _waiting.Count < 4096) _waiting.Add(stroke);
            }
            if (_failed) return;
            if (_menu != null && s.MenuId != _menuId) Close();
            if (_menu == null)
            {
                _timeScaleBefore = Time.timeScale;
                var pushed = GameAPP.UIManager?.Push(UIType.ScratchOffMenu, false)?.TryCast<ScratchOffMenu>();
                if (pushed == null) { _failed = true; MpLog.I.Warn(LogCat.LEVEL, "scratch: the card did not open here"); return; }
                _menu = pushed; _copy = true; _menuId = s.MenuId; _since = Time.unscaledTime; _sent = ""; _drawn.Clear();
                pushed.firstCost = s.FirstCost;
                pushed.SetLevel(s.Card);   // its own prizes; the host's replace them below
                Level.LevelUi.HideWaiting();
                MpLog.I.Info(LogCat.LEVEL, $"scratch {_menuId}: the host's card {s.Card} is on this screen");
                return;
            }
            if (Time.unscaledTime - _since < 0.3f) return;   // its Start sets its own prices first
            Level.LevelUi.HideWaiting();   // "the host paused" may come after the card
            if (Time.unscaledTime >= _nextStrokes) { _nextStrokes = Time.unscaledTime + 0.1f; Flush(m => j.SendScratch((ScratchInput)m), j.Level.Seq, j.MyId); }
            string key = $"{s.Cost}:{string.Join(",", s.Cells)}";
            if (key != _sent)
            {
                _sent = key;
                _menu.cost = s.Cost;
                // The game writes the price on its reroll buttons only when it rerolls itself.
                foreach (var button in new[] { _menu.refreshButton1, _menu.refreshButton2, _menu.refreshButton3, _menu.refreshButton4 })
                    if (button != null)
                        foreach (var text in button.GetComponentsInChildren<Il2CppTMPro.TMP_Text>(true))
                            text.text = Regex.Replace(text.text ?? "", "[0-9]+", s.Cost.ToString());
                var cells = Cells(_menu);
                for (int i = 0; i < cells.Count && i < s.Cells.Length; i++)
                {
                    var (flags, type) = s.Cells[i];
                    if ((flags & ScratchState.Unlocked) != 0) cells[i].UnlockCell(); else cells[i].LockCell();
                    if ((flags & ScratchState.Zombie) != 0) { Drop<PlantType>(cells[i], "thePlantType"); cells[i].SetZombieType((ZombieType)type); }
                    else if ((flags & ScratchState.Empty) == 0) { Drop<ZombieType>(cells[i], "theZombieType"); cells[i].SetPlantType((PlantType)type); }
                    // Scratched before I got here: uncover it.
                    if ((flags & ScratchState.Revealed) != 0 && cells[i].scratchProgress < Revealed) Uncover(cells[i]);
                }
            }
            int cellCount = Cells(_menu).Count;
            foreach (var stroke in _waiting)
                if (stroke.MenuId == _menuId && stroke.Index < cellCount) Draw(stroke);
            _waiting.Clear();
        }

        static void Uncover(ScratchCell cell)
        {
            _replaying = true;
            try
            {
                for (float x = 0.05f; x < 1f; x += 0.08f)
                    for (float y = 0.05f; y < 1f; y += 0.08f) cell.DrawAtUV(new Vector2(x, y));
                cell.scratchProgress = cell.GetScratchProgressSync();
            }
            finally { _replaying = false; }
        }

        /// <summary>Only our own card is ever popped (as with the vote screen).</summary>
        static void Close()
        {
            if (_menu == null) return;
            var menu = _menu;
            try
            {
                var ui = GameAPP.UIManager;
                if (menu != null && ui != null)
                {
                    int where = VoteUi.InStack(ui, menu);
                    if (where == 1) return;
                    if (where == 2) ui.Pop();
                }
                if (menu != null && menu.gameObject != null) UnityEngine.Object.Destroy(menu.gameObject);
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, "scratch: closing the card: " + ex.Message); }
            _menu = null; _copy = false; _drawn.Clear(); _sent = "";
            if (Net.Join?.Level.Phase == Core.Level.JoinPhase.Started) Time.timeScale = _timeScaleBefore;
            MpLog.I.Info(LogCat.LEVEL, $"scratch {_menuId}: closed here");
        }

        // ---------------------------------------------------------------- test copies

        /// <summary>What a bot sees and does; each action goes through the same method as a click.</summary>
        public static object Bot(string op, int index)
        {
            if (op == "buy")
            {
                var cards = Level.GameCalls.BankCards();
                for (int i = 0, n = 0; cards != null && i < cards.Count; i++)
                    if (cards[i] != null && n++ == index) { cards[i].TryCast<SpecialCard>()?.ClickedEvent(); break; }
            }
            var menu = UnityEngine.Object.FindObjectOfType<ScratchOffMenu>();
            if (menu != null)
            {
                var cells = Cells(menu);
                if (op == "scratch" && index < cells.Count)
                {
                    for (float x = 0.05f; x < 1f; x += 0.1f)
                        for (float y = 0.05f; y < 0.6f; y += 0.1f) cells[index].DrawAtUV(new Vector2(x, y));
                    cells[index].scratchProgress = cells[index].GetScratchProgressSync();
                }
                if (op == "rig")   // the first cells hold one plant, so the card wins packets
                    for (int i = 0; i < index && i < cells.Count; i++) { Drop<ZombieType>(cells[i], "theZombieType"); cells[i].SetPlantType(PlantType.Peashooter); }
                if (op == "reroll") menu.Refresh(index);
                if (op == "finish") menu.CloseMenu();
            }
            menu = UnityEngine.Object.FindObjectOfType<ScratchOffMenu>();
            return new Dictionary<string, object?>
            {
                ["open"] = menu != null,
                ["cost"] = menu?.cost,
                ["sun"] = Board.Instance != null ? Board.Instance.theSun : -1,
                ["cells"] = menu == null ? "" : string.Join(" ", Cells(menu).Select(Describe).Where(d => (d.Flags & ScratchState.Unlocked) != 0)
                    .Select(d => $"{((d.Flags & ScratchState.Zombie) != 0 ? "z" : "")}{d.Type}{((d.Flags & ScratchState.Revealed) != 0 ? "!" : "")}")),
            };
        }
    }
}
