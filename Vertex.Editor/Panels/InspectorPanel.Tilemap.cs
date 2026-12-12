using System.Numerics;
using System.Runtime.CompilerServices;

using Vertex.Editor.Editing;
using Vertex.Editor.Gui;
using Vertex.Editor.Inspection;
using Vertex.Editor.SceneEditing;
using Vertex.Rendering;
using Vertex.UI;

namespace Vertex.Editor.Panels
{
    // The Tilemap card: its tools, and the palette of its tile set's tiles to paint with.
    public sealed partial class InspectorPanel
    {
        private static readonly (TilemapTool Tool, Icon Icon, string Name, string Hint)[] _tilemapTools =
        [
            (TilemapTool.Paint, Icons.TerrainPaint, "Paint", "Drag in the scene view to paint the brush's tiles; hold Shift to take tiles away."),
            (TilemapTool.Erase, Icons.TileErase, "Erase", "Drag to take tiles away."),
            (TilemapTool.Box, Icons.TileBox, "Box", "Drag out a box to fill with the brush's tiles; hold Shift to empty it."),
            (TilemapTool.Fill, Icons.TileFill, "Fill", "Click to fill the joined cells with the same tile (or the empty space inside the map) with the brush's tile; Shift empties them."),
            (TilemapTool.Pick, Icons.TilePick, "Pick", "Click a tile in the scene view to paint with it.")
        ];

        // Where a drag across the palette started, to pick a brush several tiles big.
        private int _paletteFrom = -1;

        /// <summary>Under a Tilemap's values: its tools, and its tiles to pick a brush from.</summary>
        private float TilemapBody(Tilemap tilemap, float x, float y, float width)
        {
            int id = Ui.Id(RuntimeHelpers.GetHashCode(tilemap), "tilemap");
            TilemapTools tools = _context.TilemapTools;
            if (tilemap.Tiles is not { } tiles)
            {
                return Note("Pick a Tile Set to paint with: make one in the Assets panel with Create › Data Asset › Tile Set, and give it the picture of your tiles.",
                    x, y + 4f, width);
            }

            y += 6f;
            const float gap = 6f;
            float size = MathF.Min(40f, (width - gap * (_tilemapTools.Length - 1)) / _tilemapTools.Length);
            float left = x + (width - (size * _tilemapTools.Length + gap * (_tilemapTools.Length - 1))) * 0.5f;
            for (int i = 0; i < _tilemapTools.Length; i++)
            {
                (TilemapTool tool, Icon icon, string name, _) = _tilemapTools[i];
                var rect = new Rect(left + i * (size + gap), y, size, size);
                if (Widgets.IconButton(Ui.Id(id, i), rect, icon, name, selected: tools.Tool == tool)) tools.Tool = tools.Tool == tool ? TilemapTool.None : tool;
            }

            y += size + 10f;
            if (tiles.Texture is not { } texture || tiles.Count == 0)
            {
                y = Note("Its tile set has no picture yet, or its tiles are bigger than the picture.", x, y, width);
            }
            else
            {
                // Which tiles things pass through: a click marks one, rather than picking it.
                float labelWidth = PropertyGrid.LabelWidth(width);
                Ui.Text(new Rect(x, y + 4f, labelWidth, 20f), tools.EditingCollision ? "Tiles · passable shown" : $"Tiles ({tiles.Count})", Theme.TextDim, size: Theme.SmallTextSize, bold: true);
                var collisionButton = new Rect(x + width - 132f, y, 132f, 26f);
                if (Widgets.Button(Ui.Id(id, "collision"), collisionButton, tools.EditingCollision ? "Done" : "Edit Collision", tools.EditingCollision ? ButtonStyle.Primary : ButtonStyle.Subtle,
                        "Click tiles to mark which ones things pass through (grass, signs, background) and which are solid", Icons.TilemapCollider2D))
                {
                    tools.EditingCollision = !tools.EditingCollision;
                }

                y = Palette(id, tilemap, tiles, texture, tools, x, y + 32f, width);
            }

            // What the tool does, under the palette, so picking a tile (which picks Paint) doesn't move the palette.
            int chosen = Array.FindIndex(_tilemapTools, t => t.Tool == tools.Tool);
            if (chosen < 0) return Note("Choose a tool to paint the tilemap in the scene view, and pick its tiles above.", x, y, width);

            Ui.Text(new Rect(x, y, width, 20f), _tilemapTools[chosen].Name, Theme.Text, bold: true);
            return Note(_tilemapTools[chosen].Hint, x, y + 22f, width);
        }

        /// <summary>A sprite atlas's packed picture, how big it is, and a button to pack it again (after adding pictures to its folder).</summary>
        private float AtlasPreview(SpriteAtlas atlas, float x, float y, float width)
        {
            y += 8f;
            if (atlas.Texture is not { } packed)
            {
                return Note("Nothing packed yet: list pictures above, or name a folder of them.", x, y, width);
            }

            Ui.Text(new Rect(x, y, width, 20f), $"Packed into {packed.Width} × {packed.Height}", Theme.TextDim, size: Theme.SmallTextSize, bold: true);
            y += 24f;
            float scale = MathF.Min(1f, MathF.Min(width / packed.Width, 320f / packed.Height));
            var picture = new Rect(x + (width - packed.Width * scale) * 0.5f, y, packed.Width * scale, packed.Height * scale);
            Ui.Rect(picture.Grow(4f), Theme.Field, Theme.ControlRadius);
            Canvas.DrawImage(packed, picture.Position, picture.Size, Vector2.Zero, Vector2.One, Ui.Fade(Color.White));
            y = picture.Bottom + 10f;

            if (Widgets.Button(Ui.Id(RuntimeHelpers.GetHashCode(atlas), "repack"), new Rect(x, y, width, 26f), "Pack Again",
                    tooltip: "Look in its folder again for pictures added since, and pack them all"))
            {
                atlas.Repack();
            }

            return y + 26f + PropertyGrid.RowGap;
        }

        /// <summary>
        /// The tile set's tiles in their grid: click one to paint with it, or drag across several for a bigger brush. While
        /// editing collision, a click marks a tile passable or solid instead.
        /// </summary>
        private float Palette(int id, Tilemap tilemap, TileSet tiles, Texture texture, TilemapTools tools, float x, float y, float width)
        {
            int columns = Math.Max(tiles.Columns, 1), rows = Math.Max(tiles.Rows, 1);
            const float gap = 2f;
            float cell = Math.Clamp((width - gap * (columns - 1)) / columns, 12f, 48f);
            float shown = Math.Min(width, columns * (cell + gap) - gap);
            var area = new Rect(x + (width - shown) * 0.5f, y, shown, rows * (cell + gap) - gap);
            Ui.Rect(area.Grow(4f), Theme.Field, Theme.ControlRadius);

            int paletteId = Ui.Id(id, "palette");
            Interaction press = Ui.Interact(paletteId, area);
            int under = -1;
            if (area.Contains(Ui.Mouse))
            {
                int column = Math.Clamp((int)((Ui.Mouse.X - area.X) / (cell + gap)), 0, columns - 1);
                int row = Math.Clamp((int)((Ui.Mouse.Y - area.Y) / (cell + gap)), 0, rows - 1);
                under = row * columns + column;
            }

            if (press.Pressed && under >= 0)
            {
                if (tools.EditingCollision)
                {
                    var passable = new List<int>(tiles.PassableTiles);
                    if (!passable.Remove(under)) passable.Add(under);
                    passable.Sort();
                    SetValue.Apply(_context.History, passable.Contains(under) ? "Make Tile Passable" : "Make Tile Solid", tiles,
                        typeof(TileSet).GetProperty(nameof(TileSet.PassableTiles))!, passable);
                }
                else
                {
                    _paletteFrom = under;
                }
            }

            // Dragged across several: the brush is the box between where it started and where it is.
            if (_paletteFrom >= 0 && !tools.EditingCollision && under >= 0 && (press.Held || press.Released))
            {
                int fromColumn = _paletteFrom % columns, fromRow = _paletteFrom / columns, toColumn = under % columns, toRow = under / columns;
                tools.Tile = Math.Min(fromRow, toRow) * columns + Math.Min(fromColumn, toColumn);
                tools.BrushWidth = Math.Abs(toColumn - fromColumn) + 1;
                tools.BrushHeight = Math.Abs(toRow - fromRow) + 1;
                if (tools.Tool is TilemapTool.None or TilemapTool.Erase or TilemapTool.Pick) tools.Tool = TilemapTool.Paint;
            }

            if (!press.Held) _paletteFrom = -1;

            Color tint = Ui.Fade(tilemap.Color with { A = 1f });
            for (int i = 0; i < tiles.Count; i++)
            {
                var rect = new Rect(area.X + i % columns * (cell + gap), area.Y + i / columns * (cell + gap), cell, cell);
                if (Canvas.ClipRect is { } clip && (rect.Bottom < clip.Position.Y || rect.Y > clip.Position.Y + clip.Size.Y)) continue;
                (Vector2 uvMin, Vector2 uvMax) = tiles.UvOf(i);
                Canvas.DrawImage(texture, rect.Position, rect.Size, uvMin, uvMax, tint);
                if (tools.EditingCollision)
                {
                    bool solid = tiles.IsSolid(i);
                    Ui.Rect(rect, solid ? new Color(0.35f, 0.85f, 0.45f, 0.18f) : new Color(0f, 0f, 0f, 0.55f));
                    if (!solid) Ui.Line(new Vector2(rect.X + 3f, rect.Bottom - 3f), new Vector2(rect.Right - 3f, rect.Y + 3f), Theme.TextDim, 1.2f);
                }

                if (i == under) Ui.Outline(rect, Theme.Text.WithAlpha(0.6f), 2f, 1f);
            }

            // The brush, outlined.
            if (!tools.EditingCollision && tools.Tile < tiles.Count)
            {
                int column = tools.Tile % columns, row = tools.Tile / columns;
                int brushWidth = Math.Min(Math.Max(tools.BrushWidth, 1), columns - column), brushHeight = Math.Min(Math.Max(tools.BrushHeight, 1), rows - row);
                var brush = new Rect(area.X + column * (cell + gap) - 2f, area.Y + row * (cell + gap) - 2f, brushWidth * (cell + gap) + 2f, brushHeight * (cell + gap) + 2f);
                Ui.Outline(brush, Theme.Accent, 3f, 2f);
            }

            float end = area.Bottom + 10f;
            if (tools.EditingCollision)
            {
                end = Note("Dark tiles with a line through are passable; the rest are solid to a Tilemap Collider 2D.", x, end, width);
            }

            return end;
        }
    }
}
