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
        public static void Apply(HarmonyLib.Harmony h, Action<string> fail)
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
            Hook(A, "SetTrigger", new[] { typeof(string) }, nameof(TriggerS));
            Hook(A, "SetTrigger", new[] { typeof(int) }, nameof(TriggerI));
            Hook(A, "SetBool", new[] { typeof(string), typeof(bool) }, nameof(BoolS));
            Hook(A, "SetBool", new[] { typeof(int), typeof(bool) }, nameof(BoolI));
            Hook(A, "SetFloat", new[] { typeof(string), typeof(float) }, nameof(FloatS));
            Hook(A, "SetFloat", new[] { typeof(int), typeof(float) }, nameof(FloatI));
            Hook(A, "SetInteger", new[] { typeof(string), typeof(int) }, nameof(IntS));
            Hook(A, "SetInteger", new[] { typeof(int), typeof(int) }, nameof(IntI));
            Hook(A, "set_speed", null, nameof(Speed));
            Hook(typeof(Zombie), "TakeDamage", null, nameof(ZombieHit));
            Hook(typeof(Plant), "FlashOnce", null, nameof(PlantFlash));
            Hook(typeof(ParticleManager), "SetParticle", null, nameof(Particle));
            Hook(typeof(NumberPopManager), "SetPopUp", null, nameof(Pop));
        }

        // The game sets some parameters every frame with the same value (first visuals pass: 653 103 events in one level):
        // a parameter or speed goes out only when it changes. Per level (Reset).
        static readonly Dictionary<(uint Id, int Hash, VisualKind Kind), int> _last = new Dictionary<(uint, int, VisualKind), int>();
        static readonly Dictionary<VisualKind, long> _sent = new Dictionary<VisualKind, long>(), _same = new Dictionary<VisualKind, long>();

        public static void Reset()
        {
            if (_sent.Count > 0 || _same.Count > 0)
                MpLog.I.Info(LogCat.STATE, "mirror visuals this level: sent " + string.Join(", ", _sent.Select(kv => kv.Key + " " + kv.Value))
                    + "; unchanged, not sent " + string.Join(", ", _same.Select(kv => kv.Key + " " + kv.Value)));
            _last.Clear(); _keysOf.Clear(); _sent.Clear(); _same.Clear();
        }

        // Per entity, the keys it has in _last: a removal drops only its own (review: a scan of the whole table per removal).
        static readonly Dictionary<uint, List<(uint, int, VisualKind)>> _keysOf = new Dictionary<uint, List<(uint, int, VisualKind)>>();

        public static void Forget(uint id)
        {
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

        static void ZombieHit(Zombie __instance) { if (HostCapture.On && __instance != null && HostCapture.TryId(__instance.Pointer, out var id)) Send(VisualEvent.ZombieFlash(id)); }
        static void PlantFlash(Plant __instance) { if (HostCapture.On && __instance != null && HostCapture.TryId(__instance.Pointer, out var id)) Send(VisualEvent.PlantFlash(id)); }

        static void Particle(ParticleType particleType, Vector2 position, int layerRow, bool lim, float scale)
        {
            if (HostCapture.On) Send(VisualEvent.Particle((int)particleType, position.x, position.y, layerRow, lim, scale));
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
