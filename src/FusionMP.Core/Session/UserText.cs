using FusionMP.Core.Net;

namespace FusionMP.Core.Session
{
    public static class UserText
    {
        public static string Refused(RefuseReason r, string detail)
        {
            switch (r)
            {
                case RefuseReason.VersionMismatch: return $"Your game or mods don't match the host's. Different files: {detail}.";
                case RefuseReason.NameTaken: return $"Someone in this session already uses the name \"{detail}\".";
                case RefuseReason.WrongPassword: return "Wrong password.";
                case RefuseReason.SessionFull: return $"This session is full ({JoinRules.MaxPlayers} players).";
                case RefuseReason.LevelRunning: return "The host is already in a level. Wait for them to return to the menu.";
                default: return "This FusionMP version can't talk to the host's version.";
            }
        }

        /// <summary>Ends a list of differing files that was too long to show whole.</summary>
        public static string MoreFiles(int count) => $"and {count} more";

        public static string Unreachable(string ip, int port)
            => $"Couldn't reach {ip}:{port}. Check the host's Radmin IP, that the host pressed Host, and that Windows Firewall allows PvZ Fusion.";

        public static string PortInUse(int port)
            => $"Port {port} is already in use. Close the other game or pick another port.";

        public const string BadPort = "Port must be a number from 1 to 65535.";

        public const string LeaveConfirm = "You are in a session. Press Esc or Back again to leave it and close.";

        public const string HostLost = "Lost connection to the host.";

        public static string PlayerLeft(string name) => name + " left.";
        /// <summary>LevelSolo's reason labels for the host's own Zuma / Parallel Spacetime (friends read the usual solo notice).</summary>
        public const string ZumaWhy = "Zuma";
        public const string SpacetimeWhy = "Parallel Spacetime";

        public static string Kicked(string reason) => $"Removed from the session: {reason}";

        // ---- stage 2: levels

        /// <summary>"Ann", "Ann and Bob", "Ann, Bob and Cy".</summary>
        public static string Names(System.Collections.Generic.IReadOnlyList<string> n)
            => n.Count == 0 ? "" : n.Count == 1 ? n[0] : string.Join(", ", System.Linq.Enumerable.Take(n, n.Count - 1)) + " and " + n[n.Count - 1];

        public static string SoloReason(string r) => "Multiplayer can't play this level yet (" + r + "), so the host plays it alone.";
        /// <summary>LevelSolo's reason while the host chooses the cards everyone will share (The Gods levels).</summary>
        public const string PickingWhy = "picking";
        public static string SoloNotice(string host, string? why)
            => why == PickingWhy ? host + " is choosing the plants. You join when the level starts." : HostPlayingSolo(host);
        public static string HostPlayingSolo(string host) => host + " is playing a level alone. You'll be back here when it ends.";
        public static string WaitingLoad(string names) => "Waiting for " + names + " to load.";
        public static string WaitingReady(string names) => "Waiting for " + names + " to be ready.";
        public static string StartWithout(string names) => names + " still hasn't loaded. Press Let's Rock again to start without them.";
        public static string HostPlaying(string host) => host + " is playing. The shared lawn comes in the next update.";
        /// <summary>Stage 3a: the friend watches the host's lawn live. Not yet seen by the owner.</summary>
        public static string HostWatching(string host) => "You are watching " + host + "'s lawn. Planting together comes in the next update.";

        // ---------------------------------------------------------------- playing together (stage 3b)
        public static string PlayingOn(string host) => "Playing on " + host + "'s lawn";
        public const string PlayNotYet = "Not yet in multiplayer.";
        public const string WheelWhere = "Use the wheelbarrow again where it should go.";
        public const string WheelRecharging = "The wheelbarrow is recharging.";
        public const string HammerRecharging = "The hammer is recharging.";
        public const string PlayWaiting = "Waiting for the host...";
        public static string WaitingFor(string names) => "Waiting for " + names + "...";
        public static string HostPaused(string host) => PausedBy(host);
        public static string PausedBy(string who) => who + " paused the game.";
        public const string ClickAgainToResume = "Click Again";   // one line on the Resume button, like the menu's own button texts (owner: vanilla look)
        /// <summary>Stands in for the name of a pauser who has left the roster.</summary>
        public const string SomeonePaused = "A player";
        public const string ContinueWithout = "Continue without";

        public static string CatchUpQuestion(string host, int theirs, int mine)
            => $"{host} is further than you (level {theirs}, you are on level {mine}). Catch up changes your save (Adventure progress and its plants); a backup is made. Just borrow changes nothing.";
        public const string CatchUpButton = "Catch up", BorrowButton = "Just borrow";
        public const string Borrowing = "Borrowing the host's plants. Your save is unchanged.";
        public const string CaughtUp = "Caught up. A backup of your old save was made.";
        public const string CatchUpFailed = "Could not catch up; your save is unchanged. You are borrowing. Restart the game and join again to retry.";
        public const string SettingsNotSaved = "Your settings could not be saved yet. Close this game only after leaving the session.";
        public const string CatchUpRestart = "Could not catch up. Please close the game; your old save returns at the next start.";
        public const string HammerBusy = "The host is busy; try again.";
        /// <summary>A belt card another player holds cannot be taken.</summary>
        public static string BeltHeldBy(string name) => "Held by " + name + ".";
        public const string GloveRecharging = "The glove is still recharging.";

        /// <summary>Why the host refused a friend's plant, shovel or collect; "" for Ok.</summary>
        public static string PlayRefused(FusionMP.Core.Play.Reason r) => r switch
        {
            FusionMP.Core.Play.Reason.Ok => "",
            FusionMP.Core.Play.Reason.NoSun => "Not enough sun.",
            FusionMP.Core.Play.Reason.Cooling => "That seed is still recharging.",
            FusionMP.Core.Play.Reason.NotYours => "That is not your seed packet.",
            FusionMP.Core.Play.Reason.Locked => "You have not unlocked that plant.",
            FusionMP.Core.Play.Reason.UsedUp => "That seed packet is used up.",
            FusionMP.Core.Play.Reason.Occupied => "You can't plant there.",
            FusionMP.Core.Play.Reason.Refused => "The host's game said no.",
            FusionMP.Core.Play.Reason.Unsupported => PlayNotYet,
            FusionMP.Core.Play.Reason.Stale => "Too late: the level changed.",
            FusionMP.Core.Play.Reason.Busy => "Too many clicks; slow down.",
            FusionMP.Core.Play.Reason.HostBusy => "The host is holding something. Retry.",
            _ => "The host said no.",
        };
        public const string StartedWithoutYou = "The level started without you.";
        public const string LevelOver = "The level is over.";
        public const string GiftSaved = "A gift! The plant is in your Zen Garden.";
        public const string GiftGardenFull = "A gift, but your Zen Garden has no room for it.";
        /// <summary>A friend pressed a button on an end screen: the host decides what happens next.</summary>
        public static string HostChooses(string host) => host + " decides what happens next.";
        public const string LevelRewarded = "Level complete! It is saved to your game.";
        public const string Ready = "Ready";
        public const string Cancel = "Cancel";
        public const string Leave = "Leave";
        /// <summary>A friend's pause menu: Main Menu asks this, then leaves the session as the Leave button does.</summary>
        public const string LeaveSessionAsk = "Leave the session?";
        public static string WaitingForStart(string host) => "Waiting for " + host + " to start...";
        public const string Stay = "Stay";
        /// <summary>Stands in for the host's name if the roster does not have it.</summary>
        public const string TheHost = "The host";
        public const string BackupFailed = "Couldn't back up your save, so multiplayer did not start.";
        public static string PatchesMissing(string names) => "Can't start: these parts of the game could not be hooked: " + names + ".";
    }
}
