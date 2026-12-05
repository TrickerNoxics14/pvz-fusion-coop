using FusionMP.Core.Progress;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        [Test]
        public static void AskState_OncePerSession_OnlyInTheLobby()
        {
            var a = new AskState();
            Check.True(!a.ShouldAsk(behind: true, inLobby: false) && !a.ShouldAsk(false, true) && a.ShouldAsk(true, true), "behind, in the lobby");
            Check.Equal(FriendStanding.Borrowing, a.Standing(behind: true));
            Check.Equal(FriendStanding.NotBehind, a.Standing(false));
            a.Answer(catchUp: false);
            Check.True(!a.ShouldAsk(true, true), "asked once");
            Check.Equal(FriendStanding.Borrowing, a.Standing(true));
        }

        [Test]
        public static void AskState_LevelStartingMeansBorrow_OnlyWhenAsked()
        {
            var a = new AskState();
            a.LevelStarting();
            Check.True(a.ShouldAsk(true, true), "a late joiner who never saw the question is asked back in the lobby");
            a.Shown();
            a.LevelStarting();
            Check.True(!a.ShouldAsk(true, true), "unanswered when the level started: borrow");
        }

        [Test]
        public static void AskState_CaughtUp_UsesBoth_AndIsNotAskedAgain()
        {
            var a = new AskState();
            a.Answer(true); a.Applied(true);
            Check.Equal(FriendStanding.CaughtUp, a.Standing(false));
            Check.True(!a.ShouldAsk(true, true), "behind again later: no second question");
            var failed = new AskState();
            failed.Answer(true); failed.Applied(false);
            Check.Equal(FriendStanding.Borrowing, failed.Standing(true));
        }
    }
}
