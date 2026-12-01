using System.Numerics;

using Vertex.Physics;
using Vertex.Rendering;
using Vertex.Serialization;

namespace Vertex.Tests
{
    public class LayerTests : EngineTest
    {
        [Fact]
        public void Objects_are_found_by_tag_once_in_the_scene_and_after_a_change_of_tag()
        {
            var player = new GameObject("Hero") { Tag = Tags.Player };
            var crate = new GameObject("Crate");
            Assert.Same(player, GameObject.FindWithTag(Tags.Player));

            Scene.Active.ApplyChanges();
            Assert.Same(player, GameObject.FindWithTag(Tags.Player));
            Assert.True(player.CompareTag("Player"));
            Assert.Equal(Tags.Untagged, crate.Tag);

            player.Tag = "";
            Assert.Equal(Tags.Untagged, player.Tag);
            crate.Tag = Tags.Player;
            Assert.Same(crate, GameObject.FindWithTag(Tags.Player));
            Assert.Equal(["Hero", "Crate"], GameObject.FindAllWithTag(Tags.Untagged).Concat(GameObject.FindAllWithTag(Tags.Player)).Select(o => o.Name));

            crate.Active = false;
            Assert.Null(GameObject.FindWithTag(Tags.Player));
            crate.Active = true;
            crate.Destroy();
            Scene.Active.ApplyChanges();
            Assert.Null(GameObject.FindWithTag(Tags.Player));
        }

        [Fact]
        public void Layers_have_names_and_masks_are_made_from_them()
        {
            Layers.SetName(8, "Enemies");
            Layers.SetName(9, "Walls");

            Assert.Equal(8, Layers.Find("Enemies"));
            Assert.Equal(-1, Layers.Find("Nowhere"));
            Assert.Equal("Default", Layers.NameOf(0));
            Assert.Throws<ArgumentOutOfRangeException>(() => Layers.SetName(1, "Mine"));

            LayerMask mask = LayerMask.Of("Enemies", "Walls", "Nowhere");
            Assert.Equal((1u << 8) | (1u << 9), mask.Value);
            Assert.True(mask.Contains(8));
            Assert.False(mask.Without(8).Contains(8));
            Assert.Equal("Enemies, Walls", mask.ToString());
            Assert.False(LayerMask.DefaultRaycast.Contains(Layers.IgnoreRaycast));
            Assert.Throws<ArgumentOutOfRangeException>(() => new GameObject().Layer = 32);
        }

        [Fact]
        public void A_projects_tags_and_layers_come_back_as_they_were()
        {
            Layers.SetName(8, "Enemies");
            Layers.SetCollide(8, 0, false);
            Tags.Add("Pickup");
            TagsAndLayers saved = Layers.Current();

            Layers.Reset();
            Assert.Equal("", Layers.NameOf(8));
            Assert.True(Layers.Collide(0, 8));
            Assert.False(Tags.Exists("Pickup"));

            Layers.Use(saved);
            Assert.Equal("Enemies", Layers.NameOf(8));
            Assert.False(Layers.Collide(0, 8));
            Assert.False(Layers.Collide(8, 0));
            Assert.True(Layers.Collide(8, 8));
            Assert.Equal(["Untagged", "Player", "Pickup"], Tags.All);
        }

        [Fact]
        public void Tags_layers_and_masks_are_saved_with_the_scene()
        {
            var guard = new GameObject("Guard") { Tag = "Enemy", Layer = 8 };
            Camera camera = new GameObject("Camera").AddComponent<Camera>();
            camera.CullingMask = LayerMask.Of(0, 8);

            string json = SceneFile.Save(Scene.Active);
            var loaded = new Scene();
            SceneFile.LoadJson(json, loaded);
            loaded.ApplyChanges();

            GameObject copy = loaded.Find("Guard")!;
            Assert.Equal("Enemy", copy.Tag);
            Assert.Equal(8, copy.Layer);
            Assert.Equal(LayerMask.Of(0, 8), loaded.Find("Camera")!.GetComponent<Camera>()!.CullingMask);
            Assert.Equal(Tags.Untagged, loaded.Find("Camera")!.Tag);
            loaded.Unload();
            _ = guard;
        }

        private static GameObject Box(string name, Vector3 position, int layer, bool moving = false)
        {
            var box = new GameObject(name) { Layer = layer };
            box.Transform.Position = position;
            box.AddComponent<BoxCollider>();
            if (moving) box.AddComponent<Rigidbody>();
            return box;
        }

        [Fact]
        public void Raycasts_only_hit_the_layers_asked_for_and_skip_ignore_raycast_unless_asked()
        {
            Layers.SetName(8, "Glass");
            GameObject glass = Box("Glass", new Vector3(0f, 2f, 0f), 8);
            GameObject floor = Box("Floor", new Vector3(0f, 0f, 0f), 0);
            GameObject ghost = Box("Ghost", new Vector3(0f, 4f, 0f), Layers.IgnoreRaycast);
            var loop = new GameLoop(new EmptyGame());
            loop.Load();
            RunFrames(loop, 3);

            PhysicsWorld physics = Scene.Active.Physics;
            Vector3 from = new(0f, 10f, 0f), down = -Vector3.UnitY;
            Assert.True(physics.Raycast(from, down, 50f, out RaycastHit hit));
            Assert.Same(glass, hit.GameObject);
            Assert.True(physics.Raycast(from, down, 50f, out hit, LayerMask.Everything));
            Assert.Same(ghost, hit.GameObject);
            Assert.True(physics.Raycast(from, down, 50f, out hit, LayerMask.Of("Default")));
            Assert.Same(floor, hit.GameObject);
            Assert.True(physics.SphereCast(from, 0.2f, down, 50f, out hit, LayerMask.Of(0)));
            Assert.Same(floor, hit.GameObject);
            Assert.False(physics.Raycast(from, down, 50f, out _, LayerMask.Nothing));

            // Moved to another layer while the game runs.
            glass.Layer = 0;
            RunFrames(loop, 1);
            Assert.True(physics.Raycast(from, down, 50f, out hit, LayerMask.Of("Default")));
            Assert.Same(glass, hit.GameObject);
        }

        [Fact]
        public void Layers_that_dont_collide_fall_through_each_other()
        {
            Layers.SetName(8, "Debris");
            Box("Floor", new Vector3(0f, -0.5f, 0f), 0).Transform.Scale = new Vector3(20f, 1f, 20f);
            GameObject debris = Box("Debris", new Vector3(0f, 2f, 0f), 8, moving: true);
            GameObject crate = Box("Crate", new Vector3(3f, 2f, 0f), 0, moving: true);
            Layers.SetCollide(8, 0, false);

            var loop = new GameLoop(new EmptyGame());
            loop.Load();
            RunFrames(loop, 120);

            Assert.True(debris.Transform.Position.Y < -3f, $"debris at {debris.Transform.Position.Y}");
            Assert.InRange(crate.Transform.Position.Y, 0.3f, 0.7f);

            // Colliding again while it runs: the next one stops on the floor.
            Layers.SetCollide(8, 0, true);
            GameObject second = Box("Second", new Vector3(-3f, 2f, 0f), 8, moving: true);
            RunFrames(loop, 120);
            Assert.InRange(second.Transform.Position.Y, 0.3f, 0.7f);
        }

        [Fact]
        public void A_camera_only_draws_the_layers_in_its_culling_mask()
        {
            var backend = new RendererTests.RecordingBackend();
            var renderer = new Renderer(backend);
            renderer.Resize(640, 360);

            Layers.SetName(8, "Hidden");
            new GameObject("Shown").AddComponent<MeshRenderer>().Mesh = Primitives.Cube;
            var hidden = new GameObject("Hidden") { Layer = 8 };
            hidden.AddComponent<MeshRenderer>().Mesh = Primitives.Cube;
            var eye = new GameObject("Camera");
            eye.Transform.Position = new Vector3(0f, 0f, -5f);
            Camera camera = eye.AddComponent<Camera>();
            Scene.Active.Update();

            renderer.Render(Scene.Active);
            Assert.Equal(2, backend.LastDraws.Count);

            camera.CullingMask = LayerMask.Everything.Without(8);
            renderer.Render(Scene.Active);
            Assert.Single(backend.LastDraws);
        }
    }
}
