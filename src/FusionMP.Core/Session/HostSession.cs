using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using FusionMP.Core.Level;
using FusionMP.Core.Logging;
using FusionMP.Core.Net;
using FusionMP.Core.Progress;
using FusionMP.Core.Play;

namespace FusionMP.Core.Session
{
    public sealed class HostSession : IDisposable
    {
        const long TimeoutMs = 5000;
        static readonly TimeSpan GraceWait = TimeSpan.FromMilliseconds(500);

        sealed class Peer
        {
            public int ConnId;
            public bool HelloDone;
            public byte Id;
            public string Name = "";
            public bool Ready;
            public long WelcomedAtMs = long.MinValue;
            public long JoinSeq;
            public readonly Queue<long> ActionTimes = new Queue<long>();   // accepted requests in the last second (rate cap)
            public long RefuseLogAt = long.MinValue; public int RefuseUnlogged;   // Stale/Busy log lines: one per second
        }

        readonly string _hostName;
        readonly string _password;
        readonly string _buildHash;
        readonly BuildFile[] _files;
        readonly Func<long> _nowMs;
        readonly MpLog _log;
        readonly HostServer _server;
        readonly Dictionary<int, Peer> _peers = new Dictionary<int, Peer>();
        readonly List<NetEvent> _evs = new List<NetEvent>();
        readonly HostLimits _limits;
        int _closers;
        long _joinCounter;
        bool _hostReady;
        volatile bool _stopped;
        PlayerEntry[] _players;

        public string SessionId { get; private set; } = "";
        public int Port => _server.Port;
        public bool InLevel { get; set; }
        uint _hostTick;
        public uint HostTick { get => Volatile.Read(ref _hostTick); set => Volatile.Write(ref _hostTick, value); }
        public long HostMs => _nowMs();
        public IReadOnlyList<PlayerEntry> Players => _players;
        /// <summary>Welcomed player ids, oldest arrival first (the host is not included). Remainder slots go in this order.</summary>
        public IReadOnlyList<byte> JoinOrder => _peers.Values.Where(x => x.HelloDone).OrderBy(x => x.JoinSeq).Select(x => x.Id).ToArray();
        public long BytesIn => _server.BytesIn;
        public long BytesOut => _server.BytesOut;

        public HostSession(string myName, string password, string buildHash, BuildFile[] files, Func<long> nowMs, MpLog log, HostLimits? limits = null)
        {
            _hostName = JoinRules.CleanName(myName, "Player");
            _password = password ?? "";
            _buildHash = buildHash; _files = files; _nowMs = nowMs; _log = log;
            _limits = limits ?? HostLimits.Default;
            _server = new HostServer(nowMs, log) { FrameTap = OnFrameTap, Limits = _limits };
            _players = BuildPlayers();
        }

        public string? Start(int port)
        {
            try { _server.Start(port); }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressAlreadyInUse
                                          || ex.SocketErrorCode == SocketError.AccessDenied)
            {
                _log.Write(LogCat.NET, LogLevel.Warn, "port " + port + " unavailable: " + ex.SocketErrorCode);
                return UserText.PortInUse(port);
            }
            catch (SocketException ex)
            {
                _log.Write(LogCat.NET, LogLevel.Warn, "cannot listen on " + port + ": " + ex.Message);
                return "Couldn't start hosting on port " + port + ": " + ex.Message;
            }
            SessionId = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Random.Shared.Next(0x10000).ToString("x4");
            _log.SetPlayer(_hostName);   // before SetSession: the session's files carry this name
            _log.SetSession(SessionId);
            _log.Write(LogCat.NET, LogLevel.Info, $"hosting session {SessionId} on port {_server.Port} as \"{_hostName}\" (player 0, instance {_log.Instance})");
            return null;
        }

        // ---------------------------------------------------------------- levels (main thread, like Tick)

        HostLevel? _level;
        // Stage 3e: players dropped from the running level (by name), those the host still waits for, and late starters.
        readonly Dictionary<string, SavedPlayer> _lost = new Dictionary<string, SavedPlayer>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> _waitingLost = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<byte> _restoring = new HashSet<byte>();
        /// <summary>Late players who just started (the host driver sends them the lawn and builds their packets).</summary>
        public Queue<byte> LateStarted { get; } = new Queue<byte>();
        /// <summary>Names of friends who left on purpose (said Bye); the host driver drains it every frame. Capped at 8.</summary>
        public Queue<string> Left { get; } = new Queue<string>();

        /// <summary>Names the host is waiting for: dropped players, and latecomers still picking.</summary>
        public IReadOnlyList<string> WaitingFor
        {
            get
            {
                if (_level == null || !_levelStarted) return Array.Empty<string>();
                return _waitingLost.Concat(_level.Late.Select(NameOf)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            }
        }

        /// <summary>"Continue without them": latecomers are sent back to the lobby; dropped players keep their cards for a
        /// later rejoin; the host stops waiting.</summary>
        public void ContinueWithout()
        {
            if (_level == null || !_levelStarted) return;
            foreach (var id in _level.Late.ToArray())
            {
                var saved = _level.Drop(id);
                if (saved != null && _restoring.Remove(id)) _lost[NameOf(id)] = saved;
                SendTo(id, new LevelEnd(_level.Seq, LevelEndReason.StartedWithoutYou));
                _log.Write(LogCat.LEVEL, LogLevel.Info, $"level {_level.Seq}: continuing without player {id}");
            }
            if (_waitingLost.Count > 0) _log.Write(LogCat.LEVEL, LogLevel.Info, $"level {_level.Seq}: continuing without " + string.Join(", ", _waitingLost));
            _waitingLost.Clear();
            SendPickState();
        }

        public bool MirrorsTo(byte id) => _level != null && _levelStarted && id != 0 && _level.Mirrored.Contains(id);

        void ForgetLate() { _lost.Clear(); _waitingLost.Clear(); _restoring.Clear(); LateStarted.Clear(); _ending = null; }
        bool _levelStarted;
        uint _levelSeq;

        /// <summary>The card-pick rules of the current level; null outside a level and during a solo level.</summary>
        public HostLevel? Level => _level;
        public bool LevelStarted => _levelStarted;
        public uint LevelSeq => _levelSeq;

        string NameOf(byte id) => _players.FirstOrDefault(x => x.Id == id)?.Name ?? ("player " + id);

        /// <summary>New level: levelSeq + 1, InLevel, LevelEnter to every welcomed peer, then the first PickState.
        /// The players taking part and their order come from enter.Shares (host first, then join order).</summary>
        public uint BeginLevel(Func<uint, LevelEnter> build)
        {
            AnswerQueuedStale();
            ForgetLate(); _pan = null; Pauses.Clear();
            uint seq = ++_levelSeq;
            var enter = build(seq) with { LevelSeq = seq };
            _level = new HostLevel(seq, enter, enter.Shares.Select(s => s.Id).ToArray(), _nowMs(), NameOf);
            _levelStarted = false;
            InLevel = true;
            _log.Write(LogCat.LEVEL, LogLevel.Info, $"level {seq}: enter type={enter.LevelType} number={enter.LevelNumber} seed={enter.Seed} slots={enter.TotalSlots} shares="
                + string.Join(",", enter.Shares.Select(s => s.Id + ":" + s.Share)) + $" forced={enter.Forced.Length} waves={enter.Waves.Length}");
            foreach (var p in _peers.Values) if (p.HelloDone) _server.Get(p.ConnId)?.Send(enter, HostTick);
            SendPickState();
            return seq;
        }

        /// <summary>A level with no card pick (hammer challenge, stage 3f): started on the host at once; every friend in the
        /// session joins it as a latecomer, so the host waits for them.</summary>
        public uint BeginStartedLevel(Func<uint, LevelEnter> build)
        {
            AnswerQueuedStale();
            ForgetLate(); _pan = null; Pauses.Clear();
            uint seq = ++_levelSeq;
            var enter = build(seq) with { LevelSeq = seq };
            _level = new HostLevel(seq, enter, new byte[] { 0 }, _nowMs(), NameOf);
            _levelStarted = true;
            InLevel = true;
            _log.Write(LogCat.LEVEL, LogLevel.Info, $"level {seq}: enter type={enter.LevelType} number={enter.LevelNumber} (no card pick, already running)");
            foreach (var p in _peers.Values.Where(x => x.HelloDone).OrderBy(x => x.JoinSeq)) _level.AddLate(p.Id);
            var msg = _level.EnterNow();
            foreach (var p in _peers.Values) if (p.HelloDone) _server.Get(p.ConnId)?.Send(msg, HostTick);
            SendPickState();
            return seq;
        }

        /// <summary>A level multiplayer cannot play yet: the host plays alone, friends wait in the lobby (owner choice 8).</summary>
        public void BeginSolo(string why)
        {
            AnswerQueuedStale();
            ForgetLate(); _pan = null; Pauses.Clear();
            uint seq = ++_levelSeq;
            _level = null; _levelStarted = false;
            InLevel = true;
            why = TextLimit.Utf8(why ?? "", LevelCaps.MaxTextBytes);
            _log.Write(LogCat.LEVEL, LogLevel.Info, $"level {seq}: host plays alone ({why})");
            var msg = new LevelSolo(seq, why);
            foreach (var p in _peers.Values) if (p.HelloDone) _server.Get(p.ConnId)?.Send(msg, HostTick);
        }

        // ---------------------------------------------------------------- the opening camera pan (2026-12-10)

        PanGate? _pan;

        /// <summary>The host's copy is holding its time at the start of the pan, waiting for the friends who are loading.</summary>
        public bool PanWaiting => _pan != null && !_pan.Released;
        public bool PanReleased => _pan != null && _pan.Released;
        /// <summary>The host-clock moment (32-bit ms) every copy lets its time go; valid when PanReleased.</summary>
        public uint PanTick => _pan?.Tick ?? 0;

        /// <summary>After BeginLevel or BeginStartedLevel with PanHold: waits for every friend's PanReady, then (in Tick) sends PanAt.</summary>
        public void BeginPanHold()
        {
            if (_level == null) return;
            _panMoveSent = false; _panMoveTick = 0;
            _pan = new PanGate(_level.Seq, _peers.Values.Where(x => x.HelloDone).Select(x => x.Id), _nowMs());
            _log.Write(LogCat.LEVEL, LogLevel.Info, $"level {_level.Seq}: holding the opening pan for " + (_peers.Values.Count(x => x.HelloDone)) + " friend(s)");
            PollPan();
        }

        bool _panMoveSent;
        uint _panMoveTick;

        /// <summary>The host's camera reached its first move of the opening pan. Names the moment (host clock) every copy moves
        /// its camera and tells the friends in the level; returns the tick, or 0 when there is nothing to sync (no held pan in
        /// this level, nobody else in it, or already sent): the host then goes at once.</summary>
        public uint SendPanMove()
        {
            var g = _pan;
            if (g == null || _level == null || g.LevelSeq != _level.Seq || !g.Released || _panMoveSent) return 0;
            _panMoveSent = true;
            var friends = _level.InLevel.Where(id => id != 0).ToList();
            if (friends.Count == 0 || !_peers.Values.Any(x => x.HelloDone && friends.Contains(x.Id))) return 0;
            _panMoveTick = EndingTiming.PanMoveTick(_nowMs());
            _log.Write(LogCat.LEVEL, LogLevel.Info, $"level {g.LevelSeq}: opening pan camera moves at host tick {_panMoveTick}");
            var msg = new PanMove(g.LevelSeq, _panMoveTick);
            foreach (var id in friends) SendTo(id, msg);
            return _panMoveTick;
        }

        void PollPan()
        {
            var g = _pan;
            if (g == null || _level == null || !g.Poll(_nowMs())) return;
            _log.Write(LogCat.LEVEL, g.TimedOut ? LogLevel.Warn : LogLevel.Info,
                $"level {g.LevelSeq}: opening pan released at host tick {g.Tick}" + (g.TimedOut ? " (waited " + PanGate.TimeoutMs / 1000 + " s, going on without the rest)" : ""));
            var msg = new PanAt(g.LevelSeq, g.Tick);
            foreach (var p in _peers.Values) if (p.HelloDone) _server.Get(p.ConnId)?.Send(msg, HostTick);
        }

        void OnPanReady(Peer p, PanReady m)
        {
            if (!CurrentLevel(p, MsgType.PanReady, m.LevelSeq)) return;
            var g = _pan;
            if (g == null || g.LevelSeq != m.LevelSeq) { SendTo(p.Id, new PanAt(m.LevelSeq, 0)); return; }   // the host does not hold: go now
            if (g.Released)
            {
                SendTo(p.Id, new PanAt(g.LevelSeq, g.Tick));
                if (_panMoveSent && _panMoveTick != 0) SendTo(p.Id, new PanMove(g.LevelSeq, _panMoveTick));   // so it does not wait for it
                return;
            }   // a straggler: the tick has passed or is near
            g.Ready(p.Id);
            PollPan();
        }

        public void SetHostPicks(Pick[] picks)
        {
            if (_level == null || _levelStarted) return;
            _level.SetHostPicks(picks, true);
            SendPickState();
        }

        /// <summary>The host pressed Let's Rock. On Start: LevelEnd(StartedWithoutYou) to anyone left out, LevelStart to the rest.</summary>
        public StartVerdict TryStart()
        {
            if (_level == null || _levelStarted) return new StartVerdict(false, null, Array.Empty<byte>());
            var v = _level.TryStart(_nowMs());
            _log.Write(LogCat.LEVEL, LogLevel.Info, $"level {_level.Seq}: Let's Rock -> " + (v.Start ? "start" + (v.Without.Length > 0 ? " without " + string.Join(",", v.Without) : "") : "refused: " + v.Refusal));
            if (!v.Start) { SendPickState(v.Refusal); return v; }
            _levelStarted = true;
            foreach (var id in v.Without) SendTo(id, new LevelEnd(_level.Seq, LevelEndReason.StartedWithoutYou));
            var start = new LevelStart(_level.Seq, _level.State().Players) { StartTick = (uint)_nowMs() };
            foreach (var id in _level.InLevel) if (id != 0) SendTo(id, start);
            if (v.Without.Length > 0) SendPickState();   // the left-out player's share and forced cards were dealt again
            return v;
        }

        /// <summary>The host's level ended by any route: LevelEnd to everyone, out of the level, lobby ready marks cleared.</summary>
        public void EndLevel(LevelEndReason r)
        {
            if (!InLevel) return;
            AnswerQueuedStale();   // before LevelEnd: every request gets its one reply
            ForgetLate(); _pan = null; Pauses.Clear();
            _log.Write(LogCat.LEVEL, LogLevel.Info, $"level {_levelSeq}: end ({r})");
            var msg = new LevelEnd(_levelSeq, r);
            foreach (var p in _peers.Values) if (p.HelloDone) _server.Get(p.ConnId)?.Send(msg, HostTick);
            _level = null; _levelStarted = false;
            InLevel = false;
            _hostReady = false;
            foreach (var p in _peers.Values) p.Ready = false;
            PlayersChanged();
        }

        // ---------------------------------------------------------------- mirror (stage 3): only inside a started level

        readonly List<(byte Peer, SyncDetail Detail)> _syncDetails = new List<(byte, SyncDetail)>();

        /// <summary>To every friend in the running level. Nothing before Let's Rock or after the level ends.</summary>
        public void SendMirror(IMessage m)
        {
            if (_level == null || !_levelStarted) return;
            foreach (var id in _level.Mirrored) if (id != 0) SendTo(id, m);
        }

        public void SendMirrorTo(byte id, IMessage m)
        {
            if (!MirrorsTo(id)) return;
            SendTo(id, m);
        }

        /// <summary>Friends' per-entity hashes after a mismatch, for the host mirror to diff (main thread).</summary>
        /// <summary>Friends' votes on the modifier cards, for the game side to take.</summary>
        /// <summary>Friends' pause and resume requests of the running level, for the host game (main thread).</summary>
        public Queue<(byte Player, PauseRequest Request)> Pauses { get; } = new Queue<(byte, PauseRequest)>();
        public Queue<(byte Player, ModifierCast Cast)> Casts { get; } = new Queue<(byte, ModifierCast)>();

        /// <summary>Friends' scratch card inputs, for the game side to take.</summary>
        public Queue<(byte Player, ScratchInput Input)> Scratches { get; } = new Queue<(byte, ScratchInput)>();

        public List<(byte Peer, SyncDetail Detail)> TakeSyncDetails()
        {
            var l = new List<(byte, SyncDetail)>(_syncDetails);
            _syncDetails.Clear();
            return l;
        }

        // ---------------------------------------------------------------- play (stage 3b): friends' requests

        public const int MaxActionsPerSecond = 20;

        /// <summary>Friends' requests for the running level, in arrival order, after the rate cap (main thread drains it).
        /// The session itself answers Stale (old level, before start, after the end) and Busy.</summary>
        public Queue<(byte Player, ActionRequest Request)> Actions { get; } = new Queue<(byte, ActionRequest)>();

        /// <summary>The host's answer to one request of this player.</summary>
        public void Reply(byte playerId, ActionReply reply) => SendTo(playerId, reply);

        /// <summary>This friend's packets (cooldowns, uses); only inside the running level.</summary>
        public void SendPackets(byte playerId, PacketState state) => SendMirrorTo(playerId, state);

        public void SendBelt(byte playerId, BeltState state) => SendMirrorTo(playerId, state);
        /// <summary>The exact belt (card positions, order, holders) to this friend; only inside the running level.</summary>
        public void SendBeltPose(byte playerId, BeltPose pose) => SendMirrorTo(playerId, pose);
        public void SendDrops(byte playerId, DropState state) => SendMirrorTo(playerId, state);
        public void SendUpgrades(byte playerId, UpgradeState state) => SendMirrorTo(playerId, state);
        /// <summary>This friend's own recharge of one tool (owner 2026-12-09); only inside the running level.</summary>
        public void SendTools(byte playerId, ToolState state) => SendMirrorTo(playerId, state);

        /// <summary>The host opened a gift box: the friends in the level now get the same garden plant.</summary>
        public void Gift(int plant)
        {
            if (_level == null || !_levelStarted || plant < 0) return;
            _log.Write(LogCat.LEVEL, LogLevel.Info, $"level {_level.Seq}: gift plant {plant} for players {string.Join(",", _level.Mirrored.Where(id => id != 0))}");
            foreach (var id in _level.Mirrored.ToArray()) SendMirrorTo(id, new GardenGift(_level.Seq, plant));
        }

        uint _wonSeq;
        LevelWon _wonMsg = null!;   // this level's win, kept for a player who comes in during the award screen

        /// <summary>The host's trophy was picked up: told once per level, to the friends in it now.</summary>
        public void LevelWon(long coins)
        {
            if (_level == null || !_levelStarted || _wonSeq == _level.Seq) return;
            _wonSeq = _level.Seq;
            _wonMsg = new LevelWon(_level.Seq, Math.Max(0, coins)) { HostTick = (uint)_nowMs() };
            _log.Write(LogCat.LEVEL, LogLevel.Info, $"level {_level.Seq}: won; {coins} coin(s); rewards for players {string.Join(",", _level.Mirrored)}");
            foreach (var id in _level.Mirrored.ToArray()) SendMirrorTo(id, _wonMsg);
        }

        /// <summary>The host's lose screen opened (the level goes on until the host leaves it): friends get the game's lose screen too.</summary>
        public void Lose(string reason)
        {
            if (_level == null || !_levelStarted || _ending != null) return;
            var cue = new EndCue(_level.Seq, (uint)_nowMs(), EndCueKind.Lose, TextLimit.Utf8(reason ?? "", LevelCaps.MaxTextBytes), Array.Empty<long>());
            _log.Write(LogCat.LEVEL, LogLevel.Info, $"level {_level.Seq}: lose screen for players {string.Join(",", _level.Mirrored.Where(id => id != 0))}");
            SendEnding(cue);
        }

        /// <summary>The host's "Level Complete" screen opened: friends get theirs, with the host's numbers.</summary>
        public void ResultScreen(long[] numbers)
        {
            if (_level == null || !_levelStarted || _ending != null) return;
            if (!ResultStats.Valid(numbers)) { _log.Write(LogCat.LEVEL, LogLevel.Warn, $"level {_level.Seq}: result screen numbers are not valid; friends get none"); return; }
            var cue = new EndCue(_level.Seq, (uint)_nowMs(), EndCueKind.Result, "", numbers);
            _log.Write(LogCat.LEVEL, LogLevel.Info, $"level {_level.Seq}: award screen for players {string.Join(",", _level.Mirrored.Where(id => id != 0))}");
            SendEnding(cue);
        }

        EndCue? _ending;   // the end screen the host is on (kept for a player who comes in during it)

        void SendEnding(EndCue cue)
        {
            _ending = cue;
            foreach (var id in _level!.Mirrored.ToArray()) SendMirrorTo(id, cue);
        }

        /// <summary>A player who just joined the running level (a late start or a rejoin) gets the end screen the host is on.</summary>
        public void ResendEnding(byte id)
        {
            if (_ending == null || _level == null || _ending.LevelSeq != _level.Seq) return;
            if (_wonMsg != null && _wonMsg.LevelSeq == _level.Seq) SendMirrorTo(id, _wonMsg);   // the win first: the cue's screen needs it
            SendMirrorTo(id, _ending);
        }

        public const long CursorLifeMs = 2000;
        readonly Dictionary<byte, (CursorPos At, uint Seq, long Ms)> _cursors = new Dictionary<byte, (CursorPos, uint, long)>();

        /// <summary>The friends' pointers heard within the last 2 s in the running level, by player number.</summary>
        public IReadOnlyList<CursorPos> FriendCursors(long? nowMs = null)
        {
            long now = nowMs ?? _nowMs();
            return _cursors.Values.Where(c => _level != null && c.Seq == _level.Seq && MirrorsTo(c.At.Player) && now - c.Ms < CursorLifeMs)
                .Select(c => c.At).OrderBy(c => c.Player).ToArray();
        }

        /// <summary>Everyone else's pointer to each friend; <paramref name="host"/> null when the host's is not on the lawn.</summary>
        public void SendCursors(CursorPos? host)
        {
            if (_level == null || !_levelStarted) return;
            var friends = FriendCursors();
            foreach (var id in _level.Mirrored.ToArray())
            {
                var others = friends.Where(c => c.Player != id).ToList();
                if (host != null) others.Insert(0, host with { Player = 0 });
                SendMirrorTo(id, new Cursors(_level.Seq, others.Take(Cursors.Max).ToArray()));
            }
        }

        void OnCursor(Peer p, Cursors cu)
        {
            if (_level == null || !_levelStarted || cu.LevelSeq != _level.Seq || !_level.Mirrored.Contains(p.Id) || cu.All.Length != 1) return;
            _cursors[p.Id] = (cu.All[0] with { Player = p.Id }, cu.LevelSeq, _nowMs());   // never the number it claims
        }

        void OnAction(Peer p, ActionRequest q)
        {
            long now = _nowMs();
            if (_level != null && _levelStarted && _ending != null && q.LevelSeq == _level.Seq && _level.Mirrored.Contains(p.Id))
            {
                // The host is on its lose or award screen: its lawn is frozen (or gone), nothing is carried out.
                RefuseLog(p, now, LogLevel.Info, $"action {q.Kind} req={q.ReqId} refused: the host is on an end screen (player {p.Id})");
                SendTo(p.Id, new ActionReply(q.LevelSeq, q.ReqId, Reason.Refused, q.EntityId));
                return;
            }
            if (_level == null || !_levelStarted || q.LevelSeq != _level.Seq || !_level.Mirrored.Contains(p.Id))
            {
                RefuseLog(p, now, LogLevel.Info, $"stale action {q.Kind} req={q.ReqId} seq={q.LevelSeq} current={_levelSeq} started={_levelStarted} from player {p.Id}");
                SendTo(p.Id, new ActionReply(q.LevelSeq, q.ReqId, Reason.Stale, q.EntityId));
                return;
            }
            while (p.ActionTimes.Count > 0 && now - p.ActionTimes.Peek() >= 1000) p.ActionTimes.Dequeue();
            if (p.ActionTimes.Count >= MaxActionsPerSecond)
            {
                RefuseLog(p, now, LogLevel.Warn, $"level {q.LevelSeq}: busy: player {p.Id} sent more than {MaxActionsPerSecond} requests in a second; req={q.ReqId} {q.Kind} refused");
                SendTo(p.Id, new ActionReply(q.LevelSeq, q.ReqId, Reason.Busy, q.EntityId));
                return;
            }
            p.ActionTimes.Enqueue(now);
            _log.Write(LogCat.INPUT, LogLevel.Info, $"level {q.LevelSeq}: player {p.Id} request {q.ReqId}: {q.Kind} type={q.PlantType}{(q.Extra ? "x" : "")} cell={q.Row},{q.Col} id={q.EntityId}");
            Actions.Enqueue((p.Id, q));
        }

        /// <summary>Stale and Busy refusals: every one is answered, but at most one log line per second per player, the next
        /// line saying how many were not logged (final review: a flood wrote a line per request).</summary>
        void RefuseLog(Peer p, long now, LogLevel level, string line)
        {
            if (p.RefuseLogAt != long.MinValue && now - p.RefuseLogAt < 1000) { p.RefuseUnlogged++; return; }
            if (p.RefuseUnlogged > 0) line += $" (+{p.RefuseUnlogged} refused requests not logged in the last second)";
            p.RefuseLogAt = now; p.RefuseUnlogged = 0;
            _log.Write(LogCat.INPUT, level, line);
        }

        void AnswerQueuedStale()
        {
            while (Actions.Count > 0)
            {
                var (id, q) = Actions.Dequeue();
                _log.Write(LogCat.INPUT, LogLevel.Info, $"level {q.LevelSeq}: request {q.ReqId} of player {id} still queued at the level change: Stale");
                SendTo(id, new ActionReply(q.LevelSeq, q.ReqId, Reason.Stale, q.EntityId));
            }
        }

        void SendTo(byte id, IMessage m)
        {
            foreach (var p in _peers.Values) if (p.HelloDone && p.Id == id) _server.Get(p.ConnId)?.Send(m, HostTick);
        }

        void SendPickState(string? hostRefusal = null)
        {
            if (_level == null) return;
            var s = _level.State(_nowMs());
            if (!string.IsNullOrEmpty(hostRefusal)) s = s with { Waiting = hostRefusal! };
            // Once the level runs, the waiting line is whom the host is paused for (friends show it too).
            if (_levelStarted) s = s with { Waiting = WaitingFor.Count > 0 ? TextLimit.Utf8(UserText.WaitingFor(string.Join(", ", WaitingFor)), LevelCaps.MaxTextBytes) : "" };
            foreach (var id in _level.InLevel) if (id != 0) SendTo(id, s);
        }

        bool CurrentLevel(Peer p, MsgType type, uint seq)
        {
            if (_level != null && seq == _level.Seq && _level.InLevel.Contains(p.Id)) return true;
            _log.Write(LogCat.LEVEL, LogLevel.Info, $"stale {type} seq={seq} current={_levelSeq} from player {p.Id}");
            return false;
        }

        public void SetReady(bool ready)
        {
            if (_hostReady == ready) return;
            _hostReady = ready;
            _log.Write(LogCat.NET, LogLevel.Info, $"ready change: player 0 ({_hostName}) ready={ready}");
            PlayersChanged();
        }

        public void Tick()
        {
            if (_stopped) return;
            _evs.Clear();
            _server.Drain(_evs, _limits.MaxEventsPerTick);
            if (_evs.Count >= _limits.MaxEventsPerTick && _server.HasPending)
                _server.LimitLog.Hit("events per tick", $"more than {_limits.MaxEventsPerTick} network events queued; the rest are handled next tick");
            foreach (var e in _evs)
            {
                switch (e)
                {
                    case Connected c:
                        _peers[c.ConnId] = new Peer { ConnId = c.ConnId };
                        _log.Write(LogCat.NET, LogLevel.Info, $"connect conn={c.ConnId} remote={c.Remote}");
                        break;
                    case Received r:
                        if (_peers.TryGetValue(r.ConnId, out var rp)) HandleFrame(rp, r.Frame);
                        break;
                    case Closed cl:
                        if (_peers.TryGetValue(cl.ConnId, out var cp))
                        {
                            // Ended without a Bye: either the connection failed, or the reader thread refused what arrived.
                            bool broken = cl.Reason.StartsWith("bad frame", StringComparison.Ordinal)
                                       || cl.Reason.StartsWith("limit:", StringComparison.Ordinal);
                            Remove(cp, (broken ? "protocol violation: " : "lost connection (no Bye): ") + cl.Reason + SinceLastHeard(cl.LastHeardMs),
                                false, broken ? "protocol" : "peer-lost");
                        }
                        break;
                }
            }

            PollPan();
            long now = _nowMs();
            foreach (var p in _peers.Values.ToArray())
            {
                var conn = _server.Get(p.ConnId);
                if (conn == null) continue;
                // A Hello handled after a main-thread stall must not count the stall as the new player's silence.
                long quiet = now - Math.Max(conn.LastHeardMs, p.WelcomedAtMs);
                if (quiet < TimeoutMs) continue;
                Drop(p, p.HelloDone ? "silent for 5 s" : "no Hello within 5 s");
            }
        }


        // Reader-thread path: answers Ping immediately with only thread-safe calls (no Tick, no game objects).
        void OnFrameTap(Connection conn, Frame f)
        {
            if (f.Type != MsgType.Ping || _stopped || !conn.Authenticated) return;
            Ping p;
            try { p = (Ping)MessageCodec.Decode(f); } catch (FrameException) { return; }
            conn.Send(new Pong(p.SentMs, HostMs), HostTick);
        }
        // Draining a Closed event forgets the connection, so its time is also looked up in this tick's events.
        long LastHeardOf(int connId)
        {
            var c = _server.Get(connId);
            if (c != null) return c.LastHeardMs;
            foreach (var e in _evs) if (e is Closed cl && cl.ConnId == connId) return cl.LastHeardMs;
            return -1;
        }

        string Seconds(long lastHeardMs) => ((_nowMs() - lastHeardMs) / 1000.0).ToString("0.0", CultureInfo.InvariantCulture);
        string SinceLastHeard(long lastHeardMs) => lastHeardMs < 0 ? "" : $", {Seconds(lastHeardMs)}s since last heard";

        void HandleFrame(Peer p, Frame f)
        {
            IMessage m;
            try { m = MessageCodec.Decode(f); }
            catch (FrameException ex) { Drop(p, "protocol violation: " + ex.Message); return; }

            if (!p.HelloDone)
            {
                if (m is Hello h) HandleHello(p, h);
                else if (m is Bye early)
                    Remove(p, "left before Hello: " + TextLimit.OneLine(early.Reason, 200) + SinceLastHeard(LastHeardOf(p.ConnId)), true);
                else Drop(p, "protocol violation: " + f.Type + " before Hello");
                return;
            }
            switch (m)
            {
                case SetReady sr:
                    if (p.Ready != sr.Ready)
                    {
                        p.Ready = sr.Ready;
                        _log.Write(LogCat.NET, LogLevel.Info, $"ready change: player {p.Id} ({p.Name}) ready={sr.Ready}");
                        PlayersChanged();
                    }
                    break;
                case Ping _:
                    break; // Pong is sent by OnFrameTap on the reader thread, so liveness never waits for Tick
                case Bye b:
                    Remove(p, "left: " + TextLimit.OneLine(b.Reason, 200) + SinceLastHeard(LastHeardOf(p.ConnId)), true, deliberate: true);
                    break;
                case LevelLoaded ll:
                    if (!CurrentLevel(p, MsgType.LevelLoaded, ll.LevelSeq)) break;
                    _log.Write(LogCat.LEVEL, LogLevel.Info, $"level {ll.LevelSeq}: player {p.Id} ({p.Name}) loaded ok={ll.Ok}"
                        + (ll.Ok ? $" unlocked={ll.Unlocked.Length}" : " reason=" + TextLimit.OneLine(ll.Reason, 200)));
                    if (!ll.Ok) _pan?.Drop(p.Id);
                    // A running level's players have loaded; only a latecomer can still fail (review 2026-12-04).
                    if (!ll.Ok && _levelStarted && !_level!.IsLate(p.Id)) break;
                    if (!ll.Ok && _levelStarted && _restoring.Remove(p.Id))
                    {
                        var saved = _level!.Drop(p.Id);   // a rejoin that failed keeps its cards for the next try
                        if (saved != null) _lost[p.Name] = saved;
                    }
                    else _level!.OnLoaded(p.Id, ll);
                    SendPickState();
                    break;
                case PanReady pr:
                    OnPanReady(p, pr);
                    break;
                case MyPicks mp:
                    if (!CurrentLevel(p, MsgType.MyPicks, mp.LevelSeq)) break;
                    if (_levelStarted && !_level!.IsLate(p.Id)) { _log.Write(LogCat.LEVEL, LogLevel.Info, $"level {mp.LevelSeq}: picks from player {p.Id} after start ignored"); break; }
                    bool all = _level!.OnPicks(p.Id, mp);
                    _log.Write(LogCat.INPUT, all ? LogLevel.Info : LogLevel.Warn, $"level {mp.LevelSeq}: player {p.Id} ({p.Name}) picks "
                        + string.Join(",", mp.Picks.Select(x => x.Plant + (x.IsExtra ? "x" : ""))) + $" ready={mp.Ready}" + (all ? "" : " (some rejected)"));
                    SendPickState();
                    if (_levelStarted && _level.TryLateStart(p.Id))
                    {
                        _restoring.Remove(p.Id);
                        _log.Write(LogCat.LEVEL, LogLevel.Info, $"level {_level.Seq}: player {p.Id} ({p.Name}) starts in the running level");
                        SendTo(p.Id, new LevelStart(_level.Seq, _level.State().Players));
                        LateStarted.Enqueue(p.Id);
                        SendPickState();   // nobody to wait for any more
                    }
                    break;
                case ActionRequest aq:
                    OnAction(p, aq);
                    break;
                case Cursors cu:
                    OnCursor(p, cu);
                    break;
                case ModifierCast mc:
                    if (CurrentLevel(p, MsgType.ModifierCast, mc.LevelSeq) && _levelStarted && Casts.Count < 64) Casts.Enqueue((p.Id, mc));
                    break;
                case PauseRequest pq:
                    if (CurrentLevel(p, MsgType.PauseRequest, pq.LevelSeq) && _levelStarted && Pauses.Count < 16) Pauses.Enqueue((p.Id, pq));
                    break;
                case ScratchInput si:
                    if (CurrentLevel(p, MsgType.ScratchInput, si.LevelSeq) && _levelStarted && Scratches.Count < 512) Scratches.Enqueue((p.Id, si));
                    break;
                case SyncDetail sd:
                    if (!CurrentLevel(p, MsgType.SyncDetail, sd.LevelSeq) || !_levelStarted) break;
                    if (_syncDetails.Count < 16) _syncDetails.Add((p.Id, sd));
                    else _log.Write(LogCat.SYNC, LogLevel.Warn, $"sync detail from player {p.Id} dropped: 16 already waiting");
                    break;
                default:
                    Drop(p, "protocol violation: unexpected " + f.Type);
                    break;
            }
        }

        void HandleHello(Peer p, Hello raw)
        {
            var h = raw with { Name = JoinRules.CleanName(raw.Name, "Player") };
            var names = new List<string> { _hostName };
            names.AddRange(_peers.Values.Where(x => x.HelloDone).Select(x => x.Name));
            var ctx = new HostRulesContext(_buildHash, _files, _password, 1 + _peers.Values.Count(x => x.HelloDone), InLevel, names, Joinable: _level != null && _levelStarted);
            var (reason, detail) = JoinRules.Check(h, ctx);
            var conn = _server.Get(p.ConnId);
            if (reason != null)
            {
                _log.Write(LogCat.NET, LogLevel.Info, $"refuse conn={p.ConnId} name=\"{h.Name}\" reason={reason} detail={detail}");
                _peers.Remove(p.ConnId);
                if (conn != null)
                {
                    conn.Send(new Refuse(reason.Value, detail), HostTick);
                    CloseRefused(conn, "refused: " + reason.Value);
                }
                return;
            }

            byte id = 1;
            while (id < JoinRules.MaxPlayers - 1 && _peers.Values.Any(x => x.HelloDone && x.Id == id)) id++;
            p.HelloDone = true; p.Id = id; p.Name = h.Name; p.Ready = false;
            p.WelcomedAtMs = _nowMs(); p.JoinSeq = ++_joinCounter;
            _log.Write(LogCat.NET, LogLevel.Info, $"joined: player {id} ({h.Name}) conn={p.ConnId} remote={conn?.Remote ?? "?"}");
            _players = BuildPlayers();
            conn?.Authenticate(); // before Welcome: the joiner's next frames may arrive at once
            conn?.Send(new Welcome(SessionId, id, _players), HostTick);
            if (_progress != null) conn?.Send(new HostProgress(_progress), HostTick);
            LogPlayers();
            Broadcast();
            if (_level != null && _levelStarted) JoinRunning(p);
        }

        AdvProgress? _progress;

        /// <summary>The host's Adventure progress for friends (null: friends do not bring their own plants). Sent on change.</summary>
        public void SetProgress(AdvProgress? p)
        {
            if (p == null ? _progress == null : _progress != null && p.Round == _progress.Round && p.Current == _progress.Current && p.Done.SequenceEqual(_progress.Done)) return;
            _progress = p;
            foreach (var peer in _peers.Values) if (peer.HelloDone) _server.Get(peer.ConnId)?.Send(new HostProgress(p), HostTick);
        }

        /// <summary>Into the started level: back with its cards when it was dropped from it, else new with extra slots.</summary>
        void JoinRunning(Peer p)
        {
            if (_lost.Remove(p.Name, out var saved))
            {
                _waitingLost.Remove(p.Name);
                _level!.Restore(p.Id, saved);
                _restoring.Add(p.Id);
                _log.Write(LogCat.LEVEL, LogLevel.Info, $"level {_level.Seq}: {p.Name} is back as player {p.Id}");
            }
            else
            {
                _level!.AddLate(p.Id);
                _log.Write(LogCat.LEVEL, LogLevel.Info, $"level {_level.Seq}: {p.Name} joins the running level as player {p.Id}");
            }
            SendTo(p.Id, _level.EnterNow());
            SendPickState();
        }

        // Never block Tick: flush and close on a short-lived background thread, a bounded number at a time.
        void CloseRefused(Connection conn, string why)
        {
            if (Interlocked.Increment(ref _closers) > _limits.MaxRefusalClosers)
            {
                Interlocked.Decrement(ref _closers);
                _server.LimitLog.Hit("refusal closers", $"{_limits.MaxRefusalClosers} refused peers are already being closed; closing conn={conn.Id} at once");
                conn.Close(why);
                return;
            }
            new Thread(() =>
            {
                try { conn.CloseAfterFlush(why, GraceWait); } catch { }
                finally { Interlocked.Decrement(ref _closers); }
            }) { IsBackground = true, Name = "FusionMP-refuse-close" }.Start();
        }

        // Abortive close of a misbehaving or silent peer.
        void Drop(Peer p, string reason)
        {
            long heard = LastHeardOf(p.ConnId);
            Remove(p, reason + (heard < 0 ? "" : $" ({Seconds(heard)}s since last heard)"), true,
                reason.StartsWith("protocol violation", StringComparison.Ordinal) ? "protocol" : "peer-lost");
        }

        /// <param name="failure">Incident kind when the peer went away wrongly; null for a normal leave.</param>
        /// <param name="deliberate">A Bye: the friend chose to leave, so the host does not wait for it (its cards are still kept for a rejoin).</param>
        void Remove(Peer p, string why, bool closeConn, string? failure = null, bool deliberate = false)
        {
            if (!_peers.Remove(p.ConnId)) return;
            if (p.HelloDone && Actions.Any(a => a.Player == p.Id))   // nobody left to answer: the friend's requests are dropped
            {
                var keep = Actions.Where(a => a.Player != p.Id).ToArray();
                Actions.Clear();
                foreach (var a in keep) Actions.Enqueue(a);
            }
            if (p.HelloDone && Pauses.Any(a => a.Player == p.Id))
            {
                var keepP = Pauses.Where(a => a.Player != p.Id).ToArray();
                Pauses.Clear();
                foreach (var a in keepP) Pauses.Enqueue(a);
            }
            string line = $"drop conn={p.ConnId} player={(p.HelloDone ? p.Id.ToString() : "-")} ({p.Name}): {why}";
            _log.Write(LogCat.NET, failure != null && p.HelloDone ? LogLevel.Warn : LogLevel.Info, line);
            if (closeConn) _server.Get(p.ConnId)?.Close(why);
            // Something that never got past Hello is not a lost player; it gets its own, separate incident budget.
            if (failure != null) _log.Incident(p.HelloDone ? failure : "stranger", line);
            if (p.HelloDone) _pan?.Drop(p.Id);
            if (p.HelloDone)
            {
                if (deliberate)
                {
                    Left.Enqueue(p.Name);
                    while (Left.Count > 8) Left.Dequeue();
                }
                _players = BuildPlayers();
                LogPlayers();
                Broadcast();
                if (_level != null && _levelStarted && _level.InLevel.Contains(p.Id))
                {
                    bool late = _level.IsLate(p.Id);
                    var saved = _level.Drop(p.Id);
                    if (saved != null && (!late || _restoring.Remove(p.Id))) _lost[p.Name] = saved;
                    if (saved != null && !late && !deliberate) _waitingLost.Add(p.Name);
                    _log.Write(LogCat.LEVEL, LogLevel.Info, $"level {_level.Seq}: player {p.Id} ({p.Name}) gone mid-level" + (late ? " while picking" : deliberate ? "; left on purpose, not waiting" : "; waiting for it"));
                    SendPickState();
                }
                if (_level != null && !_levelStarted && _level.InLevel.Contains(p.Id))
                {
                    _level.RemovePlayer(p.Id);
                    _log.Write(LogCat.LEVEL, LogLevel.Info, $"level {_level.Seq}: player {p.Id} gone while picking; shares now "
                        + string.Join(",", _level.State().Players.Select(x => x.Id + ":" + x.Share)));
                    SendPickState();
                }
            }
        }

        PlayerEntry[] BuildPlayers()
        {
            var l = new List<PlayerEntry> { new PlayerEntry(0, _hostName, _hostReady) };
            l.AddRange(_peers.Values.Where(x => x.HelloDone).OrderBy(x => x.Id).Select(x => new PlayerEntry(x.Id, x.Name, x.Ready)));
            return l.ToArray();
        }

        void PlayersChanged()
        {
            _players = BuildPlayers();
            LogPlayers();
            Broadcast();
        }

        void LogPlayers()
            => _log.Write(LogCat.NET, LogLevel.Info, "players: " + string.Join(", ", _players.Select(x => $"{x.Id}={x.Name}{(x.Ready ? "*" : "")}")));

        void Broadcast()
        {
            var msg = new PlayerList(_players);
            foreach (var p in _peers.Values)
                if (p.HelloDone) _server.Get(p.ConnId)?.Send(msg, HostTick);
        }

        public void Stop(string reason)
        {
            if (_stopped) return;
            _stopped = true;
            _log.Write(LogCat.NET, LogLevel.Info, "host stopping: " + reason);
            var bye = new Bye(reason);
            foreach (var p in _peers.Values) _server.Get(p.ConnId)?.Send(bye, HostTick);
            _server.StopGraceful(GraceWait);
            _peers.Clear();
        }

        public void Dispose() => Stop("host closed");
    }
}
