using System.Collections.Concurrent;
using System.Numerics;
using System.Reflection;

namespace Vertex
{
    /// <summary>
    /// Lines drawn over the editor's scene view to show what a component does: how far it reaches, where it aims, the
    /// box it fills. Call these from a component's <see cref="Component.OnDrawGizmos"/> (drawn always) or
    /// <see cref="Component.OnDrawGizmosSelected"/> (drawn while it or an object above it is selected). They're only seen
    /// in the editor, so they cost a game nothing.
    /// <code>
    /// protected override void OnDrawGizmosSelected()
    /// {
    ///     Gizmos.Color = Color.Yellow;
    ///     Gizmos.DrawWireSphere(Transform.Position, HearingRange);
    ///     Gizmos.DrawRay(Transform.Position, Transform.Forward * 2f);
    /// }
    /// </code>
    /// </summary>
    public static class Gizmos
    {
        private const int CircleSegments = 32;

        private static readonly List<WorldLine> _lines = new();
        private static readonly ConcurrentDictionary<(Type, bool), bool> _draws = new();
        private static readonly HashSet<string> _failures = new();
        private static Vector3 _eye;

        /// <summary>The colour of the lines drawn next. Back to white for each component's turn.</summary>
        public static Color Color { get; set; } = Color.White;

        /// <summary>
        /// Moves, turns and scales what's drawn next: set it to <c>Transform.WorldMatrix</c> to draw in the object's own
        /// space. Back to none (the identity) for each component's turn.
        /// </summary>
        public static Matrix4x4 Matrix { get; set; } = Matrix4x4.Identity;

        /// <summary>A line from <paramref name="from"/> to <paramref name="to"/>.</summary>
        public static void DrawLine(Vector3 from, Vector3 to) => Add(Place(from), Place(to));

        /// <summary>A line from <paramref name="from"/> along <paramref name="direction"/> (its length is the line's).</summary>
        public static void DrawRay(Vector3 from, Vector3 direction) => DrawLine(from, from + direction);

        /// <summary>A box's edges, <paramref name="size"/> across, round <paramref name="center"/>.</summary>
        public static void DrawWireCube(Vector3 center, Vector3 size)
        {
            Vector3 half = size * 0.5f;
            Span<Vector3> corners = stackalloc Vector3[8];
            for (int i = 0; i < 8; i++)
            {
                var corner = new Vector3((i & 1) == 0 ? -half.X : half.X, (i & 2) == 0 ? -half.Y : half.Y, (i & 4) == 0 ? -half.Z : half.Z);
                corners[i] = Place(center + corner);
            }

            // Each corner joins the ones that differ from it in one axis.
            for (int i = 0; i < 8; i++)
            {
                for (int bit = 1; bit < 8; bit <<= 1)
                {
                    if ((i & bit) == 0) Add(corners[i], corners[i | bit]);
                }
            }
        }

        /// <summary>
        /// A ball of <paramref name="radius"/> round <paramref name="center"/>: a ring round each axis, and its outline as
        /// the scene view's camera sees it, so it reads as round from anywhere.
        /// </summary>
        public static void DrawWireSphere(Vector3 center, float radius)
        {
            Circle(center, Vector3.UnitX, Vector3.UnitY, radius, placed: false);
            Circle(center, Vector3.UnitY, Vector3.UnitZ, radius, placed: false);
            Circle(center, Vector3.UnitZ, Vector3.UnitX, radius, placed: false);

            // The outline, in the world: the ball's edge as seen from the eye.
            Vector3 middle = Place(center);
            float scale = MathF.Max(new Vector3(Matrix.M11, Matrix.M12, Matrix.M13).Length(),
                MathF.Max(new Vector3(Matrix.M21, Matrix.M22, Matrix.M23).Length(), new Vector3(Matrix.M31, Matrix.M32, Matrix.M33).Length()));
            float worldRadius = radius * scale;
            Vector3 toEye = _eye - middle;
            float distance = toEye.Length();
            if (distance <= worldRadius || distance < 1e-5f) return;

            Vector3 facing = toEye / distance;
            Vector3 side = Vector3.Normalize(Vector3.Cross(facing, MathF.Abs(facing.Y) < 0.99f ? Vector3.UnitY : Vector3.UnitX));
            Vector3 up = Vector3.Cross(side, facing);

            // Where the lines from the eye just touch the ball: a circle nearer the eye, a little smaller.
            float along = worldRadius * worldRadius / distance;
            float ring = MathF.Sqrt(worldRadius * worldRadius - along * along);
            Circle(middle + facing * along, side, up, ring, placed: true);
        }

        private static void Circle(Vector3 center, Vector3 right, Vector3 up, float radius, bool placed)
        {
            Vector3 previous = default;
            for (int i = 0; i <= CircleSegments; i++)
            {
                float angle = i * MathF.Tau / CircleSegments;
                Vector3 point = center + (right * MathF.Cos(angle) + up * MathF.Sin(angle)) * radius;
                if (!placed) point = Place(point);
                if (i > 0) Add(previous, point);
                previous = point;
            }
        }

        private static Vector3 Place(Vector3 point) => Matrix.IsIdentity ? point : Vector3.Transform(point, Matrix);

        private static void Add(Vector3 from, Vector3 to) => _lines.Add(new WorldLine(from, to, Color));

        // ---------------------------------------------------------------- Asked for by the editor

        /// <summary>
        /// Runs <see cref="Component.OnDrawGizmos"/> on every enabled component of the scene's active objects, and
        /// <see cref="Component.OnDrawGizmosSelected"/> on those of <paramref name="selected"/> and the objects under
        /// them, and gives back the lines they drew. <paramref name="eye"/> is where the scene's seen from (for the
        /// outlines of balls). One that throws is logged once and left out.
        /// </summary>
        internal static IReadOnlyList<WorldLine> Collect(Scene scene, IEnumerable<GameObject> selected, Vector3 eye)
        {
            _lines.Clear();
            _eye = eye;

            var chosen = new HashSet<GameObject>(selected);
            foreach (GameObject gameObject in scene.GameObjects)
            {
                if (!gameObject.ActiveInHierarchy) continue;

                bool isSelected = false;
                if (chosen.Count > 0)
                {
                    for (GameObject? above = gameObject; above != null; above = above.Transform.Parent?.GameObject)
                    {
                        if (chosen.Contains(above))
                        {
                            isSelected = true;
                            break;
                        }
                    }
                }

                foreach (Component component in gameObject.Components)
                {
                    if (!component.Enabled) continue;
                    if (Draws(component.GetType(), selectedOnly: false)) Run(component, selectedOnly: false);
                    if (isSelected && Draws(component.GetType(), selectedOnly: true)) Run(component, selectedOnly: true);
                }
            }

            Color = Color.White;
            Matrix = Matrix4x4.Identity;
            return _lines;
        }

        private static void Run(Component component, bool selectedOnly)
        {
            Color = Color.White;
            Matrix = Matrix4x4.Identity;
            try
            {
                if (selectedOnly) component.OnDrawGizmosSelected();
                else component.OnDrawGizmos();
            }
            catch (Exception exception)
            {
                string what = $"{component.GetType().Name}.{(selectedOnly ? nameof(Component.OnDrawGizmosSelected) : nameof(Component.OnDrawGizmos))}";
                if (_failures.Add(what + exception.Message)) Log.Error($"{what} on {component.GameObject.Name} failed: {exception.Message}");
            }
        }

        /// <summary>Whether <paramref name="type"/> has its own OnDrawGizmos (or OnDrawGizmosSelected), so others aren't called for nothing.</summary>
        private static bool Draws(Type type, bool selectedOnly) => _draws.GetOrAdd((type, selectedOnly), static key =>
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            string name = key.Item2 ? nameof(Component.OnDrawGizmosSelected) : nameof(Component.OnDrawGizmos);
            return key.Item1.GetMethod(name, flags, Type.EmptyTypes)?.DeclaringType != typeof(Component);
        });
    }

    /// <summary>A coloured line in the world: a gizmo's, or one from <see cref="Debug.DrawLine(Vector3, Vector3, Color, float)"/>.</summary>
    internal readonly record struct WorldLine(Vector3 From, Vector3 To, Color Color);
}
