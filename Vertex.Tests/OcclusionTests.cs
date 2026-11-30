using System.Numerics;

using Vertex.Rendering;

namespace Vertex.Tests
{
    public class OcclusionTests : EngineTest
    {
        private readonly RendererTests.RecordingBackend _backend = new();
        private readonly Renderer _renderer;
        private readonly Material _wallMaterial = new(Color.Gray), _boxMaterial = new(Color.Red);
        private readonly Camera _camera;

        public OcclusionTests()
        {
            _renderer = new Renderer(_backend);
            _renderer.Resize(640, 360);
            var eye = new GameObject("Camera");
            eye.Transform.Position = new Vector3(0f, 1f, 10f);
            _camera = eye.AddComponent<Camera>();
            _camera.OcclusionCulling = true;
        }

        private MeshRenderer Box(string name, Vector3 position, Vector3 size, Material material, bool isStatic = false, Mesh? mesh = null)
        {
            var box = new GameObject(name);
            box.Transform.Position = position;
            box.Transform.Scale = size;
            MeshRenderer renderer = box.AddComponent<MeshRenderer>();
            renderer.Mesh = mesh ?? Primitives.Cube;
            renderer.Material = material;
            renderer.Static = isStatic;
            return renderer;
        }

        private List<string> Drawn()
        {
            Scene.Active.Update();
            _renderer.Render(Scene.Active);
            return _backend.LastDraws.Select(d => d.Material == _wallMaterial ? "wall" : "box").ToList();
        }

        [Fact]
        public void Whats_wholly_behind_a_big_static_mesh_isnt_drawn()
        {
            Box("Wall", new Vector3(0f, 1f, 0f), new Vector3(12f, 8f, 0.3f), _wallMaterial, isStatic: true);
            Box("Crate", new Vector3(0f, 1f, -5f), new Vector3(1f), _boxMaterial);

            Assert.Equal(["wall"], Drawn());
            Assert.Equal(1, _renderer.Stats.OccludedDrawCalls);
        }

        [Fact]
        public void Something_peeking_past_the_edge_is_drawn()
        {
            Box("Wall", new Vector3(0f, 1f, 0f), new Vector3(6f, 8f, 0.3f), _wallMaterial, isStatic: true);
            // Its right side reaches past the wall's edge, seen from the camera.
            Box("Crate", new Vector3(4.6f, 1f, -5f), new Vector3(1f), _boxMaterial);

            Assert.Equal(["box", "wall"], Drawn().Order());
        }

        [Fact]
        public void A_wall_of_two_triangles_hides_across_its_middle()
        {
            // A plane stood up: two triangles sharing a diagonal, which mustn't leave a gap.
            var plane = Box("Wall", new Vector3(0f, 1f, 0f), new Vector3(12f, 1f, 8f), _wallMaterial, isStatic: true, mesh: Primitives.Plane);
            plane.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2f);
            plane.Material.DoubleSided = true;
            foreach (float x in new[] { -3f, -1f, 0f, 1f, 3f }) Box("Crate", new Vector3(x, 1f + x * 0.5f, -4f), new Vector3(0.5f), _boxMaterial);

            Assert.Equal(["wall"], Drawn());
        }

        [Fact]
        public void Only_static_meshes_hide_things_and_a_camera_can_turn_it_off()
        {
            MeshRenderer wall = Box("Wall", new Vector3(0f, 1f, 0f), new Vector3(12f, 8f, 0.3f), _wallMaterial);
            Box("Crate", new Vector3(0f, 1f, -5f), new Vector3(1f), _boxMaterial);
            Assert.Equal(2, Drawn().Count);

            wall.Static = true;
            Assert.Single(Drawn());

            _camera.OcclusionCulling = false;
            Assert.Equal(2, Drawn().Count);
        }

        [Fact]
        public void See_through_walls_hide_nothing()
        {
            _wallMaterial.Transparency = Transparency.Glass;
            Box("Window", new Vector3(0f, 1f, 0f), new Vector3(12f, 8f, 0.3f), _wallMaterial, isStatic: true);
            Box("Crate", new Vector3(0f, 1f, -5f), new Vector3(1f), _boxMaterial);
            Assert.Equal(2, Drawn().Count);
        }

        [Fact]
        public void Things_hidden_from_the_camera_still_cast_shadows()
        {
            new GameObject("Sun").AddComponent<Light>().Type = LightType.Directional;
            Box("Wall", new Vector3(0f, 1f, 0f), new Vector3(12f, 8f, 0.3f), _wallMaterial, isStatic: true);
            Box("Crate", new Vector3(0f, 1f, -5f), new Vector3(1f), _boxMaterial);

            Assert.Equal(["wall"], Drawn());
            Assert.Contains(_backend.LastShadowCasters.SelectMany(c => c), d => d.Material == _boxMaterial);
        }

        [Fact]
        public void Whats_in_front_of_the_wall_or_round_the_camera_is_drawn()
        {
            Box("Wall", new Vector3(0f, 1f, 0f), new Vector3(12f, 8f, 0.3f), _wallMaterial, isStatic: true);
            Box("In front", new Vector3(0f, 1f, 4f), new Vector3(1f), _boxMaterial);
            Box("Round the camera", new Vector3(0f, 1f, 10f), new Vector3(3f), _boxMaterial);
            Assert.Equal(3, Drawn().Count);
        }

        [Fact]
        public void The_occlusion_picture_hides_boxes_only_where_every_pixel_is_covered_nearer()
        {
            var buffer = new OcclusionBuffer();
            Matrix4x4 view = Matrix4x4.CreateLookAt(Vector3.Zero, -Vector3.UnitZ, Vector3.UnitY);
            Matrix4x4 projection = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 3f, 16f / 9f, 0.1f, 100f);
            buffer.Begin(view, projection, 16f / 9f, 0.1f);
            // A wall 4 wide and 4 tall, 5 away.
            var wall = Matrix4x4.CreateScale(4f, 4f, 0.1f) * Matrix4x4.CreateTranslation(0f, 0f, -5f);
            buffer.Draw(Primitives.Cube, wall);
            buffer.Finish();

            Assert.True(buffer.Hidden(new Vector3(0f, 0f, -10f), new Vector3(0.5f)));
            Assert.False(buffer.Hidden(new Vector3(0f, 0f, -3f), new Vector3(0.5f)));
            Assert.False(buffer.Hidden(new Vector3(0f, 0f, -5.5f), new Vector3(0.5f, 0.5f, 0.6f)));
            Assert.False(buffer.Hidden(new Vector3(5f, 0f, -10f), new Vector3(0.5f)));
            Assert.False(buffer.Hidden(new Vector3(0f, 0f, 1f), new Vector3(0.5f)));
        }
    }
}
