using MelonLoader;

namespace FusionMP
{
    public static class Prefs
    {
        static MelonPreferences_Entry<string>? _name, _lastIp, _password, _joinPassword, _logLevel, _overlayKey;
        static MelonPreferences_Entry<int>? _port, _joinPort, _cursorColour;
        static MelonPreferences_Entry<bool>? _overlayStartVisible, _allFusions, _friendsOwn, _legacyCursors;

        public static void Init()
        {
            var cat = MelonPreferences.CreateCategory("FusionMP");
            _name = cat.CreateEntry("Name", "");
            _port = cat.CreateEntry("Port", 7777);
            _lastIp = cat.CreateEntry("LastIp", "");
            _password = cat.CreateEntry("Password", "");
            _joinPort = cat.CreateEntry("JoinPort", 7777);
            _joinPassword = cat.CreateEntry("JoinPassword", "");
            _logLevel = cat.CreateEntry("LogLevel", "Debug");
            _overlayKey = cat.CreateEntry("OverlayKey", "F9");
            _overlayStartVisible = cat.CreateEntry("OverlayStartVisible", false);
            _allFusions = cat.CreateEntry("AllFusions", false);
            _friendsOwn = cat.CreateEntry("FriendsOwnPlants", false);
            _cursorColour = cat.CreateEntry("CursorColour", 0);
            _legacyCursors = cat.CreateEntry("LegacyCursors", true);
            MelonPreferences.Save();
        }

        public static string Name { get => _name?.Value ?? ""; set { if (_name != null) _name.Value = value; } }
        // Port and Password are for hosting, JoinPort and JoinPassword for joining: typing one must not change the other.
        public static int Port { get => _port?.Value ?? 7777; set { if (_port != null) _port.Value = value; } }
        public static string LastIp { get => _lastIp?.Value ?? ""; set { if (_lastIp != null) _lastIp.Value = value; } }
        public static string Password { get => _password?.Value ?? ""; set { if (_password != null) _password.Value = value; } }
        public static int JoinPort { get => _joinPort?.Value ?? 7777; set { if (_joinPort != null) _joinPort.Value = value; } }
        public static string JoinPassword { get => _joinPassword?.Value ?? ""; set { if (_joinPassword != null) _joinPassword.Value = value; } }
        public static string LogLevel => _logLevel?.Value ?? "Debug";
        public static string OverlayKey => _overlayKey?.Value ?? "F9";
        public static bool OverlayStartVisible => _overlayStartVisible?.Value ?? false;
        /// <summary>This player's cursor colour (CursorColors); 0 = the colour of its player number.</summary>
        public static int CursorColour { get => _cursorColour?.Value ?? 0; set { if (_cursorColour != null) _cursorColour.Value = value; } }
        /// <summary>How this player sees the others' pointers: on = the dot that follows the mouse (as always); off = a coloured square on the grid cell while they hold a card or tool.</summary>
        public static bool LegacyCursors { get => _legacyCursors?.Value ?? true; set { if (_legacyCursors != null) _legacyCursors.Value = value; } }
        /// <summary>Host option: friends pick from their own unlocked plants; off, from the host's.</summary>
        public static bool FriendsOwnPlants { get => _friendsOwn?.Value ?? false; set { if (_friendsOwn != null) _friendsOwn.Value = value; } }
        /// <summary>Every fusion allowed, alone or while hosting (nothing unlocked in the save).</summary>
        public static bool AllFusions { get => _allFusions?.Value ?? false; set { if (_allFusions != null) _allFusions.Value = value; } }
        public static void Save() { try { MelonPreferences.Save(); } catch { } }
    }
}
