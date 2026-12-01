using System.Numerics;

using Vertex.Rendering;
using Vertex.Rendering.Shaders;

namespace Vertex.Tests
{
    /// <summary>Decals: which a view paints with, in what order, and what the shaders are given for each.</summary>
    public class DecalTests : EngineTest
    {
        private readonly RendererTests.RecordingBackend _backend = new();
        private readonly Renderer _renderer;
        private readonly Camera _camera;

        public DecalTests()
        {
            _renderer = new Renderer(_backend);
            _renderer.Resize(640, 360);
            _camera = new GameObject("Camera").AddComponent<Camera>();
            _camera.Transform.Position = new Vector3(0f, 1f, -10f);
        }

        private void Frame()
        {
            Scene.Active.ApplyChanges();
            _renderer.Render(Scene.Active);
        }

        private static Decal AddDecal(string name, Vector3 at, int sortingOrder = 0)
        {
            var gameObject = new GameObject(name);
            gameObject.Transform.Position = at;
            Decal decal = gameObject.AddComponent<Decal>();
            decal.SortingOrder = sortingOrder;
            return decal;
        }

        [Fact]
        public void A_decal_in_view_is_painted_with_its_box_and_the_way_it_faces()
        {
            Decal decal = AddDecal("Splat", new Vector3(1f, 0f, 0f));
            decal.Size = new Vector3(2f, 2f, 0.5f);
            decal.Transform.EulerAngles = new Vector3(90f, 0f, 0f);
            decal.Color = new Color(1f, 0f, 0f, 0.5f);
            AddDecal("Behind", new Vector3(0f, 0f, -30f));
            AddDecal("Off", Vector3.Zero).Enabled = false;
            AddDecal("Clear", Vector3.Zero).Color = new Color(1f, 1f, 1f, 0f);

            Frame();

            DecalData seen = Assert.Single(_backend.LastDecals);
            Assert.Equal(decal.Color, seen.Color);
            Assert.True(Vector3.Distance(-Vector3.UnitY, seen.Forward) < 1e-4f, $"It points down, was {seen.Forward}.");

            // The box takes its corners to the corners of -0.5 to 0.5: two wide, two deep (it's turned), half a unit high.
            Vector3 corner = Vector3.Transform(new Vector3(2f, 0.25f, -1f), seen.WorldToBox);
            Assert.True(Vector3.Distance(new Vector3(0.5f), Vector3.Abs(corner)) < 1e-4f, $"Was {corner}.");
            Assert.True(seen.Radius >= new Vector3(1f, 0.25f, -1f).Length() - 1e-4f);
        }

        [Fact]
        public void The_nearest_are_kept_then_painted_by_sorting_order_and_otherwise_as_made()
        {
            for (int i = 0; i < Decal.MaxInView + 6; i++) AddDecal($"Far {i}", new Vector3(0f, 0f, -(-20f - i)));
            Decal top = AddDecal("Top", Vector3.Zero, sortingOrder: 1);
            AddDecal("Under", Vector3.Zero);

            Frame();

            Assert.Equal(Decal.MaxInView, _backend.LastDecals.Count);
            Assert.Equal(top.Color, _backend.LastDecals[^1].Color);
            Assert.True(Vector3.Distance(_backend.LastDecals[^2].Centre, Vector3.Zero) < 1e-4f, "Under is near, and kept, just before Top.");
            Assert.DoesNotContain(_backend.LastDecals, d => d.Centre.Z > 20f + (Decal.MaxInView - 3));
        }

        [Fact]
        public void A_camera_leaves_out_decals_on_layers_it_doesnt_draw_and_draws_carry_their_layer()
        {
            Decal decal = AddDecal("Splat", Vector3.Zero);
            decal.GameObject.Layer = 6;
            var wall = new GameObject("Wall") { Layer = 3 };
            wall.AddComponent<MeshRenderer>().Mesh = Primitives.Cube;

            Frame();
            Assert.Single(_backend.LastDecals);
            Assert.Equal(3, Assert.Single(_backend.LastDraws).Layer);

            _camera.CullingMask = LayerMask.Everything.Without(6);
            Frame();
            Assert.Empty(_backend.LastDecals);
        }

        [Fact]
        public void Reflection_probes_pictures_have_no_decals()
        {
            AddDecal("Splat", Vector3.Zero);
            new GameObject("Probe").AddComponent<ReflectionProbe>();

            Frame();

            Assert.Equal(6, _backend.ProbeFaces.Count);
            Assert.Equal(0, _backend.ProbeFaceDecals);
            Assert.Single(_backend.LastDecals);
        }

        [Fact]
        public void The_shaders_get_its_ball_colour_picture_and_layers()
        {
            Decal decal = AddDecal("Splat", new Vector3(1f, 2f, -3f));
            decal.Color = new Color(0.5f, 1f, 1f, 2f);
            decal.Roughness = 0.2f;
            decal.Layers = LayerMask.Everything.Without(31);
            Frame();

            DecalConstants constants = DecalConstants.From(_backend.LastDecals[0], picture: 4);

            DecalData seen = _backend.LastDecals[0];
            Assert.Equal(new Vector4(seen.Centre, seen.Radius * seen.Radius), constants.Sphere);
            Assert.Equal(FrameUniforms.ToLinear(decal.Color), new Vector3(constants.Color.X, constants.Color.Y, constants.Color.Z));
            Assert.Equal(1f, constants.Color.W);
            Assert.Equal(0.2f, constants.Facing.W);
            Assert.Equal(4, constants.Picture);
            Assert.Equal(int.MaxValue, constants.Layers);
            Assert.Equal(128, System.Runtime.CompilerServices.Unsafe.SizeOf<DecalConstants>());
        }

        [Fact]
        public void Pictures_are_stretched_smoothly_and_shrunk_by_averaging()
        {
            // Left half black, right half white.
            byte[] pixels = new byte[4 * 2 * 4];
            for (int y = 0; y < 2; y++)
            for (int x = 0; x < 4; x++)
            {
                byte v = x < 2 ? (byte)0 : (byte)255;
                pixels[(y * 4 + x) * 4] = pixels[(y * 4 + x) * 4 + 1] = pixels[(y * 4 + x) * 4 + 2] = v;
                pixels[(y * 4 + x) * 4 + 3] = 255;
            }

            var texture = new Texture(4, 2, pixels);
            byte[] big = texture.Resampled(8);
            Assert.Equal(0, big[0]);
            Assert.Equal(255, big[7 * 4]);
            Assert.InRange(big[4 * 4], 1, 254);

            byte[] small = texture.Resampled(1);
            Assert.InRange(small[0], 120, 135);
            Assert.Equal(255, small[3]);
        }
    }
}
