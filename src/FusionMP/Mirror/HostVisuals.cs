using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using FusionMP.Core.Logging;
using FusionMP.Core.Mirror;
using FusionMP.Core.Net;
using HarmonyLib;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes;
using UnityEngine;

namespace FusionMP.Mirror
{
    /// <summary>
    /// The host's visuals that friends replay (owner 2026-12-02: "Fix all of the animation problem like the plants.
    /// Zombies. And hitting/Damaging the zombies."). ISIL research wf_fc52a055-c82: animator triggers and parameters
    /// (shoot, bite, GoDie, isAttacking, Speed ...), the zombie hit flash (TakeDamage sets flashTime 0.2 s), the plant
    /// flash (Plant.FlashOnce), splats and other particles (ParticleManager.SetParticle) and damage numbers
    /// (NumberPopManager.SetPopUp). Each hook only reports; friends call the same game method (FriendMirror.Visual).
    /// Required on the host like the capture hooks (fail closed). Effect sync (owner 2026-12-09, "Doomstorm" = DoomBlover):
    /// ParticleManager.Spawn (both overloads, 4.2's second particle path), the doom cloud's HideSprite, ScreenShake, FogMgr.Blown and every
    /// lawn sound of the level (SoundRule) are sent too, within the limits of VisualRate; these hooks are optional (a missing
    /// one loses that effect on friends, logged, and does not stop hosting).
    /// </summary>
    public static class HostVisuals
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static IEnumerable<bool> Steps(HarmonyLib.Harmony h, Action<string> fail, Action<string> optionalFail)
        {
            void Hook(Type t, string m, Type[]? args, string? post, bool optional = false, string? pre = null, string? fin = null)
            {
                string name = t.Name + "." + m + "(" + (args == null ? "" : string.Join(",", Array.ConvertAll(args, a => a.Name))) + ") (mirror visuals)";
                MethodBase? target = null;
                try { target = args == null ? AccessTools.Method(t, m) : AccessTools.Method(t, m, args); }
                catch (Exception ex) { MpLog.I.Warn(LogCat.PATCH, "lookup " + name + ": " + ex.Message); }
                HarmonyMethod? Own(string? n) => n == null ? null : new HarmonyMethod(typeof(HostVisuals).GetMethod(n, BindingFlags.Static | BindingFlags.NonPublic));
                if (!Patches.TryPatch(h, target, name, Own(pre), Own(post), false, Own(fin))) (optional ? optionalFail : fail)(name);
            }
            var A = typeof(Animator);
            Hook(A, "SetTrigger", new[] { typeof(string) }, nameof(TriggerS)); yield return true;
            Hook(A, "SetTrigger", new[] { typeof(int) }, nameof(TriggerI)); yield return true;
            Hook(A, "SetBool", new[] { typeof(string), typeof(bool) }, nameof(BoolS)); yield return true;
            Hook(A, "SetBool", new[] { typeof(int), typeof(bool) }, nameof(BoolI)); yield return true;
            Hook(A, "SetFloat", new[] { typeof(string), typeof(float) }, nameof(FloatS)); yield return true;
            Hook(A, "SetFloat", new[] { typeof(int), typeof(float) }, nameof(FloatI)); yield return true;
            Hook(A, "SetInteger", new[] { typeof(string), typeof(int) }, nameof(IntS)); yield return true;
            Hook(A, "SetInteger", new[] { typeof(int), typeof(int) }, nameof(IntI)); yield return true;
            Hook(A, "set_speed", null, nameof(Speed)); yield return true;
            Hook(typeof(Zombie), "TakeDamage", null, nameof(ZombieHit)); yield return true;
            Hook(typeof(Plant), "FlashOnce", null, nameof(PlantFlash)); yield return true;
            Hook(typeof(ParticleManager), "SetParticle", null, nameof(Particle)); yield return true;
            // Stage B (co-op menus, goal 6): the host's damage numbers go out even when the host's own toggle is off. The swallow
            // prefix rides on the same hook as the sending postfix (one detour per method). Optional: without it a friend whose
            // toggle is on sees no numbers when the host's is off.
            Hook(typeof(NumberPopManager), "SetPopUp", null, nameof(Pop), pre: nameof(SwallowPop)); yield return true;
            Hook(typeof(DamageReporter), "Report", null, null, optional: true, pre: nameof(ReportPre), fin: nameof(ReportDone)); yield return true;
            // Status effects: a friend's lawn never ticks, so both the start and the end come from the host.
            Hook(typeof(EffectManager), "SetEffect", new[] { typeof(Zombie), typeof(EffectType), typeof(float), typeof(float) }, nameof(ZombieEffect)); yield return true;
            Hook(typeof(EffectManager), "SetEffect", new[] { typeof(Plant), typeof(EffectType), typeof(float), typeof(float) }, nameof(PlantEffect)); yield return true;
            Hook(typeof(GameAPP), "PlaySound", new[] { typeof(int), typeof(float), typeof(float) }, nameof(Sound)); yield return true;
            Hook(typeof(ParticleManager), "Spawn", SpawnTypeArgs, nameof(SpawnType), optional: true); yield return true;
            Hook(typeof(ParticleManager), "Spawn", SpawnPrefabArgs, nameof(SpawnPrefab), optional: true); yield return true;
            Hook(typeof(Particle_doom), "HideSprite", null, nameof(DoomHide), optional: true); yield return true;
            Hook(typeof(ScreenShake), "TriggerShake", null, nameof(Shake), optional: true); yield return true;
            // A Blover blows the fog away (Blover.AnimBlow and the other blowers); the friend's own blow event is blocked.
            Hook(typeof(FogMgr), "Blown", null, nameof(FogBlown), optional: true); yield return true;
            // A burnt zombie (doom, jalapeno ...) turns to ash: the friend's own lawn never burns it.
            Hook(typeof(Zombie), "SetCarred", null, nameof(Charred), optional: true); yield return true;
            // Missing effects (census 2026-12-10): board effects the game makes outside the particle manager. Optional each.
            Hook(typeof(BoardAction), "CreateFireAnim", new[] { typeof(int) }, nameof(FireRow), optional: true); yield return true;
            Hook(typeof(BoardAction), "CreateFreeze", new[] { typeof(Vector2), typeof(float), typeof(bool) }, nameof(IceBurst), optional: true); yield return true;
            Hook(typeof(Tower_electricOnion), "CreateLine", new[] { typeof(Vector2), typeof(Vector2), typeof(float) }, nameof(ElectricArc), optional: true); yield return true;
            Hook(typeof(FreezedPlant), "InitFreezedPlant", new[] { typeof(PlantType) }, nameof(FrozenPlant), optional: true); yield return true;
            // Round 2: a lantern's laser. Its colour is set once it knows what it hit (both laser makers call this).
            Hook(typeof(LaserBullet), "SetLaserColorGradient", null, nameof(Laser), optional: true); yield return true;
        }

        /// <summary>ParticleManager.Spawn(ParticleType, Vector3, int row, bool setLayer, Quaternion? rotation, Transform parent).</summary>
        internal static readonly Type[] SpawnTypeArgs = { typeof(ParticleType), typeof(Vector3), typeof(int), typeof(bool), typeof(Il2CppSystem.Nullable<Quaternion>), typeof(Transform) };
        /// <summary>ParticleManager.Spawn(GameObject prefab, ...) with the same rest.</summary>
        internal static readonly Type[] SpawnPrefabArgs = { typeof(GameObject), typeof(Vector3), typeof(int), typeof(bool), typeof(Il2CppSystem.Nullable<Quaternion>), typeof(Transform) };

        /// <summary>The per-frame and per-second limits on particles, effects, sounds and shakes (per level).</summary>
        static readonly VisualRate _rate = new VisualRate();

        /// <summary>The host's batch went out: a new send window for the limits.</summary>
        public static void NextWindow() => _rate.NextWindow();

        // The game sets some parameters every frame with the same value (first visuals pass: 653 103 events in one level):
        // a parameter or speed goes out only when it changes. Per level (Reset).
        static readonly Dictionary<(uint Id, int Hash, VisualKind Kind), int> _last = new Dictionary<(uint, int, VisualKind), int>();
        static readonly Dictionary<VisualKind, long> _sent = new Dictionary<VisualKind, long>(), _same = new Dictionary<VisualKind, long>();
        // Sent Spawn(ParticleType) effects by type (the bot tells the doom cloud 25 from the DoomBlover splat 27).
        static readonly Dictionary<int, long> _sentEffect = new Dictionary<int, long>();

        public static void Reset()
        {
            _effects.Clear(); _poses.Clear(); _frozenLater.Clear(); _beams.Clear(); _stages.Clear(); _plantBeams.Clear(); _shadowed.Clear(); _held.Clear(); _bossParts.Clear();
            if (_sent.Count > 0 || _same.Count > 0 || _rate.Dropped.Count > 0)
                MpLog.I.Info(LogCat.STATE, "mirror visuals this level: sent " + string.Join(", ", _sent.Select(kv => kv.Key + " " + kv.Value))
                    + "; unchanged, not sent " + string.Join(", ", _same.Select(kv => kv.Key + " " + kv.Value))
                    + "; same frame, not sent " + string.Join(", ", _rate.Repeats.Select(kv => kv.Key + " " + kv.Value))
                    + "; over the limit, not sent " + string.Join(", ", _rate.Dropped.Select(kv => kv.Key + " " + kv.Value))
                    + $"; effects on an entity {_onEntity}, parent not an entity (sent in place) {_parentLost}, prefab key unusable {_badKey}"
                    + "; effect types sent " + string.Join(", ", _sentEffect.OrderByDescending(kv => kv.Value).Take(12).Select(kv => kv.Key + " x" + kv.Value)));
            _last.Clear(); _keysOf.Clear(); _sent.Clear(); _sentEffect.Clear(); _same.Clear(); _rate.Reset();
            _effectSeq = 0; _seqOf.Clear(); _onEntity = 0; _parentLost = 0; _badKey = 0;
        }

        /// <summary>This level's counts so far (bot: the visuals command).</summary>
        public static Dictionary<string, long> Counts()
        {
            var d = _sent.ToDictionary(kv => "sent " + kv.Key, kv => kv.Value);
            foreach (var kv in _rate.Dropped) d["dropped " + kv.Key] = kv.Value;
            foreach (var kv in _rate.Repeats) d["repeat " + kv.Key] = kv.Value;
            foreach (var kv in _sentEffect) d["sent Effect " + kv.Key] = kv.Value;
            d["popsSwallowed"] = PopsSwallowed;
            d["onEntity"] = _onEntity; d["parentLost"] = _parentLost; d["badKey"] = _badKey;
            return d;
        }

        // Per entity, the keys it has in _last: a removal drops only its own (review: a scan of the whole table per removal).
        static readonly Dictionary<uint, List<(uint, int, VisualKind)>> _keysOf = new Dictionary<uint, List<(uint, int, VisualKind)>>();

        public static void Forget(uint id)
        {
            foreach (var key in _effects.Keys.Where(x => x.Id == id).ToList()) _effects.Remove(key);
            if (!_keysOf.Remove(id, out var keys)) return;
            foreach (var k in keys) _last.Remove(k);
        }

        /// <summary>True when the event went into this frame's batch.</summary>
        internal static bool Send(VisualEvent e)
        {
            try
            {
                if (e.Kind is VisualKind.Bool or VisualKind.Float or VisualKind.Int or VisualKind.AnimSpeed)
                {
                    int bits = e.Kind is VisualKind.Float or VisualKind.AnimSpeed ? BitConverter.SingleToInt32Bits(e.F) : e.A;
                    var key = (e.Id, e.Hash, e.Kind);
                    if (_last.TryGetValue(key, out int was) && was == bits) { _same[e.Kind] = _same.GetValueOrDefault(e.Kind) + 1; return false; }
                    if (!_last.ContainsKey(key)) { if (!_keysOf.TryGetValue(e.Id, out var ks)) _keysOf[e.Id] = ks = new List<(uint, int, VisualKind)>(); ks.Add(key); }
                    _last[key] = bits;
                }
                if (!_rate.Admit(e.Kind, RateKey(e), Time.frameCount, Net.NowMs())) return false;
                _sent[e.Kind] = _sent.GetValueOrDefault(e.Kind) + 1;
                if (e.Kind == VisualKind.Effect) _sentEffect[e.A] = _sentEffect.GetValueOrDefault(e.A) + 1;
                if (e.Kind <= VisualKind.AnimSpeed) AnimTrace.Event(e.Id, $"host {e.Kind} {e.Hash} {e.A} {e.F:0.###}");
                HostCapture.Visual(e);
                return true;
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "mirror visual: " + ex.Message); return false; }
        }

        static int RateKey(VisualEvent e) => e.Kind switch
        {
            VisualKind.EffectPrefab => StringComparer.Ordinal.GetHashCode(e.Text ?? ""),
            VisualKind.Shake or VisualKind.FogBlown => 0,
            _ => e.A,
        };

        static bool Anim(Animator a, out uint id) { id = 0; return a != null && HostCapture.TryAnimId(a.Pointer, out id); }

        static void TriggerS(Animator __instance, string name) { if (HostCapture.On && Anim(__instance, out var id)) Send(VisualEvent.Trigger(id, Animator.StringToHash(name))); }
        static void TriggerI(Animator __instance, int id) { if (HostCapture.On && Anim(__instance, out var e)) Send(VisualEvent.Trigger(e, id)); }
        static void BoolS(Animator __instance, string name, bool value) { if (HostCapture.On && Anim(__instance, out var id)) Send(VisualEvent.Bool(id, Animator.StringToHash(name), value)); }
        static void BoolI(Animator __instance, int id, bool value) { if (HostCapture.On && Anim(__instance, out var e)) Send(VisualEvent.Bool(e, id, value)); }
        static void FloatS(Animator __instance, string name, float value) { if (HostCapture.On && Anim(__instance, out var id)) Send(VisualEvent.Float(id, Animator.StringToHash(name), value)); }
        static void FloatI(Animator __instance, int id, float value) { if (HostCapture.On && Anim(__instance, out var e)) Send(VisualEvent.Float(e, id, value)); }
        static void IntS(Animator __instance, string name, int value) { if (HostCapture.On && Anim(__instance, out var id)) Send(VisualEvent.Int(id, Animator.StringToHash(name), value)); }
        static void IntI(Animator __instance, int id, int value) { if (HostCapture.On && Anim(__instance, out var e)) Send(VisualEvent.Int(e, id, value)); }
        static void Speed(Animator __instance, float value) { if (HostCapture.On && Anim(__instance, out var id)) Send(VisualEvent.AnimSpeed(id, value)); }

        // A repeated hit only renews an effect: it is sent when it starts and when it is gone. An effect can end several
        // ways (it runs out inside the entity's own Tick, not through RemoveBuff), so the host looks (CheckEffects).
        static readonly Dictionary<(uint Id, int Type), (Entity Entity, float Duration, float Value)> _effects = new Dictionary<(uint, int), (Entity, float, float)>();

        static void ZombieEffect(Zombie zombie, EffectType effectType, float duration, float value, bool __result)
        { if (__result && zombie != null) Effect(zombie, effectType, duration, value); }
        static void PlantEffect(Plant plant, EffectType effectType, float duration, float value, bool __result)
        { if (__result && plant != null) Effect(plant, effectType, duration, value); }

        static void Effect(Entity entity, EffectType type, float duration, float value)
        {
            if (!HostCapture.On || !HostCapture.TryId(entity.Pointer, out var id) || _effects.ContainsKey((id, (int)type))) return;
            _effects[(id, (int)type)] = (entity, duration, value);
            Send(VisualEvent.Buff(id, (int)type, true, duration, value));
        }

        static readonly List<(uint, int)> _ended = new List<(uint, int)>();

        /// <summary>Host, with each state: effects the entity no longer has.</summary>
        public static void CheckEffects()
        {
            try { SendFrozenLater(); SendChildPoses(); SendBeamsAndStages(); SendShadows(); SendHeldParts(); SendBossParts(); }
            catch (Exception ex) { if (_spawnErrors++ < 10) MpLog.I.Warn(LogCat.STATE, "mirror visual: board effects: " + ex.Message); }
            if (_effects.Count == 0) return;
            _ended.Clear();
            foreach (var kv in _effects)
            {
                try { if (kv.Value.Entity == null || !kv.Value.Entity.HasBuff((EffectType)kv.Key.Type)) _ended.Add(kv.Key); }
                catch (Exception) { _ended.Add(kv.Key); }
            }
            foreach (var key in _ended) { _effects.Remove(key); Send(VisualEvent.Buff(key.Item1, key.Item2, false, 0f, 0f)); }
        }

        /// <summary>Every effect on the lawn now, for a player who has just been sent the whole lawn.</summary>
        public static List<VisualEvent> ActiveEffects()
            => _effects.Select(kv => VisualEvent.Buff(kv.Key.Id, kv.Key.Type, true, kv.Value.Duration, kv.Value.Value)).ToList();

        /// <summary>Every lawn sound of the level (SoundRule: not the host's own clicks and menus; the huge and final wave
        /// sounds go with their texts already). Once per frame per sound, within VisualRate.</summary>
        static void Sound(int theSoundID, float theVolume, float pitch)
        {
            if (SoundRule.HostSends(HostCapture.On, theSoundID, SoundScope.UiDepth, SoundScope.LawnDepth, SoundScope.Ready, HostCapture.InWaveCode))
                Send(VisualEvent.Sound(theSoundID, theVolume, pitch));
        }

        static void ZombieHit(Zombie __instance) { if (HostCapture.On && __instance != null && HostCapture.TryId(__instance.Pointer, out var id)) Send(VisualEvent.ZombieFlash(id)); }
        static void PlantFlash(Plant __instance) { if (HostCapture.On && __instance != null && HostCapture.TryId(__instance.Pointer, out var id)) Send(VisualEvent.PlantFlash(id)); }

        static void Particle(ParticleType particleType, Vector2 position, int layerRow, bool lim, float scale)
        {
            if (HostCapture.On) Send(VisualEvent.Particle((int)particleType, position.x, position.y, layerRow, lim, scale));
        }

        // ---------------------------------------------------------------- ParticleManager.Spawn (effect sync)

        // Each sent spawn is numbered per level; a HideSprite on its object names that number. Pooled objects are reused,
        // so a newer spawn of the same object replaces the entry; old ones are dropped past a few hundred.
        static int _effectSeq;
        static readonly Dictionary<IntPtr, int> _seqOf = new Dictionary<IntPtr, int>();
        static long _onEntity, _parentLost, _badKey;

        /// <summary>Spawn(ParticleType ...): the doom cloud, DoomBlover's splats, melon splashes and 300 more call sites.</summary>
        static void SpawnType(ParticleType type, Vector3 position, int row, bool setLayer, Transform parent, GameObject __result)
        {
            if (!HostCapture.On || __result == null) return;
            try { SendSpawn(__result, position, parent, (parentId, path, at, rot, seq) => VisualEvent.Effect((int)type, at.x, at.y, at.z, row, setLayer, rot, parentId, path, seq)); }
            catch (Exception ex) { if (_spawnErrors++ < 10) MpLog.I.Warn(LogCat.STATE, "mirror visual: effect " + type + ": " + ex.Message); }
        }

        /// <summary>Spawn(GameObject prefab ...): sent by the prefab's name; a friend finds the same asset (FriendMirror).</summary>
        static void SpawnPrefab(GameObject prefab, Vector3 position, int row, bool setLayer, Transform parent, GameObject __result)
        {
            if (!HostCapture.On || __result == null || prefab == null) return;
            try
            {
                string key = prefab.name ?? "";
                if (key.Length == 0 || key.Length > VisualEvent.MaxKey || System.Text.Encoding.UTF8.GetByteCount(key) > 255)
                {
                    if (_badKey++ < 5) MpLog.I.Warn(LogCat.STATE, $"mirror visual: effect prefab \"{key}\" cannot be named on the wire ({key.Length} characters); not sent");
                    return;
                }
                SendSpawn(__result, position, parent, (parentId, path, at, rot, seq) => VisualEvent.EffectPrefab(key, at.x, at.y, at.z, row, setLayer, rot, parentId, path, seq));
            }
            catch (Exception ex) { if (_spawnErrors++ < 10) MpLog.I.Warn(LogCat.STATE, "mirror visual: effect prefab: " + ex.Message); }
        }
        static int _spawnErrors;

        static void SendSpawn(GameObject made, Vector3 position, Transform parent, Func<uint, uint, Vector3, VisualRot, int, VisualEvent> make)
        {
            uint parentId = 0, path = 0;
            Vector3 at = position;
            if (parent != null)
            {
                // Follows its entity on friends: the entity's id, the child under it, the place local to that child.
                if (Owner(parent, out parentId, out path)) { at = parent.InverseTransformPoint(position); _onEntity++; }
                else _parentLost++;
            }
            var q = made.transform.rotation;   // what Spawn set: the given rotation, identity under a parent, else the pool's
            int seq = ++_effectSeq;
            if (!Send(make(parentId, path, at, new VisualRot(q.x, q.y, q.z, q.w), seq))) return;   // over the limit: no hide either
            if (_seqOf.Count > 512) _seqOf.Clear();
            _seqOf[made.Pointer] = seq;
        }

        /// <summary>The tracked entity a transform belongs to, and the child path from it (EffectPath).</summary>
        static bool Owner(Transform t, out uint id, out uint path)
        {
            id = 0; path = 0;
            var idx = new List<int>();
            for (var cur = t; cur != null; cur = cur.parent)
            {
                foreach (var c in cur.GetComponents<Component>())
                    if (c != null && HostCapture.TryId(c.Pointer, out id))
                    {
                        idx.Reverse();
                        if (EffectPath.Pack(idx, out path)) return true;
                        id = 0;   // deeper than a path can name: sent in place
                        return false;
                    }
                idx.Add(cur.GetSiblingIndex());
            }
            return false;
        }

        /// <summary>BoardAction.SetDoom and ConfigureDoomParticle hide the cloud's sprite right after its spawn (Travel and
        /// the hideSprite flag): friends do the same to their copy of it.</summary>
        static void DoomHide(Particle_doom __instance)
        {
            if (!HostCapture.On || __instance == null) return;
            try { if (_seqOf.TryGetValue(__instance.gameObject.Pointer, out int seq)) Send(VisualEvent.EffectHide(seq)); }
            catch (Exception ex) { if (_spawnErrors++ < 10) MpLog.I.Warn(LogCat.STATE, "mirror visual: doom hide: " + ex.Message); }
        }

        static void Shake(float duration) { if (HostCapture.On) Send(VisualEvent.Shake(duration)); }
        static void FireRow(int row) { if (HostCapture.On && row >= 0 && row <= VisualEvent.MaxRow) Send(VisualEvent.FireRow(row)); }
        static void IceBurst(Vector2 pos, bool sprit) { if (HostCapture.On) Send(VisualEvent.IceBurst(pos.x, pos.y, sprit)); }
        static void ElectricArc(Tower_electricOnion __instance, Vector2 startPosition, Vector2 endPosition, float width)
        {
            if (HostCapture.On && __instance != null && HostCapture.TryId(__instance.Pointer, out var id))
                Send(VisualEvent.ElectricArc(id, startPosition.x, startPosition.y, endPosition.x, endPosition.y, width));
        }

        // An ice block is made (SetGridItem) and then given its plant; if it has no id yet, the next state tick sends it.
        static readonly List<(FreezedPlant Block, int Type)> _frozenLater = new List<(FreezedPlant, int)>();
        static void FrozenPlant(FreezedPlant __instance, PlantType thePlantType)
        {
            if (!HostCapture.On || __instance == null) return;
            if (HostCapture.TryId(__instance.Pointer, out var id)) Send(VisualEvent.FrozenPlant(id, (int)thePlantType));
            else if (_frozenLater.Count < 64) _frozenLater.Add((__instance, (int)thePlantType));
        }

        static void SendFrozenLater()
        {
            for (int i = _frozenLater.Count - 1; i >= 0; i--)
            {
                var (block, type) = _frozenLater[i];
                if (block == null) { _frozenLater.RemoveAt(i); continue; }
                if (HostCapture.TryId(block.Pointer, out var id)) { Send(VisualEvent.FrozenPlant(id, type)); _frozenLater.RemoveAt(i); }
            }
        }

        // A sniper's aim marker: a child of the plant that its own Tick moves onto the target (SniperPea.AcPositionUpdate,
        // IFVIronPuff.Tick). Sampled with the states and sent when it turns on or off or moves.
        static readonly Dictionary<uint, (bool On, float X, float Y, float A)> _poses = new Dictionary<uint, (bool, float, float, float)>();
        static void SendChildPoses()
        {
            foreach (var t in HostCapture.Objects())
            {
                if (t.Kind != EntityKind.Plant) continue;
                var p = t.Obj as Plant ?? t.Obj.TryCast<Plant>();
                if (p == null) continue;
                Transform? marker = null;
                var sp = p.TryCast<SniperPea>();
                if (sp != null) marker = sp.ac != null ? sp.ac.transform : null;
                else { var ifv = p.TryCast<IFVIronPuff>(); if (ifv != null) marker = ifv.heartTransform; }
                if (marker == null) continue;
                if (!PathUnder(marker, p.transform, out uint path)) continue;
                bool on = marker.gameObject.activeSelf;
                var pos = marker.position; float ang = marker.eulerAngles.z;
                uint key = t.Id ^ (path * 2654435761u);
                bool had = _poses.TryGetValue(key, out var was);
                if (had && was.On == on && (!on || (Math.Abs(was.X - pos.x) < 0.01f && Math.Abs(was.Y - pos.y) < 0.01f && Math.Abs(Mathf.DeltaAngle(was.A, ang)) < 15f))) continue;
                if (!had && !on) { _poses[key] = (false, 0, 0, 0); continue; }
                if (Send(VisualEvent.ChildPose(t.Id, path, on, pos.x, pos.y, ang))) _poses[key] = (on, pos.x, pos.y, ang);
            }
            if (_poses.Count > 2048) _poses.Clear();
        }

        static void Laser(LineRenderer line, LaserBullet.HitType hitType, Vector2 from, Vector2 hitPoint, float totalDistance)
        {
            if (!HostCapture.On || line == null || line.positionCount < 2) return;
            try
            {
                var lb = line.GetComponent<LaserBullet>();
                float life = lb != null && lb.lifeTime > 0 ? lb.lifeTime : 0.3f;
                int row = 0;
                var sg = line.GetComponent<UnityEngine.Rendering.SortingGroup>();
                string layer = sg != null ? sg.sortingLayerName : "";   // CreateLaserGameObject: "particle{row}"
                if (layer.StartsWith("particle")) int.TryParse(layer.Substring(8), out row);
                if (row < 0 || row > VisualEvent.MaxRow) row = 0;
                var to = line.GetPosition(1);
                if (!float.IsFinite(from.x) || !float.IsFinite(from.y) || !Finite(to) || !float.IsFinite(hitPoint.x) || !float.IsFinite(hitPoint.y) || !float.IsFinite(totalDistance)) return;
                Send(VisualEvent.Laser(row, from.x, from.y, to.x, to.y, hitPoint.x, hitPoint.y, totalDistance, (int)hitType, life));
            }
            catch (Exception ex) { if (_spawnErrors++ < 10) MpLog.I.Warn(LogCat.STATE, "mirror visual: laser: " + ex.Message); }
        }

        // A laser umbrella's beam (Weapon_laser_light, a helper) and a furnace's stage (UltimateFurnace es1..es3): sampled
        // with the states, sent when they change.
        static readonly Dictionary<uint, (bool On, Vector3 A, Vector3 B, Vector3 S)> _beams = new Dictionary<uint, (bool, Vector3, Vector3, Vector3)>();
        static readonly Dictionary<uint, int> _stages = new Dictionary<uint, int>();
        /// <summary>The looks now on the lawn (beams on, stages, aim markers), for a player who joins mid-level.</summary>
        internal static List<VisualEvent> CurrentLooks()
        {
            var l = new List<VisualEvent>();
            foreach (var kv in _beams) if (kv.Value.On) l.Add(VisualEvent.Beam(kv.Key, true, kv.Value.A.x, kv.Value.A.y, kv.Value.B.x, kv.Value.B.y, kv.Value.S.x, kv.Value.S.y));
            foreach (var kv in _plantBeams) if (kv.Value.On) l.Add(VisualEvent.PlantBeam(kv.Key.Item1, kv.Key.Item2, true, kv.Value.A.x, kv.Value.A.y, kv.Value.B.x, kv.Value.B.y, kv.Value.W, kv.Value.C0, kv.Value.C1));
            foreach (var kv in _stages) if (kv.Value > 0) l.Add(VisualEvent.Stage(kv.Key, kv.Value));
            foreach (var kv in _bossParts) l.Add(VisualEvent.ChildActive(kv.Key.Item1, kv.Key.Item2, kv.Value));
            return l;
        }

        static bool Finite(Vector3 v) => float.IsFinite(v.x) && float.IsFinite(v.y);
        static bool Near(Vector3 a, Vector3 b) => Math.Abs(a.x - b.x) < 0.02f && Math.Abs(a.y - b.y) < 0.02f;
        static void SendBeamsAndStages()
        {
            foreach (var t in HostCapture.Objects())
            {
                if (t.Kind == EntityKind.Helper)
                {
                    var tr = t.Obj.TryCast<Transform>();
                    if (tr == null || HelperNames.Clean(tr.name) != "theLight") continue;
                    var lr = tr.GetComponent<LineRenderer>();
                    if (lr == null) continue;
                    bool on = tr.gameObject.activeSelf && lr.positionCount >= 2;
                    Vector3 a = on ? lr.GetPosition(0) : default, b = on ? lr.GetPosition(1) : default;
                    if (on && !lr.useWorldSpace) { a = lr.transform.TransformPoint(a); b = lr.transform.TransformPoint(b); }
                    var ps = tr.GetComponentInChildren<ParticleSystem>(true);
                    Vector3 sp = on && ps != null ? ps.transform.position : b;
                    bool had = _beams.TryGetValue(t.Id, out var was);
                    if (had && was.On == on && (!on || (Near(was.A, a) && Near(was.B, b) && Near(was.S, sp)))) continue;
                    // First sight of a beam that is off is sent too: the friend's copy starts as its prefab (review).
                    if (on && (!Finite(a) || !Finite(b) || !Finite(sp))) continue;
                    if (Send(VisualEvent.Beam(t.Id, on, a.x, a.y, b.x, b.y, sp.x, sp.y))) _beams[t.Id] = (on, a, b, sp);
                }
                else if (t.Kind == EntityKind.Plant && t.Obj.TryCast<IceLaserUmbrella>() is IceLaserUmbrella ilu) SendPlantBeams(t.Id, ilu);
                else if (t.Kind == EntityKind.Plant)
                {
                    var uf = t.Obj.TryCast<UltimateFurnace>();
                    if (uf == null) continue;
                    int st = Math.Clamp(uf._essenceCount, 0, VisualEvent.MaxStage);
                    if (_stages.TryGetValue(t.Id, out int was) ? was == st : st == 0) { _stages[t.Id] = st; continue; }
                    if (Send(VisualEvent.Stage(t.Id, st))) _stages[t.Id] = st;
                }
            }
            if (_beams.Count > 1024) _beams.Clear();
            if (_plantBeams.Count > 1024) _plantBeams.Clear();
            if (_stages.Count > 1024) _stages.Clear();
        }

        // IceLaserUmbrella.LightUpdate turns every line off, then on for each zombie in reach (its lineRenderers, by key).
        static readonly Dictionary<(uint, int), (bool On, Vector3 A, Vector3 B, float W, int C0, int C1)> _plantBeams = new Dictionary<(uint, int), (bool, Vector3, Vector3, float, int, int)>();
        static int Rgba(Color c) { Color32 k = c; return (k.r << 24) | (k.g << 16) | (k.b << 8) | k.a; }
        static void SendPlantBeams(uint plant, IceLaserUmbrella ilu)
        {
            var d = ilu.lineRenderers;
            if (d == null) return;
            foreach (var kv in d)
            {
                var lr = kv.Value;
                if (lr == null) continue;
                bool on = lr.gameObject.activeInHierarchy && lr.positionCount >= 2;
                Vector3 a = on ? lr.GetPosition(0) : default, b = on ? lr.GetPosition(1) : default;
                if (on && !lr.useWorldSpace) { a = lr.transform.TransformPoint(a); b = lr.transform.TransformPoint(b); }
                float w = on ? lr.startWidth : 0; int c0 = on ? Rgba(lr.startColor) : 0, c1 = on ? Rgba(lr.endColor) : 0;
                var key = (plant, kv.Key);
                bool had = _plantBeams.TryGetValue(key, out var was);
                if (had && was.On == on && (!on || (Near(was.A, a) && Near(was.B, b) && Math.Abs(was.W - w) < 0.005f && was.C0 == c0 && was.C1 == c1))) continue;
                if (!had && !on) { _plantBeams[key] = (false, a, b, w, c0, c1); continue; }
                if (on && (!Finite(a) || !Finite(b) || !float.IsFinite(w))) continue;
                w = Math.Clamp(w, 0f, 10f);
                if (Send(VisualEvent.PlantBeam(plant, kv.Key, on, a.x, a.y, b.x, b.y, w, c0, c1))) _plantBeams[key] = (on, a, b, w, c0, c1);
            }
        }

        // Round 3. A cannon shot (Solar Sunflower's sun cannon): Bullet.CannonBulletUpdate shows its shadow and moves it along
        // the ground; friends run no flight code, so the shadow's pose goes with the states.
        static readonly Dictionary<uint, Bullet> _shadowed = new Dictionary<uint, Bullet>();
        internal static void NoteShadowed(uint id, Bullet b) { if (_shadowed.Count < 256) _shadowed[id] = b; }
        static void SendShadows()
        {
            if (_shadowed.Count == 0) return;
            List<uint>? gone = null;
            foreach (var kv in _shadowed)
            {
                var b = kv.Value;
                if (b == null || !HostCapture.TryId(b.Pointer, out var id) || id != kv.Key) { (gone ??= new List<uint>()).Add(kv.Key); continue; }
                var sh = b.shadow;
                if (sh != null) SendPose(kv.Key, sh, b.transform);
            }
            if (gone != null) foreach (var id in gone) _shadowed.Remove(id);
        }

        // A bullet the magnet nut holds is a copy of the one it caught, parts and all (a cactus bullet's tail is on): friends
        // make the bullet fresh, so each part's shown state is sent, twice (the friend may still be making it the first time).
        static readonly Dictionary<uint, (Transform Obj, int Passes)> _held = new Dictionary<uint, (Transform, int)>();
        internal static void NoteHeld(uint id, Transform obj) { if (_held.Count < 512) _held[id] = (obj, 0); }
        static void SendHeldParts()
        {
            if (_held.Count == 0) return;
            List<uint>? done = null;
            foreach (var id in _held.Keys.ToList())
            {
                var (obj, passes) = _held[id];
                passes++;
                if (obj == null || !HostCapture.TryId(obj.Pointer, out var now) || now != id || passes > 40) { (done ??= new List<uint>()).Add(id); continue; }
                _held[id] = (obj, passes);
                // Four times over two seconds: a friend still making the bullet (a join, a busy frame) misses the first ones.
                if (passes != 3 && passes != 10 && passes != 20 && passes != 40) continue;
                int budget = 24;
                SendParts(id, obj, obj, 0, ref budget);
            }
            if (done != null) foreach (var id in done) _held.Remove(id);
        }
        static void SendParts(uint id, Transform root, Transform at, int depth, ref int budget)
        {
            for (int i = 0; i < at.childCount && i < 16 && budget > 0; i++)
            {
                var c = at.GetChild(i);
                if (c == null || !PathUnder(c, root, out uint path)) continue;
                budget--;
                Send(VisualEvent.ChildActive(id, path, c.gameObject.activeSelf));
                if (depth < 1 && c.gameObject.activeSelf) SendParts(id, root, c, depth + 1, ref budget);
            }
        }

        // Dr. Zomboss (level 77, 144): its own code shows and hides its parts (HeadUpdate: the eye glow before an attack, the
        // ball it holds). A friend's boss runs none of it (LogicBlocks): every part down to three levels is sent when it turns
        // on or off (the parts its animation moves come with the animation).
        static readonly Dictionary<(uint, uint), bool> _bossParts = new Dictionary<(uint, uint), bool>();
        static float _bossResend;
        static void SendBossParts()
        {
            // Every 5 s all parts again: a friend still making the boss when the first ones came (level start) gets them.
            if (Time.unscaledTime >= _bossResend) { _bossResend = Time.unscaledTime + 5f; _bossParts.Clear(); }
            foreach (var t in HostCapture.Objects())
            {
                if (t.Kind != EntityKind.Zombie) continue;
                var boss = t.Obj.TryCast<ZombieBoss>();
                if (boss == null) continue;
                int budget = 400;
                WalkBoss(t.Id, boss.transform, boss.transform, 0, ref budget);
            }
            if (_bossParts.Count > 4096) _bossParts.Clear();
        }
        static void WalkBoss(uint id, Transform root, Transform at, int depth, ref int budget)
        {
            for (int i = 0; i < at.childCount && budget > 0; i++)
            {
                var c = at.GetChild(i);
                if (c == null) continue;
                budget--;
                bool on = c.gameObject.activeSelf;
                if (PathUnder(c, root, out uint path))
                {
                    var key = (id, path);
                    if (!_bossParts.TryGetValue(key, out bool was) || was != on)
                        if (Send(VisualEvent.ChildActive(id, path, on))) _bossParts[key] = on;
                }
                if (depth < 2) WalkBoss(id, root, c, depth + 1, ref budget);
            }
        }

        /// <summary>A child's shown state and pose to friends, when it turns on or off or moves.</summary>
        static void SendPose(uint id, Transform marker, Transform root)
        {
            if (!PathUnder(marker, root, out uint path)) return;
            bool on = marker.gameObject.activeSelf;
            var pos = marker.position; float ang = marker.eulerAngles.z;
            if (on && !Finite(pos)) return;
            uint key = id ^ (path * 2654435761u);
            bool had = _poses.TryGetValue(key, out var was);
            if (had && was.On == on && (!on || (Math.Abs(was.X - pos.x) < 0.01f && Math.Abs(was.Y - pos.y) < 0.01f && Math.Abs(Mathf.DeltaAngle(was.A, ang)) < 15f))) return;
            if (!had && !on) { _poses[key] = (false, 0, 0, 0); return; }
            if (Send(VisualEvent.ChildPose(id, path, on, pos.x, pos.y, ang))) _poses[key] = (on, pos.x, pos.y, ang);
        }

        static bool PathUnder(Transform child, Transform root, out uint path)
        {
            path = 0;
            var idx = new List<int>();
            for (var cur = child; cur != null; cur = cur.parent)
            {
                if (cur == root) { idx.Reverse(); return EffectPath.Pack(idx, out path); }
                idx.Add(cur.GetSiblingIndex());
            }
            return false;
        }
        static void Charred(Zombie __instance) { if (HostCapture.On && __instance != null && HostCapture.TryId(__instance.Pointer, out var id)) Send(VisualEvent.Charred(id)); }

        static void FogBlown() { if (HostCapture.On) Send(VisualEvent.FogBlown()); }

        // Stage B. Report reads config.damagePop only at its pop branch; with the host's toggle off and a friend in the level the
        // toggle is on for exactly this one synchronous call, the host's own pop is swallowed, and Pop (the postfix) still sends it.
        static bool _forced;
        public static long PopsSwallowed { get; private set; }

        static void ReportPre()
        {
            try
            {
                var cfg = GameAPP.config;
                if (!HostCapture.On || cfg == null || cfg.damagePop) return;
                _forced = true;
                cfg.damagePop = true;
            }
            catch (Exception ex) { _forced = false; MpLog.I.Warn(LogCat.STATE, "mirror visual: report pre: " + ex.Message); }
        }

        /// <summary>Runs on an exception too: the host's toggle is always put back.</summary>
        static void ReportDone()
        {
            if (!_forced) return;
            _forced = false;
            try { var cfg = GameAPP.config; if (cfg != null) cfg.damagePop = false; }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "mirror visual: report restore: " + ex.Message); }
        }

        static bool SwallowPop()
        {
            if (!_forced) return true;
            PopsSwallowed++;
            return false;
        }

        static void Pop(Vector2 position, string text, Color color, NumberPopManager.MoveType moveType)
        {
            if (!HostCapture.On || text == null) return;
            if (text.Length > VisualEvent.MaxText) text = text.Substring(0, VisualEvent.MaxText);
            Color32 c = color;
            uint rgba = ((uint)c.r << 24) | ((uint)c.g << 16) | ((uint)c.b << 8) | c.a;
            Send(VisualEvent.Pop(position.x, position.y, text, rgba, (int)moveType));
        }
    }
}
