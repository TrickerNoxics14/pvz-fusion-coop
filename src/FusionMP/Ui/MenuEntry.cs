using System;
using FusionMP.Core.Logging;
using FusionMP.Core.Ui;
using Il2CppTMPro;
using UnityEngine;

namespace FusionMP.Ui
{
    /// <summary>
    /// The "Multiplayer" entry on the main menu: the blank wooden plank Canvas/MainMenu(Clone)/Nameboard2 (SelectorScreen_WoodSign3),
    /// labelled with a script-free clone of Playername (TMP, font English) parented to the plank, and made clickable.
    /// Re-installed whenever the main menu is rebuilt. The plank is looked up through the menu root, so an inactive plank still counts.
    /// If it stays missing for 3 s while the menu is up, or installing fails, an IMGUI button is shown and an ERROR is logged once.
    /// </summary>
    public static class MenuEntry
    {
        public const string PlankPath = "Canvas/MainMenu(Clone)/Nameboard2";
        const string MenuPath = "Canvas/MainMenu(Clone)";
        const long MissingGraceMs = 3000;
        static long _nextPollMs, _missingSinceMs;
        static int _failedPlankId;
        static bool _fallbackNeeded, _errorLogged, _installedLogged;

        public static bool Installed { get; private set; }

        /// <summary>Main thread, every frame (cheap: polls twice a second).</summary>
        public static void Update()
        {
            long now = Net.NowMs();
            if (now < _nextPollMs) return;
            _nextPollMs = now + 500;

            var menu = GameObject.Find(MenuPath);
            // Parallel Spacetime (NewPVZ) has a main menu under the same path: co-op is not there yet, so no entry at all.
            if (menu != null && menu.scene.name == "NewPVZ") menu = null;
            if (menu == null) { Installed = false; _fallbackNeeded = false; _missingSinceMs = 0; return; }
            var pt = menu.transform.Find("Nameboard2"); // Transform.Find also finds inactive children
            if (pt == null)
            {
                Installed = false;
                if (_missingSinceMs == 0) _missingSinceMs = now;
                if (now - _missingSinceMs >= MissingGraceMs) { _fallbackNeeded = true; LogOnce("main menu is up but " + PlankPath + " is missing"); }
                return;
            }
            _missingSinceMs = 0;
            var plank = pt.gameObject;
            // UiKit.CanClick is asked first: GetComponent of an unregistered class would throw.
            switch (MenuEntryRules.Decide(UiKit.CanClick, UiKit.CanClick && plank.GetComponent<UiClickable>() != null,
                plank.GetInstanceID() == _failedPlankId)) // do not retry (and leak) on a plank that failed
            {
                case MenuEntryAction.Installed: Installed = true; _fallbackNeeded = false; return;
                case MenuEntryAction.Wait: return;
                case MenuEntryAction.Fallback:
                    Installed = false; _fallbackNeeded = true;
                    LogOnce("the click component could not be registered, so " + PlankPath + " cannot be made clickable");
                    return;
            }
            try { Install(plank); }
            catch (Exception ex)
            {
                _failedPlankId = plank.GetInstanceID();
                _fallbackNeeded = true; Installed = false;
                LogOnce("installing the Multiplayer entry failed: " + ex);
            }
        }

        /// <summary>The sign is a collider, so it also hears clicks made on a screen lying over the main menu (owner
        /// 2026-12-06: the almanac). The game's screen stack says what is in front.</summary>
        static void Clicked()
        {
            string over = "";
            try
            {
                var top = Il2Cpp.GameAPP.UIManager?.Peak();
                for (int i = 0; top != null && i < top.Count; i++)
                    if (top[i] != null && top[i].uIType != Il2Cpp.UIType.MainMenu && top[i].uIType != Il2Cpp.UIType.MainMenu_travel)
                        over = top[i].uIType.ToString();
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "MenuEntry: cannot tell which screen is in front: " + ex.Message); }
            if (over.Length > 0) { MpLog.I.Debug(LogCat.STATE, "Multiplayer sign ignored: " + over + " is in front"); return; }
            LobbyScreen.Open();
        }

        static void LogOnce(string why)
        {
            if (_errorLogged) return;
            _errorLogged = true;
            MpLog.I.Error(LogCat.ERROR, "MenuEntry: " + why + ". Using an IMGUI Multiplayer button instead.");
        }

        static void Install(GameObject plank)
        {
            var src = plank.transform.parent.Find("Playername");
            if (src == null) throw new InvalidOperationException("Playername (label source) not found next to Nameboard2");
            GameObject? label = null;
            try
            {
                // Born under the inactive holder so none of Playername's Fusion scripts wakes up; they are stripped before it joins the plank.
                label = UnityEngine.Object.Instantiate(src.gameObject, UiKit.Holder.transform);
                label.name = "MultiplayerLabel";
                UiKit.StripGameScripts(label);
                var t = label.GetComponent<TMP_Text>();
                if (t == null) throw new InvalidOperationException("Playername has no TMP text");
                label.transform.SetParent(plank.transform, false);
                label.SetActive(true);
                float baseFont = Math.Max(14f, Math.Min(40f, t.fontSize));
                t.text = "Multiplayer";
                t.enableAutoSizing = false;
                t.fontSize = baseFont;
                t.enableWordWrapping = false;
                t.alignment = TextAlignmentOptions.Center;
                t.raycastTarget = false;

                var prt = plank.GetComponent<RectTransform>();
                FitPlank(prt, label.GetComponent<RectTransform>(), t);
                var rect = prt.rect;
                UiKit.MakeClickable(plank, rect.width, rect.height, Clicked);
                var col = plank.GetComponent<BoxCollider2D>();
                if (col != null) col.offset = rect.center; // the pivot is no longer the rect's centre
            }
            catch
            {
                if (label != null) UnityEngine.Object.Destroy(label);
                throw;
            }
            Installed = true; _fallbackNeeded = false;
            if (!_installedLogged) { _installedLogged = true; MpLog.I.Info(LogCat.STATE, "Multiplayer entry installed on " + PlankPath); }
        }

        /// <summary>
        /// Sizes the plank from the measured word (PlankLayout) and centres the label on the solid wood. Runs once per plank instance,
        /// on its original size. anchoredPosition is left alone (the menu Animator owns it); the pivot holds the rope point still.
        /// No update-sign guard: at the 2x clamp the plank, grown from the rope, still ends short of that sign (see the task report).
        /// </summary>
        static void FitPlank(RectTransform plank, RectTransform label, TMP_Text t)
        {
            var pref = t.GetPreferredValues("Multiplayer");                   // plank-local units, unconstrained
            var before = plank.rect.size;
            var p0 = plank.pivot;
            var fit = PlankLayout.Compute(pref.x, before.x, before.y, p0.x, p0.y);

            plank.pivot = new Vector2(fit.PivotX, fit.PivotY);
            plank.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, fit.Width);
            plank.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, fit.Height);

            var anchor = new Vector2(fit.LabelAnchorX, fit.LabelAnchorY);
            label.anchorMin = anchor;
            label.anchorMax = anchor;
            label.pivot = new Vector2(0.5f, 0.5f);
            label.sizeDelta = new Vector2(pref.x + 4f, pref.y + 4f);
            label.anchoredPosition = Vector2.zero;
            label.localScale = Vector3.one;
            label.localRotation = Quaternion.identity;

            var after = plank.rect.size;
            MpLog.I.Info(LogCat.STATE, $"Multiplayer plank {before.x:0.#}x{before.y:0.#} -> {after.x:0.#}x{after.y:0.#} (scale {fit.Scale:0.##}, text {pref.x:0.#} wide, font {t.fontSize:0.#}, pivot {fit.PivotX:0.###},{fit.PivotY:0.###})");
        }

        public static void OnGUI()
        {
            if (!_fallbackNeeded || LobbyScreen.IsOpen) return;
            if (GUI.Button(new Rect(12, 12, 160, 36), "Multiplayer")) Clicked();
        }
    }
}
