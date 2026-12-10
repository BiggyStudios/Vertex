using System.Numerics;

using Vertex.Rendering;
using Vertex.UI;

namespace Vertex
{
    /// <summary>
    /// Lines drawn in the world while a game runs, to see what code is doing: where a shot went, which way something
    /// looks, the path it means to take. They're drawn over the game's picture (in front of everything) and over the
    /// editor's scene view while playing, and in debug builds (Build Game with Debug Build ticked). Other built games
    /// leave them out and the calls cost nothing.
    /// <code>
    /// if (GameObject.Scene.Physics.Raycast(eye, forward, 50f, out RaycastHit hit)) Debug.DrawLine(eye, hit.Point, Color.Red, 0.5f);
    /// Debug.DrawRay(Transform.Position, Velocity, Color.Green);
    /// </code>
    /// </summary>
    public static class Debug
    {
        // A game drawing a line every frame for a long time mustn't use up the memory.
        private const int MaxLines = 100_000;

        private static readonly List<(WorldLine Line, float Until)> _lines = new();

        /// <summary>
        /// Whether lines are kept and drawn: on in the editor, in debug builds and when a game's run from its code; off in
        /// other built games. A game can turn them off (or on) itself.
        /// </summary>
        public static bool ShowLines { get; set; } = true;

        /// <summary>A white line from <paramref name="from"/> to <paramref name="to"/>, for this frame.</summary>
        public static void DrawLine(Vector3 from, Vector3 to) => DrawLine(from, to, Color.White);

        /// <summary>
        /// A line from <paramref name="from"/> to <paramref name="to"/>, kept for <paramref name="seconds"/> (real time,
        /// so a paused game still shows it); 0 draws it for this frame only.
        /// </summary>
        public static void DrawLine(Vector3 from, Vector3 to, Color color, float seconds = 0f)
        {
            if (!ShowLines || _lines.Count >= MaxLines) return;
            _lines.Add((new WorldLine(from, to, color), Time.UnscaledTotalTime + MathF.Max(seconds, 0f)));
        }

        /// <summary>A white line from <paramref name="from"/> along <paramref name="direction"/> (its length is the line's), for this frame.</summary>
        public static void DrawRay(Vector3 from, Vector3 direction) => DrawLine(from, from + direction, Color.White);

        /// <summary>A line from <paramref name="from"/> along <paramref name="direction"/>, kept for <paramref name="seconds"/>.</summary>
        public static void DrawRay(Vector3 from, Vector3 direction, Color color, float seconds = 0f) => DrawLine(from, from + direction, color, seconds);

        /// <summary>The lines to draw now.</summary>
        internal static IEnumerable<WorldLine> Lines => _lines.Select(line => line.Line);

        internal static int Count => _lines.Count;

        /// <summary>
        /// Drops the lines whose time is up, at the start of a frame: one for "this frame" stays until the next, so the
        /// game's picture and the editor's scene view both see it, whichever is drawn first.
        /// </summary>
        internal static void NewFrame()
        {
            float now = Time.UnscaledTotalTime;
            if (_lines.Count > 0) _lines.RemoveAll(line => line.Until < now);
        }

        /// <summary>Forgets every line (play mode's Stop, tests).</summary>
        internal static void Clear() => _lines.Clear();

        /// <summary>Draws the lines over the 2D layer as <paramref name="camera"/> sees them, on a screen <paramref name="size"/> big.</summary>
        internal static void DrawOver(Camera camera, Vector2 size)
        {
            if (!ShowLines || _lines.Count == 0 || size.X <= 0f || size.Y <= 0f) return;

            Matrix4x4 viewProjection = camera.ViewMatrix * camera.GetProjectionMatrix(size.X / size.Y);
            foreach ((WorldLine line, _) in _lines)
            {
                if (OnScreen(line.From, line.To, viewProjection, size) is (Vector2 a, Vector2 b)) Canvas.DrawLine(a, b, 1.5f, line.Color);
            }
        }

        /// <summary>Where a line shows on a screen <paramref name="size"/> big, cut short where it passes behind the eye; null if it's all behind.</summary>
        internal static (Vector2 From, Vector2 To)? OnScreen(Vector3 from, Vector3 to, Matrix4x4 viewProjection, Vector2 size)
        {
            const float near = 0.01f;
            Vector4 a = Vector4.Transform(new Vector4(from, 1f), viewProjection);
            Vector4 b = Vector4.Transform(new Vector4(to, 1f), viewProjection);
            if (a.W < near && b.W < near) return null;

            if (a.W < near) a = Vector4.Lerp(a, b, (near - a.W) / (b.W - a.W));
            else if (b.W < near) b = Vector4.Lerp(b, a, (near - b.W) / (a.W - b.W));
            return (Point(a, size), Point(b, size));
        }

        private static Vector2 Point(Vector4 clip, Vector2 size)
        {
            var device = new Vector2(clip.X, clip.Y) / clip.W;
            return new Vector2((device.X + 1f) * 0.5f * size.X, (1f - device.Y) * 0.5f * size.Y);
        }
    }
}
