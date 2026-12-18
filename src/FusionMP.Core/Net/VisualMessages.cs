using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FusionMP.Core.Net
{
    /// <summary>What the host's game showed. Friends replay the same game call on their copy of the entity.</summary>
    public enum VisualKind : byte
    {
        /// <summary>Animator.SetTrigger(Hash) on entity Id.</summary>
        Trigger = 1,
        /// <summary>Animator.SetBool(Hash, A != 0).</summary>
        Bool = 2,
        /// <summary>Animator.SetFloat(Hash, F).</summary>
        Float = 3,
        /// <summary>Animator.SetInteger(Hash, A).</summary>
        Int = 4,
        /// <summary>Animator.speed = F.</summary>
        AnimSpeed = 5,
        /// <summary>The zombie's 0.2 s hit flash.</summary>
        ZombieFlash = 6,
        /// <summary>Plant.FlashOnce (bitten or hit).</summary>
        PlantFlash = 7,
        /// <summary>ParticleManager.SetParticle(type A, (X, Y), row B, lim, scale F).</summary>
        Particle = 8,
        /// <summary>NumberPopManager.SetPopUp at (X, Y) with Text, colour A (RGBA), move type B.</summary>
        Pop = 9,
        /// <summary>ParticleManager.Spawn(type A, (X, Y, F), row B, set layer Flag, rotation Rot, parent): 4.2's second particle
        /// path (the doom cloud, DoomBlover's splats, melon splashes ...). With a parent, Id is the entity that owns it, Path
        /// the child under it (EffectPath) and (X, Y, F) is local to that child. Hash numbers it for <see cref="EffectHide"/>.</summary>
        Effect = 10,
        /// <summary>A status effect on entity Id (slow, freeze, burn...): effect type A, on or off (Flag), duration F, value X.</summary>
        Buff = 11,
        /// <summary>GameAPP.PlaySound(A, volume X, pitch F): a lawn sound of the host's level (SoundRule).</summary>
        Sound = 12,
        /// <summary>ParticleManager.Spawn(prefab, ...) as <see cref="Effect"/>, the prefab named by Text (its name).</summary>
        EffectPrefab = 13,
        /// <summary>Particle_doom.HideSprite on the effect numbered Hash (BoardAction.SetDoom and ConfigureDoomParticle do it
        /// right after the spawn).</summary>
        EffectHide = 14,
        /// <summary>ScreenShake.TriggerShake(duration F).</summary>
        Shake = 15,
        /// <summary>FogMgr.Blown: a Blover blew the fog away (it comes back by itself on every copy).</summary>
        FogBlown = 16,
        /// <summary>Zombie.SetCarred on entity Id: a zombie burnt by a doom, jalapeno ... turns to ash.</summary>
        Charred = 17,
        /// <summary>A player swung the hammer at world point (X, Y) (owner 2026-12-09: a friend's swing shows on every copy);
        /// A = that player's id (its own copy already shows the swing with its own hammer).</summary>
        ToolSwing = 18,
        /// <summary>BoardAction.CreateFireAnim(row B): a jalapeno's fire along a row (the look only; the host's damage is its own).</summary>
        FireRow = 19,
        /// <summary>The ice-shroom burst of BoardAction.CreateFreeze at (X, Y), with its sprite (Flag): the prefab only, never the freeze.</summary>
        IceBurst = 20,
        /// <summary>Tower_electricOnion.CreateLine on plant Id from (X, Y) to (Rot.X, Rot.Y), width F: the electric onion's arc.</summary>
        ElectricArc = 21,
        /// <summary>FreezedPlant.InitFreezedPlant(plant type A) on ice block Id: the plant shown inside the ice.</summary>
        FrozenPlant = 22,
        /// <summary>A plant's own child Path (EffectPath) shown (Flag) at world (X, Y) with z angle F, or hidden: a sniper's aim marker.</summary>
        ChildPose = 23,
        /// <summary>A lantern's laser (LaserBullet): row B from (X, Y) to (Rot.X, Rot.Y), hit point (Rot.Z, Rot.W), total distance F,
        /// hit type A, life Hash ms. Friends draw it with the game's visual calls only (CreateLaserGameObject, SetLaserColorGradient).</summary>
        Laser = 24,
        /// <summary>A laser umbrella's beam (helper Id: a LaserUmbrella channel object, theLight): on (Flag) from (X, Y) to (Rot.X, Rot.Y), its spark at (Rot.Z, Rot.W); or off.</summary>
        Beam = 25,
        /// <summary>A plant's stage objects (UltimateFurnace es1..es3): stage A on plant Id.</summary>
        Stage = 26,
        /// <summary>A line a plant draws to one target (IceLaserUmbrella lineRenderers): plant Id, target key Hash, on (Flag) from
        /// (X, Y) to (Rot.X, Rot.Y), width F, start and end colours A and B (RGBA, 8 bits each); or off.</summary>
        PlantBeam = 27,
        /// <summary>A child of entity Id at Path shown (Flag) or hidden, not moved (a held bullet copy's parts).</summary>
        ChildActive = 28,
        /// <summary>A tower defense tower (plant Id): its upgrade step A (the game's TowerUpgradeType) and the way it faces B (Towards).</summary>
        Tower = 29,
    }

    /// <summary>A rotation (Quaternion) on the wire.</summary>
    public readonly record struct VisualRot(float X, float Y, float Z, float W);

    /// <summary>One visual event. Fields unused by a kind are 0 (and Text null) and do not travel.</summary>
    public readonly record struct VisualEvent(VisualKind Kind, uint Id, int Hash, int A, int B, float X, float Y, float F, bool Flag, string? Text, VisualRot Rot = default, uint Path = 0)
    {
        public const int MaxText = 32, MaxKey = 64, MaxRow = 15;

        public static VisualEvent Trigger(uint id, int hash) => new VisualEvent(VisualKind.Trigger, id, hash, 0, 0, 0, 0, 0, false, null);
        public static VisualEvent Bool(uint id, int hash, bool v) => new VisualEvent(VisualKind.Bool, id, hash, v ? 1 : 0, 0, 0, 0, 0, false, null);
        public static VisualEvent Float(uint id, int hash, float v) => new VisualEvent(VisualKind.Float, id, hash, 0, 0, 0, 0, v, false, null);
        public static VisualEvent Int(uint id, int hash, int v) => new VisualEvent(VisualKind.Int, id, hash, v, 0, 0, 0, 0, false, null);
        public static VisualEvent AnimSpeed(uint id, float speed) => new VisualEvent(VisualKind.AnimSpeed, id, 0, 0, 0, 0, 0, speed, false, null);
        public static VisualEvent ZombieFlash(uint id) => new VisualEvent(VisualKind.ZombieFlash, id, 0, 0, 0, 0, 0, 0, false, null);
        public static VisualEvent PlantFlash(uint id) => new VisualEvent(VisualKind.PlantFlash, id, 0, 0, 0, 0, 0, 0, false, null);
        public static VisualEvent Particle(int type, float x, float y, int row, bool lim, float scale) => new VisualEvent(VisualKind.Particle, 0, 0, type, row, x, y, scale, lim, null);
        public static VisualEvent Effect(int type, float x, float y, float z, int row, bool setLayer, VisualRot rot, uint parent = 0, uint path = 0, int seq = 0) => new VisualEvent(VisualKind.Effect, parent, seq, type, row, x, y, z, setLayer, null, rot, path);
        public static VisualEvent EffectPrefab(string key, float x, float y, float z, int row, bool setLayer, VisualRot rot, uint parent = 0, uint path = 0, int seq = 0) => new VisualEvent(VisualKind.EffectPrefab, parent, seq, 0, row, x, y, z, setLayer, key, rot, path);
        public static VisualEvent EffectHide(int seq) => new VisualEvent(VisualKind.EffectHide, 0, seq, 0, 0, 0, 0, 0, false, null);
        public static VisualEvent Shake(float duration) => new VisualEvent(VisualKind.Shake, 0, 0, 0, 0, 0, 0, duration, false, null);
        public static VisualEvent Charred(uint id) => new VisualEvent(VisualKind.Charred, id, 0, 0, 0, 0, 0, 0, false, null);
        public static VisualEvent FogBlown() => new VisualEvent(VisualKind.FogBlown, 0, 0, 0, 0, 0, 0, 0, false, null);
        public static VisualEvent Buff(uint id, int type, bool on, float duration, float value) => new VisualEvent(VisualKind.Buff, id, 0, type, 0, value, 0, duration, on, null);
        public static VisualEvent Sound(int sound, float volume = 0.5f, float pitch = 1f) => new VisualEvent(VisualKind.Sound, 0, 0, sound, 0, volume, 0, pitch, false, null);
        public static VisualEvent ToolSwing(byte player, float x, float y) => new VisualEvent(VisualKind.ToolSwing, 0, 0, player, 0, x, y, 0, false, null);
        public static VisualEvent FireRow(int row) => new VisualEvent(VisualKind.FireRow, 0, 0, 0, row, 0, 0, 0, false, null);
        public static VisualEvent IceBurst(float x, float y, bool sprite) => new VisualEvent(VisualKind.IceBurst, 0, 0, 0, 0, x, y, 0, sprite, null);
        public static VisualEvent ElectricArc(uint plant, float x, float y, float toX, float toY, float width) => new VisualEvent(VisualKind.ElectricArc, plant, 0, 0, 0, x, y, width, false, null, new VisualRot(toX, toY, 0, 0));
        public static VisualEvent FrozenPlant(uint block, int plantType) => new VisualEvent(VisualKind.FrozenPlant, block, 0, plantType, 0, 0, 0, 0, false, null);
        public static VisualEvent ChildPose(uint plant, uint path, bool on, float x, float y, float angle) => new VisualEvent(VisualKind.ChildPose, plant, 0, 0, 0, x, y, angle, on, null, default, path);
        public static VisualEvent Laser(int row, float fromX, float fromY, float toX, float toY, float hitX, float hitY, float distance, int hitType, float life)
            => new VisualEvent(VisualKind.Laser, 0, (int)Math.Round(Math.Clamp(life, 0f, 60f) * 1000f), hitType, row, fromX, fromY, distance, false, null, new VisualRot(toX, toY, hitX, hitY));
        public static VisualEvent Beam(uint helper, bool on, float fromX, float fromY, float toX, float toY, float sparkX, float sparkY)
            => new VisualEvent(VisualKind.Beam, helper, 0, 0, 0, fromX, fromY, 0, on, null, new VisualRot(toX, toY, sparkX, sparkY));
        public static VisualEvent PlantBeam(uint plant, int key, bool on, float fromX, float fromY, float toX, float toY, float width, int startColor, int endColor)
            => new VisualEvent(VisualKind.PlantBeam, plant, key, startColor, endColor, fromX, fromY, width, on, null, new VisualRot(toX, toY, 0, 0));
        public static VisualEvent ChildActive(uint entity, uint path, bool on) => new VisualEvent(VisualKind.ChildActive, entity, 0, 0, 0, 0, 0, 0, on, null, default, path);
        public static VisualEvent Tower(uint plant, int upgrade, int towards) => new VisualEvent(VisualKind.Tower, plant, 0, upgrade, towards, 0, 0, 0, false, null);
        public static VisualEvent Stage(uint plant, int stage) => new VisualEvent(VisualKind.Stage, plant, 0, stage, 0, 0, 0, 0, false, null);
        public const int MaxStage = 3;
        public static VisualEvent Pop(float x, float y, string text, uint rgba, int moveType) => new VisualEvent(VisualKind.Pop, 0, 0, unchecked((int)rgba), moveType, x, y, 0, false, text);

        internal void WriteTo(BinaryWriter w)
        {
            w.Write((byte)Kind);
            switch (Kind)
            {
                case VisualKind.Trigger: w.Write(Id); w.Write(Hash); break;
                case VisualKind.Bool: case VisualKind.Int: w.Write(Id); w.Write(Hash); w.Write(A); break;
                case VisualKind.Float: w.Write(Id); w.Write(Hash); w.Write(F); break;
                case VisualKind.AnimSpeed: w.Write(Id); w.Write(F); break;
                case VisualKind.ZombieFlash: case VisualKind.PlantFlash: w.Write(Id); break;
                case VisualKind.Particle: w.Write(A); w.Write(X); w.Write(Y); w.Write(B); w.Write(Flag); w.Write(F); break;
                case VisualKind.Effect: case VisualKind.EffectPrefab:
                    w.Write(Id); w.Write(Hash);
                    if (Kind == VisualKind.Effect) w.Write(A);
                    else
                    {
                        var k = Text ?? "";
                        var kb = Encoding.UTF8.GetBytes(k);
                        if (k.Length == 0 || k.Length > MaxKey || kb.Length > 255) throw new ArgumentException($"effect prefab key empty or too long: {k.Length} (limit {MaxKey})");
                        w.Write((byte)kb.Length); w.Write(kb);
                    }
                    w.Write(B); w.Write(X); w.Write(Y); w.Write(F); w.Write(Flag);
                    w.Write(Rot.X); w.Write(Rot.Y); w.Write(Rot.Z); w.Write(Rot.W); w.Write(Path);
                    break;
                case VisualKind.EffectHide: w.Write(Hash); break;
                case VisualKind.Shake: w.Write(F); break;
                case VisualKind.FogBlown: break;
                case VisualKind.Charred: w.Write(Id); break;
                case VisualKind.FireRow: w.Write((sbyte)Math.Clamp(B, -1, 127)); break;
                case VisualKind.IceBurst: w.Write(X); w.Write(Y); w.Write(Flag); break;
                case VisualKind.ElectricArc: w.Write(Id); w.Write(X); w.Write(Y); w.Write(Rot.X); w.Write(Rot.Y); w.Write(F); break;
                case VisualKind.FrozenPlant: w.Write(Id); w.Write(A); break;
                case VisualKind.ChildPose: w.Write(Id); w.Write(Path); w.Write(Flag); if (Flag) { w.Write(X); w.Write(Y); w.Write(F); } break;
                case VisualKind.Laser:
                    w.Write((sbyte)Math.Clamp(B, -1, 127)); w.Write(X); w.Write(Y); w.Write(Rot.X); w.Write(Rot.Y); w.Write(Rot.Z); w.Write(Rot.W); w.Write(F); w.Write(A); w.Write(Hash);
                    break;
                case VisualKind.Beam: w.Write(Id); w.Write(Flag); if (Flag) { w.Write(X); w.Write(Y); w.Write(Rot.X); w.Write(Rot.Y); w.Write(Rot.Z); w.Write(Rot.W); } break;
                case VisualKind.Stage: w.Write(Id); w.Write((sbyte)Math.Clamp(A, -1, 127)); break;
                case VisualKind.ChildActive: w.Write(Id); w.Write(Path); w.Write(Flag); break;
                case VisualKind.Tower: w.Write(Id); w.Write((byte)A); w.Write((byte)B); break;
                case VisualKind.PlantBeam:
                    w.Write(Id); w.Write(Hash); w.Write(Flag);
                    if (Flag) { w.Write(X); w.Write(Y); w.Write(Rot.X); w.Write(Rot.Y); w.Write(F); w.Write(A); w.Write(B); }
                    break;
                case VisualKind.ToolSwing:
                    if (A < 0 || A > 255) throw new ArgumentException("bad player " + A);
                    w.Write((byte)A); w.Write(X); w.Write(Y);
                    break;
                case VisualKind.Buff: w.Write(Id); w.Write(A); w.Write(Flag); w.Write(F); w.Write(X); break;
                case VisualKind.Sound: w.Write(A); w.Write(X); w.Write(F); break;
                case VisualKind.Pop:
                    var t = Text ?? "";
                    if (t.Length > MaxText) throw new ArgumentException($"pop text too long: {t.Length} (limit {MaxText})");
                    w.Write(X); w.Write(Y); w.Write(A); w.Write(B);
                    var bytes = Encoding.UTF8.GetBytes(t); w.Write((byte)bytes.Length); w.Write(bytes);
                    break;
                default: throw new ArgumentException("bad visual kind " + Kind);
            }
        }

        internal static VisualEvent ReadFrom(BinaryReader r)
        {
            var k = (VisualKind)r.ReadByte();
            switch (k)
            {
                case VisualKind.Trigger: return Trigger(r.ReadUInt32(), r.ReadInt32());
                case VisualKind.Bool: { uint id = r.ReadUInt32(); int h = r.ReadInt32(); return Bool(id, h, r.ReadInt32() != 0); }
                case VisualKind.Int: { uint id = r.ReadUInt32(); int h = r.ReadInt32(); return Int(id, h, r.ReadInt32()); }
                case VisualKind.Float: { uint id = r.ReadUInt32(); int h = r.ReadInt32(); return Float(id, h, r.ReadSingle()); }
                case VisualKind.AnimSpeed: { uint id = r.ReadUInt32(); return AnimSpeed(id, r.ReadSingle()); }
                case VisualKind.ZombieFlash: return ZombieFlash(r.ReadUInt32());
                case VisualKind.PlantFlash: return PlantFlash(r.ReadUInt32());
                case VisualKind.Particle:
                {
                    int type = r.ReadInt32(); float x = r.ReadSingle(), y = r.ReadSingle(); int row = r.ReadInt32(); bool lim = r.ReadBoolean();
                    return Particle(type, x, y, row, lim, r.ReadSingle());
                }
                case VisualKind.Effect: case VisualKind.EffectPrefab:
                {
                    uint parent = r.ReadUInt32(); int seq = r.ReadInt32();
                    int type = 0; string? key = null;
                    if (k == VisualKind.Effect) type = r.ReadInt32();
                    else
                    {
                        int n = r.ReadByte();
                        key = Encoding.UTF8.GetString(r.ReadBytes(n));
                        if (key.Length == 0 || key.Length > MaxKey) throw new FrameException("effect prefab key empty or too long: " + key.Length);
                    }
                    int row = r.ReadInt32(); float x = r.ReadSingle(), y = r.ReadSingle(), z = r.ReadSingle(); bool layer = r.ReadBoolean();
                    var rot = new VisualRot(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                    uint path = r.ReadUInt32();
                    return k == VisualKind.Effect ? Effect(type, x, y, z, row, layer, rot, parent, path, seq) : EffectPrefab(key!, x, y, z, row, layer, rot, parent, path, seq);
                }
                case VisualKind.EffectHide: return EffectHide(r.ReadInt32());
                case VisualKind.Shake: return Shake(r.ReadSingle());
                case VisualKind.FogBlown: return FogBlown();
                case VisualKind.Charred: return Charred(r.ReadUInt32());
                case VisualKind.FireRow:
                {
                    int row = r.ReadSByte();
                    if (row < 0 || row > MaxRow) throw new FrameException("bad fire row " + row);
                    return FireRow(row);
                }
                case VisualKind.IceBurst:
                {
                    float x = r.ReadSingle(), y = r.ReadSingle(); bool sprite = r.ReadBoolean();
                    if (!float.IsFinite(x) || !float.IsFinite(y)) throw new FrameException("bad ice burst point");
                    return IceBurst(x, y, sprite);
                }
                case VisualKind.ElectricArc:
                {
                    uint id = r.ReadUInt32(); float x = r.ReadSingle(), y = r.ReadSingle(), tx = r.ReadSingle(), ty = r.ReadSingle(), wd = r.ReadSingle();
                    if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(tx) || !float.IsFinite(ty) || !float.IsFinite(wd)) throw new FrameException("bad electric arc");
                    return ElectricArc(id, x, y, tx, ty, wd);
                }
                case VisualKind.FrozenPlant: { uint id = r.ReadUInt32(); return FrozenPlant(id, r.ReadInt32()); }
                case VisualKind.Laser:
                {
                    int row = r.ReadSByte();
                    float fx = r.ReadSingle(), fy = r.ReadSingle(), tx = r.ReadSingle(), ty = r.ReadSingle(), hx = r.ReadSingle(), hy = r.ReadSingle(), d = r.ReadSingle();
                    int hit = r.ReadInt32(), life = r.ReadInt32();
                    if (row < 0 || row > MaxRow) throw new FrameException("bad laser row " + row);
                    if (!float.IsFinite(fx) || !float.IsFinite(fy) || !float.IsFinite(tx) || !float.IsFinite(ty) || !float.IsFinite(hx) || !float.IsFinite(hy) || !float.IsFinite(d)) throw new FrameException("bad laser");
                    if (life < 0 || life > 60000) throw new FrameException("bad laser life " + life);
                    return Laser(row, fx, fy, tx, ty, hx, hy, d, hit, life / 1000f);
                }
                case VisualKind.Beam:
                {
                    uint id = r.ReadUInt32(); bool on = r.ReadBoolean();
                    if (!on) return Beam(id, false, 0, 0, 0, 0, 0, 0);
                    float fx = r.ReadSingle(), fy = r.ReadSingle(), tx = r.ReadSingle(), ty = r.ReadSingle(), sx = r.ReadSingle(), sy = r.ReadSingle();
                    if (!float.IsFinite(fx) || !float.IsFinite(fy) || !float.IsFinite(tx) || !float.IsFinite(ty) || !float.IsFinite(sx) || !float.IsFinite(sy)) throw new FrameException("bad beam");
                    return Beam(id, true, fx, fy, tx, ty, sx, sy);
                }
                case VisualKind.PlantBeam:
                {
                    uint id = r.ReadUInt32(); int key = r.ReadInt32(); bool on = r.ReadBoolean();
                    if (!on) return PlantBeam(id, key, false, 0, 0, 0, 0, 0, 0, 0);
                    float fx = r.ReadSingle(), fy = r.ReadSingle(), tx = r.ReadSingle(), ty = r.ReadSingle(), wd = r.ReadSingle();
                    int c0 = r.ReadInt32(), c1 = r.ReadInt32();
                    if (!float.IsFinite(fx) || !float.IsFinite(fy) || !float.IsFinite(tx) || !float.IsFinite(ty) || !float.IsFinite(wd) || wd < 0 || wd > 10) throw new FrameException("bad plant beam");
                    return PlantBeam(id, key, true, fx, fy, tx, ty, wd, c0, c1);
                }
                case VisualKind.ChildActive:
                {
                    uint id = r.ReadUInt32(), path = r.ReadUInt32(); bool on = r.ReadBoolean();
                    return ChildActive(id, path, on);
                }
                case VisualKind.Tower:
                {
                    uint id = r.ReadUInt32(); int up = r.ReadByte(), towards = r.ReadByte();
                    if (up > 3 || towards > 3) throw new FrameException("bad tower state " + up + "," + towards);
                    return Tower(id, up, towards);
                }
                case VisualKind.Stage:
                {
                    uint id = r.ReadUInt32(); int st = r.ReadSByte();
                    if (st < 0 || st > MaxStage) throw new FrameException("bad stage " + st);
                    return Stage(id, st);
                }
                case VisualKind.ChildPose:
                {
                    uint id = r.ReadUInt32(), path = r.ReadUInt32(); bool on = r.ReadBoolean();
                    if (!on) return ChildPose(id, path, false, 0, 0, 0);
                    float x = r.ReadSingle(), y = r.ReadSingle(), a = r.ReadSingle();
                    if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(a)) throw new FrameException("bad child pose");
                    return ChildPose(id, path, true, x, y, a);
                }
                case VisualKind.ToolSwing:
                {
                    byte who = r.ReadByte(); float x = r.ReadSingle(), y = r.ReadSingle();
                    if (!float.IsFinite(x) || !float.IsFinite(y)) throw new FrameException("bad swing point");
                    return ToolSwing(who, x, y);
                }
                case VisualKind.Pop:
                {
                    float x = r.ReadSingle(), y = r.ReadSingle(); int rgba = r.ReadInt32(), move = r.ReadInt32();
                    int n = r.ReadByte();
                    if (n > MaxText * 4) throw new FrameException("pop text too long: " + n);
                    var s = Encoding.UTF8.GetString(r.ReadBytes(n));
                    if (s.Length > MaxText) throw new FrameException("pop text too long: " + s.Length);
                    return Pop(x, y, s, unchecked((uint)rgba), move);
                }
                case VisualKind.Buff: { uint id = r.ReadUInt32(); int type = r.ReadInt32(); bool on = r.ReadBoolean(); float d = r.ReadSingle(); return Buff(id, type, on, d, r.ReadSingle()); }
                case VisualKind.Sound: { int id = r.ReadInt32(); float vol = r.ReadSingle(); return Sound(id, vol, r.ReadSingle()); }
                default: throw new FrameException("bad visual kind " + (byte)k);
            }
        }
    }

    /// <summary>One frame's visual events, in the order the host's game made them.</summary>
    public sealed record VisualBatch(uint LevelSeq, uint HostTick, VisualEvent[] Events) : IMessage
    {
        public MsgType Type => MsgType.VisualBatch;

        public void Write(BinaryWriter w)
        {
            if (Events == null) throw new ArgumentException("events is null");
            w.Write(LevelSeq); w.Write(HostTick);
            MWire.WCount(w, Events.Length, MirrorCaps.MaxBatch, "visual events");
            foreach (var e in Events) e.WriteTo(w);
        }

        public static VisualBatch Read(BinaryReader r)
        {
            uint seq = r.ReadUInt32(), tick = r.ReadUInt32();
            var a = new VisualEvent[MWire.Count(r, MirrorCaps.MaxBatch, "visual events")];
            for (int i = 0; i < a.Length; i++) a[i] = VisualEvent.ReadFrom(r);
            return new VisualBatch(seq, tick, a);
        }

        public static List<VisualBatch> Split(uint seq, uint tick, IReadOnlyList<VisualEvent> all)
        {
            var parts = new List<VisualBatch>();
            for (int i = 0; i < all.Count; i += MirrorCaps.MaxBatch)
            {
                int n = Math.Min(MirrorCaps.MaxBatch, all.Count - i);
                var chunk = new VisualEvent[n];
                for (int k = 0; k < n; k++) chunk[k] = all[i + k];
                parts.Add(new VisualBatch(seq, tick, chunk));
            }
            return parts;
        }
    }
}
