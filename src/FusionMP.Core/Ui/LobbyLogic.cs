using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FusionMP.Core.Session;

namespace FusionMP.Core.Ui
{
    public sealed record AdapterAddress(string Description, string Ip);

    /// <summary>The IPv4 address to show the player: the Radmin one when found, plus every address as a fallback.</summary>
    public sealed record HostAddresses(string? Radmin, IReadOnlyList<string> All)
    {
        public string Text => Radmin != null
            ? "Your Radmin IP: " + Radmin
            : All.Count > 0
                ? "Radmin not found. Your IPs: " + string.Join(", ", All)
                : "Radmin not found and no network address was found.";
    }

    public sealed record PlayerRow(int Slot, bool Occupied, byte Id, string Name, (byte r, byte g, byte b) Color, bool IsHost, bool Ready);

    public sealed record LobbyButtons(bool Host, bool Join, bool Ready, bool Leave);

    /// <summary>Pure lobby rules; no game or Unity types.</summary>
    public static class LobbyLogic
    {
        public const int DefaultPort = 7777;

        /// <summary>Prefers the first adapter whose description contains "Radmin" (case-insensitive); lists every distinct IPv4 otherwise.</summary>
        public static HostAddresses ChooseAddresses(IEnumerable<AdapterAddress> adapters)
        {
            var list = adapters.Where(a => IsIPv4(a.Ip)).ToList();
            var radmin = list.FirstOrDefault(a => a.Description != null && a.Description.IndexOf("Radmin", StringComparison.OrdinalIgnoreCase) >= 0);
            var all = list.Select(a => a.Ip).Distinct().ToList();
            return new HostAddresses(radmin?.Ip, all);
        }

        static bool IsIPv4(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return false;
            var p = s.Split('.');
            if (p.Length != 4) return false;
            foreach (var x in p) if (!int.TryParse(x, NumberStyles.None, CultureInfo.InvariantCulture, out int n) || n > 255) return false;
            return true;
        }

        /// <summary>Prefs name, else the save's player name, cleaned. "" when neither has a usable name (the player must type one).</summary>
        public static string PrefillName(string? prefsName, string? saveName)
        {
            string c = JoinRules.CleanOrEmpty(prefsName);
            return c.Length > 0 ? c : JoinRules.CleanOrEmpty(saveName);
        }

        public enum EscAction { Unfocus, Back }

        /// <summary>Esc while a text field has (or had, one frame ago) focus only unfocuses it, like Fusion's own rename dialog; otherwise it acts as Back.</summary>
        public static EscAction OnEscape(bool fieldFocusedNowOrLastFrame) => fieldFocusedNowOrLastFrame ? EscAction.Unfocus : EscAction.Back;

        public enum BackResult { Close, AskConfirm, LeaveAndClose }

        /// <summary>Back and Esc. Hosting: only closes the screen (owner choice, stage 2), so the host can reach the Adventure menu; only Leave ends the session.</summary>
        public static BackResult BackAction(bool hosting, bool joined, bool confirmPending)
            => hosting || !joined ? BackResult.Close : confirmPending ? BackResult.LeaveAndClose : BackResult.AskConfirm;

        public static bool NameIsEmpty(string? raw) => JoinRules.CleanOrEmpty(raw).Length == 0;

        /// <summary>1..65535, or null when the text is not a usable port. Empty text means the default.</summary>
        public static int? ParsePort(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return DefaultPort;
            if (!int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int p)) return null;
            return p >= 1 && p <= 65535 ? p : (int?)null;
        }

        /// <summary>Host and Join are disabled while the name is empty, while a session is running, or (Join) while the IP is blank.</summary>
        public static LobbyButtons Buttons(string? name, string? joinIp, bool sessionActive, bool inSession)
        {
            bool nameOk = !NameIsEmpty(name);
            return new LobbyButtons(
                Host: nameOk && !sessionActive,
                Join: nameOk && !sessionActive && !string.IsNullOrWhiteSpace(joinIp),
                Ready: inSession,
                Leave: sessionActive);
        }

        /// <summary>Always 4 rows: the entries in slot order, then empty slots.</summary>
        public static IReadOnlyList<PlayerRow> Rows(IReadOnlyList<PlayerEntry>? players)
        {
            var rows = new List<PlayerRow>(JoinRules.MaxPlayers);
            var sorted = (players ?? Array.Empty<PlayerEntry>()).OrderBy(p => p.Id).Take(JoinRules.MaxPlayers).ToList();
            for (int i = 0; i < JoinRules.MaxPlayers; i++)
            {
                if (i < sorted.Count)
                {
                    var p = sorted[i];
                    rows.Add(new PlayerRow(i, true, p.Id, p.Name, PlayerColors.Get(p.Id), p.Id == 0, p.Ready));
                }
                else rows.Add(new PlayerRow(i, false, (byte)i, "", PlayerColors.Get((byte)i), false, false));
            }
            return rows;
        }

        /// <summary>
        /// The status line. The leave prompt wins, then the error returned by Host/Join, then the join status.
        /// All texts are exact UserText strings (or the game's own result); nothing is invented here.
        /// </summary>
        public static string StatusLine(string? lastResult, string? joinStatus, string? confirmPrompt, bool sessionEnded = false)
        {
            if (!string.IsNullOrEmpty(confirmPrompt)) return confirmPrompt!;
            if (sessionEnded && !string.IsNullOrEmpty(joinStatus)) return joinStatus!;   // host lost / refused beats a stale level text
            if (!string.IsNullOrEmpty(lastResult)) return lastResult!;
            return joinStatus ?? "";
        }

    }
}
