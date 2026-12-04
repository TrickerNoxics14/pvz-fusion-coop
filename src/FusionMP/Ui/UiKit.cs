using System;
using System.Collections.Generic;
using FusionMP.Core.Logging;
using FusionMP.Core.Ui;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.Injection;
using Il2CppInterop.Runtime.InteropTypes;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.UI;

namespace FusionMP.Ui
{
    /// <summary>
    /// Il2Cpp MonoBehaviour that gives a cloned Fusion object the same click route Fusion's own buttons use
    /// (Collider2D + OnMouseUpAsButton), so both the real mouse and the bot "click" command reach it.
    /// Handler state lives in UiKit (an injected class cannot carry managed fields).
    /// </summary>
    public class UiClickable : MonoBehaviour
    {
        public UiClickable(IntPtr ptr) : base(ptr) { }

        public void OnMouseUpAsButton()
        {
            try { UiKit.Clicked(gameObject.GetInstanceID()); }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "UiClickable click failed: " + ex); }
        }
    }

    /// <summary>A clickable made from a cloned Fusion button (or any object with a collider).</summary>
    public sealed class UiButton
    {
        // Disabled look: the same art, faded and darkened just enough, under a neutral light label.
        static readonly Color DisabledArt = new Color(0.65f, 0.65f, 0.65f, 0.8f);
        static readonly Color DisabledText = new Color(0.94f, 0.94f, 0.94f, 1f);

        // Fusion's own colours, saved while disabled so an enabled button looks exactly as before.
        Color _artColor, _textColor;
        bool _textGradient;
        Material? _textMaterial;

        public GameObject Go = null!;
        public Image? Img;
        public TMP_Text? Label;
        public Action? Click;
        public bool Enabled = true;
        public int Id;

        public void SetEnabled(bool on)
        {
            if (Enabled == on) return;
            Enabled = on;
            if (Img != null)
            {
                if (!on) _artColor = Img.color;
                Img.color = on ? _artColor : DisabledArt;
            }
            if (Label == null) return;
            if (on)
            {
                Label.fontSharedMaterial = _textMaterial; // drops the material copy made for a coloured face
                Label.enableVertexGradient = _textGradient;
                Label.color = _textColor;
                return;
            }
            _textMaterial = Label.fontSharedMaterial;
            _textGradient = Label.enableVertexGradient;
            _textColor = Label.color;
            // Fusion's green may come from the text colour, a gradient or the font material, so all three are covered.
            Label.enableVertexGradient = false;
            Label.color = DisabledText;
            var face = Label.faceColor; // reads the material's face colour, which multiplies the text colour
            if (face.r != 255 || face.g != 255 || face.b != 255) Label.faceColor = new Color32(255, 255, 255, 255);
        }
    }

    /// <summary>Text with a change cache, so per-frame refresh only touches TMP when the string differs.</summary>
    public sealed class UiLabel
    {
        public TMP_Text T = null!;
        string? _last;
        public void Set(string s) { if (_last == s) return; _last = s; T.text = s; }
    }

    public sealed class UiInput
    {
        public GameObject Go = null!;
        public TMP_InputField Field = null!;
        public string Text => Field.text ?? "";
        public void SetText(string s) { Field.text = s ?? ""; }
    }

    /// <summary>The pieces copied from Fusion's own menu prefabs. Any null means the source was not found.</summary>
    public sealed class Templates
    {
        public GameObject Background = null!;  // OptionMenu/Background (Challenge_Background)
        public GameObject Goback = null!;      // OptionMenu/Goback (SeedChooser_Button2)
        public GameObject Toggle = null!;      // a Toggle from OptionMenu's list (options_checkbox0/1)
        public GameObject Label = null!;       // that toggle's Label (TMP, font English, parchment text colour)
        public GameObject EditBox = null!;     // ReNameMenu/Bg (editbox + TMP_InputField)
        public GameObject ButtonSmall = null!; // ReNameMenu/OK (buttonsmall)
    }

    public static class UiKit
    {
        static bool _registered;
        static GameObject? _holder;

        /// <summary>Inactive, persistent parent. Clones made under it never run Awake/OnEnable until we parent them to the lobby.</summary>
        public static GameObject Holder
        {
            get
            {
                if (_holder == null)
                {
                    _holder = new GameObject("FusionMP_Shelf");
                    _holder.SetActive(false);
                    UnityEngine.Object.DontDestroyOnLoad(_holder);
                }
                return _holder;
            }
        }
        static readonly Dictionary<Il2Cpp.UIType, GameObject> Shelves = new Dictionary<Il2Cpp.UIType, GameObject>();
        static readonly Dictionary<int, UiButton> Buttons = new Dictionary<int, UiButton>();
        static Templates? _templates;

        public static bool CanClick => _registered;

        public static void Init()
        {
            try { ClassInjector.RegisterTypeInIl2Cpp<UiClickable>(); _registered = true; }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "UiKit: could not register UiClickable, Fusion-styled buttons will not click: " + ex); }
        }

        internal static void Clicked(int goId)
        {
            if (!Buttons.TryGetValue(goId, out var b)) return;
            if (!b.Enabled) { MpLog.I.Debug(LogCat.STATE, "ui click ignored (disabled): " + b.Go.name); return; }
            MpLog.I.Info(LogCat.STATE, "ui click: " + b.Go.name);
            b.Click?.Invoke();
        }

        public static void Forget(UiButton b) { Buttons.Remove(b.Id); }

        // ---------------------------------------------------------------- sources

        static GameObject? GetPrefab(Il2Cpp.UIType t)
        {
            try
            {
                var d = Il2Cpp.GameAPP.UIManager?.UIPrefabs;
                if (d != null && d.TryGetValue(t, out var g) && g != null) return g;
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "UiKit: UIPrefabs lookup for " + t + " failed: " + ex.Message); }
            try
            {
                string want = t.ToString();
                var all = Resources.FindObjectsOfTypeAll<GameObject>();
                for (int i = 0; i < all.Length; i++)
                    if (all[i] != null && all[i].name == want) return all[i];
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "UiKit: FindObjectsOfTypeAll for " + t + " failed: " + ex.Message); }
            return null;
        }

        /// <summary>One inactive copy of a Fusion menu prefab. Its scripts never wake (inactive parent), so nothing of the game's menu logic runs; we only copy pieces from it.</summary>
        static GameObject? Shelf(Il2Cpp.UIType t)
        {
            if (Shelves.TryGetValue(t, out var s) && s != null) return s;
            var prefab = GetPrefab(t);
            if (prefab == null) return null;
            var copy = UnityEngine.Object.Instantiate(prefab, Holder.transform);
            copy.name = t.ToString();
            Shelves[t] = copy;
            return copy;
        }

        public static GameObject? Dive(GameObject root, string name)
        {
            if (root.name == name) return root;
            var t = root.transform;
            for (int i = 0; i < t.childCount; i++)
            {
                var hit = Dive(t.GetChild(i).gameObject, name);
                if (hit != null) return hit;
            }
            return null;
        }

        /// <summary>Finds every Fusion piece the lobby copies. Logs an ERROR naming what is missing and returns null if any is.</summary>
        public static Templates? LoadTemplates()
        {
            var ct = _templates;
            if (ct != null && ct.Background != null && ct.Goback != null && ct.Toggle != null && ct.Label != null && ct.EditBox != null && ct.ButtonSmall != null) return ct;
            var missing = new List<string>();
            var opt = Shelf(Il2Cpp.UIType.OptionMenu);
            var ren = Shelf(Il2Cpp.UIType.ReNameMenu);
            if (opt == null) missing.Add("prefab OptionMenu");
            if (ren == null) missing.Add("prefab ReNameMenu");
            var t = new Templates();
            if (opt != null)
            {
                t.Background = Req(Dive(opt, "Background"), "OptionMenu/Background", missing)!;
                t.Goback = Req(Dive(opt, "Goback"), "OptionMenu/Goback", missing)!;
                GameObject? tg = null;
                try { var tog = opt.GetComponentInChildren<Toggle>(true); if (tog != null) tg = tog.gameObject; } catch (Exception ex) { missing.Add("OptionMenu Toggle (" + ex.Message + ")"); }
                t.Toggle = Req(tg, "OptionMenu Toggle", missing)!;
                if (tg != null)
                {
                    t.Label = Req(Dive(tg, "Label"), "OptionMenu Toggle/Label", missing)!;
                    Req(Dive(tg, "Background"), "OptionMenu Toggle/Background", missing);
                    Req(Dive(tg, "Checkmark"), "OptionMenu Toggle/Checkmark", missing);
                }
            }
            if (ren != null)
            {
                t.EditBox = Req(Dive(ren, "Bg"), "ReNameMenu/Bg", missing)!;
                t.ButtonSmall = Req(Dive(ren, "OK"), "ReNameMenu/OK", missing)!;
            }
            if (missing.Count > 0)
            {
                MpLog.I.Error(LogCat.ERROR, "UiKit: Fusion UI source not found: " + string.Join(", ", missing) + ". Falling back to IMGUI.");
                return null;
            }
            _templates = t;
            return t;
        }

        static GameObject? Req(GameObject? g, string what, List<string> missing)
        {
            if (g == null) missing.Add(what);
            return g;
        }

        // ---------------------------------------------------------------- clone helpers

        public static GameObject Clone(GameObject template, string name)
        {
            // Born under the inactive holder: no Awake/OnEnable runs. Fusion's scripts are stripped before the clone is ever active.
            var g = UnityEngine.Object.Instantiate(template, Holder.transform);
            g.name = name;
            g.SetActive(true); // activeSelf only; it stays inactive in the hierarchy until Place/Stretch parents it
            StripGameScripts(g);
            return g;
        }

        /// <summary>
        /// Destroys every Fusion game script (a class from Assembly-CSharp) on g and its children and logs what went;
        /// Unity UI, TMP, other mods' and our own components stay (see GameScripts.IsGameImage).
        /// </summary>
        public static void StripGameScripts(GameObject g)
        {
            try
            {
                var all = g.GetComponentsInChildren<MonoBehaviour>(true);
                var doomed = new List<MonoBehaviour>();
                var names = new List<string>();
                for (int i = 0; i < all.Length; i++)
                {
                    var c = all[i];
                    // The array hands back wrappers typed MonoBehaviour, so the class is asked of the game itself.
                    if (c == null || !GameScripts.IsGameImage(ImageName(c))) continue;
                    doomed.Add(c);
                    names.Add(c.GetIl2CppType().Name + " on " + c.gameObject.name);
                }
                foreach (var c in doomed) UnityEngine.Object.DestroyImmediate(c);
                MpLog.I.Write(LogCat.STATE, doomed.Count > 0 ? LogLevel.Info : LogLevel.Debug,
                    $"UiKit: {g.name}: stripped {doomed.Count} of {all.Length} script component(s)"
                    + (names.Count > 0 ? ": " + string.Join(", ", names) : ""));
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "UiKit: stripping Fusion scripts from " + g.name + " failed: " + ex.Message); }
        }

        // The name of the il2cpp image (assembly) that declares the object's class, such as "Assembly-CSharp.dll".
        static string ImageName(Il2CppObjectBase o)
            => IL2CPP.il2cpp_image_get_name_(IL2CPP.il2cpp_class_get_image(IL2CPP.il2cpp_object_get_class(o.Pointer))) ?? "";

        public static void RemoveScript<T>(GameObject g) where T : Component
        {
            try
            {
                var c = g.GetComponent<T>();
                if (c != null) UnityEngine.Object.DestroyImmediate(c);
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "UiKit: could not remove " + typeof(T).Name + " from " + g.name + ": " + ex.Message); }
        }

        /// <summary>Parent, centre anchors, explicit size, scale 1: makes clones independent of the scale Fusion gave the source.</summary>
        public static RectTransform Place(GameObject g, Transform parent, float x, float y, float w, float h)
        {
            var t = g.transform;
            t.SetParent(parent, false);
            var rt = g.GetComponent<RectTransform>() ?? g.AddComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(w, h);
            rt.anchoredPosition = new Vector2(x, y);
            t.localScale = Vector3.one;
            t.localRotation = Quaternion.identity;
            return rt;
        }

        public static RectTransform Stretch(GameObject g, Transform parent, float l, float b, float r, float top)
        {
            var t = g.transform;
            if (parent != null) t.SetParent(parent, false);
            var rt = g.GetComponent<RectTransform>() ?? g.AddComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.offsetMin = new Vector2(l, b);
            rt.offsetMax = new Vector2(-r, -top);
            t.localScale = Vector3.one;
            t.localRotation = Quaternion.identity;
            return rt;
        }

        public static GameObject NewRect(string name, Transform parent, int layer)
        {
            var g = new GameObject(name);
            g.layer = layer;
            g.AddComponent<RectTransform>();
            g.transform.SetParent(parent, false);
            return g;
        }

        public static void StyleText(TMP_Text t, string text, float maxSize, TextAlignmentOptions align)
        {
            t.text = text;
            t.enableAutoSizing = true;
            t.fontSizeMin = 10f;
            t.fontSizeMax = maxSize;
            t.fontSize = maxSize;
            t.alignment = align;
            t.raycastTarget = false;
        }

        /// <summary>
        /// Shows the text exactly as it is: no rich-text tags and no backslash escapes. Names, file lists and reasons come
        /// from other players, and file paths contain backslashes.
        /// </summary>
        static void Literal(TMP_Text t)
        {
            t.richText = false;
            t.parseCtrlCharacters = false;
        }

        /// <summary>
        /// Wraps the text on at most maxLines lines inside its rect, shrinking it down to minSize and then cutting it, so
        /// it never spills over a neighbour.
        /// </summary>
        public static void KeepInside(TMP_Text t, float minSize, int maxLines)
        {
            t.fontSizeMin = minSize;
            t.enableWordWrapping = true;
            t.maxVisibleLines = maxLines;
            t.overflowMode = TextOverflowModes.Truncate;
            t.margin = new Vector4(0f, 0f, 0f, 0f);
        }

        public static UiLabel Label(Templates tpl, Transform parent, string name, string text, float x, float y, float w, float h, float maxSize, TextAlignmentOptions align)
        {
            var g = Clone(tpl.Label, name);
            Place(g, parent, x, y, w, h);
            var t = g.GetComponent<TMP_Text>();
            Literal(t);
            StyleText(t, text, maxSize, align);
            var l = new UiLabel { T = t };
            l.Set(text);
            return l;
        }

        static UiButton Register(GameObject g, float w, float h, Action click)
        {
            var col = g.GetComponent<BoxCollider2D>() ?? g.AddComponent<BoxCollider2D>();
            col.size = new Vector2(w, h);
            col.offset = Vector2.zero;
            var b = new UiButton { Go = g, Click = click, Id = g.GetInstanceID(), Img = g.GetComponent<Image>() };
            if (_registered)
            {
                g.AddComponent<UiClickable>();
                Buttons[b.Id] = b;
            }
            else MpLog.I.Error(LogCat.ERROR, "UiKit: UiClickable is not registered; " + g.name + " cannot be clicked");
            return b;
        }

        /// <summary>Clones a Fusion button (buttonsmall or SeedChooser_Button2), swaps Fusion's script for our click handler, and sets its label.</summary>
        public static UiButton Button(Templates tpl, GameObject template, Transform parent, string name, string text, float x, float y, float w, float h, float maxFont, Action click)
        {
            var g = Clone(template, name);
            RemoveScript<Il2Cpp.UIButton>(g);
            Place(g, parent, x, y, w, h);
            TMP_Text? lab = g.GetComponentInChildren<TMP_Text>(true);
            if (lab == null)
            {
                var lg = Clone(tpl.Label, "Text (TMP)");
                lg.transform.SetParent(g.transform, false);
                lab = lg.GetComponent<TMP_Text>();
            }
            Stretch(lab.gameObject, g.transform, 4, 2, 4, 2);
            StyleText(lab, text, maxFont, TextAlignmentOptions.Center);
            var b = Register(g, w, h, click);
            b.Label = lab;
            return b;
        }

        /// <summary>Clones Fusion's editbox + TMP_InputField.</summary>
        public static UiInput Input(Templates tpl, Transform parent, string name, string placeholder, float x, float y, float w, float h, bool password, int charLimit)
        {
            var g = Clone(tpl.EditBox, name);
            Place(g, parent, x, y, w, h);
            var field = g.GetComponentInChildren<TMP_InputField>(true);
            var frt = field.GetComponent<RectTransform>();
            Stretch(field.gameObject, g.transform, 10, 4, 10, 4);
            try { field.onValueChanged.RemoveAllListeners(); field.onEndEdit.RemoveAllListeners(); field.onSubmit.RemoveAllListeners(); } catch { }
            field.characterLimit = charLimit;
            try
            {
                field.richText = false; // the field's own switch: it sets its text component's rich-text mode
                if (field.textComponent != null) Literal(field.textComponent);
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "UiKit: literal input text not applied: " + ex.Message); }
            if (password)
            {
                try { field.contentType = TMP_InputField.ContentType.Password; field.ForceLabelUpdate(); }
                catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "UiKit: password masking not applied: " + ex.Message); }
            }
            try
            {
                var ph = field.placeholder != null ? field.placeholder.TryCast<TMP_Text>() : null;
                if (ph != null) { ph.text = placeholder; ph.enableAutoSizing = true; ph.fontSizeMin = 10; ph.fontSizeMax = h * 0.5f; }
                if (field.textComponent != null) { field.textComponent.enableAutoSizing = true; field.textComponent.fontSizeMin = 10; field.textComponent.fontSizeMax = h * 0.5f; }
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "UiKit: input text sizing failed: " + ex.Message); }
            try
            {
                // Invisible hit area so a click anywhere in the frame focuses the field.
                var img = field.gameObject.GetComponent<Image>() ?? field.gameObject.AddComponent<Image>();
                img.color = new Color(1f, 1f, 1f, 0f);
                img.raycastTarget = true;
                field.targetGraphic = img;
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "UiKit: input hit area failed: " + ex.Message); }
            return new UiInput { Go = g, Field = field };
        }

        /// <summary>Checkbox art (options_checkbox0 + checkmark options_checkbox1) with Fusion's Toggle script removed. Returns the root and its checkmark.</summary>
        public static (GameObject root, GameObject mark) CheckBox(Templates tpl, Transform parent, string name, float x, float y, float size)
        {
            var g = Clone(tpl.Toggle, name);
            RemoveScript<Toggle>(g);
            Place(g, parent, x, y, size, size);
            var bg = Dive(g, "Background");
            var mark = Dive(g, "Checkmark");
            var lab = Dive(g, "Label");
            if (bg == null || mark == null)
            {
                UnityEngine.Object.Destroy(g);
                throw new InvalidOperationException("checkbox clone is missing " + (bg == null ? "Background" : "Checkmark"));
            }
            if (lab != null) UnityEngine.Object.Destroy(lab);
            Stretch(bg, g.transform, 0, 0, 0, 0);
            Stretch(mark, bg.transform, 0, 0, 0, 0);
            return (g, mark);
        }

        public static UiButton MakeClickable(GameObject g, float w, float h, Action click) => Register(g, w, h, click);
    }
}
