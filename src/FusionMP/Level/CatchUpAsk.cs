using System;
using FusionMP.Core.Logging;
using FusionMP.Core.Progress;
using FusionMP.Core.Session;

namespace FusionMP.Level
{
    /// <summary>This friend against the host: the question, the answer, and which plants that means. One state per session.</summary>
    static class CatchUpAsk
    {
        static JoinSession? _session;
        static AskState _state = new AskState();

        static AskState State
        {
            get
            {
                if (!ReferenceEquals(_session, Net.Join)) { _session = Net.Join; _state = new AskState(); }
                return _state;
            }
        }

        static bool Behind(AdvProgress? host)
        {
            var mine = GameCalls.ReadProgress();
            return host != null && mine != null && CatchUp.Behind(mine, host);
        }

        public static FriendStanding Standing(AdvProgress? host) => State.Standing(Behind(host));

        public static void LevelStarting() => State.LevelStarting();

        /// <summary>The text to ask now, or null. Only with a catch-up the game can do (the same round).</summary>
        public static string? Question()
        {
            var j = Net.Join; var host = j?.HostProgress; var mine = GameCalls.ReadProgress();
            if (j == null || host == null || mine == null || j.State != JoinState.InLobby || !GameCalls.AtMenu() || GameCalls.BoardAlive()) return null;
            if (!State.ShouldAsk(CatchUp.Merge(mine, host, crossRoundProven: false) != null, inLobby: true)) return null;
            State.Shown();
            return UserText.CatchUpQuestion(j.Players.Count > 0 ? j.Players[0].Name : "The host", host.Current, mine.Current);
        }

        /// <returns>The line to show afterwards.</returns>
        public static string Answer(bool catchUp)
        {
            var host = Net.Join?.HostProgress;
            State.Answer(catchUp);
            MpLog.I.Info(LogCat.LEVEL, "catch-up: answered " + (catchUp ? "catch up" : "just borrow"));
            if (!catchUp || host == null) return UserText.Borrowing;
            bool ok = CatchUpApply.Run(host);
            State.Applied(ok);
            return ok ? UserText.CaughtUp : GameHooks.AllSavesBlocked ? UserText.CatchUpRestart : FriendSave.LastFlushFailed ? UserText.SettingsNotSaved : UserText.CatchUpFailed;
        }
    }
}
