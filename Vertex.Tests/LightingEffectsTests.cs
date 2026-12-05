using System.Numerics;

using Vertex.Rendering;

namespace Vertex.Tests
{
    /// <summary>Sky occlusion, the sun's shafts and flickering lights (see Lighting.SkyOcclusion, Lighting.SunShafts, Light.Flicker).</summary>
    public class LightingEffectsTests : EngineTest
    {
        private readonly RendererTests.RecordingBackend _backend = new();
        private readonly Renderer _renderer;
        private readonly Camera _camera;

        public LightingEffectsTests()
        {
            _renderer = new Renderer(_backend);
            _renderer.Resize(1280, 720);

            // Looking along +Z from just above the ground.
            var camera = new GameObject("Camera");
            camera.Transform.Position = new Vector3(0f, 2f, 0f);
            _camera = camera.AddComponent<Camera>();
        }

        private static MeshRenderer AddBox(string name, Vector3 position, Vector3 scale, bool still)
        {
            var box = new GameObject(name);
            box.Transform.Position = position;
            box.Transform.Scale = scale;
            MeshRenderer renderer = box.AddComponent<MeshRenderer>();
            renderer.Mesh = Primitives.Cube;
            renderer.Static = still;
            return renderer;
        }

        private static Light AddSun(Vector3 eulerAngles)
        {
            var sun = new GameObject("Sun");
            sun.Transform.EulerAngles = eulerAngles;
            return sun.AddComponent<Light>();
        }

        private void Render()
        {
            Scene.Active.Update();
            _renderer.Render(Scene.Active);
        }

        [Fact]
        public void Static_things_round_the_camera_are_seen_from_above_with_what_is_under_them_further_away()
        {
            Scene.Active.Lighting.SkyOcclusion = 0.8f;
            MeshRenderer roof = AddBox("Roof", new Vector3(0f, 6f, 0f), new Vector3(10f, 1f, 10f), still: true);
            AddBox("Walking", new Vector3(3f, 1f, 3f), Vector3.One, still: false);
            AddBox("Far off", new Vector3(300f, 6f, 0f), new Vector3(10f, 1f, 10f), still: true);
            Render();

            // Only the roof: what moves doesn't shade anything, and what's far away is out of reach.
            DrawCall only = Assert.Single(_backend.LastSkyCasters);
            Assert.Equal(roof.Transform.WorldMatrix, only.WorldMatrix);
            Assert.Equal(0.8f, _backend.LastUniforms.SkyOcclusion.X, 3);
            Assert.Equal(Rendering.Shaders.ShadowCascades.Count, _backend.LastUniforms.SkyOcclusion.Z);

            // Seen from above, the roof's underside is nearer than the floor under it, so the floor is in its shade.
            Matrix4x4 above = _backend.LastUniforms.SkyMatrix;
            Vector4 underside = Vector4.Transform(new Vector4(0f, 5.5f, 0f, 1f), above), floor = Vector4.Transform(new Vector4(0f, 0f, 0f, 1f), above);
            Assert.InRange(underside.Z, 0f, 1f);
            Assert.InRange(floor.Z, 0f, 1f);
            Assert.True(underside.Z < floor.Z, $"underside {underside.Z} should be nearer than the floor {floor.Z}");
            Assert.InRange(floor.X, -0.05f, 0.05f);
            Assert.InRange(floor.Y, -0.05f, 0.05f);
        }

        [Fact]
        public void A_longer_reach_keeps_a_roof_far_from_the_camera_in_the_view_from_above()
        {
            Scene.Active.Lighting.SkyOcclusion = 0.8f;
            AddBox("Far roof", new Vector3(0f, 6f, 120f), new Vector3(10f, 1f, 10f), still: true);
            Render();
            Assert.Empty(_backend.LastSkyCasters);

            // Reaching 160 each way: the roof 120 away is drawn, and the floor under it is well inside the view.
            Scene.Active.Lighting.SkyOcclusionReach = 160f;
            Render();
            Assert.Single(_backend.LastSkyCasters);
            Vector4 floor = Vector4.Transform(new Vector4(0f, 0f, 120f, 1f), _backend.LastUniforms.SkyMatrix);
            Assert.InRange(MathF.Max(MathF.Abs(floor.X), MathF.Abs(floor.Y)), 0.7f, 0.8f);
        }

        [Fact]
        public void Without_sky_occlusion_nothing_is_drawn_from_above()
        {
            AddBox("Roof", new Vector3(0f, 6f, 0f), new Vector3(10f, 1f, 10f), still: true);
            Render();

            Assert.Empty(_backend.LastSkyCasters);
            Assert.Equal(0f, _backend.LastUniforms.SkyOcclusion.X);
        }

        [Fact]
        public void The_suns_shafts_show_looking_towards_it_and_not_looking_away()
        {
            Scene.Active.Lighting.SunShafts = 1f;
            // Shining back towards the camera, from a little above where it looks.
            AddSun(new Vector3(15f, 180f, 0f));
            Render();

            Assert.True(_backend.LastPost.Shafts > 0.9f, $"shafts {_backend.LastPost.Shafts}");
            Assert.InRange(_backend.LastPost.SunPosition.X, 0.45f, 0.55f);
            Assert.InRange(_backend.LastPost.SunPosition.Y, 0f, 0.5f);

            _camera.Transform.EulerAngles = new Vector3(0f, 180f, 0f);
            Render();
            Assert.Equal(0f, _backend.LastPost.Shafts);
        }

        [Fact]
        public void A_flickering_light_wavers_round_its_brightness_each_in_its_own_time()
        {
            Assert.Equal(1f, Light.FlickerAt(0f, 3.7f, 0.2f));

            float[] one = Enumerable.Range(0, 200).Select(i => Light.FlickerAt(1f, i * 0.05f, 0.2f)).ToArray();
            float[] other = Enumerable.Range(0, 200).Select(i => Light.FlickerAt(1f, i * 0.05f, 0.7f)).ToArray();
            Assert.All(one, value => Assert.InRange(value, 0.5f, 1.5f));
            Assert.True(one.Max() - one.Min() > 0.3f, "a full flicker should waver plainly");
            Assert.InRange(one.Average(), 0.9f, 1.1f);
            Assert.NotEqual(one, other);
        }
    }
}
