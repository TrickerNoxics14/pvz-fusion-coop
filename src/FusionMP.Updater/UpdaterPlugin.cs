using System;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using FusionMP.Core.Launch;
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
        static readonly HttpClient Client = Downloader.MakeClient("FusionMP-Updater");

        public override void OnPreInitialization()
        {
            try
            {
                // Test copies point this at a local folder or server; whatever it serves must still carry the owner's signature.
                string from = Environment.GetEnvironmentVariable("FUSIONMP_UPDATE_URL") ?? Releases;
                var result = Core.Update.Updater.Run(MelonEnvironment.ModsDirectory, PublicKey.Pem,
                    // The game waits for this: the small signed list gets 8 s in all. The mod itself, once the player said
                    // yes, gets 3 minutes (a 90 s cap failed on slow connections; the game waits, so not for ever),
                    // and a cut connection is tried again.
                    name => Task.Run(() => new Downloader(Client).ToBytes(from + name, MaxDownload,
                        TimeSpan.FromSeconds(name == Core.Update.Updater.Dll ? 180 : 8))).GetAwaiter().GetResult(),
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
