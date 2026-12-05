using System;
using System.IO;
using FusionMP.Core.Progress;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        [Test]
        public static void SaveCopiedOnceBeforeANewGameVersion()
        {
            using var t = new Temp();
            Directory.CreateDirectory(t.In("save/Saves/a"));
            File.WriteAllText(t.In("save/playerData.json"), "old");
            File.WriteAllText(t.In("save/Saves/a/playerData.json"), "profile");
            File.WriteAllText(t.In("save/Player.log"), "log");
            Check.True(SaveOnce.Copy(t.In("save"), t.In("kept")) == null, "copied");
            Check.True(File.ReadAllText(t.In("kept/playerData.json")) == "old" && File.ReadAllText(t.In("kept/Saves/a/playerData.json")) == "profile" && !File.Exists(t.In("kept/Player.log")), "all but logs");
            File.WriteAllText(t.In("save/playerData.json"), "new");
            SaveOnce.Copy(t.In("save"), t.In("kept"));
            Check.True(File.ReadAllText(t.In("kept/playerData.json")) == "old", "never overwritten");
            Check.True(SaveOnce.Copy(t.In("none"), t.In("x")) == null && !Directory.Exists(t.In("x")), "no save, nothing to do");
            Directory.CreateDirectory(t.In("none"));
            File.WriteAllText(t.In("none/playerData.json"), "made by 4.2");
            Check.True(SaveOnce.Copy(t.In("none"), t.In("x")) == null && !Directory.Exists(t.In("x")), "a save the new version made is never called the old one");
        }
    }
}
