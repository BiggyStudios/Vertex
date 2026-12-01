using System.Numerics;

using Vertex.Editor.Editing;
using Vertex.Editor.Gui;
using Vertex.Editor.SceneEditing;
using Vertex.Input;
using Vertex.Physics;
using Vertex.Rendering;
using Vertex.Serialization;
using Vertex.UI;

namespace Vertex.Editor.Tests
{
    /// <summary>Terrains in the editor: making them, sculpting and painting them in the scene view, undoing that, and saving their files.</summary>
    public class TerrainEditorTests : EditorTest
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "VertexEditorTests", Guid.NewGuid().ToString("N"));
        private readonly EditorApp _app;
        private readonly string _root;

        public TerrainEditorTests()
        {
            Directory.CreateDirectory(_folder);
            Project.Create(Path.Combine(_folder, "Game" + Project.Extension), "Game");
            _app = new EditorApp();
            _app.Context.OpenProject(_folder);
            _root = _app.Context.Assets!.Root;
        }

        public override void Dispose()
        {
            base.Dispose();
            foreach (string file in Directory.GetFiles(_folder, "*", SearchOption.AllDirectories)) Assets.Forget(file);
            Directory.Delete(_folder, recursive: true);
        }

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

        /// <summary>A terrain 64 metres square centred on the origin, with two layers, and a view looking down at it from the editor's camera.</summary>
        private (Terrain Terrain, ViewProjection View) Setup(EditorContext context)
        {
            var data = new TerrainData(65, 64f, 64f, 64);
            data.AddLayer(new TerrainLayer());
            data.AddLayer(new TerrainLayer());
            GameObject gameObject = context.Create("Terrain", g =>
            {
                g.Transform.Position = new Vector3(-32f, 0f, -32f);
                g.AddComponent<Terrain>().Data = data;
            });
            context.History.Clear();

            var camera = new EditorCamera(new Scene());
            camera.Frame(Vector3.Zero, 20f);
            camera.Settle();
            return (gameObject.GetComponent<Terrain>()!, new ViewProjection(camera, new Rect(0f, 0f, ScreenWidth, ScreenHeight)));
        }

        /// <summary>Holds the left button over the terrain's middle for <paramref name="frames"/> frames, then lets go.</summary>
        private static void Stroke(EditorContext context, Terrain terrain, ViewProjection view, int frames = 10, params Key[] holding)
        {
            TerrainTools tools = context.TerrainTools;
            void Draw() => tools.Draw(terrain, view, context.History, mouseFree: true, 1f / 60f);

            InputSystem.MoveMouse(view.ToScreen(Vector3.Zero)!.Value);
            foreach (Key key in holding) InputSystem.PressKey(key);
            UiFrame(Draw);
            InputSystem.PressButton(MouseButton.Left);
            for (int i = 0; i < frames; i++) UiFrame(Draw);
            InputSystem.ReleaseButton(MouseButton.Left);
            UiFrame(Draw);
            foreach (Key key in holding) InputSystem.ReleaseKey(key);
        }

        [Fact]
        public void Making_a_terrain_gives_it_a_file_a_collider_and_a_layer_to_paint()
        {
            EditorContext context = _app.Context;
            GameObject made = context.CreateTerrain(new Vector3(10f, 2f, 10f));

            Terrain terrain = made.GetComponent<Terrain>()!;
            TerrainData data = terrain.Data!;
            Assert.NotNull(made.GetComponent<TerrainCollider>());
            Assert.Equal(Path.Combine(_root, "Terrains", "Terrain.terrain"), data.Source);
            Assert.True(File.Exists(data.Source));
            Assert.Equal(AssetKind.Terrain, AssetDatabase.KindOf(data.Source!));
            Assert.Single(data.Layers);
            // Centred on where it was made.
            Assert.Equal(new Vector3(10f - 128f, 2f, 10f - 128f), made.Transform.Position);
            Assert.Same(made, context.Selection.Object);

            // A second one gets a file of its own.
            Assert.NotEqual(data.Source, context.CreateTerrain(Vector3.Zero).GetComponent<Terrain>()!.Data!.Source);

            // The scene refers to the file.
            Assert.Contains("\"terrain\": \"file:Terrains/Terrain.terrain\"", SceneFile.Save(context.Scene, context.AssetFolders));
        }

        [Fact]
        public void A_stroke_raises_the_ground_and_is_one_undo()
        {
            var context = new EditorContext();
            (Terrain terrain, ViewProjection view) = Setup(context);
            context.TerrainTools.Tool = TerrainTool.Raise;
            Assert.True(context.TerrainTools.ActiveOn(terrain.GameObject));

            Stroke(context, terrain, view);
            float raised = terrain.HeightAt(Vector3.Zero);
            Assert.True(raised > 0.1f, $"Raised to {raised}");
            Assert.False(context.TerrainTools.Stroking);
            Assert.Equal("Sculpt Terrain", context.History.NextUndo);

            context.History.Undo();
            Assert.Equal(0f, terrain.HeightAt(Vector3.Zero));
            Assert.False(context.History.CanUndo);
            context.History.Redo();
            Assert.Equal(raised, terrain.HeightAt(Vector3.Zero));

            // Shift lowers.
            Stroke(context, terrain, view, 30, Key.ShiftLeft);
            Assert.True(terrain.HeightAt(Vector3.Zero) < raised);
        }

        [Fact]
        public void Flatten_takes_its_height_from_a_shift_click_and_brings_the_ground_to_it()
        {
            var context = new EditorContext();
            (Terrain terrain, ViewProjection view) = Setup(context);
            TerrainBrush.Raise(terrain.Data!, new Vector2(32f, 32f), 40f, 3f, softness: 0f);
            TerrainTools tools = context.TerrainTools;
            tools.Tool = TerrainTool.Flatten;

            // A Shift-click only picks the height up.
            Stroke(context, terrain, view, 1, Key.ShiftLeft);
            Assert.Equal(3f, tools.Height, 2);
            Assert.False(context.History.CanUndo);

            tools.Height = 1f;
            tools.Strength = 1f;
            Stroke(context, terrain, view, 30);
            Assert.Equal(1f, terrain.HeightAt(Vector3.Zero), 1);
            Assert.Equal("Flatten Terrain", context.History.NextUndo);
        }

        [Fact]
        public void Painting_and_cutting_holes_are_undone_too()
        {
            var context = new EditorContext();
            (Terrain terrain, ViewProjection view) = Setup(context);
            TerrainData data = terrain.Data!;
            TerrainTools tools = context.TerrainTools;

            tools.Tool = TerrainTool.Paint;
            tools.Layer = 1;
            Stroke(context, terrain, view);
            Assert.True(data.GetWeight(1, 32, 32) > 0.5f);
            Assert.Equal("Paint Terrain", context.History.NextUndo);
            context.History.Undo();
            Assert.Equal(0f, data.GetWeight(1, 32, 32));
            Assert.Equal(1f, data.GetWeight(0, 32, 32));

            tools.Tool = TerrainTool.Holes;
            tools.Size = 4f;
            Stroke(context, terrain, view, 1);
            Assert.True(data.IsHole(32, 32));
            // Clicking where there's a hole now goes through it: picking finds nothing there.
            (Vector3 origin, Vector3 direction) = view.Ray(view.ToScreen(Vector3.Zero)!.Value);
            Assert.Null(Picking.Pick(context.Scene, origin, direction));
            context.History.Undo();
            Assert.False(data.HasHoles);
            Assert.Same(terrain.GameObject, Picking.Pick(context.Scene, origin, direction)?.GameObject);
        }

        [Fact]
        public void Changes_to_its_size_and_layers_are_undone_whole()
        {
            var context = new EditorContext();
            (Terrain terrain, _) = Setup(context);
            TerrainData data = terrain.Data!;
            TerrainBrush.Raise(data, new Vector2(20f, 20f), 10f, 2f);
            float before = data.HeightAt(20f, 20f);

            TerrainChange.Make(context.History, "Terrain Heights", data, () => data.Resize(129));
            Assert.Equal(129, data.Resolution);
            context.History.Undo();
            Assert.Equal(65, data.Resolution);
            Assert.Equal(before, data.HeightAt(20f, 20f));

            TerrainChange.Make(context.History, "Remove Terrain Layer", data, () => data.RemoveLayer(0));
            Assert.Single(data.Layers);
            context.History.Undo();
            Assert.Equal(2, data.Layers.Count);
        }

        [Fact]
        public void A_terrains_file_is_saved_once_a_stroke_is_done()
        {
            EditorContext context = _app.Context;
            Terrain terrain = context.CreateTerrain(Vector3.Zero).GetComponent<Terrain>()!;
            TerrainData data = terrain.Data!;
            Frame(_app, 2);

            // Mid-stroke, nothing's written; once the button's up, it is.
            InputSystem.MoveMouse(new Vector2(ScreenWidth * 0.5f, ScreenHeight * 0.5f));
            InputSystem.PressButton(MouseButton.Left);
            TerrainBrush.Raise(data, new Vector2(100f, 100f), 10f, 4f);
            Frame(_app);
            Assert.Equal(0f, TerrainData.Load(data.Source!).GetHeight(100, 100));
            InputSystem.ReleaseButton(MouseButton.Left);
            Frame(_app, 2);
            Assert.Equal(4f, TerrainData.Load(data.Source!).GetHeight(100, 100), 3);
        }

        [Fact]
        public void The_inspector_shows_the_tools_and_W_puts_them_down()
        {
            EditorContext context = _app.Context;
            context.CreateTerrain(Vector3.Zero);
            foreach (TerrainTool tool in Enum.GetValues<TerrainTool>())
            {
                context.TerrainTools.Tool = tool;
                Frame(_app, 2);
            }

            context.TerrainTools.Tool = TerrainTool.Raise;
            Press(Key.W);
            Frame(_app);
            ReleaseAll();
            Assert.Equal(TerrainTool.None, context.TerrainTools.Tool);
        }
    }
}
