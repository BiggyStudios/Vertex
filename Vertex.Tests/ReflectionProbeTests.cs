using System.Numerics;

using Vertex.Rendering;

namespace Vertex.Tests
{
    /// <summary>Reflection probes: when their pictures are taken, of what, and what the views get to reflect.</summary>
    public class ReflectionProbeTests : EngineTest
    {
        private readonly RendererTests.RecordingBackend _backend = new();
        private readonly Renderer _renderer;

        public ReflectionProbeTests()
        {
            _renderer = new Renderer(_backend);
            _renderer.Resize(640, 360);
            new GameObject("Camera").AddComponent<Camera>().Transform.Position = new Vector3(0f, 1f, 10f);
        }

        private void Frame(int count = 1)
        {
            for (int i = 0; i < count; i++)
            {
                Scene.Active.ApplyChanges();
                _renderer.Render(Scene.Active);
            }
        }

        private static MeshRenderer AddMesh(string name, Vector3 at, bool isStatic)
        {
            var gameObject = new GameObject(name);
            gameObject.Transform.Position = at;
            MeshRenderer renderer = gameObject.AddComponent<MeshRenderer>();
            renderer.Mesh = Primitives.Cube;
            renderer.Material = new Material(Color.White);
            renderer.Static = isStatic;
            return renderer;
        }

        private static ReflectionProbe AddProbe(Vector3 at, float size, ReflectionProbeMode mode = ReflectionProbeMode.Static)
        {
            var gameObject = new GameObject("Probe");
            gameObject.Transform.Position = at;
            ReflectionProbe probe = gameObject.AddComponent<ReflectionProbe>();
            probe.Size = new Vector3(size);
            probe.Mode = mode;
            return probe;
        }

        private static bool Shows(List<DrawCall> draws, MeshRenderer renderer) => draws.Any(d => d.Material == renderer.Material);

        [Fact]
        public void A_probe_takes_six_pictures_of_the_static_meshes_round_it_and_the_view_reflects_it()
        {
            MeshRenderer wall = AddMesh("Wall", new Vector3(0f, 0f, -3f), isStatic: true);
            MeshRenderer crate = AddMesh("Crate", new Vector3(0f, 0f, 3f), isStatic: false);
            AddProbe(Vector3.Zero, 10f);

            Frame();

            Assert.Equal([0, 1, 2, 3, 4, 5], _backend.ProbeFaces.Select(f => f.Face));
            for (int face = 0; face < 6; face++) Assert.Equal(ReflectionProbes.Faces[face].Forward, _backend.ProbeFaces[face].Forward, new VectorClose());
            Assert.True(Shows(_backend.ProbeFaces[4].Draws, wall), "The wall is ahead, down -Z.");
            Assert.DoesNotContain(_backend.ProbeFaces, f => Shows(f.Draws, crate));

            ReflectionProbeData seen = Assert.Single(_backend.LastProbes);
            Assert.Equal((new Vector3(-5f), new Vector3(5f), Vector3.Zero, 0), (seen.Min, seen.Max, seen.Centre, seen.Slot));
            Assert.Equal(1, _backend.LastUniforms.ReflectionProbeCount);

            // Nothing's changed, so it isn't taken again.
            _backend.ProbeFaces.Clear();
            Frame(20);
            Assert.Empty(_backend.ProbeFaces);
        }

        [Fact]
        public void A_static_probe_is_taken_again_when_what_it_shows_changes_but_not_for_things_that_move()
        {
            MeshRenderer wall = AddMesh("Wall", new Vector3(0f, 0f, -3f), isStatic: true);
            MeshRenderer crate = AddMesh("Crate", new Vector3(0f, 0f, 3f), isStatic: false);
            var sun = new GameObject("Sun").AddComponent<Light>();
            sun.Type = LightType.Directional;
            AddProbe(Vector3.Zero, 10f);
            Frame();

            _backend.ProbeFaces.Clear();
            crate.Transform.Position += Vector3.UnitX;
            Frame(ReflectionProbes.MaxProbes + 2);
            Assert.Empty(_backend.ProbeFaces);

            // Each probe is looked over once every so many frames.
            wall.Transform.Position += Vector3.UnitX;
            Frame(ReflectionProbes.MaxProbes + 2);
            Assert.Equal(6, _backend.ProbeFaces.Count);

            _backend.ProbeFaces.Clear();
            wall.Material.Color = Color.Red;
            Frame(ReflectionProbes.MaxProbes + 2);
            Assert.Equal(6, _backend.ProbeFaces.Count);

            // The lights and sky change every probe's picture, and are noticed at once.
            _backend.ProbeFaces.Clear();
            sun.Intensity = 0.5f;
            Frame();
            Assert.Equal(6, _backend.ProbeFaces.Count);

            _backend.ProbeFaces.Clear();
            Scene.Active.Lighting.SkyColor = Color.Black;
            Frame();
            Assert.Equal(6, _backend.ProbeFaces.Count);

            _backend.ProbeFaces.Clear();
            Scene.Active.FindComponents<ReflectionProbe>().Single().Redraw();
            Frame();
            Assert.Equal(6, _backend.ProbeFaces.Count);
        }

        [Fact]
        public void A_realtime_probe_is_taken_every_frame_with_everything_in_it()
        {
            MeshRenderer crate = AddMesh("Crate", new Vector3(0f, 0f, -3f), isStatic: false);
            AddProbe(Vector3.Zero, 10f, ReflectionProbeMode.Realtime);

            Frame(3);

            Assert.Equal(18, _backend.ProbeFaces.Count);
            Assert.True(Shows(_backend.ProbeFaces[^2].Draws, crate));
        }

        [Fact]
        public void Static_probes_are_taken_one_a_frame_and_the_smallest_box_comes_first()
        {
            AddProbe(Vector3.Zero, 40f);
            AddProbe(Vector3.Zero, 4f);
            AddProbe(new Vector3(0f, 0f, 200f), 4f);

            Frame();
            Assert.Equal(6, _backend.ProbeFaces.Count);
            Assert.Single(_backend.LastProbes);

            Frame(2);
            Assert.Equal(18, _backend.ProbeFaces.Count);

            // The one behind the camera isn't in view; the small one wins where they overlap.
            Assert.Equal([4f, 40f], _backend.LastProbes.Select(p => p.Max.X - p.Min.X));
        }

        [Fact]
        public void Only_the_nearest_probes_get_pictures()
        {
            for (int i = 0; i < ReflectionProbes.MaxProbes + 4; i++) AddProbe(new Vector3(0f, 0f, 8f - i * 3f), 2f);

            Frame(ReflectionProbes.MaxProbes + 4);

            Assert.Equal(ReflectionProbes.MaxProbes * 6, _backend.ProbeFaces.Count);
            Assert.Equal(ReflectionProbes.MaxProbes, _backend.ProbeFaces.Select(f => f.Face / 6).Distinct().Count());
        }

        [Fact]
        public void A_probe_that_isnt_box_projected_tells_the_shaders_so()
        {
            ReflectionProbe probe = AddProbe(Vector3.Zero, 10f);
            probe.BoxProjection = false;
            probe.Intensity = 2f;
            probe.BlendDistance = 0.5f;

            Frame();

            var uniforms = _backend.LastUniforms;
            Assert.Equal(-2f, uniforms.ProbeCentre[0].W);
            Assert.Equal(0.5f, uniforms.ProbeMax[0].W);
            Assert.Equal(0f, uniforms.ProbeMin[0].W);
        }

        /// <summary>
        /// Each face's picture, taken as an ordinary camera sees (top row first), is where the GPU looks when the shaders
        /// look up a direction with z turned round (Vulkan's cube map rules, from the spec's table).
        /// </summary>
        [Fact]
        public void Each_face_is_where_the_shaders_look_it_up()
        {
            for (int face = 0; face < 6; face++)
            {
                (Vector3 forward, Vector3 up) = ReflectionProbes.Faces[face];
                Vector3 right = Vector3.Cross(forward, up);
                foreach ((float across, float upwards) in new[] { (0f, 0f), (0.6f, 0.2f), (-0.5f, -0.7f), (0.9f, -0.9f) })
                {
                    Vector3 d = forward + right * across + up * upwards;
                    var c = new Vector3(d.X, d.Y, -d.Z);

                    (int chosen, float sc, float tc, float ma) = Major(c);
                    Assert.Equal(face, chosen);
                    Assert.Equal((across + 1f) * 0.5f, (sc / ma + 1f) * 0.5f, 1e-5f);
                    Assert.Equal((1f - upwards) * 0.5f, (tc / ma + 1f) * 0.5f, 1e-5f);
                }
            }

            static (int Face, float Sc, float Tc, float Ma) Major(Vector3 c)
            {
                Vector3 a = Vector3.Abs(c);
                if (a.X >= a.Y && a.X >= a.Z) return c.X > 0f ? (0, -c.Z, -c.Y, a.X) : (1, c.Z, -c.Y, a.X);
                if (a.Y >= a.Z) return c.Y > 0f ? (2, c.X, c.Z, a.Y) : (3, c.X, -c.Z, a.Y);
                return c.Z > 0f ? (4, c.X, -c.Y, a.Z) : (5, -c.X, -c.Y, a.Z);
            }
        }

        private sealed class VectorClose : IEqualityComparer<Vector3>
        {
            public bool Equals(Vector3 a, Vector3 b) => Vector3.Distance(a, b) < 1e-4f;
            public int GetHashCode(Vector3 v) => 0;
        }
    }
}
