using System.Numerics;

using Vertex.Editor.Editing;
using Vertex.Editor.Gui;
using Vertex.Input;
using Vertex.Rendering;

namespace Vertex.Editor.SceneEditing
{
    /// <summary>What dragging over a selected tilemap in the scene view does.</summary>
    public enum TilemapTool
    {
        /// <summary>Nothing: the scene view picks and moves things as usual.</summary>
        None,

        /// <summary>Paints the brush's tiles where the mouse goes (Shift takes tiles away instead).</summary>
        Paint,

        /// <summary>Takes tiles away where the mouse goes.</summary>
        Erase,

        /// <summary>Fills a box dragged out with the brush's tiles (Shift empties it).</summary>
        Box,

        /// <summary>Fills the cells joined to the one clicked that have the same tile (or are empty) with the brush's tile.</summary>
        Fill,

        /// <summary>Takes the tile clicked as the brush, then goes back to painting.</summary>
        Pick
    }

    /// <summary>
    /// The tilemap tools: which one's chosen and the brush (picked from the tile set in the inspector's Tilemap card), and
    /// using them on the selected tilemap in the scene view, each stroke one undo.
    /// </summary>
    public sealed class TilemapTools
    {
        /// <summary>The most cells a fill changes: an empty map's outside goes on for ever.</summary>
        public const int MostFilled = 20000;

        /// <summary>The tool in use; <see cref="TilemapTool.None"/> leaves the scene view to pick and move things.</summary>
        public TilemapTool Tool { get; set; }

        /// <summary>The brush's top-left tile in the tile set.</summary>
        public int Tile { get; set; }

        /// <summary>How many tiles across the brush is, from <see cref="Tile"/> in the tile set's grid.</summary>
        public int BrushWidth { get; set; } = 1;

        /// <summary>How many tiles down the brush is.</summary>
        public int BrushHeight { get; set; } = 1;

        /// <summary>Clicking a tile in the palette marks it passable or solid rather than picking it.</summary>
        public bool EditingCollision { get; set; }

        /// <summary>What the brush will paint, drawn see-through over the scene view (see <see cref="EditorContext.SceneOverlay"/>).</summary>
        public List<WorldQuad> Preview { get; } = new();

        private Tilemap? _strokeOn;
        private string? _before;
        private int _beforeVersion;
        private (int X, int Y)? _last, _boxFrom;

        /// <summary>Whether the tool's in use on <paramref name="selected"/>: it has a tilemap with tiles, and a tool is chosen.</summary>
        public bool ActiveOn(GameObject? selected) =>
            Tool != TilemapTool.None && selected?.GetComponent<Tilemap>() is { Tiles: not null, Enabled: true };

        /// <summary>Whether a stroke is under way.</summary>
        public bool Stroking => _strokeOn != null;

        /// <summary>The tile in the brush at (<paramref name="x"/>, <paramref name="y"/>) cells along and down from its top-left.</summary>
        public int BrushTile(TileSet tiles, int x, int y)
        {
            int columns = Math.Max(tiles.Columns, 1);
            int width = Math.Max(BrushWidth, 1), height = Math.Max(BrushHeight, 1);
            int column = Tile % columns + ((x % width) + width) % width, row = Tile / columns + ((y % height) + height) % height;
            return row * columns + column;
        }

        /// <summary>The cell the mouse is over, on the tilemap's plane, or null if it points away from it.</summary>
        public static (int X, int Y)? CellUnder(Tilemap tilemap, in ViewProjection view, Vector2 mouse)
        {
            (Vector3 origin, Vector3 direction) = view.Ray(mouse);
            Vector3 normal = tilemap.Transform.Forward;
            float facing = Vector3.Dot(direction, normal);
            if (MathF.Abs(facing) < 1e-5f) return null;
            float distance = Vector3.Dot(tilemap.Transform.WorldPosition - origin, normal) / facing;
            if (distance < 0f) return null;
            return tilemap.CellAt(origin + direction * distance);
        }

        /// <summary>
        /// Shows where the tool will go and, while the left button's held, uses it there. Takes every press in the view, so
        /// clicking doesn't pick other things while painting.
        /// </summary>
        public void Draw(Tilemap tilemap, in ViewProjection view, UndoHistory history, bool mouseFree)
        {
            Preview.Clear();
            TileSet tiles = tilemap.Tiles!;
            bool shift = InputSystem.GetKey(Key.ShiftLeft) || InputSystem.GetKey(Key.ShiftRight);
            (int X, int Y)? under = mouseFree || _strokeOn != null ? CellUnder(tilemap, view, Ui.Mouse) : null;

            if (_strokeOn != null && (!Ui.MouseHeld() || _strokeOn != tilemap))
            {
                if (_strokeOn == tilemap && Tool == TilemapTool.Box && _boxFrom is { } from && _last is { } to) FillBox(tilemap, tiles, from, to, shift);
                Finish(history);
                return;
            }

            bool erasing = Tool == TilemapTool.Erase || (shift && Tool is TilemapTool.Paint or TilemapTool.Box);
            if (under is { } cell) ShowWhere(tilemap, tiles, view, cell, erasing);

            if (mouseFree && Ui.MousePressed() && under is { } pressed)
            {
                switch (Tool)
                {
                    case TilemapTool.Pick:
                        int picked = tilemap.GetTile(pressed.X, pressed.Y);
                        if (picked >= 0)
                        {
                            (Tile, BrushWidth, BrushHeight) = (picked, 1, 1);
                            Tool = TilemapTool.Paint;
                        }

                        return;

                    case TilemapTool.Fill:
                        Begin(tilemap);
                        FloodFill(tilemap, pressed, shift ? -1 : BrushTile(tiles, 0, 0));
                        Finish(history);
                        return;
                }

                Begin(tilemap);
                _boxFrom = pressed;
                _last = null;
            }

            if (_strokeOn != tilemap || under is not { } at) return;
            if (Tool == TilemapTool.Box)
            {
                _last = at;
                return;
            }

            // Painted along the way from the last cell, so a quick drag leaves no gaps.
            (int X, int Y) start = _last ?? at;
            foreach ((int x, int y) in Line(start, at)) Stamp(tilemap, tiles, x, y, erasing);
            _last = at;
        }

        private void Begin(Tilemap tilemap)
        {
            _strokeOn = tilemap;
            _before = tilemap.Cells;
            _beforeVersion = tilemap.Version;
        }

        /// <summary>Ends the stroke under way, if there is one: what it changed becomes one undo.</summary>
        public void Finish(UndoHistory history)
        {
            if (_strokeOn is { } tilemap && _before != null && tilemap.Version != _beforeVersion)
            {
                string after = tilemap.Cells;
                if (after != _before) history.Record(new TilemapChange(Tool == TilemapTool.Erase ? "Erase Tiles" : "Paint Tiles", tilemap, _before, after));
            }

            _strokeOn = null;
            _before = null;
            _last = null;
            _boxFrom = null;
        }

        /// <summary>The brush's tiles with their top-left at (<paramref name="x"/>, <paramref name="y"/>), or as many cells emptied.</summary>
        private void Stamp(Tilemap tilemap, TileSet tiles, int x, int y, bool erase)
        {
            int width = Math.Max(BrushWidth, 1), height = Math.Max(BrushHeight, 1);
            for (int row = 0; row < height; row++)
            {
                for (int column = 0; column < width; column++)
                {
                    tilemap.SetTile(x + column, y - row, erase ? -1 : BrushTile(tiles, column, row));
                }
            }
        }

        /// <summary>The box between two cells filled with the brush's pattern, or emptied.</summary>
        private void FillBox(Tilemap tilemap, TileSet tiles, (int X, int Y) from, (int X, int Y) to, bool erase)
        {
            int left = Math.Min(from.X, to.X), right = Math.Max(from.X, to.X);
            int bottom = Math.Min(from.Y, to.Y), top = Math.Max(from.Y, to.Y);
            for (int y = bottom; y <= top; y++)
            {
                for (int x = left; x <= right; x++) tilemap.SetTile(x, y, erase || Tool == TilemapTool.Erase ? -1 : BrushTile(tiles, x - left, top - y));
            }
        }

        /// <summary>
        /// Fills the cells joined (across and down, not corner to corner) to <paramref name="start"/> that hold its tile.
        /// Empty cells only count inside the tiles' bounds, so filling the outside of a map stops at its edges.
        /// </summary>
        public static void FloodFill(Tilemap tilemap, (int X, int Y) start, int tile)
        {
            int target = tilemap.GetTile(start.X, start.Y);
            if (target == tile) return;
            if (target < 0 && tilemap.Bounds is not { } bounds) return;
            (int minX, int minY, int maxX, int maxY) = tilemap.Bounds ?? (start.X, start.Y, start.X, start.Y);

            var waiting = new Stack<(int X, int Y)>();
            var seen = new HashSet<(int, int)>();
            waiting.Push(start);
            int filled = 0;
            while (waiting.Count > 0 && filled < MostFilled)
            {
                (int x, int y) = waiting.Pop();
                if (!seen.Add((x, y)) || tilemap.GetTile(x, y) != target) continue;
                if (target < 0 && (x < minX || x > maxX || y < minY || y > maxY)) continue;
                tilemap.SetTile(x, y, tile);
                filled++;
                waiting.Push((x + 1, y));
                waiting.Push((x - 1, y));
                waiting.Push((x, y + 1));
                waiting.Push((x, y - 1));
            }
        }

        /// <summary>The cells on the way from one to another, both included.</summary>
        private static IEnumerable<(int X, int Y)> Line((int X, int Y) from, (int X, int Y) to)
        {
            int dx = Math.Abs(to.X - from.X), dy = -Math.Abs(to.Y - from.Y);
            int stepX = from.X < to.X ? 1 : -1, stepY = from.Y < to.Y ? 1 : -1;
            int error = dx + dy;
            (int x, int y) = from;
            while (true)
            {
                yield return (x, y);
                if (x == to.X && y == to.Y) yield break;
                int twice = error * 2;
                if (twice >= dy)
                {
                    error += dy;
                    x += stepX;
                }

                if (twice <= dx)
                {
                    error += dx;
                    y += stepY;
                }
            }
        }

        /// <summary>Outlines the cells the tool will change, and shows the brush's tiles there, see-through.</summary>
        private void ShowWhere(Tilemap tilemap, TileSet tiles, in ViewProjection view, (int X, int Y) cell, bool erasing)
        {
            int left = cell.X, top = cell.Y, width = Math.Max(BrushWidth, 1), height = Math.Max(BrushHeight, 1);
            if (Tool is TilemapTool.Pick or TilemapTool.Fill or TilemapTool.Erase) width = height = 1;
            if (Tool == TilemapTool.Box && _boxFrom is { } from && _strokeOn == tilemap)
            {
                left = Math.Min(from.X, cell.X);
                top = Math.Max(from.Y, cell.Y);
                width = Math.Abs(from.X - cell.X) + 1;
                height = Math.Abs(from.Y - cell.Y) + 1;
            }

            Color color = erasing ? new Color(1f, 0.55f, 0.35f) : Theme.Accent;
            Vector2 size = tilemap.SafeCellSize;
            Matrix4x4 world = tilemap.Transform.WorldMatrix;
            Vector3 Corner(int x, int y) => Vector3.Transform(new Vector3(x * size.X, y * size.Y, 0f), world);
            Vector3 a = Corner(left, top + 1), b = Corner(left + width, top + 1), c = Corner(left + width, top + 1 - height), d = Corner(left, top + 1 - height);
            view.Line(a, b, color, 2f);
            view.Line(b, c, color, 2f);
            view.Line(c, d, color, 2f);
            view.Line(d, a, color, 2f);

            if (erasing || Tool is TilemapTool.Pick or TilemapTool.Erase || tiles.Texture == null || width * height > 4096) return;

            // The tiles themselves, faintly, where they'd go: a box shows the brush's pattern repeated across it.
            int count = Math.Max(tiles.Count, 1);
            for (int row = 0; row < height; row++)
            {
                for (int column = 0; column < width; column++)
                {
                    int x = left + column, y = top - row;
                    (Vector2 uvMin, Vector2 uvMax) = tiles.UvOf(BrushTile(tiles, column, row) % count);
                    Preview.Add(new WorldQuad(tiles.Texture, Corner(x, y + 1), Corner(x + 1, y + 1), Corner(x + 1, y), Corner(x, y), uvMin, uvMax,
                        Color.White with { A = 0.6f }) { Pixelated = tilemap.Pixelated });
                }
            }
        }
    }

    /// <summary>A tilemap's tiles before and after a stroke, as one change to undo.</summary>
    internal sealed class TilemapChange(string name, Tilemap tilemap, string before, string after) : IUndoable
    {
        public string Name { get; } = name;

        public void Undo() => tilemap.Cells = before;
        public void Redo() => tilemap.Cells = after;
    }
}
