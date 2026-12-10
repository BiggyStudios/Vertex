using System.Numerics;

using Vertex.Rendering;
using Vertex.UI;

namespace Vertex.Tests
{
    public class GizmoTests : EngineTest
    {
        private sealed class Reach : Component
        {
            public float Range = 2f;

            protected internal override void OnDrawGizmos()
            {
                Gizmos.Color = Color.Red;
                Gizmos.DrawRay(Transform.Position, new Vector3(0f, 0f, Range));
            }

            protected internal override void OnDrawGizmosSelected()
            {
                // Each turn starts white, with no matrix, whatever the last one left.
                Assert.Equal(Color.White, Gizmos.Color);
                Assert.True(Gizmos.Matrix.IsIdentity);
                Gizmos.Matrix = Matrix4x4.CreateTranslation(Transform.Position);
                Gizmos.Color = Color.Green;
                Gizmos.DrawLine(Vector3.Zero, Vector3.UnitY);
            }
        }

        private sealed class Broken : Component
        {
            protected internal override void OnDrawGizmos() => throw new InvalidOperationException("not set up");
        }

        private sealed class Quiet : Component
        {
        }

        [Fact]
        public void Components_draw_their_gizmos_always_and_their_selected_ones_only_while_they_or_an_object_above_are_selected()
        {
            var parent = new GameObject("Parent");
            var guard = new GameObject("Guard");
            guard.Transform.Parent = parent.Transform;
            guard.Transform.Position = new Vector3(1f, 0f, 0f);
            guard.AddComponent<Reach>();
            new GameObject("Plain").AddComponent<Quiet>();
            Scene.Active.ApplyChanges();

            WorldLine ray = Assert.Single(Gizmos.Collect(Scene.Active, [], Vector3.Zero));
            Assert.Equal(new WorldLine(new Vector3(1f, 0f, 0f), new Vector3(1f, 0f, 2f), Color.Red), ray);

            // Selecting the parent counts for what's under it; the selected lines go through the matrix.
            IReadOnlyList<WorldLine> lines = Gizmos.Collect(Scene.Active, [parent], Vector3.Zero);
            Assert.Equal(2, lines.Count);
            Assert.Equal(new WorldLine(new Vector3(1f, 0f, 0f), new Vector3(1f, 1f, 0f), Color.Green), lines[1]);

            // Disabled components and switched-off objects draw nothing.
            guard.GetComponent<Reach>()!.Enabled = false;
            Assert.Empty(Gizmos.Collect(Scene.Active, [parent], Vector3.Zero));
            guard.GetComponent<Reach>()!.Enabled = true;
            parent.Active = false;
            Assert.Empty(Gizmos.Collect(Scene.Active, [parent], Vector3.Zero));
        }

        [Fact]
        public void A_gizmo_that_throws_is_logged_once_and_the_others_still_draw()
        {
            new GameObject("Broken").AddComponent<Broken>();
            new GameObject("Guard").AddComponent<Reach>();
            Scene.Active.ApplyChanges();

            var errors = new List<string>();
            void Written(LogEntry entry)
            {
                if (entry.Level == LogLevel.Error) errors.Add(entry.Message);
            }

            Log.Written += Written;
            try
            {
                Assert.Single(Gizmos.Collect(Scene.Active, [], Vector3.Zero));
                Assert.Single(Gizmos.Collect(Scene.Active, [], Vector3.Zero));
            }
            finally
            {
                Log.Written -= Written;
            }

            string error = Assert.Single(errors);
            Assert.Contains("Broken.OnDrawGizmos", error);
            Assert.Contains("not set up", error);
        }

        private sealed class Shapes : Component
        {
            public Action? Draw;

            protected internal override void OnDrawGizmos() => Draw?.Invoke();
        }

        [Fact]
        public void A_wire_cube_is_its_twelve_edges_and_a_wire_sphere_its_three_rings_and_its_outline_from_the_eye()
        {
            var shapes = new GameObject("Shapes").AddComponent<Shapes>();
            Scene.Active.ApplyChanges();

            shapes.Draw = () => Gizmos.DrawWireCube(new Vector3(0f, 1f, 0f), new Vector3(2f, 4f, 6f));
            IReadOnlyList<WorldLine> cube = Gizmos.Collect(Scene.Active, [], Vector3.Zero);
            Assert.Equal(12, cube.Count);
            foreach (WorldLine edge in cube)
            {
                // Every edge runs along one axis between two corners.
                foreach (Vector3 end in new[] { edge.From, edge.To })
                {
                    Assert.Equal(1f, MathF.Abs(end.X), 0.0001f);
                    Assert.Equal(2f, MathF.Abs(end.Y - 1f), 0.0001f);
                    Assert.Equal(3f, MathF.Abs(end.Z), 0.0001f);
                }

                Vector3 along = Vector3.Abs(edge.To - edge.From);
                Assert.Equal(1, (along.X > 0f ? 1 : 0) + (along.Y > 0f ? 1 : 0) + (along.Z > 0f ? 1 : 0));
            }

            // Scaled up by the matrix: the rings are twice as big; the outline, seen from 10 m away, is a little smaller and nearer.
            shapes.Draw = () =>
            {
                Gizmos.Matrix = Matrix4x4.CreateScale(2f);
                Gizmos.DrawWireSphere(Vector3.Zero, 1f);
            };
            IReadOnlyList<WorldLine> sphere = Gizmos.Collect(Scene.Active, [], new Vector3(0f, 0f, -10f));
            Assert.Equal(4 * 32, sphere.Count);
            foreach (WorldLine piece in sphere.Take(3 * 32)) Assert.Equal(2f, piece.From.Length(), 0.001f);
            foreach (WorldLine piece in sphere.Skip(3 * 32))
            {
                Assert.Equal(-0.4f, piece.From.Z, 0.001f);
                Assert.Equal(MathF.Sqrt(4f - 0.16f), new Vector2(piece.From.X, piece.From.Y).Length(), 0.001f);
            }
        }

        [Fact]
        public void A_debug_line_for_this_frame_lasts_until_the_next_and_one_with_seconds_until_they_are_up()
        {
            var loop = new GameLoop(new EmptyGame());
            loop.Load();
            RunFrames(loop, 1);

            Debug.DrawLine(Vector3.Zero, Vector3.One);
            Debug.DrawRay(Vector3.Zero, Vector3.UnitX, Color.Red, 0.5f);
            Assert.Equal(2, Debug.Count);

            RunFrames(loop, 1, 0.1);
            WorldLine kept = Assert.Single(Debug.Lines);
            Assert.Equal(new WorldLine(Vector3.Zero, Vector3.UnitX, Color.Red), kept);
            RunFrames(loop, 5, 0.1);
            Assert.Equal(0, Debug.Count);

            // Turned off (a built game that isn't a debug build), they're not even kept.
            Debug.ShowLines = false;
            Debug.DrawLine(Vector3.Zero, Vector3.One);
            Assert.Equal(0, Debug.Count);
        }

        private sealed class Pointer : Component
        {
            protected internal override void Update() => Debug.DrawLine(new Vector3(-1f, 0f, 5f), new Vector3(1f, 0f, 5f), new Color(0.2f, 0.7f, 0.4f));
        }

        [Fact]
        public void Debug_lines_are_drawn_over_the_game_where_the_main_camera_sees_them()
        {
            Canvas.FixedScale = 1f;
            var eye = new GameObject("Camera");
            eye.AddComponent<Camera>();
            new GameObject("Pointer").AddComponent<Pointer>();
            var loop = new GameLoop(new EmptyGame());
            loop.Load();
            RunFrames(loop, 2);

            // A level line ahead of the camera crosses the middle of the screen.
            var colour = new Vector4(0.2f, 0.7f, 0.4f, 1f);
            CanvasQuad line = Assert.Single(Canvas.ReadyQuads, quad => Vector4.Distance(quad.TopLeft.Color, colour) < 0.01f);
            Vector2 middle = (line.TopLeft.Position + line.BottomRight.Position) * 0.5f;
            Assert.Equal(640f, middle.X, 1f);
            Assert.Equal(360f, middle.Y, 2f);

            // One that passes behind the eye is cut where it does.
            Matrix4x4 viewProjection = eye.GetComponent<Camera>()!.ViewMatrix * eye.GetComponent<Camera>()!.GetProjectionMatrix(16f / 9f);
            (Vector2 From, Vector2 To)? cut = Debug.OnScreen(new Vector3(0f, -1f, 5f), new Vector3(0f, -1f, -5f), viewProjection, new Vector2(1280f, 720f));
            Assert.NotNull(cut);
            Assert.Null(Debug.OnScreen(new Vector3(0f, 0f, -1f), new Vector3(1f, 0f, -5f), viewProjection, new Vector2(1280f, 720f)));
        }
    }
}
