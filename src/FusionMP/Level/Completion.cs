using Il2Cpp;

namespace FusionMP.Level
{
    /// <summary>Which levels this save has completed. 4.2 keeps them in GameAPP.LevelCompletion (4.0 had one array each).</summary>
    public static class Completion
    {
        public static bool Ready => GameAPP.LevelCompletion != null;
        public static bool Done(LevelType type, int level) => GameAPP.LevelCompletion.IsCompleted(type, level);
        public static void Mark(LevelType type, int level, bool value = true) => GameAPP.LevelCompletion.SetCompleted(type, level, value);

        /// <summary>The first <paramref name="length"/> entries of one kind, as the old array was.</summary>
        public static bool[] Copy(LevelType type, int length)
        {
            var a = new bool[length];
            for (int i = 0; i < length; i++) a[i] = Done(type, i);
            return a;
        }
    }
}
