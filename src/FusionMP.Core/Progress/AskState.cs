namespace FusionMP.Core.Progress
{
    /// <summary>The "catch up or just borrow" question of one session.</summary>
    public sealed class AskState
    {
        bool _asked, _shown, _caughtUp;

        public bool ShouldAsk(bool behind, bool inLobby) => !_asked && behind && inLobby;
        public void Shown() => _shown = true;
        public void Answer(bool catchUp) => _asked = true;
        public void Applied(bool ok) => _caughtUp = ok;
        /// <summary>A level starts: a question on screen counts as "just borrow".</summary>
        public void LevelStarting() { if (_shown) _asked = true; }
        public FriendStanding Standing(bool behind)
            => _caughtUp ? FriendStanding.CaughtUp : behind ? FriendStanding.Borrowing : FriendStanding.NotBehind;
    }
}
