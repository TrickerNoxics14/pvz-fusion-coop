using FusionMP.Core.Level;
using FusionMP.Core.Net;
using FusionMP.Core.Session;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        [Test]
        public static void MenuSolo_EnterOnce_EndAfterTwoQuietFrames()
        {
            var m = new MenuSolo();
            Check.True(!m.Enter(MenuSoloKind.Zuma, hostInLevel: true, levelPending: false), "never inside a level");
            Check.True(!m.Enter(MenuSoloKind.Zuma, hostInLevel: false, levelPending: true), "never while a level loads");
            Check.True(!m.Active, "refused entries leave it off");
            Check.True(m.Enter(MenuSoloKind.Zuma, false, false), "begins");
            Check.True(m.Active && m.Kind == MenuSoloKind.Zuma, "active as Zuma");
            Check.True(!m.Enter(MenuSoloKind.Spacetime, false, false), "a second entry does nothing");
            Check.True(!m.Frame(stillThere: true), "still in Zuma");
            Check.True(!m.Frame(stillThere: false), "one empty frame is not enough");
            Check.True(!m.Frame(stillThere: true) && m.Active, "back in: counter restarts");
            Check.True(!m.Frame(false) && m.Frame(false), "two empty frames end it, once");
            Check.True(!m.Active && !m.Frame(false), "and only once");
        }

        [Test]
        public static void MenuSolo_FriendsGetTheSoloNotice_AndItEndsWithTheHost()
        {
            using var rig = new Rig();
            var a = rig.Join("Ann");
            rig.Host.BeginSolo(UserText.ZumaWhy);
            rig.Pump(() => a.Level.Phase == JoinPhase.Solo, "Ann is told");
            Check.Equal(UserText.ZumaWhy, a.Level.SoloWhy);
            Check.Equal("Host is playing a level alone. You'll be back here when it ends.", UserText.SoloNotice("Host", a.Level.SoloWhy));
            rig.Host.EndLevel(LevelEndReason.Left);
            rig.Pump(() => a.Level.Ended != null, "Ann is told it ended");
            Check.True(!rig.Host.InLevel, "host is free again");
            var b = rig.Join("Bob");
            Check.Equal(JoinState.InLobby, b.State);
        }
    }
}
