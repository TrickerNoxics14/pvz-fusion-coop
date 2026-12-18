using System.Linq;
using FusionMP.Core.Progress;
using FusionMP.Core.Session;
namespace FusionMP.Core.Tests {
  public static partial class SessionTests {
    const string Base = "{\"advLevel\":5,\"theMoneyCount\":100,\"config\":{\"gameMusicVolume\":0.5,\"gameSoundVolume\":0.5,\"gameSpeed\":3.0,\"difficulty\":0,\"damagePop\":true,\"savedCardGroups\":[]}}";
    [Test] public static void FriendLedger_StartsClean() { FriendLedger.Clear(); Check.True(!FriendLedger.Dirty, "clean"); }
    [Test] public static void FriendLedger_KeepsAllowedKey_LastWriteWins() {
      FriendLedger.Clear();
      Check.True(FriendLedger.Note("gameMusicVolume", "0.2"), "allowed"); Check.True(FriendLedger.Note("gameMusicVolume", "0.1"), "allowed again");
      Check.True(FriendLedger.Dirty, "dirty"); Check.Equal("0.1", FriendLedger.Settings["gameMusicVolume"]); Check.Equal(1, FriendLedger.Settings.Count); FriendLedger.Clear(); }
    [Test] public static void FriendLedger_RefusesGameSpeedDifficultyAndProgressKeys() {
      FriendLedger.Clear();
      foreach (var k in new[] { "gameSpeed", "difficulty", "advLevel", "theMoneyCount", "config", "advLevelCompleted", "cameraSize", "savedCardGroups" })
        Check.True(!FriendLedger.Note(k, "1"), k + " must be refused");
      Check.True(!FriendLedger.Dirty && FriendLedger.Settings.Count == 0, "nothing stored"); }
    [Test] public static void FriendLedger_Loadouts_StoredWhole_AndMakeItDirty() {
      FriendLedger.Clear();
      FriendLedger.NoteLoadouts(new[] { new LoadoutGroup("mine", new[] { 1, 2 }, new[] { false, true }) });
      Check.True(FriendLedger.Dirty, "dirty"); Check.Equal(1, FriendLedger.Loadouts!.Count); Check.Equal("mine", FriendLedger.Loadouts[0].Name);
      FriendLedger.NoteLoadouts(new LoadoutGroup[0]); Check.Equal(0, FriendLedger.Loadouts!.Count); Check.True(FriendLedger.Dirty, "deleting the last loadout is still a change");
      FriendLedger.Clear(); Check.True(FriendLedger.Loadouts == null && !FriendLedger.Dirty, "clear"); }
    [Test] public static void FriendLedger_AllowList_ExcludesTheHostsKeys()
      => Check.True(!FriendLedger.Allowed.Contains("gameSpeed") && !FriendLedger.Allowed.Contains("difficulty") && FriendLedger.Allowed.Contains("savedCardGroups") && FriendLedger.Allowed.Contains("gameSoundVolume"), "allow-list");
    [Test] public static void SaveCheck_Config_AllowedKeyChange_IsOk() {
      var after = Base.Replace("\"gameMusicVolume\":0.5", "\"gameMusicVolume\":0.2");
      Check.Equal<string?>(null, SaveCheck.CompareConfig(Base, after, FriendLedger.Allowed)); }
    [Test] public static void SaveCheck_Config_ProgressChangeIsWrong()
      => Check.Equal<string?>("advLevel", SaveCheck.CompareConfig(Base, Base.Replace("\"advLevel\":5", "\"advLevel\":9"), FriendLedger.Allowed));
    [Test] public static void SaveCheck_Config_GameSpeedChangeIsWrong()
      => Check.Equal<string?>("config.gameSpeed", SaveCheck.CompareConfig(Base, Base.Replace("\"gameSpeed\":3.0", "\"gameSpeed\":1.0"), FriendLedger.Allowed));
    [Test] public static void SaveCheck_Config_MissingKeyAndGarbage() {
      Check.Equal<string?>("config.damagePop", SaveCheck.CompareConfig(Base, Base.Replace("\"damagePop\":true,", ""), FriendLedger.Allowed));
      Check.Equal<string?>("unreadable", SaveCheck.CompareConfig(Base, "{oops", FriendLedger.Allowed)); }
    [Test] public static void FriendLedger_Missing_FindsUnwrittenValues() {
      FriendLedger.Clear(); FriendLedger.Note("gameMusicVolume", "0.1"); FriendLedger.Note("damagePop", "false");
      var ok = Base.Replace("\"gameMusicVolume\":0.5", "\"gameMusicVolume\":0.1").Replace("\"damagePop\":true", "\"damagePop\":false");
      Check.Equal<string?>(null, FriendLedger.Missing(ok));
      Check.Equal<string?>("config.gameMusicVolume", FriendLedger.Missing(Base.Replace("\"damagePop\":true", "\"damagePop\":false")));   // a save that silently did not write
      Check.Equal<string?>("config.damagePop", FriendLedger.Missing(ok.Replace("\"damagePop\":false", "\"damagePop\":true")));
      FriendLedger.NoteLoadouts(new[] { new LoadoutGroup("mine", new[] { 1, 2 }, new[] { false, true }) });
      Check.Equal<string?>("config.savedCardGroups", FriendLedger.Missing(ok));   // loadout absent
      var withGroup = ok.Replace("\"savedCardGroups\":[]", "\"savedCardGroups\":[{\"name\":\"mine\",\"savedCards\":[{\"plantType\":1,\"extra\":false},{\"plantType\":2,\"extra\":true}]}]");
      Check.Equal<string?>(null, FriendLedger.Missing(withGroup));
      Check.Equal<string?>("config.savedCardGroups", FriendLedger.Missing(withGroup.Replace("\"plantType\":2", "\"plantType\":3")));
      FriendLedger.Clear(); }
    [Test] public static void FlushGate_OnlyAtMenu_NoSession_NoBoard_Dirty() {
      Check.True(FlushGate.Ok(false, true, false, false, true), "all clear");
      Check.True(!FlushGate.Ok(true, true, false, false, true), "session still blocks saves");
      Check.True(!FlushGate.Ok(false, false, false, false, true), "not at the menu");
      Check.True(!FlushGate.Ok(false, true, true, false, true), "a board is alive");
      Check.True(!FlushGate.Ok(false, true, false, true, true), "all saves blocked after a failed catch-up");
      Check.True(!FlushGate.Ok(false, true, false, false, false), "nothing pending"); }
    [Test] public static void UserText_Settings_NotEmpty()
      => Check.True(UserText.SettingsNotSaved.Length > 0 && !UserText.SettingsNotSaved.Contains("ledger") && !UserText.SettingsNotSaved.Contains("FusionMP"), "text");
  }
}
