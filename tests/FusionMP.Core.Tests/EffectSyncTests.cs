using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FusionMP.Core.Mirror;
using FusionMP.Core.Net;

namespace FusionMP.Core.Tests
{
    /// <summary>Effect sync (owner 2026-12-09: Doomstorm = Doom-shroom + Blover; friends get every effect, lawn sound and
    /// screen shake): the new visual kinds, the per-frame and per-second limits, the parent path and the sound rule.</summary>
    public static class EffectSyncTests
    {
        static IMessage RoundTrip(IMessage m) => MessageCodec.Decode(new Frame(m.Type, 1, 2, MessageCodec.ToPayload(m)));

        static readonly VisualRot Tilt = new VisualRot(0f, 0f, 0.38268343f, 0.9238795f);

        [Test]
        public static void Effect_NewKinds_RoundTrip()
        {
            var all = new[]
            {
                VisualEvent.Effect(27, 1.5f, -2.25f, -0.5f, 3, true, Tilt),
                VisualEvent.Effect(25, 0.25f, 0.5f, 0f, 11, false, new VisualRot(0, 0, 0, 1), parent: 41, path: EffectPathOf(2, 0), seq: 77),
                VisualEvent.EffectPrefab("RadiationEffect", -1f, 2f, 0.1f, 4, true, Tilt, parent: 9, path: 0, seq: 78),
                VisualEvent.EffectHide(77),
                VisualEvent.Shake(0.4f),
                VisualEvent.Sound(70, 0.6f, 1.2f),
            };
            var r = (VisualBatch)RoundTrip(new VisualBatch(5, 2000, all));
            Check.Equal(all.Length, r.Events.Length, "events");
            for (int i = 0; i < all.Length; i++) Check.True(r.Events[i] == all[i], $"event {i}: sent {all[i]}, got {r.Events[i]}");
        }

        static uint EffectPathOf(params int[] idx) { Check.True(EffectPath.Pack(idx, out uint p), "pack"); return p; }

        [Test]
        public static void Effect_PrefabKey_TooLong_RefusedBothWays()
        {
            var e = VisualEvent.EffectPrefab(new string('k', VisualEvent.MaxKey + 1), 0, 0, 0, 11, true, Tilt);
            Check.Throws<ArgumentException>(() => MessageCodec.ToPayload(new VisualBatch(1, 1, new[] { e })));
            var ms = new MemoryStream(); var w = new BinaryWriter(ms);
            w.Write(1u); w.Write(1u); w.Write((ushort)1); w.Write((byte)VisualKind.EffectPrefab);
            w.Write(0u); w.Write(0); w.Write((byte)(VisualEvent.MaxKey + 1));
            w.Write(Enumerable.Repeat((byte)'k', VisualEvent.MaxKey + 1).ToArray());
            Check.Throws<FrameException>(() => MessageCodec.Decode(new Frame(MsgType.VisualBatch, 1, 1, ms.ToArray())));
        }

        [Test]
        public static void EffectPath_PacksAndUnpacks()
        {
            Check.True(EffectPath.Pack(Array.Empty<int>(), out uint root) && root == 0, "the entity itself is path 0");
            Check.True(EffectPath.Unpack(0).Count == 0, "path 0 is the entity itself");
            foreach (var idx in new[] { new[] { 0 }, new[] { 3, 0, 2 }, new[] { 254, 1, 0, 7 } })
            {
                Check.True(EffectPath.Pack(idx, out uint p), "pack " + string.Join(",", idx));
                Check.True(EffectPath.Unpack(p).SequenceEqual(idx), $"round trip {string.Join(",", idx)} -> {string.Join(",", EffectPath.Unpack(p))}");
            }
            Check.True(!EffectPath.Pack(new[] { 0, 0, 0, 0, 0 }, out _), "deeper than 4 levels is refused");
            Check.True(!EffectPath.Pack(new[] { 255 }, out _), "index 255 is refused");
            Check.True(!EffectPath.Pack(new[] { -1 }, out _), "negative index is refused");
        }

        // ---------------------------------------------------------------- rate

        [Test]
        public static void Rate_SameSoundSameFrame_SentOnce()
        {
            var g = new VisualRate();
            Check.True(g.Admit(VisualKind.Sound, 70, frame: 10, nowMs: 0), "first sound 70");
            Check.True(!g.Admit(VisualKind.Sound, 70, frame: 10, nowMs: 0), "same sound, same frame: a repeat");
            Check.True(g.Admit(VisualKind.Sound, 87, frame: 10, nowMs: 0), "another sound, same frame");
            Check.True(g.Admit(VisualKind.Sound, 70, frame: 11, nowMs: 16), "same sound, next frame");
            Check.Equal(1L, g.Repeats.GetValueOrDefault(VisualKind.Sound), "repeats counted");
            Check.True(g.Admit(VisualKind.Shake, 0, frame: 12, nowMs: 32) && !g.Admit(VisualKind.Shake, 0, frame: 12, nowMs: 32), "one shake per frame");
        }

        [Test]
        public static void Rate_Burst_CappedAndCounted()
        {
            var g = new VisualRate();
            var (burst, _) = VisualRate.LimitOf(VisualKind.Effect);
            int passed = 0;
            for (int i = 0; i < burst * 3; i++) if (g.Admit(VisualKind.Effect, 27, frame: 1, nowMs: 0)) passed++;
            Check.Equal(burst, passed, "one window, one kind: the burst passes, the rest is dropped");
            Check.Equal((long)(burst * 2), g.Dropped.GetValueOrDefault(VisualKind.Effect), "drops counted");
            // A DoomBlover with 50 zombies makes 50 splats a second: all of them pass at its pace.
            var d = new VisualRate();
            int ok = 0;
            for (int s = 0; s < 10; s++) { d.NextWindow(); for (int z = 0; z < 50; z++) if (d.Admit(VisualKind.Effect, 27, frame: s * 60, nowMs: s * 1000)) ok++; }
            Check.Equal(500, ok, "50 splats a second for 10 s all sent");
        }

        [Test]
        public static void Rate_FirstOfEachKind_NeverDropped()
        {
            var g = new VisualRate();
            // Use up the whole budget with many kinds of particle in one window.
            for (int k = 0; k < VisualRate.TotalBurst * 2; k++) g.Admit(VisualKind.Particle, k, frame: 1, nowMs: 0);
            Check.True(g.Dropped.GetValueOrDefault(VisualKind.Particle) == 0, "each key's first passes: nothing dropped");
            Check.True(!g.Admit(VisualKind.Particle, 0, frame: 1, nowMs: 0), "a second of an old key with the budget gone is dropped");
            Check.True(g.Admit(VisualKind.Effect, 25, frame: 1, nowMs: 0), "a new kind still passes (the doom cloud is never lost)");
            Check.True(g.Admit(VisualKind.Shake, 0, frame: 1, nowMs: 0), "its shake too");
            g.NextWindow();
            Check.True(g.Admit(VisualKind.Particle, 0, frame: 2, nowMs: 50), "next window: the first of an old key passes again");
        }

        [Test]
        public static void Rate_Refills_OverTime()
        {
            var g = new VisualRate();
            var (burst, perSecond) = VisualRate.LimitOf(VisualKind.Effect);
            for (int i = 0; i < burst + 5; i++) g.Admit(VisualKind.Effect, 27, frame: 1, nowMs: 0);
            Check.True(!g.Admit(VisualKind.Effect, 27, frame: 1, nowMs: 0), "empty");
            int ok = 0;
            for (int i = 0; i < perSecond * 2; i++) if (g.Admit(VisualKind.Effect, 27, frame: 2, nowMs: 1000)) ok++;
            Check.Equal(perSecond, ok, "a second later: one second's worth");
        }

        [Test]
        public static void Rate_UnratedKinds_AlwaysPass()
        {
            var g = new VisualRate();
            for (int i = 0; i < 5000; i++)
            {
                Check.True(g.Admit(VisualKind.Trigger, 5, frame: 1, nowMs: 0), "trigger");
                Check.True(g.Admit(VisualKind.EffectHide, 5, frame: 1, nowMs: 0), "a hide follows its effect and is never dropped");
                Check.True(g.Admit(VisualKind.Buff, 5, frame: 1, nowMs: 0), "buff");
            }
            Check.True(g.Dropped.Count == 0 && g.Repeats.Count == 0, "nothing counted");
        }

        [Test]
        public static void Rate_Reset_ClearsCounts()
        {
            var g = new VisualRate();
            for (int i = 0; i < 1000; i++) g.Admit(VisualKind.Effect, 1, frame: 1, nowMs: 0);
            g.Admit(VisualKind.Sound, 1, 1, 0); g.Admit(VisualKind.Sound, 1, 1, 0);
            g.Reset();
            Check.True(g.Dropped.Count == 0 && g.Repeats.Count == 0, "counts cleared");
            Check.True(g.Admit(VisualKind.Sound, 1, 1, 0), "same frame number after a reset is a new level");
        }

        // ---------------------------------------------------------------- sounds

        [Test]
        public static void SoundRule_Host_SendsLawnSoundsOnly()
        {
            Check.True(!SoundRule.HostSends(streaming: false, sound: 70, uiDepth: 0, lawnDepth: 0, scopesReady: true), "no level: nothing");
            Check.True(SoundRule.HostSends(true, 70, 0, 0, true), "lawn code (no UI on the stack): sent");
            Check.True(SoundRule.HostSends(true, 87, 0, 0, true), "Blover's blow: sent");
            Check.True(!SoundRule.HostSends(true, 32, 0, 0, true) && !SoundRule.HostSends(true, 33, 0, 0, true), "huge and final wave sounds go with their texts");
            Check.True(!SoundRule.HostSends(true, 5, 1, 0, true), "the host's own menu click: not sent");
            Check.True(SoundRule.HostSends(true, 5, 1, 1, true), "a lawn action the host's click made (planting): sent");
            Check.True(SoundRule.HostSends(true, 5, 1, 0, false), "UI scopes unknown: everything in the level is sent");
        }

        [Test]
        public static void SoundRule_Friend_OwnLawnSilent_OwnUiPlays()
        {
            Check.True(SoundRule.FriendPlays(blocking: false, replay: false, uiDepth: 0, lawnDepth: 0, localShow: false, scopesReady: true), "outside a mirrored level: everything plays");
            Check.True(!SoundRule.FriendPlays(true, false, 0, 0, false, true), "its own lawn code: silent (the host sends it)");
            Check.True(SoundRule.FriendPlays(true, true, 0, 0, false, true), "a host sound replayed: plays");
            Check.True(SoundRule.FriendPlays(true, false, 1, 0, false, true), "its own click or menu: plays");
            Check.True(!SoundRule.FriendPlays(true, false, 1, 1, false, true), "a lawn action under its click: silent");
            Check.True(SoundRule.FriendPlays(true, false, 0, 0, true, true), "its own win show: plays");
            Check.True(SoundRule.FriendPlays(true, false, 0, 0, false, false), "UI scopes unknown: plays (never mute its clicks)");
        }

        // ---------------------------------------------------------------- review fixes

        [Test]
        public static void FogBlown_RoundTrip_AndOncePerFrame()
        {
            var all = new[] { VisualEvent.FogBlown(), VisualEvent.Shake(0.2f) };
            var r = (VisualBatch)RoundTrip(new VisualBatch(5, 2000, all));
            Check.Equal(all.Length, r.Events.Length, "events");
            for (int i = 0; i < all.Length; i++) Check.True(r.Events[i] == all[i], $"event {i}: sent {all[i]}, got {r.Events[i]}");
            var g = new VisualRate();
            Check.True(VisualRate.Rated(VisualKind.FogBlown), "fog blows are limited");
            Check.True(g.Admit(VisualKind.FogBlown, 0, frame: 3, nowMs: 0), "first blow");
            Check.True(!g.Admit(VisualKind.FogBlown, 0, frame: 3, nowMs: 0), "two Blovers in one frame: one blow");
            Check.True(g.Admit(VisualKind.FogBlown, 0, frame: 4, nowMs: 16), "next frame");
        }

        [Test]
        public static void SoundRule_Host_WaveCodeUnderAClick_Sent()
        {
            // The next-wave button (UGUI, a UI scope) runs Board.StartNextWave -> NewZombieUpdate: its sounds are lawn.
            Check.True(SoundRule.HostSends(true, 70, uiDepth: 1, lawnDepth: 0, scopesReady: true, inWaveCode: true), "wave code under a UI scope: sent");
            Check.True(!SoundRule.HostSends(true, 32, 1, 0, true, inWaveCode: true), "the huge wave sound still goes with its text");
            Check.True(!SoundRule.HostSends(false, 70, 0, 0, true, inWaveCode: true), "no level: nothing");
        }

        [Test]
        public static void SoundScopes_HostLawnActionsFromClicks_AreLawn()
        {
            // Review: Mouse.Update (a UI scope) runs the shovel, hammer, wheelbarrow, vase, lawn clicks (suns), upgrade cards
            // and the next wave: on the host these are lawn, so friends hear them.
            foreach (var (t, m) in new[] { ("Shovel", "Use"), ("Hammer", "Use"), ("Wheel", "Use"), ("ScaryPot", "Hitted"),
                ("Mouse", "LeftClickWithSomeThing"), ("Mouse", "LeftClickWithNothing"), ("Mouse", "ClickCard"), ("Mouse", "TryToPickPlant"),
                ("Board", "StartNextWave"), ("Mouse", "TryToSetPlantByCard"), ("Mouse", "TryToSetPlantByGlove"), ("Mouse", "HammerClick") })
            {
                var hit = SoundScopeTable.Hooks.Where(h => h.Type == t && h.Method == m).ToList();
                Check.Equal(1, hit.Count, $"{t}.{m} is one scope");
                Check.True(SoundScopeTable.CountsAsLawn(hit[0].Role, isHost: true), $"{t}.{m}: lawn on the host");
            }
            // On a friend these clicks become requests or stay its own (a card it picks up, a sun it clicks): unchanged there.
            foreach (var (t, m) in new[] { ("Mouse", "LeftClickWithNothing"), ("Mouse", "ClickCard"), ("Mouse", "TryToPickPlant") })
                Check.True(!SoundScopeTable.CountsAsLawn(SoundScopeTable.Hooks.First(h => h.Type == t && h.Method == m).Role, isHost: false), $"{t}.{m}: not lawn on a friend");
            Check.True(SoundScopeTable.Hooks.Any(h => h.Type == "Mouse" && h.Method == "Update" && h.Role == ScopeRole.Ui), "the lawn mouse is still a UI scope");
            Check.Equal(SoundScopeTable.Hooks.Length, SoundScopeTable.Hooks.Select(h => h.Type + "." + h.Method).Distinct().Count(), "no scope twice");
        }

        [Test]
        public static void FriendGuard_EffectsOnlyFromTheHostsReplay()
        {
            // Review: Plant.Upgrade (run by the mirror under MirrorCall) calls ParticleManager.Spawn; the host sends that
            // spawn too, so the mirror's own call must not make it (it showed twice).
            Check.True(!FriendGuard.Runs(GuardKind.Effect, blocking: true, mirrorCall: true, effectReplay: false), "an effect inside a mirror create or upgrade: skipped");
            Check.True(FriendGuard.Runs(GuardKind.Effect, true, mirrorCall: false, effectReplay: true), "the host's effect replayed: runs");
            Check.True(!FriendGuard.Runs(GuardKind.Effect, true, false, false), "the friend's own lawn code: skipped");
            Check.True(FriendGuard.Runs(GuardKind.Effect, blocking: false, mirrorCall: false, effectReplay: false), "not blocking: runs");
            Check.True(FriendGuard.Runs(GuardKind.Create, true, mirrorCall: true, effectReplay: false), "a mirror create still runs");
            Check.True(!FriendGuard.Runs(GuardKind.Create, true, false, false), "a create by the friend's own logic: skipped");
            Check.True(!FriendGuard.Runs(GuardKind.Create, true, false, effectReplay: true), "an effect replay does not let a create through");
        }
    
        [Test]
        public static void FriendGuard_DropsNeverOnAFriend()
        {
            // 6 players 2026-12-10: a burnt zombie's replay (SetCarred under MirrorCall) reached the zombie's drop code and a
            // gift box appeared on the friend alone. A zombie's drops (gift, items, cards, sun, wheat) are the host's only:
            // they come over as their own objects. Blocked on a friend even inside a mirror call or a replay.
            Check.True(!FriendGuard.Runs(GuardKind.Drop, blocking: true, mirrorCall: true, effectReplay: false), "inside a mirror call: skipped");
            Check.True(!FriendGuard.Runs(GuardKind.Drop, true, false, effectReplay: true), "inside an effect replay: skipped");
            Check.True(!FriendGuard.Runs(GuardKind.Drop, true, false, false), "the friend's own logic: skipped");
            Check.True(FriendGuard.Runs(GuardKind.Drop, blocking: false, mirrorCall: false, effectReplay: false), "not blocking (host, solo): runs");
        }

        [Test]
        public static void Charred_RoundTrip()
        {
            // Owner 2026-12-09: zombies a doom kills turn to ash on the host, but on friends kept their look and vanished.
            var e = VisualEvent.Charred(77u);
            Check.Equal(VisualKind.Charred, e.Kind);
            var r = (VisualBatch)RoundTrip(new VisualBatch(5, 2000, new[] { e }));
            Check.Equal(1, r.Events.Length, "events");
            Check.True(r.Events[0] == e, "zombie id travels: " + r.Events[0]);
        }
    }
}
