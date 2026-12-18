using System;
using System.Collections.Generic;
using FusionMP.Core.Logging;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace FusionMP.Ui
{
    /// <summary>"All fusions" as one more row of the game's own Settings list (owner 2026-12-03), a copy of one of its
    /// checkbox rows, so it looks, scrolls and clicks like the others. The value is the mod's preference; the game's
    /// settings are not touched. Main thread.</summary>
    public static class SettingsEntry
    {
        const string ContentPath = "CanvasUp/OptionMenu(Clone)/ToggleView/Viewport/Content";
        sealed record Option(string Row, string Text, Func<bool> Get, Action<bool> Set);

        static readonly Option[] Options =
        {
            new Option("FusionMP_AllFusions", "All fusions (single player and when you host)", () => Prefs.AllFusions, on =>
            {
                Prefs.AllFusions = on;
                // Its hooks wait until after the main menu when it was off at start (start-up work 2026-12-08): in now.
                if (on) FusionMP.Level.GameHooks.FinishLater("All fusions");
            }),
            new Option("FusionMP_LegacyCursors", "Legacy cursors: a dot follows friends' mouse (off: Replanted's co-op cursor on the cell they point at)", () => Prefs.LegacyCursors, on => Prefs.LegacyCursors = on),
            new Option("FusionMP_FriendsOwnPlants", "Friends bring their own plants when you host", () => Prefs.FriendsOwnPlants, on => Prefs.FriendsOwnPlants = on),
        };

        static float _next;
        static bool _broken;
        static readonly List<Action<bool>> _changed = new List<Action<bool>>();   // kept so the game's side of the listeners stays alive
        static ScrollRect? _scroll;
        static float _topUntil;

        public static void Update()
        {
            // The list opens a row down once a row is added: held at the top for the first moments.
            if (_scroll != null) { if (Time.unscaledTime < _topUntil) _scroll.verticalNormalizedPosition = 1f; else _scroll = null; }
            if (_broken || Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 0.1f;
            try
            {
                var content = GameObject.Find(ContentPath);
                if (content == null || content.transform.childCount == 0 || content.transform.Find(Options[0].Row) != null) return;
                _changed.Clear();
                for (int i = 0; i < Options.Length; i++) Add(content.transform, Options[i], i);
                AddColour(content.transform, Options.Length);
                _scroll = content.GetComponentInParent<ScrollRect>();
                _topUntil = Time.unscaledTime + 0.4f;
            }
            catch (Exception ex) { _broken = true; MpLog.I.Error(LogCat.ERROR, "settings: could not add All fusions: " + ex); }
        }

        /// <summary>The cursor colour: a row like the others whose box shows the colour; each click takes the next one.</summary>
        static void AddColour(Transform content, int index)
        {
            Toggle? model = null;
            for (int i = 0; i < content.childCount && model == null; i++)
                if (!content.GetChild(i).name.StartsWith("FusionMP_", StringComparison.Ordinal)) model = content.GetChild(i).GetComponent<Toggle>();
            if (model == null) return;
            var row = UnityEngine.Object.Instantiate(model.gameObject, content);
            row.name = "FusionMP_CursorColour";
            var toggle = row.GetComponent<Toggle>();
            toggle.group = null;
            toggle.onValueChanged = new Toggle.ToggleEvent();
            if (toggle.graphic != null) { toggle.graphic.gameObject.SetActive(false); toggle.graphic = null; }   // no tick
            var box = row.transform.Find("Background")?.GetComponent<Image>();
            var label = row.GetComponentInChildren<TMP_Text>(true);
            void Show()
            {
                int choice = Core.Session.CursorColors.Valid(Prefs.CursorColour);
                if (label != null) label.text = $"Your cursor color: {Core.Session.CursorColors.Name(choice)} (click to change)";
                if (box == null) return;
                // The default shows the colour you get as the host.
                var (r, g, b) = Core.Session.CursorColors.Get(choice, FusionMP.Net.Join?.MyId ?? 0);
                box.sprite = Play.CursorView.DotSprite(new Color32(r, g, b, 255));
                box.color = Color.white;
            }
            Action<bool> clicked = _ =>
            {
                Prefs.CursorColour = Core.Session.CursorColors.Next(Prefs.CursorColour);
                Prefs.Save();
                Show();
                MpLog.I.Info(LogCat.INPUT, "settings: cursor colour " + Core.Session.CursorColors.Name(Prefs.CursorColour));
            };
            _changed.Add(clicked);
            toggle.onValueChanged.AddListener((UnityAction<bool>)clicked);
            Show();
            row.transform.SetSiblingIndex(index);
        }

        static void Add(Transform content, Option option, int index)
        {
            Toggle? model = null;
            for (int i = 0; i < content.childCount && model == null; i++)
                if (!content.GetChild(i).name.StartsWith("FusionMP_", StringComparison.Ordinal)) model = content.GetChild(i).GetComponent<Toggle>();
            if (model == null) return;
            var row = UnityEngine.Object.Instantiate(model.gameObject, content);
            row.name = option.Row;
            var toggle = row.GetComponent<Toggle>();
            toggle.group = null;
            toggle.onValueChanged = new Toggle.ToggleEvent();   // the copied row's own setting must not change with this one
            bool was = option.Get();
            toggle.SetIsOnWithoutNotify(was);
            if (toggle.graphic != null) toggle.graphic.canvasRenderer.SetAlpha(was ? 1f : 0f);
            var label = row.GetComponentInChildren<TMP_Text>(true);
            if (label != null) label.text = option.Text;
            Action<bool> changed = on =>
            {
                option.Set(on);
                Prefs.Save();
                MpLog.I.Info(LogCat.INPUT, $"settings: {option.Text}: {(on ? "on" : "off")}");
            };
            _changed.Add(changed);
            toggle.onValueChanged.AddListener((UnityAction<bool>)changed);
            row.transform.SetSiblingIndex(index);   // visible without scrolling
            MpLog.I.Info(LogCat.STATE, $"settings: row added: {option.Text} (copied {model.name}, on={was})");
        }
    }
}
