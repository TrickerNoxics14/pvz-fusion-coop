using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using FusionMP.Core.Level;
using FusionMP.Core.Logging;
using FusionMP.Core.Net;
using FusionMP.Core.Progress;
using FusionMP.Core.Play;

namespace FusionMP.Core.Session
{
    public enum JoinState { Idle, Connecting, InLobby, Refused, Lost }

    public sealed class JoinSession : IDisposable
    {
        const long TimeoutMs = 5000;
        /// <summary>Before the Welcome: a host busy loading a level may answer late.</summary>
        const long ConnectingTimeoutMs = 15000;
        const long PingEveryMs = 1000;
        static readonly TimeSpan GraceWait = TimeSpan.FromMilliseconds(500);
        static readonly TimeSpan ConnectTimeout = TimeSpan.FromMilliseconds(4000);

        readonly string _name;
        readonly string _password;
        readonly string _buildHash;
        readonly BuildFile[] _files;
        readonly Func<long> _nowMs;
        readonly MpLog _log;
        readonly JoinClient _client;
        readonly List<NetEvent> _evs = new List<NetEvent>();
        string _ip = ""; int _port;
        long _beganMs;
        long _nextPingAt;
        volatile bool _pinging;
        volatile bool _disposed;
        Thread? _pingThread;

        /// <summary>MyId while this player has no place in a session.</summary>
        public const byte NoId = 255;

        public JoinState State { get; private set; } = JoinState.Idle;
        public string StatusText { get; private set; } = "";
        /// <summary>NoId, and Players empty, unless State is InLobby: a lost or refused session has no roster.</summary>
        public byte MyId { get; private set; } = NoId;
        public string SessionId { get; private set; } = "";
        public IReadOnlyList<PlayerEntry> Players { get; private set; } = Array.Empty<PlayerEntry>();
        public ClockSync Clock { get; } = new ClockSync();
        public long BytesIn => _client.Conn?.BytesIn ?? 0;
        public long BytesOut => _client.Conn?.BytesOut ?? 0;

        public JoinSession(string myName, string password, string buildHash, BuildFile[] files, Func<long> nowMs, MpLog log)
        {
            _name = JoinRules.CleanName(myName, "Player");
            _password = password ?? "";
            _buildHash = buildHash; _files = files; _nowMs = nowMs; _log = log;
            _client = new JoinClient(nowMs, log) { FrameTap = OnFrameTap };
        }

        public void Begin(string ip, int port)
        {
            _ip = ip; _port = port;
            State = JoinState.Connecting;
            _beganMs = _nowMs();
            StatusText = $"Connecting to {ip}:{port}...";
            _log.SetPlayer(_name);
            _log.Write(LogCat.NET, LogLevel.Info, $"connecting to {ip}:{port} as \"{_name}\" (instance {_log.Instance})");
            _client.BeginConnect(ip, port, ConnectTimeout);
        }

        /// <summary>The host's Adventure progress; null until sent, or while friends use the host's plants anyway.</summary>
        public AdvProgress? HostProgress { get; private set; }

        /// <summary>The host's current level as this player sees it.</summary>
        public JoinLevel Level { get; } = new JoinLevel();
        /// <summary>Mirror messages of the running level, in arrival order, for the friend driver (main thread). Stale ones never get here.</summary>
        public Queue<IMessage> Mirror { get; } = new Queue<IMessage>();
        public const int MaxMirrorQueue = 50000;

        /// <summary>The vote now open in the running level; null when none.</summary>
        public ModifierBallot? Ballot { get; private set; }

        public void SendCast(ModifierCast c)
        {
            if (State == JoinState.InLobby) _client.Conn?.Send(c, 0);
        }

        public void SendPause(PauseOp op)
        {
            if (State == JoinState.InLobby) _client.Conn?.Send(new PauseRequest(Level.Seq, op), 0);
        }

        /// <summary>The host's scratch card; null when none is open.</summary>
        public ScratchState? Scratch { get; private set; }
        /// <summary>Scratch strokes not yet drawn (main thread).</summary>
        public Queue<ScratchInput> Strokes { get; } = new Queue<ScratchInput>();

        public void SendScratch(ScratchInput i)
        {
            if (State == JoinState.InLobby) _client.Conn?.Send(i, 0);
        }

        void NoScratch() { Scratch = null; Strokes.Clear(); }

        public void SendSyncDetail(SyncDetail d)
        {
            if (State != JoinState.InLobby) return;
            _client.Conn?.Send(d, 0);
        }

        void MirrorIn(IMessage m, uint seq)
        {
            if (seq != Level.Seq || Level.Phase != JoinPhase.Started) { Stale(m.Type, seq); return; }
            if (Mirror.Count >= MaxMirrorQueue)
            {
                Mirror.Dequeue();
                _log.Write(LogCat.SYNC, LogLevel.Warn, "mirror queue full; the oldest message was dropped (the driver is not keeping up)");
            }
            Mirror.Enqueue(m);
        }

        // ---------------------------------------------------------------- play (stage 3b)

        /// <summary>The host's answers to this friend's requests, any level (an old level's reply still clears its pending
        /// request; the driver ignores ids it does not know). Main thread drains.</summary>
        public Queue<ActionReply> Replies { get; } = new Queue<ActionReply>();
        /// <summary>This friend's packets from the host, running level only.</summary>
        public Queue<PacketState> Packets { get; } = new Queue<PacketState>();
        public const int MaxPlayQueue = 4096;

        /// <summary>This friend's conveyor belt from the host, running level only.</summary>
        public Queue<BeltState> Belt { get; } = new Queue<BeltState>();
        /// <summary>The host's exact belt poses (card positions, order, holders), running level only.</summary>
        public Queue<BeltPose> BeltPoses { get; } = new Queue<BeltPose>();
        public Queue<DropState> Drops { get; } = new Queue<DropState>();
        public Queue<UpgradeState> Upgrades { get; } = new Queue<UpgradeState>();
        /// <summary>This friend's own tool recharges from the host, running level only.</summary>
        public Queue<ToolState> Tools { get; } = new Queue<ToolState>();

        /// <summary>Sends a plant, shovel or collect request; only inside a started level (false otherwise, nothing sent).</summary>
        public bool Request(ActionRequest q)
        {
            if (State != JoinState.InLobby || Level.Phase != JoinPhase.Started || _client.Conn == null) return false;
            _log.Write(LogCat.INPUT, LogLevel.Info, $"level {q.LevelSeq}: request {q.ReqId}: {q.Kind} type={q.PlantType}{(q.Extra ? "x" : "")} cell={q.Row},{q.Col} id={q.EntityId}");
            _client.Conn.Send(q, 0);
            return true;
        }

        void PlayIn<T>(Queue<T> q, T m, string what)
        {
            // No drop-oldest (a lost reply would leave a request pending forever): the new one is refused, as an incident.
            if (q.Count >= MaxPlayQueue) { _log.Incident("play-queue", $"{what} queue full ({MaxPlayQueue}); one dropped (the driver is not draining)"); return; }
            q.Enqueue(m);
        }

        /// <summary>The level this friend is in was won (null until then); the driver clears it once rewarded.</summary>
        public LevelWon? Won { get; set; }

        /// <summary>The host's moment for letting the held opening pan go (this level only); null until it comes.</summary>
        public PanAt? Pan { get; set; }

        /// <summary>A repeat of the same LevelEnter (the host's replay) keeps the PanAt already received; a new level drops it.</summary>
        public static PanAt? PanAfterEnter(PanAt? pan, uint enterSeq) => pan != null && pan.LevelSeq == enterSeq ? pan : null;

        /// <summary>The host's moment for the camera's first move (this level only); null until it comes.</summary>
        public PanMove? Move { get; set; }

        public static PanMove? MoveAfterEnter(PanMove? move, uint enterSeq) => move != null && move.LevelSeq == enterSeq ? move : null;

        /// <summary>This copy's level is built and its time is held: the host waits for this before it sets the moment.</summary>
        public void SendPanReady()
        {
            if (State != JoinState.InLobby || Level.Enter == null) return;
            _log.Write(LogCat.LEVEL, LogLevel.Info, $"level {Level.Seq}: opening pan held, ready");
            _client.Conn?.Send(new PanReady(Level.Seq), 0);
        }

        /// <summary>Gift-box plants from the host not yet put in this friend's garden.</summary>
        public Queue<GardenGift> Gifts { get; } = new Queue<GardenGift>();

        /// <summary>The other players' pointers, latest only (null before the first), and when they came.</summary>
        public Cursors? Cursors { get; private set; }
        public long CursorsAtMs { get; private set; }

        /// <summary>This player's pointer; only inside a started level.</summary>
        public bool SendCursor(CursorPos c)
        {
            if (State != JoinState.InLobby || Level.Phase != JoinPhase.Started || _client.Conn == null) return false;
            _client.Conn.Send(new Cursors(Level.Seq, new[] { c }), 0);
            return true;
        }

        public void SendLoaded(bool ok, string reason, int[] unlocked)
        {
            if (State != JoinState.InLobby || Level.Enter == null) return;
            _log.Write(LogCat.LEVEL, LogLevel.Info, $"level {Level.Seq}: loaded ok={ok} unlocked={unlocked.Length}" + (ok ? "" : " reason=" + reason));
            if (unlocked.Length > LevelCaps.MaxUnlocked)
            {
                _log.Write(LogCat.LEVEL, LogLevel.Warn, $"unlocked list cut from {unlocked.Length} to {LevelCaps.MaxUnlocked}");
                unlocked = unlocked[..LevelCaps.MaxUnlocked];
            }
            _client.Conn?.Send(new LevelLoaded(Level.Seq, ok, TextLimit.Utf8(reason ?? "", LevelCaps.MaxTextBytes), unlocked), 0);
        }

        public void SendPicks(Pick[] picks, bool ready)
        {
            if (State != JoinState.InLobby || Level.Enter == null) return;
            _log.Write(LogCat.INPUT, LogLevel.Info, $"level {Level.Seq}: my picks " + string.Join(",", Array.ConvertAll(picks, x => x.Plant + (x.IsExtra ? "x" : ""))) + " ready=" + ready);
            if (picks.Length > LevelCaps.MaxPicks) picks = picks[..LevelCaps.MaxPicks];
            if (++PicksRev == 0) PicksRev = 1;
            _client.Conn?.Send(new MyPicks(Level.Seq, picks, ready, PicksRev), 0);
        }

        /// <summary>The revision of my last MyPicks; a PickState whose entry for me echoes it has seen that message.</summary>
        public ushort PicksRev { get; private set; }

        void Stale(MsgType t, uint seq) => _log.Write(LogCat.LEVEL, LogLevel.Info, $"stale {t} seq={seq} current={Level.Seq} from host");

        public void SetReady(bool ready)
        {
            if (State != JoinState.InLobby) return;
            _log.Write(LogCat.NET, LogLevel.Info, "ready change requested: " + ready);
            _client.Conn?.Send(new SetReady(ready), 0);
        }

        public void Tick()
        {
            if (State == JoinState.Idle) return;
            _evs.Clear();
            _client.Drain(_evs);
            foreach (var e in _evs)
            {
                switch (e)
                {
                    case Connected:
                        _log.Write(LogCat.NET, LogLevel.Info, $"join timing: connected after {_nowMs() - _beganMs} ms");
                        if (State == JoinState.Connecting)
                            _client.Conn?.Send(new Hello(Protocol.Version, _buildHash, _files, _name, _password), 0);
                        break;
                    case Received r:
                        if (State == JoinState.Connecting || State == JoinState.InLobby) HandleFrame(r.Frame);
                        break;
                    case Closed c:
                        OnClosed(c);
                        break;
                }
            }

            if (State == JoinState.Connecting || State == JoinState.InLobby)
            {
                var conn = _client.Conn;
                long now = _nowMs();
                if (State == JoinState.Connecting && (now - _beganMs) / 1000 is var waited && waited >= 1)
                    StatusText = $"Connecting to {_ip}:{_port}... {waited} s";
                if (conn != null)
                {
                    long limit = State == JoinState.Connecting ? ConnectingTimeoutMs : TimeoutMs;
                    if (now - conn.LastHeardMs >= limit)
                    {
                        Lose($"lost connection (no Bye): silent for {limit / 1000} s ({Seconds(conn.LastHeardMs)}s since last heard)", "peer-lost");
                        return;
                    }
                }
            }
        }


        // Reader-thread path: clock samples are applied here so they never wait for Tick.
        void OnFrameTap(Connection conn, Frame f)
        {
            if (f.Type != MsgType.Pong) return;
            Pong p;
            try { p = (Pong)MessageCodec.Decode(f); } catch (FrameException) { return; }
            Clock.AddSample(p.PingSentMs, p.HostMs, _nowMs());
        }

        // Background thread: Ping every 1000 ms with only thread-safe calls, so liveness
        // survives a main thread that is blocked (level loads).
        void StartPinging()
        {
            if (_pinging || _disposed) return;
            _pinging = true;
            _pingThread = new Thread(PingLoop) { IsBackground = true, Name = "FusionMP-ping" };
            _pingThread.Start();
        }

        void PingLoop()
        {
            while (_pinging && !_disposed)
            {
                try
                {
                    long now = _nowMs();
                    if (now >= Interlocked.Read(ref _nextPingAt))
                    {
                        Interlocked.Exchange(ref _nextPingAt, now + PingEveryMs);
                        _client.Conn?.Send(new Ping(now), 0);
                    }
                }
                catch { }
                Thread.Sleep(20);
            }
        }

        void OnClosed(Closed c)
        {
            if (State == JoinState.Connecting && c.Reason.StartsWith("unreachable", StringComparison.Ordinal))
            {
                _log.Write(LogCat.NET, LogLevel.Info, "unreachable: " + c.Reason);
                _pinging = false;
                State = JoinState.Lost;
                ClearRoster();
                StatusText = UserText.Unreachable(_ip, _port);
            }
            else if (State == JoinState.Connecting || State == JoinState.InLobby)
            {
                bool broken = c.Reason.StartsWith("bad frame", StringComparison.Ordinal);
                Lose((broken ? "protocol violation from host: " : "lost connection (no Bye): ") + c.Reason + SinceLastHeard(c.LastHeardMs),
                    broken ? "protocol" : "peer-lost");
            }
        }

        string Seconds(long lastHeardMs) => ((_nowMs() - lastHeardMs) / 1000.0).ToString("0.0", CultureInfo.InvariantCulture);
        string SinceLastHeard(long lastHeardMs) => lastHeardMs < 0 ? "" : $", {Seconds(lastHeardMs)}s since last heard";

        void ClearRoster()
        {
            Ballot = null; NoScratch();
            Players = Array.Empty<PlayerEntry>();
            MyId = NoId;
        }

        void HandleFrame(Frame f)
        {
            IMessage m;
            try { m = MessageCodec.Decode(f); }
            catch (FrameException ex)
            {
                // A belt pose is cosmetic and sent every 50 ms: one bad one is dropped, it never ends the session.
                if (f.Type == MsgType.BeltPose) { _log.Write(LogCat.NET, LogLevel.Warn, "bad belt pose from host dropped: " + ex.Message); return; }
                Lose("protocol violation from host: " + ex.Message, "protocol"); return;
            }
            switch (m)
            {
                case Welcome w:
                    if (State != JoinState.Connecting) { Lose("protocol violation from host: second Welcome", "protocol"); return; }
                    State = JoinState.InLobby;
                    MyId = w.YourId;
                    SessionId = w.SessionId;
                    Players = w.Players;
                    StatusText = "";
                    Interlocked.Exchange(ref _nextPingAt, _nowMs());
                    StartPinging();
                    _log.SetSession(w.SessionId);
                    _log.Write(LogCat.NET, LogLevel.Info, $"welcome: session {w.SessionId}, I am player {w.YourId} (instance {_log.Instance})");
                    _log.Write(LogCat.NET, LogLevel.Info, $"join timing: in the lobby after {_nowMs() - _beganMs} ms");
                    break;
                case Refuse rf:
                    _pinging = false;
                    State = JoinState.Refused;
                    ClearRoster();
                    StatusText = UserText.Refused(rf.Reason, rf.Detail);
                    _log.Write(LogCat.NET, LogLevel.Info, $"refused: {rf.Reason} detail={rf.Detail}");
                    _client.Close("refused");
                    break;
                case PlayerList pl:
                    if (State != JoinState.InLobby) { Lose("protocol violation from host: PlayerList before Welcome", "protocol"); return; }
                    Players = pl.Players;
                    _log.Write(LogCat.NET, LogLevel.Info, "players: " + string.Join(", ", Array.ConvertAll(pl.Players, p => $"{p.Id}={p.Name}{(p.Ready ? "*" : "")}")));
                    break;
                case Pong pg:
                    break; // applied on the reader thread by OnFrameTap
                case ModifierBallot mb2 when State == JoinState.InLobby:
                    if (mb2.LevelSeq == Level.Seq) Ballot = mb2.Options.Length == 0 ? null : mb2;
                    break;
                case ScratchState ss when State == JoinState.InLobby:
                    if (ss.LevelSeq == Level.Seq) { if (ss.Card == 0) NoScratch(); else Scratch = ss; }
                    break;
                case ScratchInput si when State == JoinState.InLobby:
                    if (si.LevelSeq == Level.Seq && Strokes.Count < 4096) Strokes.Enqueue(si);
                    break;
                case Net.HostProgress hp when State == JoinState.InLobby:
                    HostProgress = hp.Progress;
                    _log.Write(LogCat.LEVEL, LogLevel.Info, hp.Progress == null ? "host progress: none" : $"host progress: round {hp.Progress.Round}, level {hp.Progress.Current}");
                    break;
                case LevelEnter le when State == JoinState.InLobby:
                    Ballot = null; NoScratch();
                    Pan = PanAfterEnter(Pan, le.LevelSeq); Move = MoveAfterEnter(Move, le.LevelSeq); Level.OnEnter(le);
                    _log.Write(LogCat.LEVEL, LogLevel.Info, $"level {le.LevelSeq}: host entered type={le.LevelType} number={le.LevelNumber} seed={le.Seed} shares="
                        + string.Join(",", Array.ConvertAll(le.Shares, s => s.Id + ":" + s.Share)));
                    break;
                case LevelSolo ls when State == JoinState.InLobby:
                    Ballot = null; NoScratch();
                    Level.OnSolo(ls); Pan = null; Move = null;
                    _log.Write(LogCat.LEVEL, LogLevel.Info, $"level {ls.LevelSeq}: host plays alone ({ls.Why})");
                    break;
                case PickState ps when State == JoinState.InLobby:
                    if (!Level.OnState(ps, MyId)) Stale(f.Type, ps.LevelSeq);
                    break;
                case LevelStart st when State == JoinState.InLobby:
                    if (!Level.OnStart(st, MyId)) Stale(f.Type, st.LevelSeq);
                    else _log.Write(LogCat.LEVEL, LogLevel.Info, $"level {st.LevelSeq}: start" + (Level.Phase == JoinPhase.Started ? "" : " (without me)"));
                    break;
                case EntitySpawn ms when State == JoinState.InLobby: MirrorIn(ms, ms.LevelSeq); break;
                case EntityDespawn md when State == JoinState.InLobby: MirrorIn(md, md.LevelSeq); break;
                case StateBatch mb when State == JoinState.InLobby: MirrorIn(mb, mb.LevelSeq); break;
                case BoardState mbs when State == JoinState.InLobby: MirrorIn(mbs, mbs.LevelSeq); break;
                case SyncCheck mc when State == JoinState.InLobby: MirrorIn(mc, mc.LevelSeq); break;
                case Snapshot mss when State == JoinState.InLobby: MirrorIn(mss, mss.LevelSeq); break;
                case VisualBatch mvb when State == JoinState.InLobby: MirrorIn(mvb, mvb.LevelSeq); break;
                case FlushMark mfm when State == JoinState.InLobby: MirrorIn(mfm, mfm.LevelSeq); break;
                case AnimBatch mab when State == JoinState.InLobby: MirrorIn(mab, mab.LevelSeq); break;
                case AnimFull maf when State == JoinState.InLobby: MirrorIn(maf, maf.LevelSeq); break;
                case EndCue mec when State == JoinState.InLobby: MirrorIn(mec, mec.LevelSeq); break;
                case ActionReply ar when State == JoinState.InLobby:
                    _log.Write(LogCat.INPUT, LogLevel.Info, $"level {ar.LevelSeq}: reply {ar.ReqId}: {ar.Reason}");
                    PlayIn(Replies, ar, "reply");
                    break;
                case PacketState pst when State == JoinState.InLobby:
                    if (pst.LevelSeq != Level.Seq || Level.Phase != JoinPhase.Started) Stale(f.Type, pst.LevelSeq);
                    else PlayIn(Packets, pst, "packet");
                    break;
                case BeltState bs when State == JoinState.InLobby:
                    if (bs.LevelSeq != Level.Seq || Level.Phase != JoinPhase.Started) Stale(f.Type, bs.LevelSeq);
                    else PlayIn(Belt, bs, "belt");
                    break;
                case BeltPose bp when State == JoinState.InLobby:
                    if (bp.LevelSeq != Level.Seq || Level.Phase != JoinPhase.Started) Stale(f.Type, bp.LevelSeq);
                    else PlayIn(BeltPoses, bp, "belt pose");
                    break;
                case DropState ds when State == JoinState.InLobby:
                    if (ds.LevelSeq != Level.Seq || Level.Phase != JoinPhase.Started) Stale(f.Type, ds.LevelSeq);
                    else PlayIn(Drops, ds, "drops");
                    break;
                case UpgradeState us when State == JoinState.InLobby:
                    if (us.LevelSeq != Level.Seq || Level.Phase != JoinPhase.Started) Stale(f.Type, us.LevelSeq);
                    else PlayIn(Upgrades, us, "upgrades");
                    break;
                case ToolState ts when State == JoinState.InLobby:
                    if (ts.LevelSeq != Level.Seq || Level.Phase != JoinPhase.Started) Stale(f.Type, ts.LevelSeq);
                    else PlayIn(Tools, ts, "tools");
                    break;
                case PanAt pa when State == JoinState.InLobby:
                    if (pa.LevelSeq == Level.Seq && Level.Enter != null) { Pan = pa; _log.Write(LogCat.LEVEL, LogLevel.Info, $"level {pa.LevelSeq}: opening pan at host tick {pa.Tick}"); }
                    else Stale(f.Type, pa.LevelSeq);
                    break;
                case PanMove pm when State == JoinState.InLobby:
                    if (pm.LevelSeq == Level.Seq && Level.Enter != null) { Move = pm; _log.Write(LogCat.LEVEL, LogLevel.Info, $"level {pm.LevelSeq}: opening pan camera move at host tick {pm.Tick}"); }
                    else Stale(f.Type, pm.LevelSeq);
                    break;
                case LevelWon lw when State == JoinState.InLobby:
                    if (lw.LevelSeq == Level.Seq && Level.Phase == JoinPhase.Started) Won = lw;
                    else Stale(f.Type, lw.LevelSeq);
                    break;
                case GardenGift gg when State == JoinState.InLobby:
                    if (gg.LevelSeq == Level.Seq && Level.Phase == JoinPhase.Started) PlayIn(Gifts, gg, "gift");
                    else Stale(f.Type, gg.LevelSeq);
                    break;
                case Cursors cu when State == JoinState.InLobby:
                    if (cu.LevelSeq == Level.Seq && Level.Phase == JoinPhase.Started) { Cursors = cu; CursorsAtMs = _nowMs(); }
                    break;
                case LevelEnd en when State == JoinState.InLobby:
                    if (en.LevelSeq == Level.Seq) { Ballot = null; NoScratch(); } NoScratch();
                    if (!Level.OnEnd(en)) Stale(f.Type, en.LevelSeq);
                    else _log.Write(LogCat.LEVEL, LogLevel.Info, $"level {en.LevelSeq}: end ({en.Reason})");
                    break;
                case Bye b:
                    _log.Write(LogCat.NET, LogLevel.Info, "host said Bye: " + TextLimit.OneLine(b.Reason, 200)
                        + SinceLastHeard(_client.Conn?.LastHeardMs ?? -1));
                    _pinging = false;
                    State = JoinState.Lost;
                    ClearRoster();
                    StatusText = UserText.HostLost;
                    _client.Close("host said Bye");
                    break;
                default:
                    _log.Write(LogCat.NET, LogLevel.Warn, "ignoring unexpected " + f.Type + " from host");
                    _log.Incident("protocol", "unexpected " + f.Type + " from host");
                    break;
            }
        }

        // The session ended wrongly: log it, keep the recent history, drop the roster.
        void Lose(string logReason, string failure)
        {
            _log.Write(LogCat.NET, LogLevel.Warn, logReason);
            _pinging = false;
            State = JoinState.Lost;
            StatusText = UserText.HostLost;
            ClearRoster();
            _client.Close(logReason);
            _log.Incident(failure, logReason);
        }

        /// <summary>Test hook (bot op drop-link): closes the transport with no Bye, so the host sees a lost connection.</summary>
        public void DropLinkForTest() => _client.Close("test: link dropped");

        public void Leave()
        {
            if (State == JoinState.Idle) return;
            _log.Write(LogCat.NET, LogLevel.Info, "leaving session");
            if (State == JoinState.InLobby || State == JoinState.Connecting)
                _client.Conn?.Send(new Bye("player left"), 0);
            _client.CloseGraceful("left", GraceWait);
            _pinging = false;
            State = JoinState.Idle;
            StatusText = "";
            ClearRoster();
        }

        public void Dispose() { _disposed = true; _pinging = false; _client.Dispose(); }
    }
}
