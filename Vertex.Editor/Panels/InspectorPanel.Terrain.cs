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
    // The Terrain card: its tools (sculpting, painting, holes), their brush, the layers it's painted with, and its size.
    public sealed partial class InspectorPanel
    {
        private static readonly (TerrainTool Tool, Icon Icon, string Name, string Hint)[] _terrainTools =
        [
            (TerrainTool.Raise, Icons.TerrainRaise, "Raise or Lower", "Drag on the terrain to raise it; hold Shift to lower it."),
            (TerrainTool.Flatten, Icons.TerrainFlatten, "Flatten", "Drag to bring the ground to the height below. Shift-click the terrain to take its height there."),
            (TerrainTool.Smooth, Icons.TerrainSmooth, "Smooth", "Drag to even out bumps, steps and spikes."),
            (TerrainTool.Paint, Icons.TerrainPaint, "Paint", "Drag to paint the chosen layer."),
            (TerrainTool.Holes, Icons.TerrainHoles, "Holes", "Drag to cut holes, for caves and tunnels; hold Shift to fill them in.")
        ];

        private static readonly int[] _terrainResolutions = [33, 65, 129, 257, 513, 1025, 2049, 4097];
        private static readonly int[] _paintResolutions = [64, 128, 256, 512, 1024, 2048, 4096];
        private bool _terrainSettingsOpen;

        /// <summary>Under a Terrain's values: its tools and their brush, its layers while painting, and its size and detail.</summary>
        private float TerrainBody(Terrain terrain, float x, float y, float width)
        {
            int id = Ui.Id(RuntimeHelpers.GetHashCode(terrain), "terrain");
            TerrainTools tools = _context.TerrainTools;
            float labelWidth = PropertyGrid.LabelWidth(width);

            if (terrain.Data is not { } data)
            {
                var button = new Rect(x + labelWidth, y, width - labelWidth, 26f);
                if (Widgets.Button(Ui.Id(id, "new"), button, "New Terrain", ButtonStyle.Primary, "Make a terrain file for it in Assets/Terrains", Icons.Plus))
                {
                    SetValue.Apply(_context.History, "New Terrain", terrain, typeof(Terrain).GetProperty(nameof(Terrain.Data))!,
                        _context.NewTerrainData(PrefabSafeName(terrain.GameObject.Name)));
                }

                return y + 26f + PropertyGrid.RowGap;
            }

            // The tools, side by side: picking the one in use puts it down.
            y += 6f;
            const float gap = 6f;
            float size = MathF.Min(40f, (width - gap * (_terrainTools.Length - 1)) / _terrainTools.Length);
            float left = x + (width - (size * _terrainTools.Length + gap * (_terrainTools.Length - 1))) * 0.5f;
            for (int i = 0; i < _terrainTools.Length; i++)
            {
                (TerrainTool tool, Icon icon, string name, _) = _terrainTools[i];
                var rect = new Rect(left + i * (size + gap), y, size, size);
                if (Widgets.IconButton(Ui.Id(id, i), rect, icon, name, selected: tools.Tool == tool))
                {
                    tools.Tool = tools.Tool == tool ? TerrainTool.None : tool;
                    if (tools.Tool == TerrainTool.Paint) tools.Layer = Math.Clamp(tools.Layer, 0, Math.Max(data.Layers.Count - 1, 0));
                }
            }

            y += size + 10f;
            int chosen = Array.FindIndex(_terrainTools, t => t.Tool == tools.Tool);
            if (chosen < 0)
            {
                y = Note("Choose a tool to sculpt or paint the terrain in the scene view.", x, y, width);
            }
            else
            {
                Ui.Text(new Rect(x, y, width, 20f), _terrainTools[chosen].Name, Theme.Text, bold: true);
                y += 22f;
                y = Note(_terrainTools[chosen].Hint + " [ and ] change the brush's size.", x, y, width);
                y = BrushRows(id, tools, x, y, width);
                if (tools.Tool == TerrainTool.Paint) y = TerrainLayers(id, data, tools, x, y + 6f, width);
            }

            // Its size and detail, folded away as they're seldom changed.
            y += 4f;
            if (Widgets.Foldout(Ui.Id(id, "settings"), new Rect(x, y, width, 24f), "Terrain Settings", _terrainSettingsOpen, bold: false)) _terrainSettingsOpen = !_terrainSettingsOpen;
            y += 28f;
            if (_terrainSettingsOpen) y = TerrainSettings(id, data, tools, x, y, width);
            return y;
        }

        /// <summary>The brush: its size, strength and softness, and the height Flatten brings ground to.</summary>
        private static float BrushRows(int id, TerrainTools tools, float x, float y, float width)
        {
            float size = tools.Size;
            PropertyGrid.Row(Ui.Id(id, "size"), x, y, width, "Brush Size", "How wide the brush is, in metres", out Rect field);
            if (Widgets.Slider(Ui.Id(id, "size.value"), field, ref size, 0.5f, 100f, "0.#")) tools.Size = size;
            y += Theme.RowHeight + PropertyGrid.RowGap;

            if (tools.Tool != TerrainTool.Holes)
            {
                float strength = tools.Strength;
                PropertyGrid.Row(Ui.Id(id, "strength"), x, y, width, "Strength", "How strongly it works", out field);
                if (Widgets.Slider(Ui.Id(id, "strength.value"), field, ref strength, 0.01f, 1f)) tools.Strength = strength;
                y += Theme.RowHeight + PropertyGrid.RowGap;

                float softness = tools.Softness;
                PropertyGrid.Row(Ui.Id(id, "softness"), x, y, width, "Softness", "How much of its edge fades out: 0 for a hard edge", out field);
                if (Widgets.Slider(Ui.Id(id, "softness.value"), field, ref softness, 0f, 1f)) tools.Softness = softness;
                y += Theme.RowHeight + PropertyGrid.RowGap;
            }

            if (tools.Tool == TerrainTool.Flatten)
            {
                float height = tools.Height;
                PropertyGrid.Row(Ui.Id(id, "height"), x, y, width, "Height", "The height it flattens to, in metres above the terrain's position", out field);
                if (NumberField.Float(Ui.Id(id, "height.value"), field, ref height, speed: 0.1f)) tools.Height = height;
                y += Theme.RowHeight + PropertyGrid.RowGap;
            }

            return y;
        }

        /// <summary>The layers it's painted with: pick one to paint, add and take away layers, and the picked one's settings.</summary>
        private float TerrainLayers(int id, TerrainData data, TerrainTools tools, float x, float y, float width)
        {
            Ui.Text(new Rect(x, y + 4f, width, 20f), $"Layers ({data.Layers.Count} of {TerrainData.MaxLayers})", Theme.TextDim, size: Theme.SmallTextSize, bold: true);
            y += 26f;

            const float rowHeight = 38f;
            for (int i = 0; i < data.Layers.Count; i++)
            {
                TerrainLayer layer = data.Layers[i];
                var row = new Rect(x, y, width, rowHeight);
                int rowId = Ui.Id(id, "layer" + i);
                Interaction press = Ui.Interact(rowId, row);
                bool picked = tools.Layer == i;
                Color background = picked ? Theme.Accent.WithAlpha(0.28f) : press.Hovered ? Theme.ControlHover : Theme.Field;
                Ui.Rect(row, Ui.Smooth(rowId, background, 24f), Theme.ControlRadius);

                // Its picture (or plain colour), tinted as it's drawn.
                var swatch = new Rect(row.X + 5f, row.Y + 5f, rowHeight - 10f, rowHeight - 10f);
                if (layer.Texture is { } texture) Canvas.DrawImage(texture, swatch.Position, swatch.Size, Vector2.Zero, Vector2.One, Ui.Fade(layer.Tint with { A = 1f }), 4f);
                else Ui.Rect(swatch, layer.Tint with { A = 1f }, 4f);

                string name = layer.Texture?.Source != null ? layer.Name : $"Layer {i + 1}";
                Ui.Text(new Rect(swatch.Right + 10f, row.Y, row.Right - swatch.Right - 14f, rowHeight), name, picked ? Theme.Text : Theme.TextDim);
                if (press.Clicked) tools.Layer = i;
                y += rowHeight + 4f;
            }

            // Add one, or take the picked one away (and its paint).
            float half = (width - 6f) * 0.5f;
            if (Widgets.Button(Ui.Id(id, "addLayer"), new Rect(x, y, half, 26f), "Add Layer", tooltip: $"Up to {TerrainData.MaxLayers}", icon: Icons.Plus) &&
                data.Layers.Count < TerrainData.MaxLayers)
            {
                TerrainChange.Make(_context.History, "Add Terrain Layer", data, () => data.AddLayer(new TerrainLayer()));
                tools.Layer = data.Layers.Count - 1;
            }

            if (data.Layers.Count > 0 && Widgets.Button(Ui.Id(id, "removeLayer"), new Rect(x + half + 6f, y, half, 26f), "Remove", tooltip: "Take the picked layer away, and its paint",
                    icon: Icons.Trash))
            {
                int index = Math.Clamp(tools.Layer, 0, data.Layers.Count - 1);
                TerrainChange.Make(_context.History, "Remove Terrain Layer", data, () => data.RemoveLayer(index));
                tools.Layer = Math.Clamp(index - 1, 0, Math.Max(data.Layers.Count - 1, 0));
            }

            y += 26f + 10f;
            if (tools.Layer < data.Layers.Count) y = _grid.Draw(data.Layers[tools.Layer], x, y, width);
            else y = Note("Add a layer to paint with: a picture repeated across the ground, such as grass, rock or sand.", x, y, width);
            return y;
        }

        /// <summary>How big it is and in how much detail, and flattening the whole of it.</summary>
        private float TerrainSettings(int id, TerrainData data, TerrainTools tools, float x, float y, float width)
        {
            // Width and length: drags merge into one undo, as other values' do.
            System.Reflection.PropertyInfo sizeProperty = typeof(TerrainData).GetProperty(nameof(TerrainData.Size))!;
            Vector2 dimensions = data.Size;
            PropertyGrid.Row(Ui.Id(id, "width"), x, y, width, "Width", "How far it reaches along X, in metres", out Rect field);
            if (NumberField.Float(Ui.Id(id, "width.value"), field, ref dimensions.X, speed: 1f)) SetValue.Apply(_context.History, "Terrain Size", data, sizeProperty, dimensions with { X = MathF.Max(dimensions.X, 1f) });
            y += Theme.RowHeight + PropertyGrid.RowGap;

            dimensions = data.Size;
            PropertyGrid.Row(Ui.Id(id, "length"), x, y, width, "Length", "How far it reaches along Z, in metres", out field);
            if (NumberField.Float(Ui.Id(id, "length.value"), field, ref dimensions.Y, speed: 1f)) SetValue.Apply(_context.History, "Terrain Size", data, sizeProperty, dimensions with { Y = MathF.Max(dimensions.Y, 1f) });
            y += Theme.RowHeight + PropertyGrid.RowGap;

            string[] resolutions = _terrainResolutions.Select(r => $"{r} × {r}").ToArray();
            PropertyGrid.Row(Ui.Id(id, "resolution"), x, y, width, "Heights", "How many heights along each side: more for finer shapes", out field);
            int current = Array.IndexOf(_terrainResolutions, data.Resolution);
            if (Widgets.Dropdown(Ui.Id(id, "resolution.value"), field, resolutions, current) is int pickedHeights && pickedHeights != current)
            {
                TerrainChange.Make(_context.History, "Terrain Heights", data, () => data.Resize(_terrainResolutions[pickedHeights]));
            }

            y += Theme.RowHeight + PropertyGrid.RowGap;

            string[] paints = _paintResolutions.Select(r => $"{r} × {r}").ToArray();
            PropertyGrid.Row(Ui.Id(id, "paint"), x, y, width, "Paint Detail", "How many paint samples along each side: more for finer painting", out field);
            int currentPaint = Array.IndexOf(_paintResolutions, data.PaintResolution);
            if (Widgets.Dropdown(Ui.Id(id, "paint.value"), field, paints, currentPaint) is int pickedPaint && pickedPaint != currentPaint)
            {
                TerrainChange.Make(_context.History, "Terrain Paint Detail", data, () => data.ResizePaint(_paintResolutions[pickedPaint]));
            }

            y += Theme.RowHeight + PropertyGrid.RowGap;
            Vector2 spacing = data.Spacing;
            y = Note(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"Heights {spacing.X:0.##} m apart, paint every {data.Size.X / data.PaintResolution:0.##} m."), x, y, width);

            float labelWidth = PropertyGrid.LabelWidth(width);
            if (Widgets.Button(Ui.Id(id, "flattenAll"), new Rect(x + labelWidth, y, width - labelWidth, 26f), "Flatten All",
                    tooltip: "Put all of it at the Flatten tool's height"))
            {
                float height = tools.Height;
                TerrainChange.Make(_context.History, "Flatten Terrain", data, () => data.Flatten(height));
            }

            return y + 26f + PropertyGrid.RowGap;
        }
    }
}
