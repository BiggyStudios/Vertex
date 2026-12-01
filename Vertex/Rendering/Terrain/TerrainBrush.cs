using System.Numerics;

namespace Vertex.Rendering
{
    /// <summary>
    /// A rectangle of a terrain's points (or paint samples, or squares), from (<see cref="X0"/>, <see cref="Z0"/>) to
    /// (<see cref="X1"/>, <see cref="Z1"/>) inclusive. Empty when <see cref="X1"/> is below <see cref="X0"/>.
    /// </summary>
    public readonly record struct TerrainArea(int X0, int Z0, int X1, int Z1)
    {
        public static readonly TerrainArea None = new(0, 0, -1, -1);

        public bool IsEmpty => X1 < X0 || Z1 < Z0;

        /// <summary>The smallest rectangle holding both.</summary>
        public TerrainArea Union(TerrainArea other) =>
            IsEmpty ? other : other.IsEmpty ? this : new(Math.Min(X0, other.X0), Math.Min(Z0, other.Z0), Math.Max(X1, other.X1), Math.Max(Z1, other.Z1));
    }

    /// <summary>
    /// Shapes and paints a <see cref="TerrainData"/> with a round brush, as the editor's terrain tools do: for a game to
    /// dig craters where things explode, wear paths where players walk, or build its world as it starts. Positions are in
    /// metres from the terrain's corner (see <see cref="Terrain.ToTerrain"/>); the brush is full strength in its middle,
    /// fading to nothing at its edge over <c>softness</c> of its radius.
    /// </summary>
    public static class TerrainBrush
    {
        /// <summary>How much of the brush reaches a point <paramref name="distance"/> from its middle, from 1 to 0.</summary>
        public static float Falloff(float distance, float radius, float softness)
        {
            if (distance >= radius) return 0f;
            float inner = radius * (1f - Math.Clamp(softness, 0f, 1f));
            if (distance <= inner) return 1f;
            float t = (distance - inner) / MathF.Max(radius - inner, 1e-5f);
            return 1f - t * t * (3f - 2f * t);
        }

        /// <summary>The points within <paramref name="radius"/> of <paramref name="centre"/>, as a rectangle kept on the terrain.</summary>
        private static TerrainArea Around(TerrainData data, Vector2 centre, float radius, Vector2 spacing, int last)
        {
            int x0 = Math.Max((int)MathF.Floor((centre.X - radius) / spacing.X), 0), x1 = Math.Min((int)MathF.Ceiling((centre.X + radius) / spacing.X), last);
            int z0 = Math.Max((int)MathF.Floor((centre.Y - radius) / spacing.Y), 0), z1 = Math.Min((int)MathF.Ceiling((centre.Y + radius) / spacing.Y), last);
            return new TerrainArea(x0, z0, x1, z1);
        }

        /// <summary>Raises the ground under the brush by up to <paramref name="amount"/> metres (lowers it, if negative). Returns the points changed.</summary>
        public static TerrainArea Raise(TerrainData data, Vector2 centre, float radius, float amount, float softness = 0.5f) =>
            Change(data, centre, radius, softness, (height, _, _, strength) => height + amount * strength);

        /// <summary>
        /// Brings the ground under the brush towards <paramref name="height"/> metres: by <paramref name="strength"/> of
        /// the way (1 all the way) in its middle. For level ground to build on, terraces and plateaus.
        /// </summary>
        public static TerrainArea Flatten(TerrainData data, Vector2 centre, float radius, float height, float strength, float softness = 0.5f) =>
            Change(data, centre, radius, softness, (current, _, _, reach) => current + (height - current) * Math.Clamp(strength * reach, 0f, 1f));

        /// <summary>Evens out the ground under the brush, towards the average of the points round each: softens ridges, steps and spikes.</summary>
        public static TerrainArea Smooth(TerrainData data, Vector2 centre, float radius, float strength, float softness = 0.5f)
        {
            int resolution = data.Resolution;
            // Read from a copy, so points already smoothed don't count towards their neighbours.
            TerrainArea area = Around(data, centre, radius, data.Spacing, resolution - 1);
            if (area.IsEmpty) return area;
            int width = area.X1 - area.X0 + 3, length = area.Z1 - area.Z0 + 3;
            float[] copy = new float[width * length];
            for (int z = 0; z < length; z++)
            {
                for (int x = 0; x < width; x++) copy[z * width + x] = data.GetHeight(area.X0 - 1 + x, area.Z0 - 1 + z);
            }

            return Change(data, centre, radius, softness, (current, x, z, reach) =>
            {
                float sum = 0f;
                int cx = x - area.X0 + 1, cz = z - area.Z0 + 1;
                for (int dz = -1; dz <= 1; dz++)
                {
                    for (int dx = -1; dx <= 1; dx++) sum += copy[(cz + dz) * width + cx + dx];
                }

                return current + (sum / 9f - current) * Math.Clamp(strength * reach, 0f, 1f);
            });
        }

        /// <summary>The points under the brush, each changed by <paramref name="change"/> (given its height, where it is, and how much of the brush reaches it).</summary>
        private static TerrainArea Change(TerrainData data, Vector2 centre, float radius, float softness, Func<float, int, int, float, float> change)
        {
            radius = MathF.Max(radius, 1e-3f);
            Vector2 spacing = data.Spacing;
            int resolution = data.Resolution;
            TerrainArea area = Around(data, centre, radius, spacing, resolution - 1);
            if (area.IsEmpty) return TerrainArea.None;

            float[] heights = data.HeightArray;
            bool changed = false;
            for (int z = area.Z0; z <= area.Z1; z++)
            {
                for (int x = area.X0; x <= area.X1; x++)
                {
                    float reach = Falloff(Vector2.Distance(new Vector2(x * spacing.X, z * spacing.Y), centre), radius, softness);
                    if (reach <= 0f) continue;
                    int index = z * resolution + x;
                    float height = change(heights[index], x, z, reach);
                    if (height == heights[index] || !float.IsFinite(height)) continue;
                    heights[index] = height;
                    changed = true;
                }
            }

            if (!changed) return TerrainArea.None;
            data.ChangedHeights(area.X0, area.Z0, area.X1, area.Z1);
            return area;
        }

        /// <summary>
        /// Paints layer <paramref name="layer"/> under the brush: by <paramref name="strength"/> (0 to 1, all of it at 1)
        /// in its middle, the other layers making way. Returns the paint samples changed.
        /// </summary>
        public static TerrainArea Paint(TerrainData data, int layer, Vector2 centre, float radius, float strength, float softness = 0.5f)
        {
            if ((uint)layer >= TerrainData.MaxLayers || strength <= 0f) return TerrainArea.None;
            int size = data.PaintResolution;
            // Paint samples sit in the middles of squares across the terrain, as a texture's pixels do.
            var spacing = new Vector2(data.Size.X / size, data.Size.Y / size);
            Vector2 at = centre / spacing - new Vector2(0.5f);
            Vector2 reachIn = new Vector2(radius) / spacing;
            int x0 = Math.Max((int)MathF.Floor(at.X - reachIn.X), 0), x1 = Math.Min((int)MathF.Ceiling(at.X + reachIn.X), size - 1);
            int z0 = Math.Max((int)MathF.Floor(at.Y - reachIn.Y), 0), z1 = Math.Min((int)MathF.Ceiling(at.Y + reachIn.Y), size - 1);
            if (x1 < x0 || z1 < z0) return TerrainArea.None;

            for (int z = z0; z <= z1; z++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    float reach = Falloff(Vector2.Distance(new Vector2((x + 0.5f) * spacing.X, (z + 0.5f) * spacing.Y), centre), radius, softness);
                    if (reach > 0f) data.PaintSample(layer, z * size + x, strength * reach);
                }
            }

            data.PaintChanged();
            return new TerrainArea(x0, z0, x1, z1);
        }

        /// <summary>Cuts holes in the squares whose middles are under the brush (or fills them in again). Returns the squares changed.</summary>
        public static TerrainArea CutHoles(TerrainData data, Vector2 centre, float radius, bool hole = true)
        {
            Vector2 spacing = data.Spacing;
            int squares = data.Resolution - 1;
            TerrainArea area = Around(data, centre, radius, spacing, squares - 1);
            if (area.IsEmpty) return TerrainArea.None;

            bool changed = false;
            for (int z = area.Z0; z <= area.Z1; z++)
            {
                for (int x = area.X0; x <= area.X1; x++)
                {
                    if (Vector2.Distance(new Vector2((x + 0.5f) * spacing.X, (z + 0.5f) * spacing.Y), centre) > radius) continue;
                    changed |= data.SetHoleQuietly(x, z, hole);
                }
            }

            if (!changed) return TerrainArea.None;
            data.HolesChanged(area.X0, area.Z0, area.X1, area.Z1);
            return area;
        }
    }
}
