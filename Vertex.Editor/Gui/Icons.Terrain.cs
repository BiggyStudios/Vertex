using System.Numerics;

using Vertex.UI;

namespace Vertex.Editor.Gui
{
    // The terrain's icon, its collider's, and its tools' (see TerrainTools).
    public static partial class Icons
    {
        /// <summary>The skyline of two hills, a big one behind a small one.</summary>
        private static void Hills(Vector2 centre, float size, Color color, float thickness, bool dashed = false)
        {
            float s = size;
            Span<Vector2> line =
            [
                centre + new Vector2(-0.42f * s, 0.26f * s),
                centre + new Vector2(-0.2f * s, -0.02f * s),
                centre + new Vector2(-0.08f * s, 0.08f * s),
                centre + new Vector2(0.1f * s, -0.24f * s),
                centre + new Vector2(0.42f * s, 0.26f * s)
            ];
            if (dashed)
            {
                // Each stretch in two, every other piece drawn, as the colliders' are.
                Span<Vector2> pieces = stackalloc Vector2[line.Length * 2 - 1];
                for (int i = 0; i < line.Length; i++)
                {
                    pieces[i * 2] = line[i];
                    if (i + 1 < line.Length) pieces[i * 2 + 1] = (line[i] + line[i + 1]) * 0.5f;
                }

                Dashed(pieces, color, thickness, closed: false);
            }
            else
            {
                for (int i = 0; i + 1 < line.Length; i++) Ui.Line(line[i], line[i + 1], color, thickness);
            }
        }

        /// <summary>Hills on the ground: a terrain.</summary>
        public static void Terrain(Vector2 centre, float size, Color color)
        {
            Hills(centre, size, color, 1.4f);
            Ui.Line(centre + new Vector2(-0.42f * size, 0.3f * size), centre + new Vector2(0.42f * size, 0.3f * size), color.WithAlpha(0.6f), 1.1f);
        }

        /// <summary>The hills dashed: a terrain's collider.</summary>
        public static void TerrainCollider(Vector2 centre, float size, Color color) => Hills(centre, size, color, 1.3f, dashed: true);

        /// <summary>A hill with an arrow rising from its top: raising and lowering ground.</summary>
        public static void TerrainRaise(Vector2 centre, float size, Color color)
        {
            float s = size;
            Ui.Line(centre + new Vector2(-0.42f * s, 0.32f * s), centre + new Vector2(-0.05f * s, 0.02f * s), color, 1.4f);
            Ui.Line(centre + new Vector2(-0.05f * s, 0.02f * s), centre + new Vector2(0.42f * s, 0.32f * s), color, 1.4f);
            Vector2 tip = centre + new Vector2(-0.05f * s, -0.4f * s);
            Ui.Line(centre + new Vector2(-0.05f * s, -0.1f * s), tip, color, 1.4f);
            Ui.Line(tip, tip + new Vector2(-0.13f * s, 0.13f * s), color, 1.4f);
            Ui.Line(tip, tip + new Vector2(0.13f * s, 0.13f * s), color, 1.4f);
        }

        /// <summary>A hill with its top cut flat: flattening ground to a height.</summary>
        public static void TerrainFlatten(Vector2 centre, float size, Color color)
        {
            float s = size;
            Span<Vector2> line =
            [
                centre + new Vector2(-0.44f * s, 0.28f * s),
                centre + new Vector2(-0.18f * s, -0.12f * s),
                centre + new Vector2(0.18f * s, -0.12f * s),
                centre + new Vector2(0.44f * s, 0.28f * s)
            ];
            for (int i = 0; i + 1 < line.Length; i++) Ui.Line(line[i], line[i + 1], color, 1.4f);
            Ui.Line(centre + new Vector2(-0.36f * s, -0.3f * s), centre + new Vector2(0.36f * s, -0.3f * s), color.WithAlpha(0.6f), 1.1f);
        }

        /// <summary>A gentle wave: smoothing ground.</summary>
        public static void TerrainSmooth(Vector2 centre, float size, Color color)
        {
            Vector2 previous = default;
            for (int i = 0; i <= 16; i++)
            {
                float t = i / 16f;
                var point = new Vector2(centre.X + (t - 0.5f) * size * 0.86f, centre.Y + MathF.Sin(t * MathF.Tau) * size * 0.14f);
                if (i > 0) Ui.Line(previous, point, color, 1.4f);
                previous = point;
            }

            Ui.Line(centre + new Vector2(-0.43f * size, 0.3f * size), centre + new Vector2(0.43f * size, 0.3f * size), color.WithAlpha(0.6f), 1.1f);
        }

        /// <summary>A paintbrush: painting a terrain's layers.</summary>
        public static void TerrainPaint(Vector2 centre, float size, Color color)
        {
            float s = size;
            // The handle, slanting up to the right, and the bristles' rounded tip at the bottom left.
            Ui.Line(centre + new Vector2(0.36f * s, -0.38f * s), centre + new Vector2(0.02f * s, -0.04f * s), color, 1.6f);
            Vector2 a = centre + new Vector2(-0.04f * s, -0.12f * s), b = centre + new Vector2(0.1f * s, 0.02f * s);
            Vector2 tip = centre + new Vector2(-0.3f * s, 0.3f * s);
            Canvas.DrawTriangle(a, b, tip, Ui.Fade(color));
            Ui.Circle(centre + new Vector2(-0.2f * s, 0.2f * s), s * 0.1f, color);
        }

        /// <summary>The ground with a dark hole in it: cutting holes in a terrain.</summary>
        public static void TerrainHoles(Vector2 centre, float size, Color color)
        {
            float s = size;
            Span<Vector2> round = stackalloc Vector2[16];
            Ellipse(round, centre + new Vector2(0f, 0.06f * s), 0.22f * s, 0.12f * s);
            for (int i = 0; i < round.Length; i++) Ui.Line(round[i], round[(i + 1) % round.Length], color, 1.3f);
            Ui.Line(centre + new Vector2(-0.44f * s, 0.06f * s), centre + new Vector2(-0.24f * s, 0.06f * s), color, 1.3f);
            Ui.Line(centre + new Vector2(0.24f * s, 0.06f * s), centre + new Vector2(0.44f * s, 0.06f * s), color, 1.3f);
            Ui.Line(centre + new Vector2(-0.14f * s, 0.12f * s), centre + new Vector2(-0.1f * s, 0.34f * s), color.WithAlpha(0.6f), 1.1f);
            Ui.Line(centre + new Vector2(0.14f * s, 0.12f * s), centre + new Vector2(0.1f * s, 0.34f * s), color.WithAlpha(0.6f), 1.1f);
        }
    }
}
