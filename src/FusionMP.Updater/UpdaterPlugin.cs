using System;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using FusionMP.Core.Update;
using MelonLoader;
using MelonLoader.Utils;

[assembly: MelonInfo(typeof(FusionMP.Updater.UpdaterPlugin), "FusionMP Updater", "1.0", "FusionMP")]

namespace FusionMP.Updater
{
    /// <summary>Runs before the mods load, so FusionMP.dll is not in use and can be replaced.</summary>
    public sealed class UpdaterPlugin : MelonPlugin
    {
        const string Releases = "https://github.com/TrickerNoxics14/pvz-fusion-coop/releases/download/fusion-4.2/";
        const int MaxDownload = 32 * 1024 * 1024;

        public override void OnPreInitialization()
        {
            try
            {
                // Test copies point this at a local folder or server; whatever it serves must still carry the owner's signature.
                string from = Environment.GetEnvironmentVariable("FUSIONMP_UPDATE_URL") ?? Releases;
                var result = Core.Update.Updater.Run(MelonEnvironment.ModsDirectory, PublicKey.Pem,
                    name =>
                    {
                        using var c = new HttpClient { Timeout = TimeSpan.FromSeconds(name == Core.Update.Updater.Dll ? 90 : 8), MaxResponseContentBufferSize = MaxDownload };
                        c.DefaultRequestHeaders.UserAgent.ParseAdd("FusionMP-Updater");
                        return c.GetByteArrayAsync(from + name).GetAwaiter().GetResult();
                    },
                    Ask, line => LoggerInstance.Msg(line));
                LoggerInstance.Msg("update check: " + result);
            }
            catch (Exception ex) { LoggerInstance.Warning("update check failed: " + ex.Message); }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int MessageBoxW(IntPtr window, string text, string caption, uint type);

        static bool Ask(int build)
        {
            var answer = Environment.GetEnvironmentVariable("FUSIONMP_UPDATE_ANSWER");   // test copies: no box
            if (answer != null) return answer == "yes";
            const uint YesNo = 0x4, Question = 0x20, OnTop = 0x40000, IdYes = 6;
            return MessageBoxW(IntPtr.Zero, "A new version of the multiplayer mod is ready.\n\nUpdate now? It takes a few seconds. Everyone playing together needs the same version.",
                "Multiplayer update", YesNo | Question | OnTop) == IdYes;
        }
    }
}
