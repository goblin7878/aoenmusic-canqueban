using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Muonium.Peak.UI
{
    /// <summary>
    /// Minimal runtime uGUI builder. Everything is created through code: no prefabs, no Resources
    /// textures, no imported sprites. Colours are drawn by Image components with a null sprite,
    /// which renders the default white quad tinted by Image.color.
    /// </summary>
    internal static class UiFactory
    {
        internal static GameObject NewObject(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            var rt = (RectTransform)go.transform;
            if (parent != null) rt.SetParent(parent, false);
            rt.localScale = Vector3.one;
            rt.localRotation = Quaternion.identity;
            return go;
        }

        internal static RectTransform RectOf(Component component)
        {
            return (RectTransform)component.transform;
        }

        internal static Image NewImage(string name, Transform parent, Color color)
        {
            GameObject go = NewObject(name, parent);
            var image = go.AddComponent<Image>();
            image.color = color;
            image.raycastTarget = false;
            return image;
        }

        internal static Text NewText(string name, Transform parent, string content, int fontSize, TextAnchor anchor, Color color, bool bold = false)
        {
            GameObject go = NewObject(name, parent);
            var text = go.AddComponent<Text>();
            Font font = UiFontProvider.Font;
            if (font != null) text.font = font;
            text.text = content ?? string.Empty;
            text.fontSize = fontSize;
            text.color = color;
            text.alignment = anchor;
            text.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
            text.supportRichText = false;
            text.raycastTarget = false;
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.verticalOverflow = VerticalWrapMode.Truncate;
            return text;
        }

        internal static Button NewButton(string name, Transform parent, string label, UnityAction onClick, int fontSize = 18)
        {
            GameObject go = NewObject(name, parent);
            var image = go.AddComponent<Image>();
            image.color = UiTheme.Bar;
            image.raycastTarget = true;

            var button = go.AddComponent<Button>();
            button.targetGraphic = image;
            button.navigation = new Navigation { mode = Navigation.Mode.None };

            ColorBlock colors = button.colors;
            colors.normalColor = Color.white;
            colors.highlightedColor = new Color(0.85f, 0.85f, 0.85f, 1f);
            colors.pressedColor = new Color(0.72f, 0.72f, 0.72f, 1f);
            colors.selectedColor = Color.white;
            colors.disabledColor = new Color(0.5f, 0.5f, 0.5f, 0.5f);
            button.colors = colors;

            Text text = NewText(name + ".Label", go.transform, label, fontSize, TextAnchor.MiddleCenter, UiTheme.Text);
            Stretch(RectOf(text), 6f, 2f, 6f, 2f);

            if (onClick != null) button.onClick.AddListener(onClick);
            return button;
        }

        internal static InputField NewInputField(string name, Transform parent, string placeholderText, UnityAction<string> onSubmit)
        {
            GameObject go = NewObject(name, parent);
            var background = go.AddComponent<Image>();
            background.color = UiTheme.Field;
            background.raycastTarget = true;

            var input = go.AddComponent<InputField>();
            input.targetGraphic = background;
            input.lineType = InputField.LineType.SingleLine;
            input.characterLimit = 80;
            input.navigation = new Navigation { mode = Navigation.Mode.None };

            Text text = NewText(name + ".Text", go.transform, string.Empty, UiTheme.FontBody, TextAnchor.MiddleLeft, UiTheme.Text);
            Stretch(RectOf(text), 12f, 4f, 12f, 4f);
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            text.verticalOverflow = VerticalWrapMode.Truncate;

            Text placeholder = NewText(name + ".Placeholder", go.transform, placeholderText, UiTheme.FontBody, TextAnchor.MiddleLeft, UiTheme.TextDim);
            Stretch(RectOf(placeholder), 12f, 4f, 12f, 4f);
            placeholder.horizontalOverflow = HorizontalWrapMode.Overflow;

            input.textComponent = text;
            input.placeholder = placeholder;
            input.caretColor = UiTheme.Text;
            input.customCaretColor = true;

            if (onSubmit != null) input.onEndEdit.AddListener(onSubmit);
            return input;
        }

        internal static Slider NewSlider(string name, Transform parent, float value, UnityAction<float> onChanged)
        {
            GameObject go = NewObject(name, parent);
            var slider = go.AddComponent<Slider>();
            slider.navigation = new Navigation { mode = Navigation.Mode.None };

            Image background = NewImage(name + ".Background", go.transform, UiTheme.Bar);
            RectTransform backgroundRect = RectOf(background);
            backgroundRect.anchorMin = new Vector2(0f, 0.3f);
            backgroundRect.anchorMax = new Vector2(1f, 0.7f);
            backgroundRect.offsetMin = Vector2.zero;
            backgroundRect.offsetMax = Vector2.zero;

            GameObject fillArea = NewObject(name + ".Fill Area", go.transform);
            var fillAreaRect = (RectTransform)fillArea.transform;
            fillAreaRect.anchorMin = new Vector2(0f, 0.3f);
            fillAreaRect.anchorMax = new Vector2(1f, 0.7f);
            fillAreaRect.offsetMin = Vector2.zero;
            fillAreaRect.offsetMax = new Vector2(-8f, 0f);

            Image fill = NewImage(name + ".Fill", fillArea.transform, UiTheme.Accent);
            RectTransform fillRect = RectOf(fill);
            fillRect.anchorMin = Vector2.zero;
            fillRect.anchorMax = Vector2.one;
            fillRect.offsetMin = Vector2.zero;
            fillRect.offsetMax = Vector2.zero;

            GameObject handleArea = NewObject(name + ".Handle Slide Area", go.transform);
            var handleAreaRect = (RectTransform)handleArea.transform;
            handleAreaRect.anchorMin = Vector2.zero;
            handleAreaRect.anchorMax = Vector2.one;
            handleAreaRect.offsetMin = new Vector2(8f, 0f);
            handleAreaRect.offsetMax = Vector2.zero;

            Image handle = NewImage(name + ".Handle", handleArea.transform, UiTheme.Text);
            RectTransform handleRect = RectOf(handle);
            handleRect.anchorMin = new Vector2(0f, 0f);
            handleRect.anchorMax = new Vector2(0f, 1f);
            handleRect.sizeDelta = new Vector2(14f, 0f);

            slider.fillRect = fillRect;
            slider.handleRect = handleRect;
            slider.targetGraphic = handle;
            slider.direction = Slider.Direction.LeftToRight;
            slider.minValue = 0f;
            slider.maxValue = 1f;
            slider.wholeNumbers = false;
            slider.value = Mathf.Clamp01(value);

            if (onChanged != null) slider.onValueChanged.AddListener(onChanged);
            return slider;
        }

        internal static ScrollRect NewScrollView(string name, Transform parent, out RectTransform content)
        {
            GameObject go = NewObject(name, parent);
            var scroll = go.AddComponent<ScrollRect>();

            GameObject viewport = NewObject(name + ".Viewport", go.transform);
            var viewportRect = (RectTransform)viewport.transform;
            viewportRect.anchorMin = Vector2.zero;
            viewportRect.anchorMax = Vector2.one;
            viewportRect.offsetMin = Vector2.zero;
            viewportRect.offsetMax = Vector2.zero;
            viewport.AddComponent<RectMask2D>();
            // ScrollRect only receives drag/wheel events through a Graphic in its own subtree; the
            // rows are children, but their buttons never consume a drag, so one transparent hit
            // area on the viewport keeps the list scrollable.
            Image viewportHit = viewport.AddComponent<Image>();
            viewportHit.color = new Color(0f, 0f, 0f, 0f);
            viewportHit.raycastTarget = true;

            GameObject contentObject = NewObject(name + ".Content", viewport.transform);
            content = (RectTransform)contentObject.transform;
            content.anchorMin = new Vector2(0f, 1f);
            content.anchorMax = new Vector2(1f, 1f);
            content.pivot = new Vector2(0.5f, 1f);
            content.anchoredPosition = Vector2.zero;
            content.sizeDelta = new Vector2(0f, 0f);

            var layout = contentObject.AddComponent<VerticalLayoutGroup>();
            layout.spacing = 4f;
            layout.padding = new RectOffset(0, 0, 0, 0);
            layout.childAlignment = TextAnchor.UpperLeft;
            layout.childControlHeight = false;
            layout.childControlWidth = true;
            layout.childForceExpandHeight = false;
            layout.childForceExpandWidth = true;

            var fitter = contentObject.AddComponent<ContentSizeFitter>();
            fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            scroll.viewport = viewportRect;
            scroll.content = content;
            scroll.horizontal = false;
            scroll.vertical = true;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 30f;
            scroll.inertia = true;
            scroll.decelerationRate = 0.135f;
            return scroll;
        }

        /// <summary>Full stretch inside the parent, with per-side padding.</summary>
        internal static void Stretch(RectTransform rt, float left, float top, float right, float bottom)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(left, bottom);
            rt.offsetMax = new Vector2(-right, -top);
        }

        /// <summary>Split the parent horizontally by anchor fractions and stretch vertically.</summary>
        internal static void SliceX(RectTransform rt, float xMin, float xMax, float leftPad, float rightPad, float topPad = 0f, float bottomPad = 0f)
        {
            rt.anchorMin = new Vector2(xMin, 0f);
            rt.anchorMax = new Vector2(xMax, 1f);
            rt.offsetMin = new Vector2(leftPad, bottomPad);
            rt.offsetMax = new Vector2(-rightPad, -topPad);
        }

        /// <summary>Top-left anchored fixed-size rect.</summary>
        internal static void Place(RectTransform rt, float x, float y, float width, float height)
        {
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = new Vector2(x, -y);
            rt.sizeDelta = new Vector2(width, height);
        }

        /// <summary>Full-width band hanging from the top edge of the parent.</summary>
        internal static void Band(RectTransform rt, float top, float height, float leftPad = 0f, float rightPad = 0f)
        {
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(0.5f, 1f);
            rt.offsetMin = new Vector2(leftPad, -top - height);
            rt.offsetMax = new Vector2(-rightPad, -top);
        }

        internal static void MarkLayout(RectTransform rt, float preferredHeight)
        {
            var element = rt.gameObject.AddComponent<LayoutElement>();
            element.minHeight = preferredHeight;
            element.preferredHeight = preferredHeight;
        }

        internal static RectTransform NewRect(string name, Transform parent)
        {
            return (RectTransform)NewObject(name, parent).transform;
        }

        /// <summary>Full-width band hanging from the parent's top edge.</summary>
        internal static RectTransform NewBand(string name, Transform parent, float top, float height, float leftPad, float rightPad)
        {
            RectTransform rt = NewRect(name, parent);
            Band(rt, top, height, leftPad, rightPad);
            return rt;
        }

        /// <summary>Band carved out of a horizontal fraction of the parent's top edge; the page grid unit.</summary>
        internal static void Cell(RectTransform rt, float xMin, float xMax, float top, float height, float leftPad, float rightPad)
        {
            rt.anchorMin = new Vector2(xMin, 1f);
            rt.anchorMax = new Vector2(xMax, 1f);
            rt.pivot = new Vector2(0.5f, 1f);
            rt.offsetMin = new Vector2(leftPad, -top - height);
            rt.offsetMax = new Vector2(-rightPad, -top);
        }

        internal static RectTransform NewCell(string name, Transform parent, float xMin, float xMax, float top, float height, float leftPad, float rightPad)
        {
            RectTransform rt = NewRect(name, parent);
            Cell(rt, xMin, xMax, top, height, leftPad, rightPad);
            return rt;
        }

        /// <summary>Rect stretched inside the parent with per-side insets; the page body unit.</summary>
        internal static RectTransform NewFill(string name, Transform parent, float top, float leftPad, float rightPad, float bottom)
        {
            RectTransform rt = NewRect(name, parent);
            Stretch(rt, leftPad, top, rightPad, bottom);
            return rt;
        }

        /// <summary>Bottom-anchored full-width band; the status line unit.</summary>
        internal static RectTransform NewFooter(string name, Transform parent, float bottom, float height, float leftPad, float rightPad)
        {
            RectTransform rt = NewRect(name, parent);
            rt.anchorMin = new Vector2(0f, 0f);
            rt.anchorMax = new Vector2(1f, 0f);
            rt.pivot = new Vector2(0.5f, 0f);
            rt.offsetMin = new Vector2(leftPad, bottom);
            rt.offsetMax = new Vector2(-rightPad, bottom + height);
            return rt;
        }

        /// <summary>Pin a rect to the parent's right edge over a fixed width.</summary>
        internal static void PinRight(RectTransform rt, float width, float padTop, float padBottom)
        {
            rt.anchorMin = new Vector2(1f, 0f);
            rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(1f, 0.5f);
            rt.offsetMin = new Vector2(-width, padBottom);
            rt.offsetMax = new Vector2(0f, -padTop);
        }

        private static readonly Dictionary<int, Sprite> RoundedSprites = new Dictionary<int, Sprite>();

        /// <summary>
        /// One procedurally generated nine-slice rounded rectangle, cached per radius. The alpha
        /// ramp is a rounded-rect distance field with one pixel of antialiasing, so the panels need
        /// no imported art. The cache is static on purpose: the sprites outlive any one canvas and
        /// survive Destroy()/Show() cycles.
        /// </summary>
        internal static Sprite RoundedSprite(int radius)
        {
            if (radius < 2) radius = 2;
            Sprite cached;
            if (RoundedSprites.TryGetValue(radius, out cached) && cached != null) return cached;

            int size = radius * 2 + 2;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
            texture.name = "MuoniumPEAK.Rounded" + radius;
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.filterMode = FilterMode.Bilinear;

            var pixels = new Color32[size * size];
            float half = size * 0.5f;
            float inner = half - radius;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = Mathf.Max(Mathf.Abs(x + 0.5f - half) - inner, 0f);
                    float dy = Mathf.Max(Mathf.Abs(y + 0.5f - half) - inner, 0f);
                    float distance = Mathf.Sqrt(dx * dx + dy * dy) - radius;
                    float alpha = Mathf.Clamp01(0.5f - distance);
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255f));
                }
            }

            texture.SetPixels32(pixels);
            texture.Apply(false, false);

            Sprite sprite = Sprite.Create(texture, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f), 100f, 0,
                SpriteMeshType.FullRect, new Vector4(radius, radius, radius, radius));
            sprite.name = texture.name;
            RoundedSprites[radius] = sprite;
            return sprite;
        }

        /// <summary>Point an existing Image at the generated nine-slice sprite.</summary>
        internal static Image ApplyRounded(Image image, int radius)
        {
            if (image == null) return null;
            image.sprite = RoundedSprite(radius);
            image.type = Image.Type.Sliced;
            return image;
        }

        internal static Image NewPanel(string name, Transform parent, Color color, int radius)
        {
            return ApplyRounded(NewImage(name, parent, color), radius);
        }

        internal static string SafeText(string value, string fallback)
        {
            return string.IsNullOrEmpty(value) ? fallback : value;
        }

        internal static string FormatMs(long milliseconds)
        {
            if (milliseconds < 0) milliseconds = 0;
            long seconds = milliseconds / 1000;
            return (seconds / 60).ToString("00") + ":" + (seconds % 60).ToString("00");
        }
    }
}
