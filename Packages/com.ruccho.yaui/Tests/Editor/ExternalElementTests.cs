using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Yaui.Core;
using Yaui.Rendering;
using Yaui.Tests.External;

namespace Yaui.Tests
{
    /// <summary>
    /// An element built outside the package on the public API (<see cref="MonospaceLabel"/>): its measurement, its
    /// content primitives in the draw order, and its textures.
    /// </summary>
    public class ExternalElementTests
    {
        private readonly List<Object> _created = new();

        [TearDown]
        public void TearDown()
        {
            foreach (var o in _created)
                if (o != null)
                    Object.DestroyImmediate(o);

            _created.Clear();
        }

        private YauiElement CreateRoot()
        {
            var go = new GameObject("TestPanel");
            _created.Add(go);
            var panel = go.AddComponent<YauiPanel>();
            panel.RenderMode = PanelRenderMode.World;
            panel.ReferenceResolution = new Vector2(1000f, 1000f);
            var root = panel.GetComponent<YauiElement>();
            var layout = root.Layout;
            layout.alignItems = FlexAlign.FlexStart;
            root.Layout = layout;
            return root;
        }

        private MonospaceLabel CreateLabel(YauiElement parent, string text)
        {
            var atlas = new Texture2D(256, 256, TextureFormat.Alpha8, false) { hideFlags = HideFlags.DontSave };
            _created.Add(atlas);
            var go = new GameObject("Label");
            go.transform.SetParent(parent.transform, false);
            var label = go.AddComponent<MonospaceLabel>();
            label.Atlas = atlas;
            label.Text = text;
            return label;
        }

        private static PrimitiveData Content(YauiElement element, int index)
        {
            return YauiSystem.Primitives.Read(element.ContentRange.Start + index);
        }

        [Test]
        public void ContentIsMeasuredAndWraps()
        {
            var label = CreateLabel(CreateRoot(), "Hello");
            YauiPanel.ForceUpdate();
            Assert.AreEqual(new Vector2(50f, 20f), label.Element.LayoutRect.size);

            var layout = label.Element.Layout;
            layout.width = 30f;
            label.Element.Layout = layout;
            YauiPanel.ForceUpdate();
            Assert.AreEqual(new Vector2(30f, 40f), label.Element.LayoutRect.size, "Three columns: two lines.");

            label.Text = "Hello world";
            YauiPanel.ForceUpdate();
            Assert.AreEqual(80f, label.Element.LayoutRect.height, "Measured again after the text changed.");
        }

        [Test]
        public void ContentPrimitivesAreDrawnAfterTheBox()
        {
            var root = CreateRoot();
            var label = CreateLabel(root, "Hi");
            var box = label.Element.Box;
            box.backgroundColor = Color.white;
            label.Element.Box = box;
            YauiPanel.ForceUpdate();

            Assert.AreEqual(2, label.PrimitiveCount);
            var glyph = Content(label.Element, 1);
            Assert.AreEqual((uint)label.Element.NodeSlot, glyph.Node);
            Assert.AreEqual(PrimitiveFlags.Text, glyph.Flags & (PrimitiveFlags)0xffffu);
            Assert.AreEqual(10f, glyph.Rect.x);
            Assert.AreEqual(label.Atlas, YauiSystem.Textures.Get(PrimitiveTexture.IdOf(glyph.Flags)));
            Assert.AreEqual(MonospaceLabel.Spread, YauiSystem.Textures.Parameters(label.AtlasTexture.Id).y);

            // The box, then the whole block of the content.
            var state = root.PanelState;
            Assert.AreEqual(1 + label.Element.ContentRange.Capacity, state.DrawCount);

            // More primitives than the block holds: a new block in the draw order.
            label.Text = "Hello world";
            YauiPanel.ForceUpdate();
            Assert.AreEqual(11, label.PrimitiveCount);
            Assert.AreEqual(1 + label.Element.ContentRange.Capacity, state.DrawCount);
        }

        [Test]
        public void ShadowsAndRectanglesMixWithGlyphs()
        {
            var label = CreateLabel(CreateRoot(), "abc");
            label.Shadow = true;
            label.Underline = true;
            YauiPanel.ForceUpdate();

            Assert.AreEqual(7, label.PrimitiveCount);
            Assert.IsTrue((Content(label.Element, 0).Flags & PrimitiveFlags.Shadow) != 0, "Shadows come first.");
            Assert.AreEqual(1f, Content(label.Element, 0).Rect.x, "Offset by the shadow.");
            Assert.IsTrue((Content(label.Element, 3).Flags & PrimitiveFlags.Shadow) == 0);
            var underline = Content(label.Element, 6);
            Assert.AreEqual(0, PrimitiveTexture.IdOf(underline.Flags), "A plain rectangle.");
            Assert.AreEqual(30f, underline.Rect.z);

            // Fewer primitives in the same block empty the rest.
            label.Shadow = false;
            YauiPanel.ForceUpdate();
            Assert.AreEqual(4, label.PrimitiveCount);
            Assert.AreEqual(0f, Content(label.Element, 5).Rect.z);
        }

        [Test]
        public void DisablingReleasesTheContentAndTheTexture()
        {
            var label = CreateLabel(CreateRoot(), "Hi");
            YauiPanel.ForceUpdate();
            var id = label.AtlasTexture.Id;
            Assert.IsNotNull(YauiSystem.Textures.Get(id));

            label.enabled = false;
            Assert.AreEqual(0, label.Element.ContentRange.Capacity);
            Assert.IsNull(YauiSystem.Textures.Get(id), "The only reference was released.");

            label.enabled = true;
            YauiPanel.ForceUpdate();
            Assert.AreEqual(2, label.PrimitiveCount);
            Assert.IsTrue(label.AtlasTexture.IsValid);
        }

        [Test]
        public void ChangingTheTextureRebuildsTheDrawOrder()
        {
            var root = CreateRoot();
            var label = CreateLabel(root, "Hi");
            YauiPanel.ForceUpdate();
            var state = root.PanelState;
            Assert.IsFalse(state.OrderDirty);

            var other = new Texture2D(256, 256, TextureFormat.Alpha8, false) { hideFlags = HideFlags.DontSave };
            _created.Add(other);

            // Registered already, so that it does not take over the id the label releases.
            var held = YauiTexture.Acquire(other);
            label.Atlas = other;
            Assert.IsTrue(state.OrderDirty, "The draw splits by textures.");
            YauiPanel.ForceUpdate();
            Assert.AreEqual(held.Id, state.SegmentTextures[0]);
            held.Release();
        }

        [Test]
        public void LayoutChangedOnLayoutAppliedIsLaidOutInTheSameUpdate()
        {
            var label = CreateLabel(CreateRoot(), "Hello");
            var calls = 0;

            // Centers the label on x = 100 from its own size, as a pivot would.
            label.Element.LayoutApplied += () =>
            {
                calls++;
                var layout = label.Element.Layout;
                layout.margin.left = 100f - label.Element.LayoutRect.width * 0.5f;
                label.Element.Layout = layout;
            };

            YauiPanel.ForceUpdate();
            Assert.AreEqual(new Rect(75f, 0f, 50f, 20f), label.Element.LayoutRect);
            Assert.Greater(calls, 0);

            label.Text = "Hello world";
            YauiPanel.ForceUpdate();
            Assert.AreEqual(new Rect(45f, 0f, 110f, 20f), label.Element.LayoutRect, "Placed from the new size, not the old.");
        }

        [Test]
        public void MeasureExceptionsGiveAnEmptySize()
        {
            var root = CreateRoot();
            var go = new GameObject("Throwing");
            go.transform.SetParent(root.transform, false);
            var content = go.AddComponent<ThrowingMeasureElement>();

            // Logged at every measurement, which Yoga may repeat.
            LogAssert.ignoreFailingMessages = true;
            YauiPanel.ForceUpdate();
            Assert.AreEqual(Vector2.zero, content.Element.LayoutRect.size);
        }

        [Test]
        public void ContentAddedToAnElementReplacesItsChildrenAndGoesAway()
        {
            var root = CreateRoot();
            var go = new GameObject("Element");
            go.transform.SetParent(root.transform, false);
            var element = go.AddComponent<YauiElement>();
            var childObject = new GameObject("Child");
            childObject.transform.SetParent(go.transform, false);
            var child = childObject.AddComponent<YauiElement>();
            var childLayout = child.Layout;
            childLayout.width = 40f;
            childLayout.height = 30f;
            child.Layout = childLayout;
            YauiPanel.ForceUpdate();
            Assert.AreEqual(new Vector2(40f, 30f), element.LayoutRect.size, "Sized by the child.");

            var atlas = new Texture2D(256, 256, TextureFormat.Alpha8, false) { hideFlags = HideFlags.DontSave };
            _created.Add(atlas);
            var label = go.AddComponent<MonospaceLabel>();
            label.Atlas = atlas;
            label.Text = "Hello";
            YauiPanel.ForceUpdate();
            Assert.AreSame(label, element.Content);
            Assert.AreEqual(new Vector2(50f, 20f), element.LayoutRect.size, "Measured by the content.");
            Assert.AreEqual(5, label.PrimitiveCount);
            Assert.AreEqual(-1, child.DfsIndex, "A measured element has no children.");

            Object.DestroyImmediate(label);
            YauiPanel.ForceUpdate();
            Assert.IsNull(element.Content);
            Assert.AreEqual(0, element.ContentRange.Capacity);
            Assert.AreEqual(new Vector2(40f, 30f), element.LayoutRect.size, "Sized by the child again.");
            Assert.GreaterOrEqual(child.DfsIndex, 0);
        }

        [Test]
        public void ContentEnabledBeforeTheElementIsDrawnOnceTheElementIsEnabled()
        {
            var label = CreateLabel(CreateRoot(), "Hi");
            var element = label.Element;
            element.enabled = false;
            label.enabled = false;
            label.enabled = true;
            Assert.AreEqual(0, label.PrimitiveCount, "Not registered without the element.");

            element.enabled = true;
            YauiPanel.ForceUpdate();
            Assert.AreEqual(2, label.PrimitiveCount);
            Assert.AreEqual(new Vector2(20f, 20f), element.LayoutRect.size);
        }
    }
}
