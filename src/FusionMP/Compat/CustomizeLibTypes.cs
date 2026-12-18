using System;
using System.Linq;
using HarmonyLib;

namespace FusionMP.Compat
{
    /// <summary>
    /// A CustomizeLib type by its full name, looked up in CustomizeLib's own assembly (perf 2026-12-10). AccessTools.TypeByName
    /// walks every type of every loaded assembly first (~76-80 ms on the first call, at start-up); the type object is the same.
    /// </summary>
    internal static class CustomizeLibTypes
    {
        public static Type? Find(string fullName)
        {
            var asm = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "CustomizeLib.MelonLoader");
            if (asm == null) return null;                                   // no CustomizeLib (and so no Fusion+): no such type anywhere
            return asm.GetType(fullName, throwOnError: false) ?? AccessTools.TypeByName(fullName);   // a moved type: the old full search
        }
    }
}
