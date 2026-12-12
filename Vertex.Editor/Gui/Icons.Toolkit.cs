using System.Numerics;

using Vertex.UI;

namespace Vertex.Editor.Gui
{
    // The 2D toolkit's icons (tilemaps, their tools, 2D lights, one-way platforms) and the splines'.
    public static partial class Icons
    {
        /// <summary>A grid of tiles, some filled: a tilemap.</summary>
        public static void Tilemap(Vector2 centre, float size, Color color)
        {
            float cell = size * 0.24f;
            var corner = centre - new Vector2(cell * 1.5f);
            for (int y = 0; y < 3; y++)
            {
                for (int x = 0; x < 3; x++)
                {
                    var rect = new Rect(corner.X + x * cell + 0.8f, corner.Y + y * cell + 0.8f, cell - 1.6f, cell - 1.6f);
                    // The bottom row and a step on the left filled, as ground is painted.
                    if (y == 2 || (y == 1 && x == 0)) Ui.Rect(rect, color, 1.5f);
                    else Ui.Outline(rect, color.WithAlpha(0.55f), 1.5f, 1f);
                }
            }
        }

        /// <summary>A step of tiles outlined in dashes: a tilemap's collider.</summary>
        public static void TilemapCollider2D(Vector2 centre, float size, Color color)
        {
            float s = size;
            Span<Vector2> corners =
            [
                centre + new Vector2(-0.38f * s, 0.32f * s), centre + new Vector2(-0.38f * s, -0.32f * s),
                centre + new Vector2(-0.08f * s, -0.32f * s), centre + new Vector2(-0.08f * s, -0.04f * s),
                centre + new Vector2(0.38f * s, -0.04f * s), centre + new Vector2(0.38f * s, 0.32f * s)
            ];

            // Each side in two, so every side shows a dash and a gap, as the other colliders' do.
            Span<Vector2> outline = stackalloc Vector2[corners.Length * 2];
            for (int i = 0; i < corners.Length; i++)
            {
                outline[i * 2] = corners[i];
                outline[i * 2 + 1] = (corners[i] + corners[(i + 1) % corners.Length]) * 0.5f;
            }

            Dashed(outline, color, 1.3f, closed: true);
        }

        /// <summary>A lamp's glow on a flat card: a 2D light.</summary>
        public static void Light2D(Vector2 centre, float size, Color color)
        {
            Vector2 middle = centre + new Vector2(0f, -size * 0.06f);
            Ui.Circle(middle, size * 0.12f, color);
            for (int i = 0; i < 6; i++)
            {
                float a = MathF.PI + i * MathF.PI / 5f;
                var direction = new Vector2(MathF.Cos(a), MathF.Sin(a));
                Ui.Line(middle + direction * size * 0.2f, middle + direction * size * 0.32f, color, 1.2f);
            }

            Ui.Line(centre + new Vector2(-size * 0.4f, size * 0.3f), centre + new Vector2(size * 0.4f, size * 0.3f), color.WithAlpha(0.6f), 1.2f);
            Ui.Line(centre + new Vector2(-size * 0.2f, size * 0.12f), centre + new Vector2(size * 0.2f, size * 0.12f), color.WithAlpha(0.35f), 1f);
        }

        /// <summary>A ledge with an arrow passing up through it: a one-way platform.</summary>
        public static void OneWayPlatform(Vector2 centre, float size, Color color)
        {
            float s = size;
            Ui.Rect(new Rect(centre.X - 0.4f * s, centre.Y - 0.02f * s, 0.8f * s, 0.1f * s), color, 1f);
            Vector2 tip = centre + new Vector2(0f, -0.38f * s);
            Ui.Line(centre + new Vector2(0f, 0.38f * s), centre + new Vector2(0f, 0.16f * s), color.WithAlpha(0.6f), 1.3f);
            Ui.Line(centre + new Vector2(0f, -0.08f * s), tip, color, 1.3f);
            Ui.Line(tip, tip + new Vector2(-0.12f * s, 0.12f * s), color, 1.3f);
            Ui.Line(tip, tip + new Vector2(0.12f * s, 0.12f * s), color, 1.3f);
        }

        /// <summary>An eraser, slanted: taking tiles away.</summary>
        public static void TileErase(Vector2 centre, float size, Color color)
        {
            float s = size;
            Vector2 along = Vector2.Normalize(new Vector2(1f, -1f)), across = new(along.Y, -along.X);
            Vector2 a = centre - along * 0.3f * s - across * 0.13f * s, b = centre + along * 0.3f * s - across * 0.13f * s;
            Vector2 c = centre + along * 0.3f * s + across * 0.13f * s, d = centre - along * 0.3f * s + across * 0.13f * s;
            Ui.Line(a, b, color, 1.3f);
            Ui.Line(b, c, color, 1.3f);
            Ui.Line(c, d, color, 1.3f);
            Ui.Line(d, a, color, 1.3f);
            Vector2 middleTop = centre - across * 0.13f * s, middleBottom = centre + across * 0.13f * s;
            Canvas.DrawTriangle(a, middleTop, middleBottom, Ui.Fade(color));
            Canvas.DrawTriangle(a, middleBottom, d, Ui.Fade(color));
            Ui.Line(centre + new Vector2(-0.4f * s, 0.38f * s), centre + new Vector2(0.1f * s, 0.38f * s), color.WithAlpha(0.5f), 1.1f);
        }

        /// <summary>A rectangle dragged out, filled: filling a box of tiles.</summary>
        public static void TileBox(Vector2 centre, float size, Color color)
        {
            float h = size * 0.32f;
            var rect = new Rect(centre.X - h, centre.Y - h * 0.8f, h * 2f, h * 1.6f);
            Ui.Rect(rect, color.WithAlpha(0.35f), 2f);
            Ui.Outline(rect, color, 2f, 1.3f);
            Ui.Circle(new Vector2(rect.Right, rect.Bottom), size * 0.07f, color);
        }

        /// <summary>A tipping paint pot: filling a connected area of tiles.</summary>
        public static void TileFill(Vector2 centre, float size, Color color)
        {
            float s = size;
            Vector2 a = centre + new Vector2(-0.3f * s, -0.08f * s), b = centre + new Vector2(0.02f * s, -0.38f * s);
            Vector2 c = centre + new Vector2(0.3f * s, -0.08f * s), d = centre + new Vector2(-0.02f * s, 0.22f * s);
            Ui.Line(a, b, color, 1.3f);
            Ui.Line(b, c, color, 1.3f);
            Ui.Line(c, d, color, 1.3f);
            Ui.Line(d, a, color, 1.3f);
            // Paint running out of its open side, gathering in a drop.
            Ui.Line(c, centre + new Vector2(0.34f * s, 0.18f * s), color, 1.3f);
            Ui.Circle(centre + new Vector2(0.34f * s, 0.26f * s), s * 0.08f, color);
        }

        /// <summary>An eyedropper: taking the tile under the mouse to paint with.</summary>
        public static void TilePick(Vector2 centre, float size, Color color)
        {
            float s = size;
            Vector2 tip = centre + new Vector2(-0.34f * s, 0.34f * s), neck = centre + new Vector2(0.04f * s, -0.04f * s);
            Ui.Line(tip, neck, color, 1.6f);
            Ui.Circle(centre + new Vector2(0.18f * s, -0.18f * s), s * 0.14f, color);
            Ui.Line(centre + new Vector2(-0.02f * s, -0.24f * s), centre + new Vector2(0.24f * s, 0.02f * s), color, 1.4f);
        }

        /// <summary>A curve through three points: a spline.</summary>
        public static void Spline(Vector2 centre, float size, Color color)
        {
            float s = size;
            Vector2 a = centre + new Vector2(-0.38f * s, 0.24f * s), b = centre + new Vector2(0f, -0.2f * s), c = centre + new Vector2(0.38f * s, 0.18f * s);
            SplineLine(a, b, c, color, 1.4f);
            Ui.Circle(a, s * 0.07f, color);
            Ui.Circle(b, s * 0.07f, color);
            Ui.Circle(c, s * 0.07f, color);
        }

        /// <summary>A curve with an arrow riding along it: something following a spline.</summary>
        public static void SplineFollower(Vector2 centre, float size, Color color)
        {
            float s = size;
            Vector2 a = centre + new Vector2(-0.38f * s, 0.26f * s), b = centre + new Vector2(0f, -0.14f * s), c = centre + new Vector2(0.38f * s, 0.22f * s);
            SplineLine(a, b, c, color.WithAlpha(0.55f), 1.2f);
            Vector2 at = centre + new Vector2(0.02f * s, -0.06f * s);
            Canvas.DrawTriangle(at + new Vector2(0.2f * s, 0f), at + new Vector2(-0.1f * s, -0.14f * s), at + new Vector2(-0.1f * s, 0.14f * s), Ui.Fade(color));
        }

        /// <summary>A ribbon laid along a curve: a mesh made along a spline (a road, a rail).</summary>
        public static void SplineExtrude(Vector2 centre, float size, Color color)
        {
            float s = size;
            Vector2 a = centre + new Vector2(-0.4f * s, 0.12f * s), b = centre + new Vector2(0f, -0.3f * s), c = centre + new Vector2(0.4f * s, 0.06f * s);
            var down = new Vector2(0f, 0.2f * s);
            SplineLine(a, b, c, color, 1.3f);
            SplineLine(a + down, b + down, c + down, color, 1.3f);
            for (int i = 0; i <= 4; i++)
            {
                Vector2 on = Bend(a, b, c, i / 4f);
                Ui.Line(on, on + down, color.WithAlpha(0.6f), 1f);
            }
        }

        private static Vector2 Bend(Vector2 a, Vector2 b, Vector2 c, float t) => (1f - t) * (1f - t) * a + 2f * (1f - t) * t * b + t * t * c;

        private static void SplineLine(Vector2 a, Vector2 b, Vector2 c, Color color, float thickness)
        {
            // Through b rather than towards it: the control point that does that is twice as far out.
            Vector2 control = b * 2f - (a + c) * 0.5f;
            Vector2 previous = a;
            for (int i = 1; i <= 12; i++)
            {
                Vector2 point = Bend(a, control, c, i / 12f);
                Ui.Line(previous, point, color, thickness);
                previous = point;
            }
        }
    }
}
