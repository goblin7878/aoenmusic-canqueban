using System;
using UnityEngine;
using UnityEngine.UI;

namespace Muonium.Peak.UI.Cover
{
    /// <summary>
    /// Rounded clipping for a cover slot that already has its own size, with no layout involvement:
    /// one nine-sliced mask graphic is built inside the slot, the slot's existing visuals move under
    /// it, and the returned rect is where new visuals belong. Nothing here measures a parent, uses an
    /// AspectRatioFitter or resizes a child, so a 32 px list row, the 104 px play card and the 40 px
    /// island capsule all clip identically.
    /// </summary>
    internal static class CoverRounded
    {
        /// <summary>UiFactory.RoundedSprite rejects a smaller radius; keep the two in step.</summary>
        internal const int MinRadius = 2;

        /// <summary>Name of the mask rect; also what makes <see cref="Attach"/> idempotent.</summary>
        internal const string HolderName = "Rounded";

        /// <summary>
        /// Builds the mask under <paramref name="slot"/> (or refreshes an existing one) and returns the
        /// rect to parent visuals into. <paramref name="radius"/> is clamped to half the slot's short
        /// edge first: a nine-slice whose borders are wider than its target cannot render its corners
        /// and shows the artwork square instead of rounded.
        /// </summary>
        internal static RectTransform Attach(RectTransform slot, int radius)
        {
            if (slot == null) return null;

            int effective = Clamp(radius, slot);
            RectTransform holder = FindHolder(slot);
            if (holder == null)
            {
                holder = UiFactory.NewRect(HolderName, slot);
                UiFactory.Stretch(holder, 0f, 0f, 0f, 0f);

                // The Image is the mask's stencil shape and is never drawn: showMaskGraphic = false
                // clears its colour write, so the rounded edge cannot show up as a frame around the
                // artwork the way a visible plate would. Image.Type.Sliced keeps the corner radius
                // constant at any slot size, and the sprite is cached per radius by UiFactory.
                var graphic = holder.gameObject.AddComponent<Image>();
                graphic.color = Color.white;
                graphic.raycastTarget = false;

                var mask = holder.gameObject.AddComponent<Mask>();
                mask.showMaskGraphic = false;

                AdoptChildren(slot, holder);
            }

            Image image = holder.GetComponent<Image>();
            if (image != null)
            {
                image.sprite = UiFactory.RoundedSprite(effective);
                image.type = Image.Type.Sliced;
            }

            return holder;
        }

        /// <summary>A rounded slot and the cover view filling it, the shape every call site wants.</summary>
        internal static CoverView AttachCover(RectTransform slot, int radius, Action<string> log)
        {
            int effective = Clamp(radius, slot);
            return CoverView.Create(Attach(slot, effective), effective, log);
        }

        /// <summary>
        /// Radius limited to half the slot's short edge. A rect that is still zero has no resolved
        /// layout yet, so the requested radius is left alone rather than clamped to the minimum.
        /// </summary>
        internal static int Clamp(int radius, RectTransform slot)
        {
            if (radius < MinRadius) radius = MinRadius;
            if (slot == null) return radius;

            Rect rect = slot.rect;
            float shortEdge = Mathf.Min(rect.width, rect.height);
            if (shortEdge <= 0.5f) return radius;

            int half = Mathf.FloorToInt(shortEdge * 0.5f);
            if (half < MinRadius) half = MinRadius;
            return radius > half ? half : radius;
        }

        private static RectTransform FindHolder(RectTransform slot)
        {
            for (int i = 0; i < slot.childCount; i++)
            {
                Transform child = slot.GetChild(i);
                if (child == null || !string.Equals(child.name, HolderName, StringComparison.Ordinal)) continue;
                if (child.GetComponent<Image>() == null) continue;
                return child as RectTransform;
            }

            return null;
        }

        /// <summary>
        /// Moves the slot's own visuals under the mask. They keep their anchors and offsets, and the
        /// holder is stretched to exactly the slot, so nothing moves or resizes on screen.
        /// </summary>
        private static void AdoptChildren(RectTransform slot, RectTransform holder)
        {
            int count = slot.childCount;
            var children = new Transform[count];
            for (int i = 0; i < count; i++) children[i] = slot.GetChild(i);

            for (int i = 0; i < children.Length; i++)
            {
                Transform child = children[i];
                if (child == null || child == holder) continue;
                child.SetParent(holder, false);
            }
        }
    }
}
