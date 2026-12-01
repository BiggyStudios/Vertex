using System.Numerics;

namespace Vertex.Rendering
{
    /// <summary>The meshes a <see cref="Terrain"/> is drawn with, a piece at a time, and finding where a ray meets it.</summary>
    internal static class TerrainMesh
    {
        /// <summary>
        /// Piece (<paramref name="chunkX"/>, <paramref name="chunkZ"/>) of the terrain, using every
        /// <paramref name="step"/>th height: 1 for full detail, 2 for half and so on. A piece beside it in less detail
        /// leaves out some of the points along their shared edge, so this one's edge there follows that piece's (every
        /// <paramref name="west"/>th, <paramref name="east"/>th, <paramref name="south"/>th or <paramref name="north"/>th
        /// point, the ones between put on the line joining them), and the two meet without cracks.
        /// </summary>
        public static Mesh Build(TerrainData data, int chunkX, int chunkZ, int step, int west = 1, int east = 1, int south = 1, int north = 1)
        {
            int full = data.QuadsPerChunk;
            step = Math.Clamp(step, 1, full);
            int quads = full / step, across = quads + 1;
            int resolution = data.Resolution;
            Vector2 spacing = data.Spacing;
            int x0 = chunkX * full, z0 = chunkZ * full;

            var vertices = new MeshVertex[across * across];
            var indices = new uint[quads * quads * 6];
            for (int j = 0; j <= quads; j++)
            {
                for (int i = 0; i <= quads; i++)
                {
                    int x = Math.Min(x0 + i * step, resolution - 1), z = Math.Min(z0 + j * step, resolution - 1);
                    float height = data.GetHeight(x, z);
                    if (j == 0 && south > step) height = Between(x, z, south, alongX: true);
                    else if (j == quads && north > step) height = Between(x, z, north, alongX: true);
                    if (i == 0 && west > step) height = Between(x, z, west, alongX: false);
                    else if (i == quads && east > step) height = Between(x, z, east, alongX: false);
                    vertices[j * across + i] = new MeshVertex(new Vector3(x * spacing.X, height, z * spacing.Y), data.NormalAtPoint(x, z),
                        new Vector2(x / (resolution - 1f), z / (resolution - 1f)));
                }
            }

            int index = 0;
            for (int j = 0; j < quads; j++)
            {
                for (int i = 0; i < quads; i++)
                {
                    uint a = (uint)(j * across + i), b = a + 1, c = a + (uint)across, d = c + 1;
                    // Two triangles facing up, split from (x + 1, z) to (x, z + 1), as TerrainData.HeightAt has them.
                    indices[index++] = a;
                    indices[index++] = c;
                    indices[index++] = b;
                    indices[index++] = b;
                    indices[index++] = c;
                    indices[index++] = d;
                }
            }

            return new Mesh(vertices, indices);

            // The height at a point on the edge as a coarser piece has it: on the line between the points it keeps either side.
            float Between(int x, int z, int coarse, bool alongX)
            {
                int along = alongX ? x - x0 : z - z0;
                int before = along / coarse * coarse, after = Math.Min(before + coarse, full);
                if (before == along) return data.GetHeight(x, z);
                float t = (float)(along - before) / (after - before);
                float a = alongX ? data.GetHeight(x0 + before, z) : data.GetHeight(x, z0 + before);
                float b = alongX ? data.GetHeight(x0 + after, z) : data.GetHeight(x, z0 + after);
                return a + (b - a) * t;
            }
        }

        /// <summary>
        /// How far from <paramref name="from"/> to <paramref name="to"/> (0 to 1, both in the terrain's own space) the line
        /// first goes down through the ground, not where holes are cut; null if it doesn't.
        /// </summary>
        public static float? Raycast(TerrainData data, Vector3 from, Vector3 to)
        {
            (float low, float high) = data.HeightRange();
            Vector3 min = new(0f, low - 0.01f, 0f), max = new(data.Size.X, high + 0.01f, data.Size.Y);
            if (Clip(from, to, min, max) is not (float enter, float leave)) return null;

            Vector3 delta = to - from;
            float flat = new Vector2(delta.X, delta.Z).Length() * (leave - enter);
            float step = MathF.Min(data.Spacing.X, data.Spacing.Y) * 0.5f;
            int steps = Math.Max((int)MathF.Ceiling(flat / step), 1);

            float previous = enter, previousAbove = Above(enter);
            for (int s = 1; s <= steps; s++)
            {
                float t = enter + (leave - enter) * s / steps;
                float above = Above(t);
                if (previousAbove >= 0f && above < 0f)
                {
                    // Gone down through it between the two: halve the gap until it's found closely.
                    float a = previous, b = t;
                    for (int i = 0; i < 24; i++)
                    {
                        float middle = (a + b) * 0.5f;
                        if (Above(middle) >= 0f) a = middle;
                        else b = middle;
                    }

                    Vector3 hit = from + delta * b;
                    int x = (int)MathF.Floor(hit.X / data.Spacing.X), z = (int)MathF.Floor(hit.Z / data.Spacing.Y);
                    if (!data.IsHole(Math.Min(x, data.Resolution - 2), Math.Min(z, data.Resolution - 2))) return b;
                }

                previous = t;
                previousAbove = above;
            }

            return null;

            float Above(float t)
            {
                Vector3 point = from + delta * t;
                return point.Y - data.HeightAt(point.X, point.Z);
            }
        }

        /// <summary>Where along the line from <paramref name="from"/> to <paramref name="to"/> (0 to 1) it's inside the box; null if it never is.</summary>
        private static (float Enter, float Leave)? Clip(Vector3 from, Vector3 to, Vector3 min, Vector3 max)
        {
            float enter = 0f, leave = 1f;
            Vector3 delta = to - from;
            for (int axis = 0; axis < 3; axis++)
            {
                float start = from[axis], change = delta[axis];
                if (MathF.Abs(change) < 1e-9f)
                {
                    if (start < min[axis] || start > max[axis]) return null;
                    continue;
                }

                float a = (min[axis] - start) / change, b = (max[axis] - start) / change;
                if (a > b) (a, b) = (b, a);
                enter = MathF.Max(enter, a);
                leave = MathF.Min(leave, b);
                if (enter > leave) return null;
            }

            return (enter, leave);
        }
    }
}
