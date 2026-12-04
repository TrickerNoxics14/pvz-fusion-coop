using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FusionMP.Level;
using UnityEngine;

namespace FusionMP.TestMode
{
    /// <summary>Bot commands for a level (plan Task 11). Main thread only (called through BotCommands.OnMain).</summary>
    public static class BotLevel
    {
        const string StartPath = "CanvasUp/InGameUI(Clone)/Bottom/SeedLibrary/StartGameButton";
        const string LawnPath = "CanvasUp/InGameUI(Clone)/Bottom/SeedLibrary/ShowLawn";

        static Il2Cpp.CardUI? LibraryCard(int plant, bool extra)
        {
            var bank = Il2Cpp.InGameUI.Instance?.Cards;
            var inBank = new HashSet<IntPtr>();
            if (bank != null) for (int i = 0; i < bank.Count; i++) if (bank[i] != null) inBank.Add(bank[i].Pointer);
            foreach (var c in UnityEngine.Object.FindObjectsOfType<Il2Cpp.CardUI>())
                if (c != null && c.theSeedType == plant && c.isExtra == extra && !inBank.Contains(c.Pointer) && c.gameObject.activeInHierarchy) return c;
            return null;
        }

        /// <summary>Through the game's own AddCardToBank, so every rule (share, teammates, ready) applies as for a click.</summary>
        public static Dictionary<string, object?> Pick(int plant, bool extra)
        {
            if (!GameCalls.OnCardScreen()) throw new BotError("not on the card screen");
            var c = LibraryCard(plant, extra) ?? throw new BotError($"card {plant}{(extra ? "x" : "")} is not in the library");
            bool ok = Il2Cpp.InGameUI.Instance!.AddCardToBank(c, false);
            return new Dictionary<string, object?> { ["added"] = ok, ["bank"] = Bank() };
        }

        public static Dictionary<string, object?> Unpick(int plant, bool extra)
        {
            if (!GameCalls.OnCardScreen()) throw new BotError("not on the card screen");
            var cards = Il2Cpp.InGameUI.Instance?.Cards;
            Il2Cpp.CardUI? card = null;
            if (cards != null) for (int i = 0; i < cards.Count; i++) { var c = cards[i]; if (c != null && c.theSeedType == plant && c.isExtra == extra) { card = c; break; } }
            if (card == null) throw new BotError($"card {plant}{(extra ? "x" : "")} is not in the bank");
            bool ok = Il2Cpp.InGameUI.Instance!.RemoveCardFromBank(card, false);
            return new Dictionary<string, object?> { ["removed"] = ok, ["bank"] = Bank() };
        }

        public static object? Start() => UiClick.Run(StartPath);

        /// <summary>Host test helper: puts a plant on the running lawn through the game's own create function (no cost, no card).</summary>
        public static Dictionary<string, object?> Plant(int type, int row, int col, bool free = true)
        {
            if (Net.Join != null) throw new BotError("plant is for the host (friends plant in milestone 3b)");
            if (!GameCalls.BoardAlive() || Il2Cpp.GameAPP.theGameStatus != Il2Cpp.GameStatus.InGame) throw new BotError("no running level");
            var p = Il2Cpp.CreatePlant.Instance.SetPlant(col, row, (Il2Cpp.PlantType)type, null, default, free, true, null);
            return new Dictionary<string, object?> { ["made"] = p == null ? null : p.GetIl2CppType().Name, ["type"] = p == null ? -1 : (int)p.thePlantType };
        }
        public static object? LookLawn() => UiClick.Run(LawnPath);

        static List<string> Bank() => GameCalls.ReadBank().Select(p => p.Plant + (p.IsExtra ? "x" : "")).ToList();

        static string Sha(IEnumerable<string> lines)
        {
            var text = string.Join("\n", lines);
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant().Substring(0, 16);
        }

        static string F(float v) => v.ToString("0.00", CultureInfo.InvariantCulture);

        /// <summary>The level as this copy sees it. Equal hashes on two copies = the same level (waves, preview zombies, graves).</summary>
        public static Dictionary<string, object?> Status()
        {
            var d = new Dictionary<string, object?>
            {
                ["gameStatus"] = Il2Cpp.GameAPP.theGameStatus.ToString(),
                ["type"] = (int)Il2Cpp.GameAPP.theBoardType,
                ["number"] = Il2Cpp.GameAPP.theBoardLevel,
                ["board"] = GameCalls.BoardAlive(),
                ["onCardScreen"] = GameCalls.OnCardScreen(),
                ["frozen"] = JoinDriver.Frozen,
                ["joinerPicking"] = JoinDriver.InCardPick,
                ["joinerReady"] = JoinDriver.IsReady,
                ["hostRefusal"] = HostDriver.LastRefusal,
                ["saveBlocks"] = GameHooks.SaveBlocks,
                ["seedChecks"] = new Dictionary<string, int>(GameCalls.SeedChecks),
                ["mirror"] = new Dictionary<string, object?>
                {
                    ["friendOn"] = FusionMP.Mirror.FriendMirror.On, ["friendCount"] = FusionMP.Mirror.FriendMirror.Count,
                    ["failedCreates"] = FusionMP.Mirror.FriendMirror.FailedCreates, ["mismatchesSent"] = FusionMP.Mirror.FriendMirror.MismatchesSent,
                    ["hostLive"] = FusionMP.Mirror.HostCapture.Live, ["hostMismatches"] = FusionMP.Mirror.HostCapture.Mismatches,
                    ["blocksOn"] = FusionMP.Mirror.LogicBlocks.Applied, ["blocking"] = FusionMP.Mirror.LogicBlocks.Blocking,
                },
            };
            var h = Net.Host; var j = Net.Join;
            if (h != null) { d["seq"] = h.LevelSeq; d["inLevel"] = h.InLevel; d["started"] = h.LevelStarted; d["solo"] = h.InLevel && h.Level == null; }
            if (j != null) { d["seq"] = j.Level.Seq; d["phase"] = j.Level.Phase.ToString(); d["soloWhy"] = j.Level.SoloWhy; }
            var ps = h?.Level?.State() ?? j?.Level.State;
            if (ps != null)
                d["players"] = ps.Players.Select(p => new Dictionary<string, object?>
                {
                    ["id"] = (int)p.Id, ["share"] = (int)p.Share, ["loaded"] = p.Loaded, ["ready"] = p.Ready,
                    ["picks"] = p.Picks.Select(x => x.Plant + (x.IsExtra ? "x" : "")).ToList(), ["forced"] = p.Forced.ToList(),
                }).ToList();
            if (ps != null) d["waiting"] = ps.Waiting;
            if (!GameCalls.BoardAlive()) return d;

            var ui = Il2Cpp.InGameUI.Instance;
            d["slots"] = ui?.CardSlotManager != null ? ui.CardSlotManager._maxCardCount : -1;
            d["bank"] = Bank();
            if (GameCalls.OnCardScreen())
            {
                var inBank = new HashSet<IntPtr>();
                var bank = ui?.Cards;
                if (bank != null) for (int i = 0; i < bank.Count; i++) if (bank[i] != null) inBank.Add(bank[i].Pointer);
                d["library"] = UnityEngine.Object.FindObjectsOfType<Il2Cpp.CardUI>()
                    .Where(c => c != null && !inBank.Contains(c.Pointer) && c.gameObject.activeInHierarchy && !c.isExtra)
                    .Select(c => c.theSeedType).Distinct().OrderBy(x => x).ToList();
            }
            var waves = GameCalls.ReadWaves();
            d["waves"] = waves.Length;
            d["zombieHash"] = Sha(waves.Select(w => string.Join(",", w.Select(z => z.Zombie + ":" + z.Row)))
                .Concat(new[] { "types=" + string.Join(",", GameCalls.ReadZombieTypes()), "max=" + GameCalls.ReadMaxWave() }));
            var zs = UnityEngine.Object.FindObjectsOfType<Il2Cpp.Zombie>()
                .Where(z => z != null).Select(z => { var p = z.transform.position; return (int)z.theZombieType + "@" + F(p.x) + "," + F(p.y); })
                .OrderBy(s => s, StringComparer.Ordinal).ToList();
            d["previewZombies"] = zs.Count;
            d["previewHash"] = Sha(zs);
            var gs = UnityEngine.Object.FindObjectsOfType<Il2Cpp.Grave>()
                .Where(g => g != null).Select(g => g.theItemColumn + "," + g.theItemRow).OrderBy(s => s, StringComparer.Ordinal).ToList();
            d["graves"] = gs.Count;
            d["graveHash"] = Sha(gs);
            return d;
        }
    }
}
