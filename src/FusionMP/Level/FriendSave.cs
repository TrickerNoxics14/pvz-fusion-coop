using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FusionMP.Core.Logging;
using FusionMP.Core.Progress;
using FusionMP.Core.Session;
using Il2Cpp;
using Il2CppSystem.Collections.Generic;

namespace FusionMP.Level
{
    /// <summary>
    /// A friend's settings and saved loadouts changed during a session (their saves are blocked): noted into
    /// <see cref="FriendLedger"/> and written once the friend is back at their own menu with no session and no board.
    /// Same pattern as <see cref="CatchUpApply"/>: reload from disk (no session state survives), apply only the ledger,
    /// the game's own save, key-by-key check; anything wrong puts the backup back. Main thread only; never throws.
    /// </summary>
    public static class FriendSave
    {
        /// <summary>This save is Flush's own: the joiner block lets it through.</summary>
        public static bool Saving { get; private set; }
        public static bool LastFlushFailed { get; private set; }
        static int _failStreak;
        static int _retryAt;

        static string Folder => Path.Combine(GameInfo.GameDir, "UserData", "FusionMP");

        // ---------------------------------------------------------------- capture (a blocked SavePlayerData)

        public static void Capture()
        {
            try
            {
                var cfg = GameAPP.config;
                if (cfg == null) return;
                var inv = CultureInfo.InvariantCulture;
                int n = 0;
                void F(string k, float v) { if (FriendLedger.Note(k, v.ToString("R", inv))) n++; }
                void B(string k, bool v) { if (FriendLedger.Note(k, v ? "true" : "false")) n++; }
                F("gameMusicVolume", cfg.gameMusicVolume); F("gameSoundVolume", cfg.gameSoundVolume);
                B("damagePop", cfg.damagePop); B("showBulletDamage", cfg.showBulletDamage); B("distablexplodeFlash", cfg.distablexplodeFlash);
                B("disableSolarStarEffect", cfg.disableSolarStarEffect); B("disableScreenShake", cfg.disableScreenShake);
                B("enableBossHealthSlider", cfg.enableBossHealthSlider); B("disableBoardStatistics", cfg.disableBoardStatistics);
                B("disableHealthToData", cfg.disableHealthToData); B("disableMenuAnim", cfg.disableMenuAnim); B("disablelevelTutor", cfg.disablelevelTutor);
                var groups = new System.Collections.Generic.List<LoadoutGroup>();
                var src = cfg.savedCardGroups;
                if (src != null)
                    for (int i = 0; i < src.Count; i++)
                    {
                        var g = src[i]; if (g == null) continue;
                        var cards = g.savedCards; int c = cards?.Count ?? 0;
                        var t = new int[c]; var e = new bool[c];
                        for (int k = 0; k < c; k++) { t[k] = (int)cards![k].plantType; e[k] = cards[k].extra; }
                        groups.Add(new LoadoutGroup(g.name ?? "", t, e));
                    }
                FriendLedger.NoteLoadouts(groups);
                MpLog.I.Info(LogCat.STATE, $"friend settings noted: {n} keys, {groups.Count} loadouts");
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "friend settings: capture failed: " + ex.Message); }
        }

        // ---------------------------------------------------------------- flush

        /// <returns>true when nothing was pending, or it was written and verified.</returns>
        public static bool Flush(string why)
        {
            if (!FriendLedger.Dirty) return true;
            LastFlushFailed = false;
            string? backup = null, file = null;
            SaveInfo? save = null;
            try
            {
                if (GameCalls.BoardAlive() || !GameCalls.AtMenu()) return Fail(why, "not at the menu");
                save = SaveInfo.Instance;
                if (save == null || GameHooks.AllSavesBlocked) return Fail(why, "no save object, or saving is blocked");
                string dir = SaveInfo.GetDataPath(); file = Path.Combine(dir, "playerData.json");
                if (!SaveCheck.Parses(file)) return Fail(why, "the save file does not read: " + file);
                var (error, dest) = SaveBackupFiles.Run(dir, Path.Combine(Folder, "settings-backups"), DateTime.Now, 20);
                if (error != null || dest == null) return Fail(why, error ?? "no backup");
                backup = Path.Combine(dest, "playerData.json");
                if (!SaveCheck.Parses(backup) || !File.ReadAllBytes(backup).SequenceEqual(File.ReadAllBytes(file))) return Fail(why, "the backup is not the same as the save");
                MpLog.I.Info(LogCat.STATE, $"friend settings: flush ({why}); backup {dest}");
            }
            catch (Exception ex) { return Fail(why, ex.Message); }

            try
            {
                save.LoadPlayerData();   // memory := disk: nothing a host's level left behind can ride along
                Apply(GameAPP.config);
                Saving = true;
                try { save.SavePlayerData(); }
                finally { Saving = false; }
                string before = File.ReadAllText(backup), after = File.ReadAllText(file);
                var wrong = SaveCheck.CompareConfig(before, after, FriendLedger.Allowed);
                if (wrong != null) throw new InvalidDataException("the saved file is wrong at " + wrong);
                var missing = FriendLedger.Missing(after);
                if (missing != null) throw new InvalidDataException("the saved file lacks " + missing);
                int n = FriendLedger.Settings.Count, m = FriendLedger.Loadouts?.Count ?? 0;
                FriendLedger.Clear(); _failStreak = 0;
                MpLog.I.Info(LogCat.STATE, $"friend settings written: {n} keys, {m} loadouts");
                return true;
            }
            catch (Exception ex)
            {
                // A read-only or locked file is a handled case (retried later, the backup is put back): a warning, not an error,
                // and only the first of a streak with its full detail.
                if (ex is UnauthorizedAccessException || ex is IOException || ex.InnerException is UnauthorizedAccessException || ex.Message.Contains("UnauthorizedAccess") || ex.Message.Contains("IOException"))
                {
                    if (_failStreak++ == 0) MpLog.I.Warn(LogCat.STATE, "friend settings: the save could not be written yet (will retry), putting it back: " + ex.Message);
                }
                else MpLog.I.Error(LogCat.ERROR, "friend settings: failed, putting the save back: " + ex);
                try
                {
                    if (!SaveCheck.PutBack(backup, file)) throw new IOException("the backup could not be copied back");
                    save.LoadPlayerData();
                }
                catch (Exception ex2)
                {
                    GameHooks.AllSavesBlocked = true;
                    MpLog.I.Error(LogCat.ERROR, "friend settings: could not undo; nothing will be saved until the game is closed: " + ex2);
                }
                return Fail(why, "write failed");
            }
        }

        static bool Fail(string why, string reason)
        {
            LastFlushFailed = true;
            MpLog.I.Warn(LogCat.STATE, $"friend settings: not written ({why}): {reason}");
            return false;
        }

        static void Apply(GameConfig? cfg)
        {
            if (cfg == null) throw new InvalidOperationException("no config");
            var inv = CultureInfo.InvariantCulture;
            foreach (var kv in FriendLedger.Settings)
            {
                bool b = kv.Value == "true"; float f = 0;
                if (kv.Key == "gameMusicVolume" || kv.Key == "gameSoundVolume") f = float.Parse(kv.Value, inv);
                switch (kv.Key)
                {
                    case "gameMusicVolume": cfg.gameMusicVolume = f; break;
                    case "gameSoundVolume": cfg.gameSoundVolume = f; break;
                    case "damagePop": cfg.damagePop = b; break;
                    case "showBulletDamage": cfg.showBulletDamage = b; break;
                    case "distablexplodeFlash": cfg.distablexplodeFlash = b; break;
                    case "disableSolarStarEffect": cfg.disableSolarStarEffect = b; break;
                    case "disableScreenShake": cfg.disableScreenShake = b; break;
                    case "enableBossHealthSlider": cfg.enableBossHealthSlider = b; break;
                    case "disableBoardStatistics": cfg.disableBoardStatistics = b; break;
                    case "disableHealthToData": cfg.disableHealthToData = b; break;
                    case "disableMenuAnim": cfg.disableMenuAnim = b; break;
                    case "disablelevelTutor": cfg.disablelevelTutor = b; break;
                }
            }
            var loads = FriendLedger.Loadouts;
            if (loads != null)
            {
                var list = new Il2CppSystem.Collections.Generic.List<SavedCardGroup>();
                foreach (var g in loads)
                {
                    var sg = new SavedCardGroup { name = g.Name, savedCards = new Il2CppSystem.Collections.Generic.List<SavedCard>() };
                    for (int i = 0; i < g.PlantTypes.Length; i++) sg.savedCards.Add(new SavedCard { plantType = (PlantType)g.PlantTypes[i], extra = g.Extra[i] });
                    list.Add(sg);
                }
                cfg.savedCardGroups = list;
            }
        }

        // ---------------------------------------------------------------- per frame

        public static void Frame()
        {
            try
            {
                if (!FriendLedger.Dirty) return;
                if (!FlushGate.Ok(GameHooks.BlockJoinerSaves, GameCalls.AtMenu(), GameCalls.BoardAlive(), GameHooks.AllSavesBlocked, true)) return;
                int now = Environment.TickCount;
                if (_retryAt != 0 && unchecked(now - _retryAt) < 0) return;
                if (!Flush("left session")) _retryAt = unchecked(now + 2000) | 1;
                else _retryAt = 0;
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "friend settings: frame: " + ex.Message); }
        }
    }
}
