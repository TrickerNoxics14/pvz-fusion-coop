using System;
using System.Linq;
using FusionMP.Core.Net;
using FusionMP.Core.Session;

namespace FusionMP.Core.Tests
{
    public static class JoinRulesTests
    {
        static readonly BuildFile[] Files = { new BuildFile("GameAssembly.dll", "aa") };

        static Hello MakeHello(string name = "Kai", string pw = "", string hash = "H", BuildFile[]? files = null, ushort ver = Protocol.Version)
            => new Hello(ver, hash, files ?? Files, name, pw);

        static HostRulesContext Ctx(string pw = "", int count = 1, bool inLevel = false, params string[] names)
            => new HostRulesContext("H", Files, pw, count, inLevel, names.Length == 0 ? new[] { "Host" } : names);

        [Test] public static void JoinRules_CleanName_Trims() => Check.Equal("Kai", JoinRules.CleanName("  Kai  ", "x"));
        [Test] public static void JoinRules_CleanName_Empty_UsesFallback() => Check.Equal("Fb", JoinRules.CleanName("   ", "Fb"));
        [Test] public static void JoinRules_CleanName_EmptyFallback_Player() => Check.Equal("Player", JoinRules.CleanName("", ""));
        [Test] public static void JoinRules_CleanName_DropsControlChars() => Check.Equal("ab", JoinRules.CleanName("a\u0001\nb\t", "x"));

        [Test]
        public static void JoinRules_CleanName_CutsTo16()
            => Check.Equal(16, JoinRules.CleanName(new string('x', 40), "x").Length);

        [Test]
        public static void JoinRules_CleanName_EmojiNotSplit()
        {
            string raw = string.Concat(Enumerable.Repeat("\U0001F33B", 20));
            string c = JoinRules.CleanName(raw, "x");
            Check.Equal(string.Concat(Enumerable.Repeat("\U0001F33B", 16)), c);
        }

        [Test] public static void JoinRules_CleanName_Chinese() => Check.Equal("植物大战僵尸", JoinRules.CleanName("植物大战僵尸", "x"));
        [Test] public static void JoinRules_CleanName_LoneSurrogateDropped() => Check.Equal("ab", JoinRules.CleanName("a\uD800b", "x"));

        [Test]
        public static void JoinRules_Order()
        {
            var r = JoinRules.Check(MakeHello(pw: "bad"), Ctx(pw: "secret", count: 6));
            Check.Equal(RefuseReason.WrongPassword, r.Reason!.Value);
        }

        [Test]
        public static void JoinRules_FullThenLevelThenName()
        {
            Check.Equal(RefuseReason.SessionFull, JoinRules.Check(MakeHello(), Ctx(count: 6, inLevel: true)).Reason!.Value);
            Check.Equal(RefuseReason.LevelRunning, JoinRules.Check(MakeHello(name: "Host"), Ctx(inLevel: true)).Reason!.Value);
        }

        [Test] public static void JoinRules_BadProtocol() => Check.Equal(RefuseReason.BadHello, JoinRules.Check(MakeHello(ver: 99, hash: "zzz"), Ctx()).Reason!.Value);
        [Test] public static void JoinRules_Ok() => Check.True(JoinRules.Check(MakeHello(), Ctx()).Reason == null, "expected accept");

        [Test]
        public static void JoinRules_NameTaken_IgnoresCase()
        {
            var r = JoinRules.Check(MakeHello(name: "kai"), Ctx(names: new[] { "Host", "Kai" }));
            Check.Equal(RefuseReason.NameTaken, r.Reason!.Value);
            Check.Equal("kai", r.Detail);
        }

        [Test]
        public static void JoinRules_VersionMismatch_ListsFiles()
        {
            var theirs = new[] { new BuildFile("GameAssembly.dll", "aa"), new BuildFile("Blooms_QOL.dll", "bb") };
            var r = JoinRules.Check(MakeHello(hash: "other", files: theirs), Ctx());
            Check.Equal(RefuseReason.VersionMismatch, r.Reason!.Value);
            Check.Equal("Blooms_QOL.dll", r.Detail);
        }

        [Test]
        public static void JoinRules_ExtraModOnHost_Refused()
        {
            // Floating Pot (owner 2026-12-09): a friend without the host's FloatingPot.dll is refused, the file named.
            var host = new[] { new BuildFile("GameAssembly.dll", "aa"), new BuildFile("FloatingPot.dll", "fp") };
            var friend = new[] { new BuildFile("GameAssembly.dll", "aa") };
            var r = JoinRules.Check(MakeHello(hash: "friend", files: friend), new HostRulesContext("host", host, "", 1, false, new[] { "Host" }));
            Check.Equal(RefuseReason.VersionMismatch, r.Reason!.Value);
            Check.Equal("FloatingPot.dll", r.Detail);
            Check.Equal("Your game or mods don't match the host's. Different files: FloatingPot.dll.", UserText.Refused(r.Reason!.Value, r.Detail));
        }

        [Test] public static void UserText_Exact_VersionMismatch() => Check.Equal("Your game or mods don't match the host's. Different files: A.dll, B.dll.", UserText.Refused(RefuseReason.VersionMismatch, "A.dll, B.dll"));
        [Test] public static void UserText_Exact_NameTaken() => Check.Equal("Someone in this session already uses the name \"Kai\".", UserText.Refused(RefuseReason.NameTaken, "Kai"));
        [Test] public static void UserText_Exact_WrongPassword() => Check.Equal("Wrong password.", UserText.Refused(RefuseReason.WrongPassword, ""));
        [Test] public static void UserText_Exact_SessionFull() => Check.Equal("This session is full (6 players).", UserText.Refused(RefuseReason.SessionFull, ""));
        [Test] public static void UserText_Exact_LevelRunning() => Check.Equal("The host is already in a level. Wait for them to return to the menu.", UserText.Refused(RefuseReason.LevelRunning, ""));
        [Test] public static void UserText_Exact_BadHello() => Check.Equal("This FusionMP version can't talk to the host's version.", UserText.Refused(RefuseReason.BadHello, ""));
        [Test] public static void UserText_Exact_Unreachable() => Check.Equal("Couldn't reach 26.1.2.3:7777. Check the host's Radmin IP, that the host pressed Host, and that Windows Firewall allows PvZ Fusion.", UserText.Unreachable("26.1.2.3", 7777));
        [Test] public static void UserText_Exact_PortInUse() => Check.Equal("Port 7777 is already in use. Close the other game or pick another port.", UserText.PortInUse(7777));
        [Test] public static void UserText_Exact_HostLost() => Check.Equal("Lost connection to the host.", UserText.HostLost);
        [Test] public static void UserText_Exact_Kicked() => Check.Equal("Removed from the session: too slow", UserText.Kicked("too slow"));

        [Test]
        public static void PlayerColors_Values()
        {
            Check.Equal(((byte)106, (byte)190, (byte)48), PlayerColors.Get(0));
            Check.Equal(((byte)91, (byte)110, (byte)225), PlayerColors.Get(1));
            Check.Equal(((byte)223, (byte)113, (byte)38), PlayerColors.Get(2));
            Check.Equal(((byte)153, (byte)69, (byte)170), PlayerColors.Get(3));
        }
    }
}
