using System.Numerics;

using Vertex.Editor.Editing;
using Vertex.Editor.Gui;
using Vertex.Editor.SceneEditing;
using Vertex.Input;
using Vertex.Rendering;
using Vertex.Splines;
using Vertex.UI;

namespace Vertex.Editor.Tests
{
    /// <summary>Splines in the editor: picking and dragging knots and handles, adding and removing knots, undo, and roads kept up to date.</summary>
    public class SplineEditorTests : EditorTest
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

        /// <summary>A spline of three knots along the ground (x -6, 0, 6) and a view looking down at it.</summary>
        private static (Spline Spline, ViewProjection View) Setup(EditorContext context)
        {
            GameObject gameObject = context.Create("Path", g =>
            {
                var spline = g.AddComponent<Spline>();
                spline.Knots.Add(new SplineKnot(new Vector3(-6f, 0f, 0f)));
                spline.Knots.Add(new SplineKnot(new Vector3(0f, 0f, 0f)));
                spline.Knots.Add(new SplineKnot(new Vector3(6f, 0f, 0f)));
            });
            context.History.Clear();

            var camera = new EditorCamera(new Scene());
            camera.Frame(Vector3.Zero, 12f);
            camera.Settle();
            return (gameObject.GetComponent<Spline>()!, new ViewProjection(camera, new Rect(0f, 0f, ScreenWidth, ScreenHeight)));
        }

        private static Vector2 Screen(ViewProjection view, Vector3 world) => view.ToScreen(world)!.Value;

        /// <summary>Presses at <paramref name="from"/>, drags to <paramref name="to"/> and lets go, drawing the tools each frame.</summary>
        private static void Drag(EditorContext context, Spline spline, ViewProjection view, Vector2 from, Vector2 to, params Key[] holding)
        {
            void Draw() => context.SplineTools.Draw(spline, view, context.History, mouseFree: true);
            foreach (Key key in holding) InputSystem.PressKey(key);
            InputSystem.MoveMouse(from);
            UiFrame(Draw);
            InputSystem.PressButton(MouseButton.Left);
            UiFrame(Draw);
            for (int i = 1; i <= 4; i++)
            {
                InputSystem.MoveMouse(Vector2.Lerp(from, to, i / 4f));
                UiFrame(Draw);
            }

            InputSystem.ReleaseButton(MouseButton.Left);
            UiFrame(Draw);
            foreach (Key key in holding) InputSystem.ReleaseKey(key);
        }

        [Fact]
        public void Dragging_a_knot_moves_it_along_the_ground_picks_it_and_is_one_undo()
        {
            var context = new EditorContext();
            (Spline spline, ViewProjection view) = Setup(context);

            Drag(context, spline, view, Screen(view, new Vector3(6f, 0f, 0f)), Screen(view, new Vector3(6f, 0f, 4f)));

            Vector3 moved = spline.Knots[2].Position;
            Assert.True(Vector3.Distance(new Vector3(6f, 0f, 4f), moved) < 0.05f, $"It's at {moved}");
            Assert.True(context.SplineTools.PickedOn(spline.GameObject));
            Assert.Equal(2, context.SplineTools.Knot);
            Assert.Equal("Move Spline Knot", context.History.NextUndo);

            context.History.Undo();
            Assert.Equal(new Vector3(6f, 0f, 0f), spline.Knots[2].Position);

            // With Shift, it goes up and down only.
            Drag(context, spline, view, Screen(view, new Vector3(0f, 0f, 0f)), Screen(view, new Vector3(0f, 3f, 0f)), Key.ShiftLeft);
            Assert.Equal(0f, spline.Knots[1].Position.X, 3);
            Assert.Equal(0f, spline.Knots[1].Position.Z, 3);
            Assert.True(spline.Knots[1].Position.Y > 1f, $"It's at {spline.Knots[1].Position}");
        }

        [Fact]
        public void Dragging_an_auto_knots_handle_makes_it_smooth_with_the_other_handle_kept_opposite()
        {
            var context = new EditorContext();
            (Spline spline, ViewProjection view) = Setup(context);
            context.SplineTools.Pick(spline, 1);
            (_, Vector3 handle) = spline.TangentsOf(1);
            Assert.Equal(new Vector3(2f, 0f, 0f), handle);

            Drag(context, spline, view, Screen(view, handle), Screen(view, new Vector3(2f, 0f, 2f)));

            SplineKnot knot = spline.Knots[1];
            Assert.Equal(SplineTangents.Smooth, knot.Tangents);
            Assert.True(Vector3.Distance(new Vector3(2f, 0f, 2f), knot.TangentOut) < 0.05f, $"Out is {knot.TangentOut}");
            // The way in points straight back, as long as it was.
            Assert.True(Vector3.Distance(Vector3.Normalize(new Vector3(-1f, 0f, -1f)) * 2f, knot.TangentIn) < 0.05f, $"In is {knot.TangentIn}");
            Assert.Equal("Change Spline Handle", context.History.NextUndo);
            context.History.Undo();
            Assert.Equal(SplineTangents.Auto, spline.Knots[1].Tangents);
        }

        [Fact]
        public void Ctrl_click_adds_knots_between_on_the_curve_or_at_the_end_and_delete_takes_the_picked_one_away()
        {
            var context = new EditorContext();
            (Spline spline, ViewProjection view) = Setup(context);
            void Draw() => context.SplineTools.Draw(spline, view, context.History, mouseFree: true);
            void CtrlClick(Vector3 at)
            {
                InputSystem.PressKey(Key.ControlLeft);
                InputSystem.MoveMouse(Screen(view, at));
                UiFrame(Draw);
                InputSystem.PressButton(MouseButton.Left);
                UiFrame(Draw);
                InputSystem.ReleaseButton(MouseButton.Left);
                UiFrame(Draw);
                InputSystem.ReleaseKey(Key.ControlLeft);
            }

            // On the curve, between the second and third knots.
            CtrlClick(new Vector3(3f, 0f, 0f));
            Assert.Equal(4, spline.Knots.Count);
            Assert.True(Vector3.Distance(new Vector3(3f, 0f, 0f), spline.Knots[2].Position) < 0.2f, $"It's at {spline.Knots[2].Position}");
            Assert.Equal(2, context.SplineTools.Knot);

            // Off it, past the last knot: added at the end, where the mouse points on the ground.
            CtrlClick(new Vector3(10f, 0f, 3f));
            Assert.Equal(5, spline.Knots.Count);
            Assert.True(Vector3.Distance(new Vector3(10f, 0f, 3f), spline.Knots[4].Position) < 0.05f, $"It's at {spline.Knots[4].Position}");
            Assert.Equal("Add Spline Knot", context.History.NextUndo);

            Assert.True(context.SplineTools.DeletePicked(spline.GameObject, context.History));
            Assert.Equal(4, spline.Knots.Count);
            context.History.Undo();
            Assert.Equal(5, spline.Knots.Count);
            context.History.Undo();
            context.History.Undo();
            Assert.Equal(3, spline.Knots.Count);
        }

        [Fact]
        public void A_road_made_from_the_create_menu_gets_its_mesh_and_follows_its_spline_while_editing()
        {
            var app = new EditorApp();
            EditorContext context = app.Context;
            MenuItem road = CreateMenu.Items(context).Single(i => i.Label == "Spline").Children!.Single(i => i.Label == "Road");
            road.Action!();
            Frame(app, 2);

            GameObject made = context.Selection.Object!;
            Spline spline = made.GetComponent<Spline>()!;
            Mesh first = Assert.IsType<Mesh>(made.GetComponent<MeshRenderer>()!.Mesh);
            Assert.Same(first, made.GetComponent<Vertex.Physics.MeshCollider>()!.Mesh);

            spline.Knots[2].Position += new Vector3(0f, 0f, 5f);
            Frame(app);
            Assert.NotSame(first, made.GetComponent<MeshRenderer>()!.Mesh);
            Assert.Contains(made.GetComponent<MeshRenderer>()!.Mesh!.Vertices, v => v.Position.Z > 4f);
        }
    }
}
