using System.Numerics;

using Vertex.Rendering;

namespace Vertex.Tests
{
    public class TransparencyTests : EngineTest
    {
        private static MeshRenderer Cube(string name, Vector3 position, Material material)
        {
            var cube = new GameObject(name);
            cube.Transform.Position = position;
            MeshRenderer renderer = cube.AddComponent<MeshRenderer>();
            renderer.Mesh = Primitives.Cube;
            renderer.Material = material;
            return renderer;
        }

        [Fact]
        public void See_through_surfaces_are_drawn_after_solid_ones_furthest_first_by_sorting_order()
        {
            var backend = new RendererTests.RecordingBackend();
            var renderer = new Renderer(backend);
            renderer.Resize(640, 360);

            var glass = new Material(new Color(0.6f, 0.8f, 1f, 0.3f)) { Transparency = Transparency.Glass };
            var smoke = new Material(new Color(1f, 1f, 1f, 0.5f)) { Transparency = Transparency.Fade };
            var water = new Material(new Color(0.2f, 0.4f, 0.6f, 0.5f)) { Transparency = Transparency.Glass, SortingOrder = 1 };
            var stone = new Material(Color.Gray);
            Cube("Near glass", new Vector3(0f, 0f, -2f), glass);
            Cube("Far smoke", new Vector3(0f, 0f, 6f), smoke);
            Cube("Water", new Vector3(0f, 0f, 10f), water);
            Cube("Wall", new Vector3(0f, 0f, 12f), stone);

            var eye = new GameObject("Camera");
            eye.Transform.Position = new Vector3(0f, 0f, -8f);
            eye.AddComponent<Camera>();
            Scene.Active.Update();
            renderer.Render(Scene.Active);

            List<DrawCall> draws = backend.LastDraws;
            Assert.Equal(4, draws.Count);
            Assert.Equal(1, backend.LastFirstTransparent);
            Assert.Same(stone, draws[0].Material);
            // Far to near, but the water's higher sorting order puts it last however far it is.
            Assert.Equal([smoke, glass, water], draws.Skip(1).Select(d => d.Material));
        }

        [Fact]
        public void Additive_surfaces_cast_no_shadow_and_others_do()
        {
            var additive = new Material(new Color(0f, 1f, 1f)) { Transparency = Transparency.Additive };
            var faded = new Material(Color.White) { Transparency = Transparency.Fade };
            var backend = new RendererTests.RecordingBackend();
            var renderer = new Renderer(backend);
            renderer.Resize(640, 360);
            Cube("Hologram", Vector3.Zero, additive);
            Cube("Ghost", new Vector3(2f, 0f, 0f), faded);
            var eye = new GameObject("Camera");
            eye.Transform.Position = new Vector3(0f, 0f, -8f);
            eye.AddComponent<Camera>();
            Scene.Active.Update();
            renderer.Render(Scene.Active);

            Assert.False(backend.LastDraws.Single(d => d.Material == additive).CastShadows);
            Assert.True(backend.LastDraws.Single(d => d.Material == faded).CastShadows);
        }

        [Fact]
        public void A_materials_transparency_and_cutout_are_saved_with_it()
        {
            var material = new Material(Color.White) { Transparency = Transparency.Glass, AlphaCutoff = 0.4f, DoubleSided = true, SortingOrder = 2 };
            string json = Serialization.SceneFile.SaveMaterial(material);
            var loaded = new Material();
            Serialization.SceneFile.LoadMaterial(json, loaded);

            Assert.Equal((Transparency.Glass, 0.4f, true, 2), (loaded.Transparency, loaded.AlphaCutoff, loaded.DoubleSided, loaded.SortingOrder));
        }
    }
}
