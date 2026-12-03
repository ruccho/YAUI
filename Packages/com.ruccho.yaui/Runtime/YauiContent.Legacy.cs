using System;
using UnityEngine;

namespace Yaui
{
    public abstract partial class YauiContent
    {
        // Up to 0.4, images and texts derived from YauiElement and serialized its fields themselves. These fields read
        // that data under the same names, until the migration (Tools > YAUI > Migrate Elements) moves it to the
        // YauiElement next to the content. They will be removed in a later version.
        //
        // The data of 0.4 always has an opacity between 0 and 1; contents created since keep the negative value.

        [SerializeField] [HideInInspector] private LayoutStyle layout = LayoutStyle.Default;
        [SerializeField] [HideInInspector] private BoxStyle box = BoxStyle.Default;
        [SerializeField] [HideInInspector] private TransformStyle renderTransform = TransformStyle.Identity;
        [SerializeField] [HideInInspector] private float opacity = NoLegacyData;
        [SerializeField] [HideInInspector] private bool clipChildren;
        [SerializeField] [HideInInspector] private bool raycastTarget = true;
        [SerializeField] [HideInInspector] private Material material;

        private const float NoLegacyData = -1f;

        /// <summary>The names of the serialized fields that held the element's data up to 0.4.</summary>
        internal static readonly string[] LegacyElementFields =
        {
            nameof(layout), nameof(box), nameof(renderTransform), nameof(opacity), nameof(clipChildren),
            nameof(raycastTarget), nameof(material)
        };

        /// <summary>Whether the content holds element data of 0.4 that was not migrated.</summary>
        internal bool HasLegacyElementData => opacity >= 0f;

        /// <summary>Forgets the element data of 0.4, once it was copied to the element.</summary>
        internal void ClearLegacyElementData()
        {
            layout = LayoutStyle.Default;
            box = BoxStyle.Default;
            renderTransform = TransformStyle.Identity;
            opacity = NoLegacyData;
            clipChildren = false;
            raycastTarget = true;
            material = null;
        }
    }
}
