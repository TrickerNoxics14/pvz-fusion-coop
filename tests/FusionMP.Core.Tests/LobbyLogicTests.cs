using System.Linq;
using FusionMP.Core.Session;
using FusionMP.Core.Ui;

namespace FusionMP.Core.Tests
{
    public static class LobbyLogicTests
    {
        static AdapterAddress A(string d, string ip) => new AdapterAddress(d, ip);

        [Test] public static void Lobby_Radmin_Preferred()
        {
            var h = LobbyLogic.ChooseAddresses(new[] { A("Intel Ethernet", "192.168.1.5"), A("Famatech Radmin VPN Ethernet Adapter", "26.4.5.6") });
            Check.Equal("26.4.5.6", h.Radmin);
            Check.Equal("Your Radmin IP: 26.4.5.6", h.Text);
        }
        [Test] public static void LobbyLogic_Back_HostingOnlyCloses()
        {
            Check.True(LobbyLogic.BackAction(true, false, false) == LobbyLogic.BackResult.Close, "hosting: close only");
            Check.True(LobbyLogic.BackAction(true, false, true) == LobbyLogic.BackResult.Close, "hosting with a stale prompt: close only");
            Check.True(LobbyLogic.BackAction(false, true, false) == LobbyLogic.BackResult.AskConfirm, "joined: ask first");
            Check.True(LobbyLogic.BackAction(false, true, true) == LobbyLogic.BackResult.LeaveAndClose, "joined, second press: leave");
            Check.True(LobbyLogic.BackAction(false, false, false) == LobbyLogic.BackResult.Close, "no session: close");
        }
        [Test] public static void Lobby_Radmin_CaseInsensitive()
            => Check.Equal("26.1.1.1", LobbyLogic.ChooseAddresses(new[] { A("radmin vpn", "26.1.1.1") }).Radmin);
        [Test] public static void Lobby_NoRadmin_ListsAll()
        {
            var h = LobbyLogic.ChooseAddresses(new[] { A("Wi-Fi", "192.168.1.5"), A("Loopback", "127.0.0.1"), A("Wi-Fi 2", "192.168.1.5") });
            Check.True(h.Radmin == null, "no radmin");
            Check.Equal("Radmin not found. Your IPs: 192.168.1.5, 127.0.0.1", h.Text);
        }
        [Test] public static void Lobby_IgnoresNonIPv4()
        {
            var h = LobbyLogic.ChooseAddresses(new[] { A("Radmin", "fe80::1"), A("Wi-Fi", "999.1.1.1"), A("Wi-Fi", "10.0.0.2") });
            Check.True(h.Radmin == null, "bad radmin address skipped");
            Check.Equal(1, h.All.Count);
        }
        [Test] public static void Lobby_NoAddresses_Text()
            => Check.True(LobbyLogic.ChooseAddresses(new AdapterAddress[0]).Text.Contains("no network address"), "text");

        [Test] public static void Lobby_Prefill_PrefsWins() => Check.Equal("Kai", LobbyLogic.PrefillName("  Kai ", "Save"));
        [Test] public static void Lobby_Prefill_SaveFallback() => Check.Equal("Save", LobbyLogic.PrefillName("  ", "Save"));
        [Test] public static void Lobby_Prefill_BothEmpty() => Check.Equal("", LobbyLogic.PrefillName("", null));
        [Test] public static void Lobby_Prefill_Cleans() => Check.Equal(16, LobbyLogic.PrefillName("", new string('z', 40)).Length);

        [Test] public static void Lobby_ParsePort()
        {
            Check.Equal(7777, LobbyLogic.ParsePort("")!.Value);
            Check.Equal(80, LobbyLogic.ParsePort(" 80 ")!.Value);
            Check.True(LobbyLogic.ParsePort("0") == null, "0");
            Check.True(LobbyLogic.ParsePort("65536") == null, "65536");
            Check.True(LobbyLogic.ParsePort("-5") == null, "neg");
            Check.True(LobbyLogic.ParsePort("abc") == null, "abc");
            Check.Equal(65535, LobbyLogic.ParsePort("65535")!.Value);
        }

        [Test] public static void Lobby_Buttons_EmptyNameDisablesBoth()
        {
            var b = LobbyLogic.Buttons("  ", "1.2.3.4", false, false);
            Check.True(!b.Host && !b.Join, "disabled");
        }
        [Test] public static void Lobby_Buttons_JoinNeedsIp()
        {
            var b = LobbyLogic.Buttons("Kai", " ", false, false);
            Check.True(b.Host && !b.Join, "host only");
        }
        [Test] public static void Lobby_Buttons_ActiveSession()
        {
            var b = LobbyLogic.Buttons("Kai", "1.2.3.4", true, true);
            Check.True(!b.Host && !b.Join && b.Ready && b.Leave, "in session");
        }
        [Test] public static void Lobby_Buttons_ConnectingNotReady()
        {
            var b = LobbyLogic.Buttons("Kai", "1.2.3.4", true, false);
            Check.True(!b.Ready && b.Leave, "connecting");
        }

        [Test] public static void Lobby_Rows_AlwaysSix()
        {
            var rows = LobbyLogic.Rows(new[] { new PlayerEntry(1, "B", true), new PlayerEntry(0, "A", false) });
            Check.Equal(6, rows.Count);
            Check.Equal("A", rows[0].Name); Check.True(rows[0].IsHost && !rows[0].Ready, "host row");
            Check.Equal("B", rows[1].Name); Check.True(!rows[1].IsHost && rows[1].Ready, "ready row");
            Check.True(rows.Skip(2).All(r => !r.Occupied), "empty");
            Check.Equal(PlayerColors.Get(1), rows[1].Color);
        }
        [Test] public static void Lobby_Rows_NullIsEmpty() => Check.True(LobbyLogic.Rows(null).All(r => !r.Occupied), "empty");

        [Test] public static void Lobby_Escape_FocusedOnlyUnfocuses()
        {
            Check.True(LobbyLogic.OnEscape(true) == LobbyLogic.EscAction.Unfocus, "focused");
            Check.True(LobbyLogic.OnEscape(false) == LobbyLogic.EscAction.Back, "not focused");
        }

        [Test] public static void Lobby_Status_Priority()
        {
            Check.Equal(UserText.LeaveConfirm, LobbyLogic.StatusLine("err", "join", UserText.LeaveConfirm));
            Check.Equal(UserText.PortInUse(7777), LobbyLogic.StatusLine(UserText.PortInUse(7777), "join", null));
            Check.Equal("Wrong password.", LobbyLogic.StatusLine(null, "Wrong password.", null));
            Check.Equal("", LobbyLogic.StatusLine(null, "", null));
            Check.Equal("", LobbyLogic.StatusLine(null, null, null));
        }

        [Test] public static void Lobby_Status_HostLostBeatsStaleLevelText()
        {
            Check.Equal(UserText.HostLost, LobbyLogic.StatusLine(UserText.LevelOver, UserText.HostLost, null, sessionEnded: true));
            Check.Equal(UserText.LevelOver, LobbyLogic.StatusLine(UserText.LevelOver, UserText.HostLost, null, sessionEnded: false));
            Check.Equal(UserText.LevelOver, LobbyLogic.StatusLine(UserText.LevelOver, "", null, sessionEnded: true));
            Check.Equal(UserText.LeaveConfirm, LobbyLogic.StatusLine(UserText.LevelOver, UserText.HostLost, UserText.LeaveConfirm, sessionEnded: true));
            Check.Equal("Wrong password.", LobbyLogic.StatusLine("The level is over.", "Wrong password.", null, sessionEnded: true));
        }

        [Test] public static void Lobby_UserText_BadPortAndLeaveConfirm()
        {
            Check.Equal("Port must be a number from 1 to 65535.", UserText.BadPort);
            Check.True(UserText.LeaveConfirm.Contains("Esc") && UserText.LeaveConfirm.Contains("Back"), "leave prompt names both keys");
        }
    }
}
