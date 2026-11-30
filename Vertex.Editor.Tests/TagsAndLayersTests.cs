using System.Numerics;

using Vertex.Editor.Gui;
using Vertex.Editor.Panels;
using Vertex.Input;
using Vertex.UI;

namespace Vertex.Editor.Tests
{
    /// <summary>An object's tag and layer, picked in the inspector.</summary>
    public class TagsAndLayersTests : EditorTest
    {
        private static void UiFrame(Action draw)
        {
            Time.Advance(1.0 / 60.0);
            Canvas.BeginFrame(ScreenWidth, ScreenHeight, ScreenHeight);
            Ui.BeginFrame(1f / 60f);
            draw();
            Ui.EndFrame();
            Canvas.EndFrame();
            InputSystem.EndFrame();
        }

        private static void Click(Vector2 at, Action draw)
        {
            InputSystem.MoveMouse(at);
            UiFrame(draw);
            InputSystem.PressButton(MouseButton.Left);
            UiFrame(draw);
            InputSystem.ReleaseButton(MouseButton.Left);
            UiFrame(draw);
            UiFrame(draw);
        }

        /// <summary>Where the control <paramref name="id"/> is, felt for down the panel at <paramref name="x"/>.</summary>
        private static Vector2 Find(int id, float x, Action draw)
        {
            for (float y = 0f; y < 300f; y += 4f)
            {
                InputSystem.MoveMouse(new Vector2(x, y));
                UiFrame(draw);
                UiFrame(draw);
                if (Ui.HotId == id) return new Vector2(x, y + 4f);
            }

            throw new InvalidOperationException("It isn't in the panel");
        }

        [Fact]
        public void The_inspector_picks_an_objects_tag_and_layer_and_undo_puts_them_back()
        {
            Layers.SetName(8, "Enemies");
            var context = new EditorContext();
            GameObject guard = context.Create("Guard");
            context.Selection.Select(guard);
            var inspector = new InspectorPanel(context);
            var rect = new Rect(0f, 0f, 420f, 800f);
            void Draw() => inspector.Draw(rect);
            UiFrame(Draw);
            UiFrame(Draw);

            Click(Find(Ui.Id("object.tag"), 110f, Draw), Draw);
            Assert.True(Menu.Pick("Player"));
            UiFrame(Draw);
            UiFrame(Draw);
            Assert.Equal(Tags.Player, guard.Tag);

            Click(Find(Ui.Id("object.layer"), 320f, Draw), Draw);
            Assert.True(Menu.Pick("8  Enemies"));
            UiFrame(Draw);
            UiFrame(Draw);
            Assert.Equal(8, guard.Layer);

            context.History.Undo();
            Assert.Equal(0, guard.Layer);
            context.History.Undo();
            Assert.Equal(Tags.Untagged, guard.Tag);
        }
    }
}
