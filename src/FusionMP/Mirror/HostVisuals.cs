using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using FusionMP.Core.Logging;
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
    /// Required on the host like the capture hooks (fail closed).
    /// </summary>
    public static class HostVisuals
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static IEnumerable<bool> Steps(HarmonyLib.Harmony h, Action<string> fail)
        {
            void Hook(Type t, string m, Type[]? args, string post)
            {
                string name = t.Name + "." + m + "(" + (args == null ? "" : string.Join(",", Array.ConvertAll(args, a => a.Name))) + ") (mirror visuals)";
                MethodBase? target = null;
                try { target = args == null ? AccessTools.Method(t, m) : AccessTools.Method(t, m, args); }
                catch (Exception ex) { MpLog.I.Warn(LogCat.PATCH, "lookup " + name + ": " + ex.Message); }
                var hm = new HarmonyMethod(typeof(HostVisuals).GetMethod(post, BindingFlags.Static | BindingFlags.NonPublic));
                if (!Patches.TryPatch(h, target, name, null, hm)) fail(name);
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
            Hook(typeof(NumberPopManager), "SetPopUp", null, nameof(Pop)); yield return true;
            // Status effects: a friend's lawn never ticks, so both the start and the end come from the host.
            Hook(typeof(EffectManager), "SetEffect", new[] { typeof(Zombie), typeof(EffectType), typeof(float), typeof(float) }, nameof(ZombieEffect)); yield return true;
            Hook(typeof(EffectManager), "SetEffect", new[] { typeof(Plant), typeof(EffectType), typeof(float), typeof(float) }, nameof(PlantEffect)); yield return true;
            Hook(typeof(GameAPP), "PlaySound", new[] { typeof(int), typeof(float), typeof(float) }, nameof(Sound)); yield return true;
        }

        // The game sets some parameters every frame with the same value (first visuals pass: 653 103 events in one level):
        // a parameter or speed goes out only when it changes. Per level (Reset).
        static readonly Dictionary<(uint Id, int Hash, VisualKind Kind), int> _last = new Dictionary<(uint, int, VisualKind), int>();
        static readonly Dictionary<VisualKind, long> _sent = new Dictionary<VisualKind, long>(), _same = new Dictionary<VisualKind, long>();

        public static void Reset()
        {
            _effects.Clear();
            if (_sent.Count > 0 || _same.Count > 0)
                MpLog.I.Info(LogCat.STATE, "mirror visuals this level: sent " + string.Join(", ", _sent.Select(kv => kv.Key + " " + kv.Value))
                    + "; unchanged, not sent " + string.Join(", ", _same.Select(kv => kv.Key + " " + kv.Value)));
            _last.Clear(); _keysOf.Clear(); _sent.Clear(); _same.Clear();
        }

        // Per entity, the keys it has in _last: a removal drops only its own (review: a scan of the whole table per removal).
        static readonly Dictionary<uint, List<(uint, int, VisualKind)>> _keysOf = new Dictionary<uint, List<(uint, int, VisualKind)>>();

        public static void Forget(uint id)
        {
            foreach (var key in _effects.Keys.Where(x => x.Id == id).ToList()) _effects.Remove(key);
            if (!_keysOf.Remove(id, out var keys)) return;
            foreach (var k in keys) _last.Remove(k);
        }

        static void Send(VisualEvent e)
        {
            try
            {
                if (e.Kind is VisualKind.Bool or VisualKind.Float or VisualKind.Int or VisualKind.AnimSpeed)
                {
                    int bits = e.Kind is VisualKind.Float or VisualKind.AnimSpeed ? BitConverter.SingleToInt32Bits(e.F) : e.A;
                    var key = (e.Id, e.Hash, e.Kind);
                    if (_last.TryGetValue(key, out int was) && was == bits) { _same[e.Kind] = _same.GetValueOrDefault(e.Kind) + 1; return; }
                    if (!_last.ContainsKey(key)) { if (!_keysOf.TryGetValue(e.Id, out var ks)) _keysOf[e.Id] = ks = new List<(uint, int, VisualKind)>(); ks.Add(key); }
                    _last[key] = bits;
                }
                _sent[e.Kind] = _sent.GetValueOrDefault(e.Kind) + 1;
                if (e.Kind <= VisualKind.AnimSpeed) AnimTrace.Event(e.Id, $"host {e.Kind} {e.Hash} {e.A} {e.F:0.###}");
                HostCapture.Visual(e);
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "mirror visual: " + ex.Message); }
        }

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

        /// <summary>The wave sirens: only what the host's wave code plays (the huge and final wave sounds go with their
        /// texts already, HostCapture).</summary>
        static void Sound(int theSoundID)
        {
            if (HostCapture.On && HostCapture.InWaveCode && theSoundID != 32 && theSoundID != 33) Send(VisualEvent.Sound(theSoundID));
        }

        static void ZombieHit(Zombie __instance) { if (HostCapture.On && __instance != null && HostCapture.TryId(__instance.Pointer, out var id)) Send(VisualEvent.ZombieFlash(id)); }
        static void PlantFlash(Plant __instance) { if (HostCapture.On && __instance != null && HostCapture.TryId(__instance.Pointer, out var id)) Send(VisualEvent.PlantFlash(id)); }

        static void Particle(ParticleType particleType, Vector2 position, int layerRow, bool lim, float scale)
        {
            if (HostCapture.On) Send(VisualEvent.Particle((int)particleType, position.x, position.y, layerRow, lim, scale));
        }

        // Smoke, dust and the like (150+ game classes use this maker, not ParticleManager).
        static void Effect(int theParticleType, Vector3 position, int row, bool setLayer)
        {
            if (HostCapture.On) Send(VisualEvent.Effect(theParticleType, position.x, position.y, position.z, row, setLayer));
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
