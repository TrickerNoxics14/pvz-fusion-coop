using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using FusionMP.Core.Logging;
using HarmonyLib;
using Il2Cpp;
using UnityEngine;

namespace FusionMP.Play
{
    /// <summary>
    /// Plan 3b Task 1 (test copies only, log-only): which game methods a local plant, shovel and sun click goes through, in
    /// what order, and what they change (the card's CD, the sun), so the host can make the same calls for a friend. Also an
    /// injected click: the copy's own Input reports a given mouse position and a left press for one frame, so a bot drives
    /// the game's real click path without the owner's mouse.
    /// </summary>
    public static class PlayProbe
    {
        static readonly Dictionary<string, int> _calls = new Dictionary<string, int>();
        const int LogFirst = 40;

        /// <summary>Startup: only remembers Harmony. The hooks go in later, from <see cref="Frame"/>: applied during startup
        /// (the game still loading its first scene) the last batch of hooks crashed or hung the runtime in 5 of 9 launches
        /// (2026-12-03), while the same hooks applied in a running frame are fine.</summary>
        public static void Apply(HarmonyLib.Harmony h) => _harmony = h;

        static bool _applied;

        /// <summary>No probe hooks: only remembers Harmony so a bot's injected click can hook Unity Input.</summary>
        public static void ApplyInputOnly(HarmonyLib.Harmony h) { _harmony = h; _applied = true; }

        /// <summary>Every frame (test copies): applies the probe hooks once, at frame 30 (main menu up, main thread).</summary>
        public static void Frame()
        {
            if (_applied || _harmony == null || Time.frameCount < 30) return;
            _applied = true;
            MpLog.I.Info(LogCat.PATCH, $"play probe: applying hooks at frame {Time.frameCount}");
            ApplyNow(_harmony);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ApplyNow(HarmonyLib.Harmony h)
        {
            var failed = new List<string>();
            void Hook(Type t, string m, string? pre, string? post, Type[]? args = null)
            {
                string name = t.Name + "." + m + " (play probe)";
                MethodBase? target = null;
                try { target = args == null ? AccessTools.Method(t, m) : AccessTools.Method(t, m, args); } catch (Exception ex) { MpLog.I.Warn(LogCat.PATCH, "lookup " + name + ": " + ex.Message); }
                HarmonyMethod? Hm(string? n) => n == null ? null : new HarmonyMethod(typeof(PlayProbe).GetMethod(n, BindingFlags.Static | BindingFlags.NonPublic));
                if (!Patches.TryPatch(h, target, name, Hm(pre), Hm(post), exclusive: true)) failed.Add(name);
            }
            // The click path, in order of the research (Mouse.Update -> MouseClick -> LeftClick* -> ...).
            foreach (var m in new[] { "MouseClick", "LeftClickWithNothing", "LeftClickWithSomeThing", "PutDownItem", "TryToSetPlantByCard" })
                Hook(typeof(Mouse), m, nameof(MousePre), null);
            Hook(typeof(Mouse), "ClickCard", nameof(ClickCardPre), nameof(ClickCardPost));
            Hook(typeof(Mouse), "CreatePlantOnMouse", nameof(Plain), null);
            Hook(typeof(Shovel), "Use", nameof(Plain), null);
            Hook(typeof(Shovel), "OnClick", nameof(Plain), null);
            Hook(typeof(Shovel), "PayBackSun", nameof(Plain), null);
            Hook(typeof(CoinSun), "SetTarget", nameof(Plain), null);
            Hook(typeof(CoinSun), "MoveToPosition", nameof(CoinOnce), null);
            Hook(typeof(CoinMoney), "MoveToPosition", nameof(CoinOnce), null);
            // Board.GetSun / UseSun: already hooked (and logged) by the mirror probe; a second hook on them is not needed.
            // Fusion (3c probe): which of these a local fusion click runs, in what order, with what.
            Hook(typeof(CreatePlant), "CheckMix", nameof(MixPre), nameof(MixPost));
            Hook(typeof(CreatePlant), "MixFail", nameof(MixPre), nameof(MixPost));
            Hook(typeof(CreatePlant), "MixEvent", nameof(MixPre), null);
            // Not Plant.OnMix: its native code is shared with a method the game calls every frame (it "ran" at frame 30 on
            // the main menu), so the hook fired with foreign arguments and crashed both copies (2026-12-03 04:16-04:19).
            Hook(typeof(CreatePlant), "CheckBox", nameof(MixPre), nameof(MixPost));
            Hook(typeof(Mouse), "TryToSetZombieByCard", nameof(MixPre), null);
            // Hammer probe (3f).
            Hook(typeof(Hammer), "Use", nameof(MixPre), null);
            Hook(typeof(Hammer), "CrushZombie", nameof(MixPre), null);
            Hook(typeof(Hammer), "AnimCrush", nameof(CrushPre), null);
            Hook(typeof(Hammer), "EffectZombie", nameof(MixPre), null);
            Hook(typeof(Mouse), "HammerClick", nameof(MixPre), nameof(MixPost));
            // Glove probe: pick, place, cooldown.
            Hook(typeof(Mouse), "TryToPickPlant", nameof(PickPre), nameof(PickPost));
            Hook(typeof(Mouse), "GetPlantsOnMouse", null, nameof(OnMousePost));
            Hook(typeof(Mouse), "TryToSetPlantByGlove", nameof(MixPre), null);
            Hook(typeof(InGameTool), "ResolveCooldown", nameof(MixPre), nameof(MixPost));
            // Stage 3d probe: special placing, stacked-cell shovel, un-fuse.
            Hook(typeof(Mouse), "TrySubmarinePlant", nameof(MixPre), nameof(MixPost));
            Hook(typeof(Mouse), "TryHamburgerPlant", nameof(MixPre), nameof(MixPost));
            Hook(typeof(Mouse), "TryRepairPlant", nameof(MixPre), nameof(MixPost));
            Hook(typeof(Hamburger), "AddStage", nameof(MixPre), nameof(MixPost));
            Hook(typeof(SuperMachineNut), "Summon", nameof(MixPre), null);
            Hook(typeof(Mouse), "DisassemblePlant", nameof(MixPre), nameof(MixPost));
            Hook(typeof(Lawnf), "SetDroppedCard", nameof(MixPre), nameof(MixPost));
            // Injected clicks: hooked later still, on the first click (EnsureInputHooks).
            MpLog.I.Info(LogCat.PATCH, "play probe hooks applied" + (failed.Count > 0 ? "; failed: " + string.Join(", ", failed) : ""));
            LogShowText();
        }

        static int Count(string n) { lock (_calls) { _calls.TryGetValue(n, out int c); _calls[n] = ++c; return c; } }

        static string Where() => $"frame {Time.frameCount} sun {(Board.Instance != null ? Board.Instance.theSun : -1)}";

        static void MousePre(Mouse __instance, MethodBase __originalMethod)
        {
            try
            {
                string n = "Mouse." + __originalMethod.Name;
                if (Count(n) > LogFirst && __originalMethod.Name == "MouseClick" && !Input.GetMouseButtonDown(0)) return;
                if (__originalMethod.Name == "MouseClick" && !Input.GetMouseButtonDown(0) && !Input.GetMouseButtonDown(1)) return;   // every frame otherwise
                var card = __instance.theCardOnMouse;
                MpLog.I.Info(LogCat.STATE, $"play probe {n}: row {__instance.theMouseRow} col {__instance.theMouseColumn} plantOnMouse {(int)__instance.thePlantTypeOnMouse} "
                    + $"card {(card == null ? "none" : $"{(int)card.theSeedType} cost {card.theSeedCost} CD {card.CD:0.00}/{card.fullCD:0.00}")} {Where()}");
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "play probe mouse: " + ex.Message); }
        }

        static void ClickCardPre(CardUI card, out float __state)
        {
            __state = card != null ? card.CD : -1;
            try { MpLog.I.Info(LogCat.STATE, $"play probe Mouse.ClickCard pre: card {(card == null ? "null" : $"{(int)card.theSeedType} extra {card.isExtra} cost {card.theSeedCost} CD {card.CD:0.00}/{card.fullCD:0.00} uses {card.usedTimes}/{card.maxUsedTimes}")} {Where()}"); }
            catch { }
        }

        static void ClickCardPost(CardUI card, bool __result, float __state)
        {
            try { MpLog.I.Info(LogCat.STATE, $"play probe Mouse.ClickCard post: result {__result} CD {__state:0.00} -> {(card == null ? -1 : card.CD):0.00} {Where()}"); }
            catch { }
        }

        static void Plain(MethodBase __originalMethod, object[] __args)
        {
            string n = __originalMethod.DeclaringType?.Name + "." + __originalMethod.Name;
            if (Count(n) > LogFirst) return;
            MpLog.I.Info(LogCat.STATE, $"play probe {n}({string.Join(", ", (__args ?? Array.Empty<object>()).Select(a => a?.ToString() ?? "null"))}) {Where()}");
        }

        // CheckBox runs every frame under the preview while a card is held: logged only inside a click frame.
        static int _clickLogFrame = -1;
        static string Arg(object? a) => a switch { null => "null", Plant p => $"{p.thePlantType}@{p.thePlantRow},{p.thePlantColumn}", _ => a.ToString() ?? "?" };

        static readonly HashSet<string> _entered = new HashSet<string>();

        static void MixPre(MethodBase __originalMethod, object[] __args)
        {
            try
            {
                string n = __originalMethod.DeclaringType?.Name + "." + __originalMethod.Name;
                // Crash hunt (3c probe: both copies died right after these hooks went in): first entry on disk at once.
                if (_entered.Add(n)) { MpLog.I.Info(LogCat.STATE, $"play probe: first call of {n} at frame {Time.frameCount}"); MpLog.I.Flush(); }
                bool everyFrame = __originalMethod.Name == "CheckBox";
                if (everyFrame && Time.frameCount != _pressFrame && Time.frameCount != _clickLogFrame) return;
                if (Count(n) > 200) return;
                MpLog.I.Info(LogCat.STATE, $"play probe {n}({string.Join(", ", (__args ?? Array.Empty<object>()).Select(Arg))}) {Where()}"
                    + (everyFrame ? "" : "\n" + string.Join("\n", Environment.StackTrace.Split('\n').Where(l => l.Contains("Il2Cpp") || l.Contains("FusionMP")).Take(8))));
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "play probe mix: " + ex.Message); }
        }

        static void CrushPre(Hammer __instance)
        {
            try
            {
                var cam = Camera.main; var w = cam != null ? cam.ScreenToWorldPoint(Input.mousePosition) : default;
                var p = __instance.transform.position;
                var zs = string.Join(" ", UnityEngine.Object.FindObjectsOfType<Zombie>().Select(z => { var c = z.GetComponent<Collider2D>(); return c == null ? "?" : $"[{c.bounds.min.x:0.00},{c.bounds.min.y:0.00}..{c.bounds.max.x:0.00},{c.bounds.max.y:0.00} hp {z.theHealth:0} at {z.transform.position.x:0.00},{z.transform.position.y:0.00}]"; }).Take(3));
                MpLog.I.Info(LogCat.STATE, $"play probe AnimCrush: hammer at ({p.x:0.00},{p.y:0.00}) mouse ({w.x:0.00},{w.y:0.00}) parent {__instance.transform.parent?.name} zombies {zs}");
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "play probe crush: " + ex.Message); }
        }

        static void PickPre(Mouse __instance)
        {
            try
            {
                var item = __instance.theItemOnMouse;
                var tool = item == null ? null : item.GetComponent<InGameTool>();
                var gl = tool == null ? null : tool.TryCast<Glove>();
                MpLog.I.Info(LogCat.STATE, $"play probe before pick: item {(item == null ? "none" : item.name)} tool {(tool == null ? "none" : tool.GetIl2CppType().Name)} glove {(gl != null)} avail {(tool != null && tool.avaliable)} cell {__instance.theMouseRow},{__instance.theMouseColumn}");
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "play probe pre-pick: " + ex.Message); }
        }

        static void PickPost(Mouse __instance)
        {
            try
            {
                var p = __instance.thePlantOnGlove;
                MpLog.I.Info(LogCat.STATE, $"play probe after pick: onGlove {(p == null ? "none" : $"{p.thePlantType}@{p.thePlantRow},{p.thePlantColumn}")} typeOnMouse {(int)__instance.thePlantTypeOnMouse} itemOnMouse {(__instance.theItemOnMouse == null ? "none" : __instance.theItemOnMouse.name)}");
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "play probe pick: " + ex.Message); }
        }

        static void OnMousePost(Il2CppSystem.Collections.Generic.List<Plant> __result)
        {
            try
            {
                var cam = Camera.main; var w = cam != null ? cam.ScreenToWorldPoint(Input.mousePosition) : default;
                MpLog.I.Info(LogCat.STATE, $"play probe GetPlantsOnMouse at ({w.x:0.00},{w.y:0.00}) -> {(__result == null ? -1 : __result.Count)}");
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "play probe plants on mouse: " + ex.Message); }
        }

        static void MixPost(MethodBase __originalMethod, object __result)
        {
            try
            {
                bool everyFrame = __originalMethod.Name == "CheckBox";
                if (everyFrame && Time.frameCount != _pressFrame && Time.frameCount != _clickLogFrame) return;
                MpLog.I.Info(LogCat.STATE, $"play probe {__originalMethod.DeclaringType?.Name}.{__originalMethod.Name} -> {Arg(__result)}");
            }
            catch { }
        }

        /// <summary>The plants on a cell in the game's own order (Lawnf.Get1x1Plants), for the stacked-shovel probe.</summary>
        public static Dictionary<string, object?> Cell(int row, int col)
        {
            var list = new List<object?>();
            var ps = Lawnf.Get1x1Plants(col, row);
            if (ps != null)
                for (int i = 0; i < ps.Count; i++)
                {
                    var p = ps[i];
                    if (p == null) { list.Add(null); continue; }
                    list.Add(new Dictionary<string, object?> { ["type"] = (int)p.thePlantType, ["name"] = p.thePlantType.ToString(), ["hp"] = p.thePlantHealth,
                        ["max"] = p.thePlantMaxHealth, ["status"] = (int)p.theStatus });
                }
            int dropped = 0;
            try { dropped = UnityEngine.Object.FindObjectsOfType<DroppedCard>().Length; } catch { }
            return new Dictionary<string, object?> { ["plants"] = list, ["droppedCards"] = dropped, ["sun"] = Board.Instance != null ? Board.Instance.theSun : -1 };
        }

        /// <summary>Bot "plant-point": a world point where a real click on this cell reaches a plant the way the game looks for
        /// one (Mouse.GetPlantsOnMouse: Physics2D.RaycastAll at the pointer). The tile's box point can miss a plant's
        /// collider (tools run 2026-12-09: the host's own shovel and glove picked nothing there), so the plant's own collider
        /// centre, its body above its feet and its feet are tried in turn; "hit" says whether one of them is hit.</summary>
        public static Dictionary<string, object?> PlantPoint(int row, int col)
        {
            var m = Mouse.Instance;
            var cell = HostPlay.CellPlants(row, col);
            var tried = new List<object?>();
            foreach (var p in Enumerable.Reverse(cell))
            {
                if (p == null) continue;
                var c = p.GetComponent<Collider2D>();
                var pos = (Vector2)p.transform.position;
                var points = new List<Vector2>();
                if (c != null) points.Add(c.bounds.center);
                points.Add(pos + new Vector2(0f, 0.4f));
                points.Add(pos);
                foreach (var at in points)
                {
                    bool hit = false;
                    var hits = Physics2D.RaycastAll(at, Vector2.zero);
                    if (hits != null)
                        for (int i = 0; i < hits.Length && !hit; i++)
                        {
                            var hc = hits[i].collider;
                            var hp = hc != null ? hc.GetComponent<Plant>() : null;
                            hit = hp != null && hp.Pointer == p.Pointer;
                        }
                    tried.Add($"{p.thePlantType}@({at.x:0.00},{at.y:0.00})={(hit ? "hit" : "miss")}");
                    if (hit)
                        return new Dictionary<string, object?> { ["x"] = at.x, ["y"] = at.y, ["hit"] = true, ["type"] = (int)p.thePlantType, ["tried"] = tried };
                }
            }
            float bx = m != null ? m.GetBoxXFromColumn(col) : 0f, by = m != null ? m.GetBoxYFromRow(row) : 0f;
            return new Dictionary<string, object?> { ["x"] = bx, ["y"] = by, ["hit"] = false, ["plants"] = cell.Count, ["tried"] = tried };
        }

        /// <summary>Host only, test copies: turns the column rule (one planting fills the whole column) on or off on this
        /// level, to test the friend's column copies on a lawn of choice (2026-12-08).</summary>
        public static Dictionary<string, object?> Column(bool on)
        {
            var b = Board.Instance ?? throw new InvalidOperationException("no board");
            var tag = b.boardTag;
            tag.isColumn = on;
            b.boardTag = tag;
            return new Dictionary<string, object?> { ["isColumn"] = b.boardTag.isColumn };
        }

        /// <summary>Host only, test copies: sets the health of the plant of this type at a cell (a worn pumpkin for the
        /// Pumpkin repair test, 2026-12-08).</summary>
        public static Dictionary<string, object?> Hurt(int row, int col, int type, int hp)
        {
            var ps = Lawnf.Get1x1Plants(col, row);
            Plant? hit = null;
            if (ps != null) for (int i = 0; i < ps.Count; i++) if (ps[i] != null && (int)ps[i].thePlantType == type) hit = ps[i];
            if (hit == null) throw new InvalidOperationException($"no plant {type} at {row},{col}");
            hit.thePlantHealth = hp;
            return Cell(row, col);
        }

        /// <summary>Host only, test copies: the game's un-fuse on the plant at a cell (Mouse.DisassemblePlant, not forced).</summary>
        public static Dictionary<string, object?> Disassemble(int row, int col)
        {
            var ps = Lawnf.Get1x1Plants(col, row);
            if (ps == null || ps.Count == 0) throw new InvalidOperationException($"no plant at {row},{col}");
            var p = ps[0];
            bool ok = Mouse.Instance.DisassemblePlant(p, false);
            return new Dictionary<string, object?> { ["ok"] = ok, ["was"] = p.thePlantType.ToString(), ["after"] = Cell(row, col) };
        }

        /// <summary>Host probe: the game's move call as TryToSetPlantByGlove makes it (SetPlant with the held plant as target).</summary>
        public static Dictionary<string, object?> GloveMove(int row, int col, int toRow, int toCol)
        {
            var ps = HostPlay.CellPlants(row, col);
            if (ps.Count == 0) throw new InvalidOperationException($"no plant at {row},{col}");
            var src = ps[ps.Count - 1];
            var before = src.Pointer;
            var made = CreatePlant.Instance.SetPlant(toCol, toRow, src.thePlantType, src, default, false, true, null);
            return new Dictionary<string, object?>
            {
                ["made"] = made == null ? null : made.thePlantType.ToString(), ["sameObject"] = made != null && made.Pointer == before,
                ["sourceGone"] = src == null, ["sourceCell"] = src == null ? null : $"{src.thePlantRow},{src.thePlantColumn}",
                ["from"] = Cell(row, col), ["to"] = Cell(toRow, toCol),
            };
        }

        /// <summary>Recipes among these plants (MixData.TryGetMix, both orders), for the fusion probe.</summary>
        public static Dictionary<string, object?> MixesTo(int result)
        {
            var all = ((PlantType[])Enum.GetValues(typeof(PlantType))).Distinct().ToArray();
            var list = new List<object?>();
            foreach (var a in all)
                foreach (var b in all)
                {
                    if (list.Count >= 8) break;
                    PlantType c = default;
                    bool ok = false;
                    try { ok = MixData.TryGetMix(a, b, out c, false); } catch { }
                    if (ok && (int)c == result) list.Add(new Dictionary<string, object?> { ["a"] = (int)a, ["b"] = (int)b, ["names"] = $"{a}+{b}={c}" });
                }
            return new Dictionary<string, object?> { ["mixes"] = list };
        }

        /// <summary>The plants the game's travel limit refuses right now (asks the game's own check).</summary>
        public static Dictionary<string, object?> TravelLimited()
        {
            var list = new List<object?>();
            foreach (var t in ((PlantType[])Enum.GetValues(typeof(PlantType))).Distinct())
            {
                bool refused = false;
                try { refused = CreatePlant.Instance.LimTravel(t); } catch { }
                if (refused && list.Count < 60) list.Add((int)t);
            }
            return new Dictionary<string, object?> { ["limited"] = list };
        }

        public static Dictionary<string, object?> Recipes(int[] types)
        {
            var list = new List<object?>();
            foreach (var a in types)
                foreach (var b in types)
                {
                    PlantType c = default;
                    bool any = false, ordered = false;
                    try { any = MixData.TryGetMix((PlantType)a, (PlantType)b, out c, false); } catch { }
                    PlantType c2 = default;
                    try { ordered = MixData.TryGetMix((PlantType)a, (PlantType)b, out c2, true); } catch { }
                    if (any || ordered) list.Add(new Dictionary<string, object?> { ["a"] = a, ["b"] = b, ["c"] = (int)(any ? c : c2), ["name"] = (any ? c : c2).ToString(), ["any"] = any, ["ordered"] = ordered });
                }
            return new Dictionary<string, object?> { ["recipes"] = list };
        }

        static readonly HashSet<IntPtr> _coinsSeen = new HashSet<IntPtr>();
        static void CoinOnce(Component __instance, MethodBase __originalMethod)
        {
            if (__instance == null || !_coinsSeen.Add(__instance.Pointer)) return;   // MoveToPosition runs every frame: the first call per coin
            if (Count(__originalMethod.DeclaringType?.Name + ".MoveToPosition") > LogFirst) return;
            MpLog.I.Info(LogCat.STATE, $"play probe {__originalMethod.DeclaringType?.Name}.MoveToPosition starts at {__instance.transform.position} {Where()}");
        }

        static void SunPre(MethodBase __originalMethod, float count)
        {
            if (Count("Board." + __originalMethod.Name) > LogFirst) return;
            MpLog.I.Info(LogCat.STATE, $"play probe Board.{__originalMethod.Name}({count}) {Where()}");
        }

        // ---------------------------------------------------------------- injected clicks

        static Vector3? _fakePos;
        static int _pressFrame = -1, _holdUntilFrame = -1;
        static HarmonyLib.Harmony? _harmony;
        static bool _inputHooked;

        /// <summary>Hooks the two Input getters a click needs, once, from a bot command (main thread, inside a frame).</summary>
        static void EnsureInputHooks()
        {
            if (_inputHooked) return;
            _inputHooked = true;
            if (_harmony == null) throw new InvalidOperationException("play probe not applied");
            MainThread.Assert("PlayProbe.EnsureInputHooks");
            _applyThread = GetCurrentThreadId();
            MpLog.I.Info(LogCat.PATCH, $"play probe: hooking Input on native thread {_applyThread}, frame {Time.frameCount}");
            HarmonyMethod Post(string n) => new HarmonyMethod(typeof(PlayProbe).GetMethod(n, BindingFlags.Static | BindingFlags.NonPublic));
            bool a = Patches.TryPatch(_harmony, AccessTools.Method(typeof(Input), "get_mousePosition"), "Input.get_mousePosition (play probe)", null, Post(nameof(MousePosPost)), exclusive: true);
            bool b = Patches.TryPatch(_harmony, AccessTools.Method(typeof(Input), "GetMouseButtonDown", new[] { typeof(int) }), "Input.GetMouseButtonDown (play probe)", null, Post(nameof(ButtonDownPost)), exclusive: true);
            if (!a || !b) throw new InvalidOperationException("Input hooks failed; see the PATCH log");
        }

        /// <summary>The mouse reports this world point (as a screen position) for a while; a press of this button (0 left,
        /// 1 right) happens a frame or two later.</summary>
        public static Dictionary<string, object?> Click(float wx, float wy, int button = 0)
        {
            EnsureInputHooks();
            _pressButton = button;
            var cam = Camera.main ?? throw new InvalidOperationException("no camera");
            var sp = cam.WorldToScreenPoint(new Vector3(wx, wy, 0));
            _fakePos = new Vector3(sp.x, sp.y, 0);
            _pressFrame = Time.frameCount + 2;            // give the mouse a frame or two at the spot (ghost, raycasts)
            _holdUntilFrame = Time.frameCount + 30;       // keep the position a little after the press
            MpLog.I.Info(LogCat.STATE, $"play probe: injected {(button == 0 ? "left" : "button " + button)} click at world ({wx:0.00},{wy:0.00}) screen ({sp.x:0},{sp.y:0}) for frame {_pressFrame}");
            return new Dictionary<string, object?> { ["screenX"] = sp.x, ["screenY"] = sp.y, ["pressFrame"] = _pressFrame, ["button"] = button };
        }

        /// <summary>Only moves the reported mouse (hover), no press.</summary>
        public static void Hover(float wx, float wy, bool stay = false)
        {
            EnsureInputHooks();
            var cam = Camera.main ?? throw new InvalidOperationException("no camera");
            var sp = cam.WorldToScreenPoint(new Vector3(wx, wy, 0));
            _fakePos = new Vector3(sp.x, sp.y, 0); _holdUntilFrame = stay ? int.MaxValue : Time.frameCount + 60; _pressFrame = -1;
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        static uint _applyThread;
        static int _offThreadLogged;
        /// <summary>Crash hunt: which native thread calls the Input getters, and in which frame (logged a few times).</summary>
        static void NoteCaller(string what)
        {
            uint t = GetCurrentThreadId();
            if (t == _applyThread || System.Threading.Interlocked.Increment(ref _offThreadLogged) > 5) return;
            MpLog.I.Warn(LogCat.PATCH, $"play probe: {what} called on native thread {t} (hooks applied on {_applyThread}, managed {Environment.CurrentManagedThreadId})\n{Environment.StackTrace}");
            MpLog.I.Flush();
        }

        static void MousePosPost(ref Vector3 __result)
        {
            NoteCaller("Input.mousePosition");
            if (_fakePos == null) return;
            if (Time.frameCount > _holdUntilFrame) { _fakePos = null; return; }
            __result = _fakePos.Value;
        }

        static void ButtonDownPost(int button, ref bool __result) { NoteCaller("Input.GetMouseButtonDown"); if (button == _pressButton && Time.frameCount == _pressFrame) __result = true; }

        // ---------------------------------------------------------------- injected key presses

        static int _pressButton;
        static KeyCode _fakeKey = KeyCode.None;
        static int _keyFrame = -1;
        static bool _keyHooked;

        /// <summary>Test copies (bot "fake-key"): Input.GetKeyDown(key) answers true for every caller during exactly one
        /// frame, the next one, so the game's own key handlers (InGameTool.OnUpdate of each tool, SlowTrigger.Update, ...)
        /// see a real press. 4.2's code only has the KeyCode overload (ISIL: GetKeyDown(KeyCode) at native 0x182982870,
        /// shared with GetKeyDownInt; no GetKeyDown(string) is compiled in), so that is the one hooked. Hooked on first use.</summary>
        public static Dictionary<string, object?> Key(KeyCode key)
        {
            if (!_keyHooked)
            {
                if (_harmony == null) throw new InvalidOperationException("play probe not applied (not a test copy)");
                MainThread.Assert("PlayProbe.Key");
                var target = AccessTools.Method(typeof(Input), "GetKeyDown", new[] { typeof(KeyCode) });
                var post = new HarmonyMethod(typeof(PlayProbe).GetMethod(nameof(KeyDownPost), BindingFlags.Static | BindingFlags.NonPublic));
                // Not exclusive: the method sharing its native code is GetKeyDownInt(KeyCode), the same question with the same
                // argument (GetKeyDown just calls it), so the hook sees the right key either way. Test copies only.
                if (!Patches.TryPatch(_harmony, target, "Input.GetKeyDown(KeyCode) (play probe)", null, post))
                    throw new InvalidOperationException("Input.GetKeyDown hook failed; see the PATCH log");
                _keyHooked = true;
                MpLog.I.Info(LogCat.PATCH, $"play probe: hooked Input.GetKeyDown(KeyCode) at frame {Time.frameCount}");
            }
            if (_keyFrame >= Time.frameCount && _fakeKey != key)   // one pending key at a time: a second one would replace it
                throw new InvalidOperationException($"fake-key: {_fakeKey} is still pending for frame {_keyFrame}; send {key} after it");
            _fakeKey = key;
            _keyFrame = Time.frameCount + 1;
            MpLog.I.Info(LogCat.STATE, $"play probe: injected key {key} ({(int)key}) for frame {_keyFrame}");
            return new Dictionary<string, object?> { ["key"] = key.ToString(), ["code"] = (int)key, ["pressFrame"] = _keyFrame };
        }

        static void KeyDownPost(KeyCode key, ref bool __result)
        {
            if (_keyFrame < 0 || key != _fakeKey) return;
            int f = Time.frameCount;
            if (f == _keyFrame) __result = true;
            else if (f > _keyFrame) { _keyFrame = -1; _fakeKey = KeyCode.None; }
        }

        // ---------------------------------------------------------------- conveyor belt (test copies)

        /// <summary>Conveyor design probe (2026-12-03): the belt's cards and settings; "make" produces a card now, through
        /// the game's own NewCardUpdate, optionally changing its plant (can a friend's game be handed a card?).</summary>
        public static Dictionary<string, object?> Belt(bool make, int type, bool special = false)
        {
            var cm = ConveyManager.Instance;
            var d = new Dictionary<string, object?> { ["has"] = cm != null };
            if (cm == null) return d;
            if (special)
            {
                // A special card now, through the game's own ConveyManager.ElementCardEffect (it picks the kind at random); host copies only.
                if (Net.Join != null) throw new InvalidOperationException("belt special is a host probe");
                int before = cm.cardsOnBelt.Count;
                cm.ElementCardEffect();
                d["madeSpecial"] = cm.cardsOnBelt.Count - before;
            }
            if (make)
            {
                int n = cm.cardsOnBelt.Count;
                cm.time = cm.interval + 1f;
                cm.NewCardUpdate();
                d["made"] = cm.cardsOnBelt.Count - n;
                if (type >= 0 && cm.cardsOnBelt.Count > n)
                {
                    var c = cm.cardsOnBelt[cm.cardsOnBelt.Count - 1];
                    c.thePlantType = (PlantType)type;
                }
            }
            var list = new List<object?>();
            for (int i = 0; i < cm.cardsOnBelt.Count; i++)
            {
                var c = cm.cardsOnBelt[i];
                if (c == null) { list.Add(null); continue; }
                var sp = c.TryCast<SpecialCard>();   // a special card (Element levels): its FunctionCardType is the kind; no plant
                list.Add(new Dictionary<string, object?> { ["special"] = sp != null, ["kind"] = sp != null ? (int)sp.theCardType : 0, ["kindName"] = sp != null ? sp.theCardType.ToString() : "", ["type"] = (int)c.theSeedType, ["plantType"] = (int)c.thePlantType, ["cost"] = c.theSeedCost, ["id"] = Net.Join != null ? FriendBelt.IdOf(c.Pointer) : HostBelt.IdOf(c.Pointer), ["bg"] = (int)c.cardBgType,
                    ["name"] = c.gameObject.name, ["fullCd"] = c.fullCD, ["maxUses"] = c.maxUsedTimes,
                    ["x"] = Math.Round(c.transform.position.x, 3), ["y"] = Math.Round(c.transform.position.y, 3),
                    ["held"] = c.isPickUp, ["mine"] = Mouse.Instance != null && Mouse.Instance.theCardOnMouse != null && Mouse.Instance.theCardOnMouse.Pointer == c.Pointer,
                    ["scale"] = Math.Round(c.transform.localScale.x, 3) });
            }
            d["cards"] = list;
            if (HostBelt.Deal is { } deal)
                d["deal"] = deal.Players.ToDictionary(p => p.ToString(), p => (object?)deal.Of(p).Select(x => new object[] { x.Id, x.Type }).ToList());
            d["count"] = cm.cardCount; d["time"] = Math.Round(cm.time, 2); d["interval"] = cm.interval; d["speed"] = cm.speed;
            d["clearButton"] = cm.clearButton != null && cm.clearButton.activeInHierarchy;
            var pool = new List<int>();
            if (cm.plants != null) for (int i = 0; i < cm.plants.Count; i++) pool.Add((int)cm.plants[i]);
            d["pool"] = pool;
            var shared = new Dictionary<string, object?>();
            foreach (var (t, m) in new[] { (typeof(ConveyManager), "NewCardUpdate"), (typeof(ConveyManager), "CardUpdate"), (typeof(ConveyManager), "Update"), (typeof(ConveyManager), "ClearCards"), (typeof(CardUI), "Die") })
            {
                var mi = AccessTools.Method(t, m);
                shared[t.Name + "." + m] = mi == null ? "missing" : string.Join(",", NativeCode.SharedWith(mi).Take(8));
            }
            d["shared"] = shared;
            return d;
        }

        // ---------------------------------------------------------------- listings

        /// <summary>This copy's seed bank: type, extra, cost, CD/fullCD, uses, availability (probe a, f).</summary>
        public static Dictionary<string, object?> Bank()
        {
            var d = new Dictionary<string, object?>();
            var ui = InGameUI.Instance;
            var bankCards = Level.GameCalls.BankCards();
            var list = new List<object?>();
            if (bankCards != null)
                for (int i = 0; i < bankCards.Count; i++)
                {
                    var c = bankCards[i];
                    if (c == null) { list.Add(null); continue; }
                    list.Add(new Dictionary<string, object?> { ["i"] = i, ["zombie"] = (int)c.theZombieType, ["type"] = (int)c.theSeedType, ["plantType"] = (int)c.thePlantType, ["level"] = (int)c.thePlantLevel, ["name"] = c.gameObject.name, ["extra"] = c.isExtra, ["cost"] = c.theSeedCost,
                        ["cd"] = Math.Round(c.CD, 3), ["fullCd"] = Math.Round(c.fullCD, 3), ["uses"] = c.usedTimes, ["maxUses"] = c.maxUsedTimes,
                        ["durability"] = c.Durability, ["available"] = c.isAvailable, ["active"] = c.gameObject.activeInHierarchy,
                        ["x"] = Math.Round(c.transform.position.x, 3), ["y"] = Math.Round(c.transform.position.y, 3) });
                }
            d["cards"] = list;
            d["sun"] = Board.Instance != null ? Board.Instance.theSun : -1;
            d["time"] = Math.Round(Time.time, 3);
            d["timeScale"] = Time.timeScale;
            var sh = UnityEngine.Object.FindObjectOfType<Shovel>();
            if (sh != null) { d["shovelX"] = Math.Round(sh.transform.position.x, 3); d["shovelY"] = Math.Round(sh.transform.position.y, 3); }
            var gl = UnityEngine.Object.FindObjectOfType<Glove>();
            if (gl != null)
            {
                d["gloveX"] = Math.Round(gl.transform.position.x, 3); d["gloveY"] = Math.Round(gl.transform.position.y, 3);
                d["gloveCd"] = Math.Round(gl.CD, 3); d["gloveFullCd"] = Math.Round(gl.fullCD, 3); d["gloveAvailable"] = gl.avaliable; d["gloveActive"] = gl.gameObject.activeInHierarchy;
            }
            var hm = UnityEngine.Object.FindObjectOfType<Hammer>();
            if (hm != null)
            {
                d["hammerX"] = Math.Round(hm.transform.position.x, 3); d["hammerY"] = Math.Round(hm.transform.position.y, 3);
                d["hammerCd"] = Math.Round(hm.CD, 3); d["hammerFullCd"] = Math.Round(hm.fullCD, 3); d["hammerAvailable"] = hm.avaliable;
            }
            var mo = Mouse.Instance;
            if (mo != null) d["mouse"] = new Dictionary<string, object?> { ["row"] = mo.theMouseRow, ["col"] = mo.theMouseColumn, ["plantOnMouse"] = (int)mo.thePlantTypeOnMouse, ["card"] = mo.theCardOnMouse != null ? (int)mo.theCardOnMouse.theSeedType : -1 };
            return d;
        }

        /// <summary>The game's own cell check for a type (probe e, h): no mouse involved.</summary>
        public static Dictionary<string, object?> CheckBox(int row, int col, int type)
            => new Dictionary<string, object?> { ["ok"] = CreatePlant.Instance.CheckBox(col, row, (PlantType)type) };

        static void LogShowText()
        {
            try
            {
                var t = typeof(Plant).Assembly.GetTypes().FirstOrDefault(x => x.Name == "InGameText");
                var ms = t == null ? Array.Empty<MethodInfo>() : t.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly).Where(m => m.Name.Contains("Show")).ToArray();
                MpLog.I.Info(LogCat.PATCH, "play probe InGameText: " + (t == null ? "not found" : string.Join("; ", ms.Select(m => (m.IsStatic ? "static " : "") + m.ReturnType.Name + " " + m.Name + "(" + string.Join(", ", m.GetParameters().Select(p => p.ParameterType.Name + " " + p.Name)) + ")"))));
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.PATCH, "play probe InGameText: " + ex.Message); }
        }
    }
}
