using System;
using System.Collections.Generic;
using System.Linq;
using Il2Cpp;
using UnityEngine;
using FusionMP.Level;

namespace FusionMP.TestMode
{
    /// <summary>
    /// Test copies, bot only (endings 2026-12-10): force the game's own win or lose on the host, read which end screen a copy
    /// shows, and press the host's buttons on those screens the way the game's own handlers run. Main thread only.
    /// </summary>
    public static class EndingProbe
    {
        /// <summary>The game's own win: BoardVictory.Win (over, the statistics, the trophy). The host presses the trophy afterwards.</summary>
        public static Dictionary<string, object?> ForceWin()
        {
            if (Net.Join != null) throw new BotError("force-win is a host command");
            var board = Board.Instance ?? throw new BotError("no board");
            var v = board.boardVicotry ?? throw new BotError("this board has no victory rule");
            v.Win();
            return State();
        }

        /// <summary>The game's own lose screen, with the reason a zombie in the house gives.</summary>
        public static Dictionary<string, object?> ForceLose(string reason)
        {
            if (Net.Join != null) throw new BotError("force-lose is a host command");
            if (Board.Instance == null) throw new BotError("no board");
            UIMgr.EnterLoseMenu(reason);
            return State();
        }

        /// <summary>What this copy shows: the menus on the game's stack (top first), the lose and award screens, and the trophy.</summary>
        public static Dictionary<string, object?> State()
        {
            var menus = new List<object?>();
            bool lose = false, result = false;
            var stack = GameAPP.UIManager?.menuStack;
            if (stack != null)
            {
                var e = stack.GetEnumerator();
                while (e.MoveNext())
                    for (int i = 0; e.Current != null && i < e.Current.Count; i++)
                    {
                        var m = e.Current[i];
                        if (m == null) continue;
                        menus.Add(m.uIType.ToString());
                        if (m.uIType == UIType.LoseMenu) lose = true;
                        if (m.uIType == UIType.LevelResultMenu) result = true;
                    }
            }
            var prizes = UnityEngine.Object.FindObjectsOfType<PrizeMgr>().Where(p => p != null).Select(p => (object?)new Dictionary<string, object?>
                { ["fake"] = p.fake, ["x"] = Math.Round(p.transform.position.x, 2), ["y"] = Math.Round(p.transform.position.y, 2), ["active"] = p.gameObject.activeInHierarchy }).ToList();
            var d = new Dictionary<string, object?>
            {
                ["menus"] = menus, ["loseScreen"] = lose, ["awardScreen"] = result, ["prizes"] = prizes,
                ["timeScale"] = Time.timeScale, ["status"] = GameAPP.theGameStatus.ToString(), ["board"] = GameCalls.BoardAlive(),
                ["onScreen"] = EndingShow.OnScreen?.ToString(), ["hooksOk"] = EndingShow.HooksOk,
                ["marks"] = IntroProbe.Read(),
            };
            if (lose)
                d["loseText"] = UnityEngine.Object.FindObjectsOfType<Il2CppTMPro.TMP_Text>().Where(t => t != null && t.gameObject.activeInHierarchy && t.text != null && t.text.Length > 3
                    && t.GetComponentInParent<LoseMenu>() != null).Select(t => (object?)t.text).Take(6).ToList();
            if (result)
                d["resultText"] = UnityEngine.Object.FindObjectsOfType<Il2CppTMPro.TMP_Text>().Where(t => t != null && t.gameObject.activeInHierarchy && !string.IsNullOrEmpty(t.text)
                    && t.GetComponentInParent<LevelResultMenu>() != null).Select(t => (object?)t.text).Take(40).ToList();
            return d;
        }

        /// <summary>A button of the lose screen, through the game's own click handler (retry, quit), or the award screen's Close.</summary>
        public static Dictionary<string, object?> Press(string what)
        {
            switch (what)
            {
                case "retry":
                case "quit":
                {
                    var want = what == "retry" ? LoseMenuBtn.LoseBtnType.TryAgain : LoseMenuBtn.LoseBtnType.Quit;
                    var b = UnityEngine.Object.FindObjectsOfType<LoseMenuBtn>().FirstOrDefault(x => x != null && x.type == want && x.gameObject.activeInHierarchy)
                        ?? throw new BotError("no " + what + " button on screen");
                    b.OnMouseUp();
                    break;
                }
                case "restart":
                {
                    var b = UnityEngine.Object.FindObjectsOfType<LoseMenuBtn>().FirstOrDefault(x => x != null && x.type == LoseMenuBtn.LoseBtnType.Restart && x.gameObject.activeInHierarchy)
                        ?? throw new BotError("no restart button on screen");
                    b.OnMouseUp();
                    break;
                }
                case "close":
                {
                    // The Close button pops the menu; the pop runs the menu's end action (the game's next step).
                    var ui = GameAPP.UIManager ?? throw new BotError("no ui");
                    if (UnityEngine.Object.FindObjectOfType<LevelResultMenu>() == null) throw new BotError("no award screen");
                    ui.Pop();
                    break;
                }
                default: throw new BotError("press: retry, quit, restart or close");
            }
            return State();
        }
    }
}
