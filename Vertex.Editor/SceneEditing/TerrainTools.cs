using System.Numerics;

using Vertex.Editor.Editing;
using Vertex.Editor.Gui;
using Vertex.Input;
using Vertex.Rendering;

namespace Vertex.Editor.SceneEditing
{
    /// <summary>What dragging over a selected terrain in the scene view does.</summary>
    public enum TerrainTool
    {
        /// <summary>Nothing: the scene view picks and moves things as usual.</summary>
        None,

        /// <summary>Raises the ground under the brush (lowers it with Shift held).</summary>
        Raise,

        /// <summary>Brings the ground towards a height (Shift-click picks the height under the mouse).</summary>
        Flatten,

        /// <summary>Evens out bumps, steps and spikes.</summary>
        Smooth,

        /// <summary>Paints the chosen layer.</summary>
        Paint,

        /// <summary>Cuts holes (fills them back in with Shift held).</summary>
        Holes
    }

    /// <summary>
    /// The terrain tools: which one's chosen and its brush (set in the inspector's Terrain card), and using it on the
    /// selected terrain in the scene view, each stroke one undo.
    /// </summary>
    public sealed class TerrainTools
    {
        /// <summary>The tool in use; <see cref="TerrainTool.None"/> leaves the scene view to pick and move things.</summary>
        public TerrainTool Tool { get; set; }

        /// <summary>How wide the brush is, in metres.</summary>
        public float Size { get; set; } = 12f;

        /// <summary>How strongly it works, from 0 to 1.</summary>
        public float Strength { get; set; } = 0.4f;

        /// <summary>How much of its edge fades out, from 0 (a hard edge) to 1 (fading from the middle).</summary>
        public float Softness { get; set; } = 0.6f;

        /// <summary>The height Flatten brings the ground to, in metres above the terrain's own position.</summary>
        public float Height { get; set; }

        /// <summary>The layer Paint paints.</summary>
        public int Layer { get; set; }

        private TerrainStroke? _stroke;
        private Terrain? _strokeOn;

        /// <summary>Whether the tool's in use on <paramref name="selected"/>: it has a terrain with data, and a tool is chosen.</summary>
        public bool ActiveOn(GameObject? selected) =>
            Tool != TerrainTool.None && selected?.GetComponent<Terrain>() is { Data: not null, Enabled: true };

        /// <summary>
        /// Shows the brush where the mouse is over the terrain and, while the left button's held over it, uses the tool
        /// there. Takes every press in the view, so clicking doesn't pick other things while sculpting.
        /// </summary>
        public void Draw(Terrain terrain, in ViewProjection view, UndoHistory history, bool mouseFree, float deltaTime)
        {
            TerrainData data = terrain.Data!;
            bool shift = InputSystem.GetKey(Key.ShiftLeft) || InputSystem.GetKey(Key.ShiftRight);

            // [ and ] make the brush smaller and bigger, as in paint programs.
            if (mouseFree && InputSystem.GetKeyDown(Key.LeftBracket)) Size = MathF.Max(Size / 1.25f, 0.5f);
            if (mouseFree && InputSystem.GetKeyDown(Key.RightBracket)) Size = MathF.Min(Size * 1.25f, 1000f);

            (Vector3 origin, Vector3 direction) = view.Ray(Ui.Mouse);
            (Vector3 Point, float Distance)? hit = mouseFree || _stroke != null ? terrain.Raycast(origin, direction) : null;
            if (hit is { } under) DrawBrush(terrain, data, view, terrain.ToTerrain(under.Point), shift);

            if (_stroke != null && (!Ui.MouseHeld() || _strokeOn != terrain || terrain.Data != _stroke.Data))
            {
                Finish(history);
                return;
            }

            if (mouseFree && Ui.MousePressed() && hit is { } pressed)
            {
                // Shift-click with Flatten takes the height there instead.
                if (Tool == TerrainTool.Flatten && shift)
                {
                    Height = pressed.Point.Y - terrain.Transform.WorldPosition.Y;
                    return;
                }

                _stroke = new TerrainStroke(data, Tool, StrokeName());
                _strokeOn = terrain;
            }

            if (_stroke != null && hit is { } at) Apply(terrain, data, terrain.ToTerrain(at.Point), shift, deltaTime);
        }

        private string StrokeName() => Tool switch
        {
            TerrainTool.Raise => "Sculpt Terrain",
            TerrainTool.Flatten => "Flatten Terrain",
            TerrainTool.Smooth => "Smooth Terrain",
            TerrainTool.Paint => "Paint Terrain",
            _ => "Cut Terrain Holes"
        };

        /// <summary>The tool, once, at <paramref name="centre"/>: as much as <paramref name="deltaTime"/> seconds of holding it there does.</summary>
        private void Apply(Terrain terrain, TerrainData data, Vector2 centre, bool shift, float deltaTime)
        {
            float radius = MathF.Max(Size * 0.5f, 0.05f);
            float strength = Math.Clamp(Strength, 0f, 1f);
            // The share of the way to go this frame, the same however fast frames come.
            float share = 1f - MathF.Pow(1f - strength * 0.95f, deltaTime * 10f);
            TerrainArea area = Tool switch
            {
                // Bigger brushes build bigger hills, at the same pace.
                TerrainTool.Raise => TerrainBrush.Raise(data, centre, radius, (shift ? -1f : 1f) * strength * radius * 1.5f * deltaTime, Softness),
                TerrainTool.Flatten => TerrainBrush.Flatten(data, centre, radius, Height, share, Softness),
                TerrainTool.Smooth => TerrainBrush.Smooth(data, centre, radius, share, Softness),
                TerrainTool.Paint => Layer < data.Layers.Count ? TerrainBrush.Paint(data, Layer, centre, radius, share, Softness) : TerrainArea.None,
                TerrainTool.Holes => TerrainBrush.CutHoles(data, centre, radius, !shift),
                _ => TerrainArea.None
            };

            _stroke!.Touched(area);
        }

        /// <summary>Ends the stroke under way, if there is one: what it changed becomes one undo.</summary>
        public void Finish(UndoHistory history)
        {
            if (_stroke?.Finish() is { } change) history.Record(change);
            _stroke = null;
            _strokeOn = null;
        }

        /// <summary>Whether a stroke is under way.</summary>
        public bool Stroking => _stroke != null;

        /// <summary>The brush's outline on the ground: its edge, and fainter, where its soft edge starts.</summary>
        private void DrawBrush(Terrain terrain, TerrainData data, ViewProjection view, Vector2 centre, bool shift)
        {
            Matrix4x4 world = terrain.Transform.WorldMatrix;
            float radius = MathF.Max(Size * 0.5f, 0.05f);
            Color color = Tool == TerrainTool.Holes || (Tool == TerrainTool.Raise && shift) ? new Color(1f, 0.55f, 0.35f) : Theme.Accent;
            Ring(radius, color, 2f);
            float inner = radius * (1f - Math.Clamp(Softness, 0f, 1f));
            if (Tool != TerrainTool.Holes && inner > 0.05f && inner < radius - 0.05f) Ring(inner, color.WithAlpha(0.45f), 1.2f);

            void Ring(float r, Color ringColor, float thickness)
            {
                const int segments = 64;
                Vector3 previous = default;
                for (int i = 0; i <= segments; i++)
                {
                    float angle = i * MathF.Tau / segments;
                    Vector2 at = centre + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * r;
                    // A little above the ground, so it isn't lost in it.
                    Vector3 point = Vector3.Transform(new Vector3(at.X, data.HeightAt(at.X, at.Y) + 0.05f, at.Y), world);
                    if (i > 0) view.Line(previous, point, ringColor, thickness);
                    previous = point;
                }
            }
        }
    }

    /// <summary>
    /// One stroke of a terrain tool, as one change to undo: what the ground (or its paint, or holes) was and is over
    /// what it touched. A copy of everything is taken as it starts; only the part touched is kept once it's done.
    /// </summary>
    internal sealed class TerrainStroke
    {
        public readonly TerrainData Data;
        private readonly TerrainTool _tool;
        private readonly string _name;
        private readonly float[]? _heights;
        private readonly byte[]? _paint0, _paint1, _holes;
        private readonly int _resolution, _paintResolution;
        private TerrainArea _touched = TerrainArea.None;

        public TerrainStroke(TerrainData data, TerrainTool tool, string name)
        {
            Data = data;
            _tool = tool;
            _name = name;
            _resolution = data.Resolution;
            _paintResolution = data.PaintResolution;
            switch (tool)
            {
                case TerrainTool.Paint:
                    _paint0 = (byte[])data.PaintPixels(false).Clone();
                    _paint1 = (byte[])data.PaintPixels(true).Clone();
                    break;
                case TerrainTool.Holes:
                    _holes = (byte[])data.HoleArray.Clone();
                    break;
                default:
                    _heights = (float[])data.HeightArray.Clone();
                    break;
            }
        }

        public void Touched(TerrainArea area) => _touched = _touched.Union(area);

        /// <summary>The change to undo, or null if nothing changed (or the terrain was resized meanwhile).</summary>
        public IUndoable? Finish()
        {
            if (_touched.IsEmpty || Data.Resolution != _resolution || Data.PaintResolution != _paintResolution) return null;
            TerrainArea area = _touched;
            return _tool switch
            {
                TerrainTool.Paint => new TerrainRegionChange<byte>(_name, Data, area, _paintResolution, 4,
                    [(_paint0!, Data.PaintPixels(false)), (_paint1!, Data.PaintPixels(true))], data => data.PaintChanged()),
                TerrainTool.Holes => new TerrainRegionChange<byte>(_name, Data, area, _resolution - 1, 1,
                    [(_holes!, Data.HoleArray)], data => data.HolesChanged(area.X0, area.Z0, area.X1, area.Z1)),
                _ => new TerrainRegionChange<float>(_name, Data, area, _resolution, 1,
                    [(_heights!, Data.HeightArray)], data => data.ChangedHeights(area.X0, area.Z0, area.X1, area.Z1))
            };
        }
    }

    /// <summary>
    /// A rectangle of a terrain's arrays (heights, paint or holes) before and after a change, each row
    /// <paramref name="width"/> items long with <paramref name="per"/> values to an item, put back on undo and on redo.
    /// </summary>
    internal sealed class TerrainRegionChange<T> : IUndoable where T : struct
    {
        private readonly TerrainData _data;
        private readonly TerrainArea _area;
        private readonly int _width, _per;
        private readonly (T[] Before, T[] After, T[] Live)[] _parts;
        private readonly Action<TerrainData> _changed;

        public string Name { get; }

        public TerrainRegionChange(string name, TerrainData data, TerrainArea area, int width, int per, (T[] Before, T[] Live)[] arrays, Action<TerrainData> changed)
        {
            Name = name;
            _data = data;
            _area = area;
            _width = width;
            _per = per;
            _changed = changed;
            _parts = arrays.Select(a => (Cut(a.Before), Cut(a.Live), a.Live)).ToArray();
        }

        private int RowLength => (_area.X1 - _area.X0 + 1) * _per;

        private T[] Cut(T[] whole)
        {
            int rows = _area.Z1 - _area.Z0 + 1, row = RowLength;
            var part = new T[rows * row];
            for (int z = 0; z < rows; z++) Array.Copy(whole, ((_area.Z0 + z) * _width + _area.X0) * _per, part, z * row, row);
            return part;
        }

        private void Put(Func<(T[] Before, T[] After, T[] Live), T[]> which)
        {
            int rows = _area.Z1 - _area.Z0 + 1, row = RowLength;
            foreach (var part in _parts)
            {
                // The arrays are the terrain's own, unless it's been resized since (then there's nothing to put back into).
                T[] from = which(part);
                if (part.Live.Length < ((_area.Z1) * _width + _area.X1 + 1) * _per) continue;
                for (int z = 0; z < rows; z++) Array.Copy(from, z * row, part.Live, ((_area.Z0 + z) * _width + _area.X0) * _per, row);
            }

            _changed(_data);
        }

        public void Undo() => Put(part => part.Before);
        public void Redo() => Put(part => part.After);
    }
}
