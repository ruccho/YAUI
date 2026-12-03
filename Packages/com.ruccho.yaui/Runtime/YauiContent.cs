using System;
using UnityEngine;
using Yaui.Core;
using Yaui.Layout.Yoga;

namespace Yaui
{
    /// <summary>
    /// What an element draws besides its box, such as an image or a text: primitives drawn on top of the box and under
    /// the children, and for a text, the size of the element. Sits next to the <see cref="YauiElement"/> it draws for,
    /// which keeps the layout, the box, the transform and the clips. One content per element.
    /// </summary>
    /// <remarks>
    /// The element calls the hooks of the content while both are enabled and the element is in an enabled panel
    /// (<see cref="IsRegistered"/>), whichever of the two is enabled first.
    /// </remarks>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(YauiElement))]
    public abstract partial class YauiContent : MonoBehaviour
    {
        [NonSerialized] private YauiElement _element;
        [NonSerialized] private YogaMeasureFunc _measure;

        /// <summary>The element this content draws for.</summary>
        public YauiElement Element => _element != null ? _element : _element = GetComponent<YauiElement>();

        /// <summary>
        /// Whether the element draws this content in an enabled panel: the content can be written, and the hooks are
        /// called.
        /// </summary>
        protected bool IsRegistered
        {
            get
            {
                var element = Element;
                return element != null && element.NodeSlot > 0 && element.Content == this;
            }
        }

        #region Unity messages

        protected virtual void OnEnable()
        {
            var element = Element;
            if (element != null)
            {
                element.AttachContent(this);
                return;
            }

            if (_warnedMissingElement) return;

            // Images and texts of 0.4 were elements themselves.
            _warnedMissingElement = true;
            Debug.LogWarning($"[YAUI] {GetType().Name} on {name} needs a YauiElement on the same GameObject. The " +
                             "contents of YAUI 0.4 are migrated by Tools > YAUI > Migrate 0.4 Elements.", this);
        }

        private static bool _warnedMissingElement;

        protected virtual void OnDisable()
        {
            if (_element != null) _element.DetachContent(this);
        }

        protected virtual void OnValidate()
        {
        }

        // Called by Unity after an Animator wrote serialized fields directly.
        protected virtual void OnDidApplyAnimationProperties()
        {
        }

        #endregion

        #region Hooks

        /// <summary>
        /// Whether the child elements are laid out and drawn. Contents that measure the element
        /// (<see cref="MeasuresContent"/>) never have children.
        /// </summary>
        protected virtual bool AcceptsChildren => true;

        /// <summary>
        /// Whether the content draws something: the element is then hittable even without a visible box. Call
        /// <see cref="SyncHittable"/> when the value changes.
        /// </summary>
        protected virtual bool HasVisibleContent => false;

        /// <summary>
        /// Whether a <see cref="YauiMask"/> on the element takes the shape of the content (the alpha of its images)
        /// instead of the box's, while there is content.
        /// </summary>
        protected virtual bool ContentIsMaskShape => false;

        /// <summary>
        /// Whether the size of the element comes from <see cref="MeasureContent"/>, like a text. The element then has
        /// no children. Must not change while the content is enabled.
        /// </summary>
        protected virtual bool MeasuresContent => false;

        /// <summary>
        /// Width divided by height that the box of the element takes while its layout style leaves the aspect ratio
        /// auto, or 0 for none. Read on the main thread. Call <see cref="MarkAspectRatioDirty"/> when it changes.
        /// </summary>
        protected virtual float AspectRatio => 0f;

        /// <summary>
        /// The size of the content (inside the padding and the border) within the given constraints. Called during
        /// the layout, on a worker thread, possibly several times with different constraints and concurrently with
        /// other elements: read only state captured in <see cref="OnPrepareMeasure"/>, and no Unity objects.
        /// </summary>
        protected virtual Vector2 MeasureContent(float width, YauiMeasureMode widthMode, float height,
            YauiMeasureMode heightMode)
        {
            return Vector2.zero;
        }

        /// <summary>
        /// Main thread, before a layout that measures the content again: capture what <see cref="MeasureContent"/>
        /// reads. The layout may run until rendering, while the main thread goes on.
        /// </summary>
        protected virtual void OnPrepareMeasure()
        {
        }

        /// <summary>
        /// Called after the element got its slots in a panel (when the element or the content is enabled, or the
        /// element moved to another panel): write the content here. Content written before is gone.
        /// </summary>
        protected virtual void OnRegistered()
        {
        }

        /// <summary>
        /// Called before the content is no longer drawn: the element releases its slots, or the content is disabled.
        /// The content primitives are removed afterwards. The stores may already be shut down (domain reload).
        /// </summary>
        protected virtual void OnUnregistering()
        {
        }

        /// <summary>
        /// Main thread, once a frame right before rendering: the layout of the element changed
        /// (<see cref="YauiElement.LayoutRect"/>, <see cref="YauiElement.ContentBox"/>). Content written here is drawn
        /// in this frame.
        /// </summary>
        protected virtual void OnLayoutApplied()
        {
        }

        /// <summary>Called after the box style of the element was written (e.g. content that uses its corner radii).</summary>
        protected virtual void OnBoxChanged()
        {
        }

        #endregion

        #region Services

        /// <summary>
        /// The content box of the element (inside the border and the padding) from the last layout, in the local
        /// space of the element's box.
        /// </summary>
        protected Rect ContentBox => Element.ContentBox;

        /// <summary>The number of content primitives.</summary>
        protected int ContentCount => IsRegistered ? Element.ContentCount : 0;

        /// <summary>
        /// Replaces the content: primitives drawn on top of the box and under the children, in the order given.
        /// They follow the element's transform, opacity, tint and clips. Does nothing unless
        /// <see cref="IsRegistered"/>; write the content in <see cref="OnRegistered"/>.
        /// </summary>
        protected void SetContent(ReadOnlySpan<YauiPrimitive> primitives)
        {
            if (!IsRegistered) return;

            var element = Element;
            element.ResizeContent(primitives.Length);
            for (var i = 0; i < primitives.Length; i++) element.WriteContent(i, primitives[i].Data);
        }

        /// <summary>Replaces one content primitive, below <see cref="ContentCount"/>.</summary>
        protected void SetContent(int index, in YauiPrimitive primitive)
        {
            if (!IsRegistered) return;

            var element = Element;
            if ((uint)index >= (uint)element.ContentCount) throw new ArgumentOutOfRangeException(nameof(index));

            element.WriteContent(index, primitive.Data);
            YauiSystem.RequestUpdate();
        }

        /// <summary><see cref="AspectRatio"/> changed: lays out the element again.</summary>
        protected void MarkAspectRatioDirty()
        {
            if (IsRegistered) Element.MarkLayoutStyleDirty();
        }

        /// <summary>Removes the content.</summary>
        protected void ClearContent()
        {
            if (IsRegistered) Element.ResizeContent(0);
        }

        /// <summary>Updates whether the element receives hits, after <see cref="HasVisibleContent"/> changed.</summary>
        protected void SyncHittable()
        {
            if (IsRegistered) Element.SyncHittable();
        }

        /// <summary>The size of the content changed: measures it again at the next layout.</summary>
        protected void MarkMeasureDirty()
        {
            if (IsRegistered) Element.MarkMeasureDirty();
        }

        #endregion

        #region Element bridge

        internal bool AcceptsChildrenInternal => AcceptsChildren;
        internal bool HasVisibleContentInternal => HasVisibleContent;
        internal bool ContentIsMaskShapeInternal => ContentIsMaskShape;
        internal bool MeasuresContentInternal => MeasuresContent;
        internal float AspectRatioInternal => AspectRatio;

        internal void NotifyRegistered()
        {
            OnRegistered();
        }

        internal void NotifyUnregistering()
        {
            OnUnregistering();
        }

        internal void NotifyLayoutApplied()
        {
            OnLayoutApplied();
        }

        internal void NotifyBoxChanged()
        {
            OnBoxChanged();
        }

        /// <summary>The measure function the element gives its Yoga node while this content measures it.</summary>
        internal virtual YogaMeasureFunc MeasureFunction => _measure ??= InvokeMeasureContent;

        /// <summary>
        /// Main thread, at submission, while this content measures the element: prepares the measurement.
        /// <paramref name="measureDirty"/> tells that the content asked to be measured again, or that the measure
        /// function was just set.
        /// </summary>
        internal virtual void PrepareMeasure(YogaNode yoga, bool measureDirty)
        {
            if (!measureDirty) return;

            OnPrepareMeasure();
            yoga.MarkDirty();
        }

        private YogaSize InvokeMeasureContent(YogaNode node, float width, YogaMeasureMode widthMode, float height,
            YogaMeasureMode heightMode)
        {
            try
            {
                var size = MeasureContent(width, (YauiMeasureMode)widthMode, height, (YauiMeasureMode)heightMode);
                return new YogaSize(size.x, size.y);
            }
            catch (Exception e)
            {
                // It must not unwind through the layout job.
                Debug.LogException(e);
                return default;
            }
        }

        #endregion
    }
}
