using System.Collections;
using Vertex.Rendering;
using Vertex.Serialization;

namespace Vertex.Tests
{
    public class SceneLoadTests : EngineTest
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "VertexTests", Guid.NewGuid().ToString("N"));
        private readonly string[] _assetFolders = Application.AssetFolders;
        private readonly GameLoop _loop = new(new EmptyGame());

        public SceneLoadTests()
        {
            Directory.CreateDirectory(Path.Combine(_folder, "Scenes"));
            Application.AssetFolders = [_folder];
        }

        public override void Dispose()
        {
            base.Dispose();
            foreach (string file in Directory.GetFiles(_folder, "*", SearchOption.AllDirectories)) Assets.Forget(file);
            Application.AssetFolders = _assetFolders;
            try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
        }

        /// <summary>A small picture file (uncompressed TGA).</summary>
        private string Picture(string name)
        {
            string path = Path.Combine(_folder, name);
            using var writer = new BinaryWriter(File.Create(path));
            writer.Write(new byte[] { 0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
            writer.Write((short)4);
            writer.Write((short)4);
            writer.Write((byte)32);
            writer.Write((byte)0x28);
            for (int i = 0; i < 16; i++) writer.Write(new byte[] { 200, 100, 50, 255 });
            return path;
        }

        /// <summary>A scene file with <paramref name="names"/> in it, made with <paramref name="build"/> as well.</summary>
        private string SceneFileOf(string name, Action<Scene>? build = null, params string[] names)
        {
            var scene = new Scene();
            foreach (string objectName in names) new GameObject(objectName, scene);
            build?.Invoke(scene);
            scene.ApplyChanges();
            string path = Path.Combine(_folder, "Scenes", name + ".scene");
            SceneFile.Save(scene, path, _folder);
            scene.Discard();
            return "Scenes/" + name + ".scene";
        }

        private static void WaitForFiles(SceneLoad load)
        {
            for (int i = 0; i < 500 && !load.IsReady; i++) Thread.Sleep(10);
            Assert.True(load.IsReady, "Its files weren't read in time.");
        }

        [Fact]
        public void A_scene_loaded_in_the_background_has_its_files_read_first_and_opens_at_the_start_of_a_frame()
        {
            string brick = Picture("Brick.tga");
            string level = SceneFileOf("Level 2", scene =>
            {
                var wall = new GameObject("Wall", scene).AddComponent<MeshRenderer>();
                wall.Mesh = Primitives.Builtin("cube");
                wall.Material = new Material { Texture = Texture.Load(brick) };
                scene.Lighting.AmbientIntensity = 0.25f;
            });

            Scene before = Scene.Active;
            new GameObject("Old");
            SceneLoad load = Scene.LoadInBackground(level);
            WaitForFiles(load);

            // Read, not yet switched to.
            Assert.NotNull(Assets.LoadedTexture(brick));
            Assert.Same(before, Scene.Active);
            Assert.False(load.IsDone);
            Assert.Equal(0.9f, load.Progress);

            int finished = 0;
            load.Finished += _ => finished++;
            RunFrames(_loop, 1);

            Assert.True(load.IsDone);
            Assert.Equal(1f, load.Progress);
            Assert.Same(load.Scene, Scene.Active);
            Assert.Equal(1, finished);
            Assert.NotNull(GameObject.Find("Wall"));
            Assert.Null(GameObject.Find("Old"));
            Assert.Equal(0.25f, Scene.Active.Lighting.AmbientIntensity);
            Assert.Same(Assets.LoadedTexture(brick), GameObject.Find("Wall")!.GetComponent<MeshRenderer>()!.Material!.Texture);
        }

        [Fact]
        public void A_load_held_back_waits_until_its_let_go()
        {
            SceneLoad load = Scene.LoadInBackground(SceneFileOf("Next", null, "Thing"));
            load.SwitchWhenReady = false;
            WaitForFiles(load);
            RunFrames(_loop, 3);
            Assert.False(load.IsDone);
            Assert.Null(GameObject.Find("Thing"));

            load.SwitchWhenReady = true;
            RunFrames(_loop, 1);
            Assert.True(load.IsDone);
            Assert.NotNull(GameObject.Find("Thing"));
        }

        [Fact]
        public void A_scene_that_isnt_there_fails_and_says_why()
        {
            SceneLoad load = Scene.LoadInBackground("Scenes/Nowhere.scene");
            Assert.True(load.IsDone);
            Assert.Contains("Nowhere.scene", load.Error);
            Assert.Null(load.Scene);
        }

        [Fact]
        public void Scenes_stack_on_the_one_thats_open_and_come_off_again()
        {
            string room = SceneFileOf("Room", scene =>
            {
                var lamp = new GameObject("Lamp", scene);
                new GameObject("Shade", scene).Transform.Parent = lamp.Transform;
                lamp.AddComponent<MeshRenderer>().LightmapIndex = 3;
                scene.Lighting.AmbientIntensity = 0.1f;
            }, "Table");

            Scene.Active.Lighting.AmbientIntensity = 0.8f;
            new GameObject("Hall");
            SceneLoad load = Scene.Active.AddInBackground(room);
            WaitForFiles(load);
            RunFrames(_loop, 1);

            Assert.True(load.IsDone);
            Assert.Same(Scene.Active, load.Scene);
            Assert.Equal(["Lamp", "Shade", "Table"], load.Objects.Select(o => o.Name).Order());
            Assert.NotNull(GameObject.Find("Hall"));

            // The hall keeps its own lighting, and the room's baked light (baked for its own scene) isn't used.
            Assert.Equal(0.8f, Scene.Active.Lighting.AmbientIntensity);
            Assert.Equal(-1, GameObject.Find("Lamp")!.GetComponent<MeshRenderer>()!.LightmapIndex);

            load.Remove();
            RunFrames(_loop, 1);
            Assert.Null(GameObject.Find("Lamp"));
            Assert.Null(GameObject.Find("Shade"));
            Assert.Null(GameObject.Find("Table"));
            Assert.NotNull(GameObject.Find("Hall"));
        }

        private sealed class Counter : Component
        {
            public int Steps;

            public IEnumerator Count()
            {
                while (true)
                {
                    Steps++;
                    yield return null;
                }
            }
        }

        [Fact]
        public void Objects_kept_between_scenes_move_into_the_next_with_their_children_and_coroutines()
        {
            string level = SceneFileOf("Level 2", null, "Exit");

            var player = new GameObject("Player") { KeepOnLoad = true };
            var gun = new GameObject("Gun");
            gun.Transform.Parent = player.Transform;
            Counter counter = player.AddComponent<Counter>();
            new GameObject("Level 1 Floor");
            RunFrames(_loop, 1);
            counter.StartCoroutine(counter.Count());
            RunFrames(_loop, 2);
            int steps = counter.Steps;

            Scene next = Scene.Load(level);
            RunFrames(_loop, 3);

            Assert.Same(next, player.Scene);
            Assert.Same(next, gun.Scene);
            Assert.Same(player, GameObject.Find("Player"));
            Assert.Same(gun, GameObject.Find("Gun"));
            Assert.Null(GameObject.Find("Level 1 Floor"));
            Assert.False(player.IsDestroyed);
            Assert.Equal(steps + 3, counter.Steps);
        }

        [Fact]
        public void A_coroutine_can_wait_for_a_scene_and_load_one_itself()
        {
            string level = SceneFileOf("Level 2", null, "Exit");
            string room = SceneFileOf("Room", null, "Chair");
            var steps = new List<string>();

            IEnumerator Run()
            {
                SceneLoad adding = Scene.Active.AddInBackground(room);
                yield return adding;
                steps.Add("added " + adding.Objects.Count);

                // Loading a scene from in a coroutine unloads the one it's running in.
                Scene.Load(level);
                steps.Add("loaded");
            }

            var host = new GameObject("Host").AddComponent<Counter>();
            RunFrames(_loop, 1);
            host.StartCoroutine(Run());
            for (int i = 0; i < 300 && steps.Count < 2; i++)
            {
                RunFrames(_loop, 1);
                Thread.Sleep(5);
            }

            Assert.Equal(["added 1", "loaded"], steps);
            Assert.NotNull(GameObject.Find("Exit"));
            RunFrames(_loop, 2);
        }
    }
}
