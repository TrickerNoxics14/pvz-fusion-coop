using System;
using FusionMP.Core.Logging;
using Il2Cpp;

namespace FusionMP.Play
{
    /// <summary>Where a Puzzle level's red line stands: the game draws it with Board.SetRedLine(column), and zombies go in
    /// from the next column on. Null on a level without a line.</summary>
    public static class PuzzleLine
    {
        static IntPtr _board;
        static int _first;

        public static int? Column => Board.Instance is { } b && b.Pointer == _board ? _first : (int?)null;

        /// <summary>A new level: the old line is gone (a new board may reuse the old one's address).</summary>
        public static void Reset() => _board = IntPtr.Zero;

        public static void Apply(HarmonyLib.Harmony h, Action<string> failed)
        {
            var post = new HarmonyLib.HarmonyMethod(typeof(PuzzleLine).GetMethod(nameof(Post), System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic));
            if (!Patches.TryPatch(h, HarmonyLib.AccessTools.Method(typeof(Board), "SetRedLine"), "Board.SetRedLine (puzzle line)", null, post)) failed("Board.SetRedLine");
        }

        static void Post(Board __instance, int theColumn)
        {
            try
            {
                _board = __instance.Pointer; _first = theColumn + 1;
                MpLog.I.Info(LogCat.LEVEL, $"red line after column {theColumn}");
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, "red line hook: " + ex.Message); }
        }
    }
}
