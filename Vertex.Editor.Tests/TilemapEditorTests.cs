using System.Numerics;
using System.Runtime.CompilerServices;

using Vertex.Editor.Gui;
using Vertex.Editor.Panels;
using Vertex.Editor.SceneEditing;
using Vertex.Input;
using Vertex.Rendering;
using Vertex.UI;

namespace Vertex.Editor.Tests
{
    /// <summary>Tilemaps in the editor: painting, erasing, boxes, fills and picking in the scene view, the palette, and undo.</summary>
    public class TilemapEditorTests : EditorTest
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

        /// <summary>A tilemap at the origin, painted with eight tiles (four across, two down), and a 2D view looking at it.</summary>
        private static (Tilemap Tilemap, ViewProjection View) Setup(EditorContext context)
        {
            var tiles = new TileSet { Texture = new Texture(64, 32, new byte[64 * 32 * 4]), TileSize = new Vector2(16f) };
            GameObject gameObject = context.Create("Ground", g => g.AddComponent<Tilemap>().Tiles = tiles);
            context.History.Clear();

            var camera = new EditorCamera(new Scene());
            camera.Set2D(true);
            camera.Frame(new Vector3(2f, 0f, 0f), 6f);
            camera.Settle();
            return (gameObject.GetComponent<Tilemap>()!, new ViewProjection(camera, new Rect(0f, 0f, ScreenWidth, ScreenHeight)));
        }

        private static Vector2 Over(Tilemap tilemap, ViewProjection view, int x, int y) => view.ToScreen(tilemap.CellCentre(x, y))!.Value;

        /// <summary>Presses over the first cell, drags through the rest, and lets go, drawing the tools each frame.</summary>
        private static void Stroke(EditorContext context, Tilemap tilemap, ViewProjection view, (int X, int Y)[] cells, params Key[] holding)
        {
            TilemapTools tools = context.TilemapTools;
            void Draw() => tools.Draw(tilemap, view, context.History, mouseFree: true);

            InputSystem.MoveMouse(Over(tilemap, view, cells[0].X, cells[0].Y));
            foreach (Key key in holding) InputSystem.PressKey(key);
            UiFrame(Draw);
            InputSystem.PressButton(MouseButton.Left);
            UiFrame(Draw);
            foreach ((int x, int y) in cells.Skip(1))
            {
                InputSystem.MoveMouse(Over(tilemap, view, x, y));
                UiFrame(Draw);
            }

            InputSystem.ReleaseButton(MouseButton.Left);
            UiFrame(Draw);
            foreach (Key key in holding) InputSystem.ReleaseKey(key);
        }

        [Fact]
        public void Painting_a_stroke_fills_every_cell_on_the_way_and_is_one_undo()
        {
            var context = new EditorContext();
            (Tilemap tilemap, ViewProjection view) = Setup(context);
            context.TilemapTools.Tool = TilemapTool.Paint;
            context.TilemapTools.Tile = 5;
            Assert.True(context.TilemapTools.ActiveOn(tilemap.GameObject));

            // From the first cell straight to the fifth: the ones between are painted too.
            Stroke(context, tilemap, view, [(0, 0), (4, 0)]);

            Assert.Equal(5, tilemap.TileCount);
            Assert.All(Enumerable.Range(0, 5), x => Assert.Equal(5, tilemap.GetTile(x, 0)));
            Assert.False(context.TilemapTools.Stroking);
            Assert.Equal("Paint Tiles", context.History.NextUndo);

            context.History.Undo();
            Assert.Equal(0, tilemap.TileCount);
            context.History.Redo();
            Assert.Equal(5, tilemap.TileCount);

            // Shift takes them away instead.
            Stroke(context, tilemap, view, [(1, 0), (2, 0)], Key.ShiftLeft);
            Assert.Equal([5, -1, -1, 5, 5], Enumerable.Range(0, 5).Select(x => tilemap.GetTile(x, 0)));
        }

        [Fact]
        public void A_brush_of_several_tiles_paints_them_as_they_lie_in_the_tile_set_and_a_box_repeats_them()
        {
            var context = new EditorContext();
            (Tilemap tilemap, ViewProjection view) = Setup(context);
            TilemapTools tools = context.TilemapTools;
            // Tiles 1 and 2 on the top row, 5 and 6 under them.
            (tools.Tile, tools.BrushWidth, tools.BrushHeight) = (1, 2, 2);
            tools.Tool = TilemapTool.Paint;

            Stroke(context, tilemap, view, [(0, 0)]);
            Assert.Equal([1, 2, 5, 6], new[] { tilemap.GetTile(0, 0), tilemap.GetTile(1, 0), tilemap.GetTile(0, -1), tilemap.GetTile(1, -1) });

            tilemap.Clear();
            tools.Tool = TilemapTool.Box;
            Stroke(context, tilemap, view, [(0, 1), (2, 1), (2, 0)]);
            Assert.Equal(6, tilemap.TileCount);
            Assert.Equal([1, 2, 1], Enumerable.Range(0, 3).Select(x => tilemap.GetTile(x, 1)));
            Assert.Equal([5, 6, 5], Enumerable.Range(0, 3).Select(x => tilemap.GetTile(x, 0)));
        }

        [Fact]
        public void Fill_fills_joined_cells_of_one_tile_and_pick_takes_a_tile_to_paint_with()
        {
            var context = new EditorContext();
            (Tilemap tilemap, ViewProjection view) = Setup(context);
            // A ring of tile 0 round an empty middle, with tile 3 in one corner.
            tilemap.Fill(0, 0, 4, 4, 0);
            tilemap.Fill(1, 1, 3, 3, -1);
            tilemap.SetTile(4, 4, 3);
            TilemapTools tools = context.TilemapTools;
            tools.Tool = TilemapTool.Fill;
            tools.Tile = 7;

            // The empty middle, and not the outside.
            Stroke(context, tilemap, view, [(2, 2)]);
            Assert.Equal(7, tilemap.GetTile(1, 3));
            Assert.Equal(-1, tilemap.GetTile(-1, 2));
            Assert.Equal("Paint Tiles", context.History.NextUndo);

            // The ring of 0s, not the 3 joined to it.
            tools.Tile = 6;
            Stroke(context, tilemap, view, [(0, 0)]);
            Assert.Equal(6, tilemap.GetTile(4, 0));
            Assert.Equal(3, tilemap.GetTile(4, 4));

            tools.Tool = TilemapTool.Pick;
            Stroke(context, tilemap, view, [(4, 4)]);
            Assert.Equal((3, TilemapTool.Paint), (tools.Tile, tools.Tool));
        }

        [Fact]
        public void The_palette_picks_a_brush_by_dragging_and_marks_tiles_passable_while_editing_collision()
        {
            var context = new EditorContext();
            (Tilemap tilemap, _) = Setup(context);
            context.Selection.Select(tilemap.GameObject);
            var inspector = new InspectorPanel(context);
            var rect = new Rect(0f, 0f, 420f, 900f);
            void Draw() => inspector.Draw(rect);
            UiFrame(Draw);
            UiFrame(Draw);

            // Felt for down the middle of the panel: the palette's top-left tile is there, it being four across.
            int palette = Ui.Id(Ui.Id(RuntimeHelpers.GetHashCode(tilemap), "tilemap"), "palette");
            Vector2 found = default;
            for (float y = 0f; y < 900f && found == default; y += 4f)
            {
                InputSystem.MoveMouse(new Vector2(150f, y));
                UiFrame(Draw);
                UiFrame(Draw);
                if (Ui.HotId == palette) found = new Vector2(150f, y + 6f);
            }

            Assert.NotEqual(default, found);
            InputSystem.MoveMouse(found);
            UiFrame(Draw);
            InputSystem.PressButton(MouseButton.Left);
            UiFrame(Draw);
            // Across one tile and down one: a brush two by two.
            InputSystem.MoveMouse(found + new Vector2(60f, 50f));
            UiFrame(Draw);
            InputSystem.ReleaseButton(MouseButton.Left);
            UiFrame(Draw);

            TilemapTools tools = context.TilemapTools;
            Assert.Equal((2, 2, TilemapTool.Paint), (tools.BrushWidth, tools.BrushHeight, tools.Tool));
            int topLeft = tools.Tile;

            tools.EditingCollision = true;
            InputSystem.MoveMouse(found);
            UiFrame(Draw);
            InputSystem.PressButton(MouseButton.Left);
            UiFrame(Draw);
            InputSystem.ReleaseButton(MouseButton.Left);
            UiFrame(Draw);
            Assert.Equal([topLeft], tilemap.Tiles!.PassableTiles);
            Assert.False(tilemap.Tiles.IsSolid(topLeft));
            context.History.Undo();
            Assert.Empty(tilemap.Tiles.PassableTiles);
        }
    }
}
