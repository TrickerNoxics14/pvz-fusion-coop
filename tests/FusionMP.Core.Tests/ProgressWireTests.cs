using System;
using System.IO;
using System.Linq;
using FusionMP.Core.Net;
using FusionMP.Core.Progress;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        [Test]
        public static void HostProgress_RoundTrips()
        {
            var got = (HostProgress)Decoded(new HostProgress(P(1, 6, R(1, 5))));
            Check.True(got.Progress!.Round == 1 && got.Progress.Current == 6 && got.Progress.Done.SequenceEqual(P(1, 6, R(1, 5)).Done), "same");
            Check.True(((HostProgress)Decoded(new HostProgress(null))).Progress == null, "off");
        }

        [Test]
        public static void HostProgress_BadLengthIsRefused()
        {
            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms)) { w.Write((byte)1); w.Write(1); w.Write(3); w.Write((byte)45); w.Write(new byte[45]); }
            bool refused = false;
            try { HostProgress.Read(new BinaryReader(new MemoryStream(ms.ToArray()))); }
            catch (FrameException) { refused = true; }
            Check.True(refused, "45 entries refused");
        }

        [Test]
        public static void HostProgress_ReachesJoinersAlreadyThereAndLater()
        {
            using var rig = new Rig();
            var a = rig.Join("Ann");
            rig.Host.SetProgress(P(1, 6, R(1, 5)));
            rig.Pump(() => a.HostProgress?.Current == 6, "Ann has it");
            var b = rig.Join("Bob");
            rig.Pump(() => b.HostProgress?.Current == 6, "Bob, who joined later");
            rig.Host.SetProgress(null);
            rig.Pump(() => a.HostProgress == null && b.HostProgress == null, "turned off");
        }

        [Test]
        public static void LevelEnter_CarriesHostPlants()
        {
            var m = new LevelEnter(1, 0, 3, 5, 10, new (int, int)[0][], new int[0], 6, new[] { ((byte)0, (byte)6) }, new (byte, int)[0], 1, 1)
                { HostPlants = new[] { 0, 3, 7 } };
            Check.Equal("0,3,7", string.Join(",", ((LevelEnter)Decoded(m)).HostPlants));
        }
    }
}
