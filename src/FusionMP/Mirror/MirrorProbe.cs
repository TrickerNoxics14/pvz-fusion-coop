using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using FusionMP.Core.Logging;
using FusionMP.Level;
using HarmonyLib;
using Il2Cpp;
using UnityEngine;

namespace FusionMP.Mirror
{
    /// <summary>
    /// Plan 3a Task 1: log-only hooks that settle the research's probe list (docs/research/m3-mirror.md section 11)
    /// in a game run, plus the bot's lawn listing and a test spawn. Nothing here changes the game. All optional:
    /// a failed probe hook is logged, never a reason to refuse a session.
    /// </summary>
    public static class MirrorProbe
    {
        /// <summary>Test copies: what each mirrored object looks like on this screen, by the shared id: world position,
        /// local position, scale, rotation and draw order (the lowest and highest sorting order of its sprites), so a
        /// host and a friend can be compared object by object.</summary>
        public static List<Dictionary<string, object?>> Positions()
        {
            var list = new List<Dictionary<string, object?>>();
            var src = Net.Host != null ? HostCapture.Objects() : FriendMirror.Objects();
            foreach (var (id, kind, obj) in src)
            {
                try
                {
                    var c = (Component)(object)obj;
                    if (c == null) continue;
                    var t = c.transform; var p = t.position; var l = t.localPosition; var s = t.lossyScale;
                    int lo = int.MaxValue, hi = int.MinValue, n = 0; string layer = "";
                    var rs = c.GetComponentsInChildren<SpriteRenderer>(false);
                    if (rs != null) foreach (var r in rs) { if (r == null || !r.enabled) continue; n++; lo = Math.Min(lo, r.sortingOrder); hi = Math.Max(hi, r.sortingOrder); if (layer == "") layer = r.sortingLayerName; }
                    int type = obj switch { Plant pl => (int)pl.thePlantType, Zombie z => (int)z.theZombieType, Bullet b => (int)b.theBulletType, _ => 0 };
                    int row = obj switch { Plant pl => pl.thePlantRow, Zombie z => z.theZombieRow, _ => -1 }, col = obj is Plant pc ? pc.thePlantColumn : -1;
                    list.Add(new Dictionary<string, object?>
                    {
                        ["id"] = id, ["kind"] = kind.ToString(), ["type"] = type, ["row"] = row, ["col"] = col,
                        ["x"] = Math.Round(p.x, 3), ["y"] = Math.Round(p.y, 3), ["z"] = Math.Round(p.z, 3),
                        ["lx"] = Math.Round(l.x, 3), ["ly"] = Math.Round(l.y, 3), ["sx"] = Math.Round(s.x, 3), ["sy"] = Math.Round(s.y, 3),
                        ["rot"] = Math.Round(t.eulerAngles.z, 1), ["parent"] = t.parent != null ? t.parent.name : "",
                        ["sprites"] = n, ["orderLo"] = n > 0 ? lo : 0, ["orderHi"] = n > 0 ? hi : 0, ["layer"] = layer,
                        ["active"] = c.gameObject.activeInHierarchy,
                    });
                }
                catch (Exception ex) { list.Add(new Dictionary<string, object?> { ["id"] = id, ["error"] = ex.Message }); }
            }
            return list;
        }

        /// <summary>Test copies: lawn objects on this screen that no mirrored id stands for (a friend's own extras).</summary>
        public static List<Dictionary<string, object?>> Strays()
        {
            var known = new HashSet<IntPtr>((Net.Host != null ? HostCapture.Objects() : FriendMirror.Objects()).Select(o => o.Obj.Pointer));
            var r = new List<Dictionary<string, object?>>();
            void Add(Component c, string kind, int type, int row, int col)
            {
                if (c == null || known.Contains(c.Pointer) || !c.gameObject.activeInHierarchy) return;
                var p = c.transform.position;
                r.Add(new Dictionary<string, object?> { ["kind"] = kind, ["type"] = type, ["row"] = row, ["col"] = col, ["x"] = Math.Round(p.x, 3), ["y"] = Math.Round(p.y, 3), ["name"] = c.gameObject.name });
            }
            foreach (var p in UnityEngine.Object.FindObjectsOfType<Plant>()) Add(p, "Plant", (int)p.thePlantType, p.thePlantRow, p.thePlantColumn);
            foreach (var z in UnityEngine.Object.FindObjectsOfType<Zombie>()) Add(z, "Zombie", (int)z.theZombieType, z.theZombieRow, -1);
            foreach (var g in UnityEngine.Object.FindObjectsOfType<GridItem>()) Add(g, "GridItem", (int)g.theItemType, g.theItemRow, g.theItemColumn);
            foreach (var m in UnityEngine.Object.FindObjectsOfType<Mower>()) Add(m, "Mower", (int)m.theMowerType, m.theMowerRow, -1);
            return r;
        }

        static readonly Dictionary<string, int> _calls = new Dictionary<string, int>();
        static int _depth;
        const int LogFirst = 60;

        public static IReadOnlyDictionary<string, int> Calls { get { lock (_calls) return new Dictionary<string, int>(_calls); } }
        public static List<string> Failed { get; } = new List<string>();

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Apply(HarmonyLib.Harmony h)
        {
            var pre = new HarmonyMethod(typeof(MirrorProbe).GetMethod(nameof(CreatePre), BindingFlags.Static | BindingFlags.NonPublic));
            var post = new HarmonyMethod(typeof(MirrorProbe).GetMethod(nameof(CreatePost), BindingFlags.Static | BindingFlags.NonPublic));
            var plain = new HarmonyMethod(typeof(MirrorProbe).GetMethod(nameof(Plain), BindingFlags.Static | BindingFlags.NonPublic));
            void Hook(Type t, string m, HarmonyMethod? p, HarmonyMethod q)
            {
                string name = t.Name + "." + m;
                MethodBase? target = null;
                try { target = AccessTools.Method(t, m); } catch (Exception ex) { MpLog.I.Warn(LogCat.PATCH, "mirror probe lookup " + name + ": " + ex.Message); }
                if (!Patches.TryPatch(h, target, name + " (mirror probe)", p, q)) Failed.Add(name);
            }
            // Creation: count, nesting (fusion calls SetPlant inside SetPlant), null results, the returned type.
            Hook(typeof(CreatePlant), "SetPlant", pre, post);
            Hook(typeof(CreateZombie), "SetZombie", pre, post);
            Hook(typeof(CreateZombie), "SetZombieWithMindControl", pre, post);
            Hook(typeof(CreateBullet), "SetBullet", pre, post);
            Hook(typeof(CreateItem), "SetCoin", pre, post);
            Hook(typeof(CreateMower), "SetMower", pre, post);
            Hook(typeof(GridItem), "SetGridItem", pre, post);
            Hook(typeof(Lawnf), "SetAward", pre, post);
            // Removal, sun, status, damage: count and arguments only.
            foreach (var (t, m) in new[] { (typeof(Plant), "Die"), (typeof(Zombie), "Die"), (typeof(Bullet), "Die"), (typeof(Mower), "Die"),
                         (typeof(CoinSun), "Die"), (typeof(GridItem), "Die"), (typeof(Board), "UseSun"), (typeof(Board), "GetSun"),
                         (typeof(Zombie), "ChangeStatus"), (typeof(Plant), "MoveBox"), (typeof(DamageReporter), "Report") })
                Hook(t, m, null, plain);
            MpLog.I.Info(LogCat.PATCH, "mirror probe hooks applied" + (Failed.Count > 0 ? "; failed: " + string.Join(", ", Failed) : ""));
            LogFieldOffsets(typeof(InGameUI));
            LogFieldOffsets(typeof(Zombie));   // names the head flag at +309 and loseHand at +536
        }

        /// <summary>Field name and native offset of a game class: ISIL names fields only by offset (e.g. the UI objects
        /// Board.NewZombieUpdate switches at the first wave: InGameUI +176/+392, +216, +224).</summary>
        static void LogFieldOffsets(Type t)
        {
            try
            {
                IntPtr cls = Il2CppInterop.Runtime.Il2CppClassPointerStore.GetNativeClassPointer(t);
                var parts = new List<string>();
                IntPtr iter = IntPtr.Zero, f;
                while ((f = Il2CppInterop.Runtime.IL2CPP.il2cpp_class_get_fields(cls, ref iter)) != IntPtr.Zero)
                {
                    string? n = System.Runtime.InteropServices.Marshal.PtrToStringAnsi(Il2CppInterop.Runtime.IL2CPP.il2cpp_field_get_name(f));
                    parts.Add(Il2CppInterop.Runtime.IL2CPP.il2cpp_field_get_offset(f) + "=" + n);
                }
                MpLog.I.Info(LogCat.PATCH, $"field offsets {t.Name}: " + string.Join(", ", parts));
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.PATCH, $"field offsets {t.Name}: {ex.Message}"); }
        }

        static int Count(string name) { lock (_calls) { _calls.TryGetValue(name, out int n); _calls[name] = ++n; return n; } }

        static void CreatePre() => _depth++;

        static void CreatePost(MethodBase __originalMethod, object __result, object[] __args)
        {
            try
            {
                int depth = _depth--;
                string name = __originalMethod.DeclaringType?.Name + "." + __originalMethod.Name;
                int n = Count(name);
                if (depth == 1) Count(name + "@top");   // one per outside call: a fusion's inner SetPlant is not a second create (review)
                if (n > LogFirst) return;
                string what = __result == null ? "NULL" : (__result is Il2CppSystem.Object o ? o.GetIl2CppType().Name : __result.GetType().Name);
                MpLog.I.Debug(LogCat.SPAWN, $"probe {name} #{n} depth={depth} -> {what} args=({string.Join(", ", (__args ?? Array.Empty<object>()).Select(a => a?.ToString() ?? "null"))}) {GameCalls.Brief()}");
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.SPAWN, "mirror probe log failed: " + ex.Message); }
        }

        static void Plain(MethodBase __originalMethod, object[] __args)
        {
            try
            {
                string name = __originalMethod.DeclaringType?.Name + "." + __originalMethod.Name;
                int n = Count(name);
                if (n > LogFirst) return;
                MpLog.I.Debug(LogCat.DESPAWN, $"probe {name} #{n} args=({string.Join(", ", (__args ?? Array.Empty<object>()).Select(a => a?.ToString() ?? "null"))})");
            }
            catch { }
        }

        // ---------------------------------------------------------------- bot

        static Dictionary<string, object?> Anim(Entity e)
        {
            var d = new Dictionary<string, object?>();
            try
            {
                var a = e.anim;
                if (a != null && a.isActiveAndEnabled)
                {
                    var s = a.GetCurrentAnimatorStateInfo(0);
                    d["animHash"] = s.fullPathHash; d["animTime"] = Math.Round(s.normalizedTime, 3); d["animSpeed"] = a.speed;
                }
            }
            catch (Exception ex) { d["animError"] = ex.Message; }
            return d;
        }

        static Dictionary<string, object?> Pos(Component c)
        {
            var p = c.transform.position;
            return new Dictionary<string, object?> { ["x"] = Math.Round(p.x, 3), ["y"] = Math.Round(p.y, 3) };
        }

        static Dictionary<string, object?> Merge(params Dictionary<string, object?>[] parts)
        {
            var r = new Dictionary<string, object?>();
            foreach (var p in parts) foreach (var kv in p) r[kv.Key] = kv.Value;
            return r;
        }

        /// <summary>Every live lawn entity with its type, cell, position, health, status and animator state (probes 5, 6, 9, 10).</summary>
        public static Dictionary<string, object?> Lawn()
        {
            var d = new Dictionary<string, object?> { ["board"] = GameCalls.BoardAlive(), ["status"] = GameAPP.theGameStatus.ToString() };
            var b = Board.Instance;
            if (b != null) d["sun"] = b.theSun;
            d["plants"] = UnityEngine.Object.FindObjectsOfType<Plant>().Where(p => p != null).Select(p => Merge(new Dictionary<string, object?>
            { ["class"] = p.GetIl2CppType().Name, ["type"] = (int)p.thePlantType, ["row"] = p.thePlantRow, ["col"] = p.thePlantColumn, ["health"] = p.thePlantHealth, ["status"] = p.theStatus.ToString() }, Pos(p), Anim(p))).ToList();
            d["zombies"] = UnityEngine.Object.FindObjectsOfType<Zombie>().Where(z => z != null).Select(z => Merge(new Dictionary<string, object?>
            { ["class"] = z.GetIl2CppType().Name, ["type"] = (int)z.theZombieType, ["row"] = z.theZombieRow, ["health"] = z.theHealth, ["armor1"] = z.theFirstArmorHealth, ["armor2"] = z.theSecondArmorHealth, ["status"] = z.theStatus.ToString(),
              // What the player sees of the armor (the cone or bucket object, its type, its crack stage).
              ["armor1Obj"] = z.theFirstArmor != null, ["armor1Type"] = (int)z.theFirstArmorType, ["armor1Stage"] = z.theFirstArmorBroken,
              // Arm and head (ISIL BodyTakeDamage: loseHand at +536; the head flag at +309 is beforeDying, by the runtime offsets).
              ["armLost"] = z.loseHand, ["headLost"] = z.beforeDying }, Pos(z), Anim(z))).ToList();
            d["armorCalls"] = FriendMirror.ArmorCalls;
            d["hostWaveTexts"] = HostCapture.WaveTexts;
            d["visualsShown"] = FriendMirror.VisualsShown;
            d["friendWaveTexts"] = FriendMirror.AnnouncementsShown;
            try
            {
                var names = new List<string>();
                if (b != null) for (int i = 0; i < b.transform.childCount; i++) { var n = b.transform.GetChild(i).name; if (n.StartsWith(HostCapture.HugeWavePrefab) || n.StartsWith(HostCapture.FinalWavePrefab)) names.Add(n); }
                d["waveTextsOnBoard"] = names;
            }
            catch (Exception ex) { d["waveTextsOnBoard"] = "error: " + ex.Message; }
            d["bodyCalls"] = FriendMirror.BodyCalls;
            d["createsSkipped"] = LogicBlocks.CreatesSkipped;
            d["bullets"] = UnityEngine.Object.FindObjectsOfType<Bullet>().Where(x => x != null).Select(x => Merge(new Dictionary<string, object?>
            { ["class"] = x.GetIl2CppType().Name, ["type"] = (int)x.theBulletType, ["row"] = x.theBulletRow, ["status"] = x.theStatus.ToString() }, Pos(x))).ToList();
            d["suns"] = UnityEngine.Object.FindObjectsOfType<CoinSun>().Where(x => x != null).Select(x => Merge(new Dictionary<string, object?> { ["coinType"] = x.theCoinType }, Pos(x))).ToList();
            d["money"] = UnityEngine.Object.FindObjectsOfType<CoinMoney>().Where(x => x != null).Select(x => Pos(x)).ToList();
            d["mowers"] = UnityEngine.Object.FindObjectsOfType<Mower>().Where(x => x != null).Select(x => Merge(new Dictionary<string, object?> { ["row"] = x.theMowerRow, ["type"] = x.theMowerType.ToString() }, Pos(x))).ToList();
            d["gridItems"] = UnityEngine.Object.FindObjectsOfType<GridItem>().Where(x => x != null).Select(x => new Dictionary<string, object?>
            { ["class"] = x.GetIl2CppType().Name, ["row"] = x.theItemRow, ["col"] = x.theItemColumn }).ToList();
            d["drops"] = UnityEngine.Object.FindObjectsOfType<DroppedCard>().Where(x => x != null).Select(x => Merge(new Dictionary<string, object?> { ["plant"] = (int)x.theSeedType, ["plantType"] = (int)x.thePlantType, ["held"] = Mouse.Instance != null && Mouse.Instance.theCardOnMouse != null && Mouse.Instance.theCardOnMouse.Pointer == x.Pointer, ["active"] = x.gameObject.activeInHierarchy, ["life"] = Math.Round(x.existTime, 2), ["maxLife"] = Math.Round(x.lifeTime, 2), ["parent"] = x.transform.parent != null ? x.transform.parent.name : "" }, Pos(x))).ToList();
            d["brains"] = UnityEngine.Object.FindObjectsOfType<Brain>().Where(x => x != null).Select(x => x.theRow).OrderBy(r => r).ToList();
            d["prizes"] = UnityEngine.Object.FindObjectsOfType<PrizeMgr>().Where(x => x != null).Select(x => Merge(new Dictionary<string, object?> { ["fake"] = x.fake, ["clicked"] = x.isClicked }, Pos(x))).ToList();
            try { var bar = InGameUI.Instance != null ? InGameUI.Instance.LevProgress : null; d["progressShown"] = bar != null && bar.activeSelf; } catch { d["progressShown"] = null; }
            try { var ui = InGameUI.Instance; d["zombieCountShown"] = ui != null && ui.ZombieNum != null ? ui.ZombieNum.GetComponentInChildren<Il2CppTMPro.TextMeshProUGUI>()?.text : null; } catch { d["zombieCountShown"] = null; }
            // What InGameUI.UpdateZombieCount counts (run 4: P2 showed 3 with one zombie on the lawn).
            try
            {
                var list = new List<object?>();
                if (b != null && b.zombieArray != null)
                    foreach (var z in b.zombieArray)
                    {
                        bool alive = z != null;   // Unity's null: false once destroyed
                        list.Add(new Dictionary<string, object?> { ["alive"] = alive, ["type"] = alive ? (int)z!.theZombieType : -1,
                            ["active"] = alive && z!.gameObject.activeInHierarchy, ["mind"] = alive && z!.isMindControlled, ["ptr"] = z == null ? 0 : ((Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase)z).Pointer.ToInt64() });
                    }
                d["zombieArray"] = list;
            }
            catch (Exception ex) { d["zombieArray"] = "error: " + ex.Message; }
            d["calls"] = Calls;
            d["mirrorCreateCalls"] = FriendMirror.CreateCalls;   // read in the same frame as the call counts
            return d;
        }

        /// <summary>Probe 3: what the create function makes when a second copy replays a spawn on the free-set path.</summary>
        public static Dictionary<string, object?> TestSpawn(string kind, int type, int row, int col, float x)
        {
            if (!GameCalls.BoardAlive()) throw new InvalidOperationException("no board");
            if (kind == "plant")
            {
                var p = CreatePlant.Instance.SetPlant(col, row, (PlantType)type, null, default, true, true, null);
                return new Dictionary<string, object?> { ["made"] = p == null ? null : p.GetIl2CppType().Name, ["type"] = p == null ? -1 : (int)p.thePlantType, ["row"] = p?.thePlantRow, ["col"] = p?.thePlantColumn };
            }
            if (kind == "zombie")
            {
                var z = CreateZombie.Instance.SetZombie(row, (ZombieType)type, x, false);
                return new Dictionary<string, object?> { ["made"] = z == null ? null : z.GetIl2CppType().Name, ["type"] = z == null ? -1 : (int)z.theZombieType, ["row"] = z?.theZombieRow };
            }
            throw new ArgumentException("kind must be plant or zombie");
        }
    }
}
