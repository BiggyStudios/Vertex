using System.Numerics;

namespace Vertex.Tests
{
    /// <summary>Awake, OnEnable and OnDisable: when they're called, and in what order.</summary>
    public class LifecycleTests : EngineTest
    {
        public sealed class Hooks : Component
        {
            public List<string> Calls { get; } = new();
            public Vector3 WokenAt;

            protected internal override void Awake()
            {
                Calls.Add("Awake");
                WokenAt = Transform.WorldPosition;
            }

            protected internal override void OnEnable() => Calls.Add("OnEnable");
            protected internal override void OnDisable() => Calls.Add("OnDisable");
            protected internal override void Start() => Calls.Add("Start");
            protected internal override void OnDestroy() => Calls.Add("OnDestroy");
        }

        [Fact]
        public void A_scenes_objects_wake_on_its_first_update_before_anything_starts()
        {
            Hooks first = new GameObject().AddComponent<Hooks>();
            Hooks second = new GameObject().AddComponent<Hooks>();
            Assert.Empty(first.Calls);

            Scene.Active.Update();

            Assert.Equal(["Awake", "OnEnable", "Start"], first.Calls);
            Assert.Equal(["Awake", "OnEnable", "Start"], second.Calls);
        }

        [Fact]
        public void A_component_added_while_the_game_runs_wakes_as_it_is_added()
        {
            Scene.Active.Update();

            Hooks hooks = new GameObject().AddComponent<Hooks>();

            Assert.Equal(["Awake", "OnEnable"], hooks.Calls);
            Scene.Active.Update();
            Assert.Equal(["Awake", "OnEnable", "Start"], hooks.Calls);
        }

        [Fact]
        public void Disabling_and_switching_off_call_OnDisable_and_back_on_OnEnable()
        {
            var parent = new GameObject();
            var child = new GameObject();
            child.Transform.Parent = parent.Transform;
            Hooks hooks = child.AddComponent<Hooks>();
            Scene.Active.Update();
            hooks.Calls.Clear();

            hooks.Enabled = false;
            hooks.Enabled = true;
            parent.Active = false;
            hooks.Enabled = false;
            parent.Active = true;
            hooks.Enabled = true;

            Assert.Equal(["OnDisable", "OnEnable", "OnDisable", "OnEnable"], hooks.Calls);
        }

        [Fact]
        public void An_inactive_object_wakes_when_first_switched_on()
        {
            var gameObject = new GameObject { Active = false };
            Hooks hooks = gameObject.AddComponent<Hooks>();
            Scene.Active.Update();
            Assert.Empty(hooks.Calls);

            gameObject.Active = true;

            Assert.Equal(["Awake", "OnEnable"], hooks.Calls);
        }

        [Fact]
        public void A_disabled_component_wakes_but_is_not_enabled()
        {
            var gameObject = new GameObject();
            Hooks hooks = gameObject.AddComponent<Hooks>();
            hooks.Enabled = false;

            Scene.Active.Update();

            Assert.Equal(["Awake"], hooks.Calls);
        }

        [Fact]
        public void Destroying_calls_OnDisable_then_OnDestroy()
        {
            var gameObject = new GameObject();
            Hooks hooks = gameObject.AddComponent<Hooks>();
            Scene.Active.Update();
            hooks.Calls.Clear();

            gameObject.Destroy();
            Scene.Active.Update();

            Assert.Equal(["OnDisable", "OnDestroy"], hooks.Calls);
        }

        [Fact]
        public void Nothing_wakes_in_a_scene_that_is_not_running()
        {
            var gameObject = new GameObject();
            Hooks hooks = gameObject.AddComponent<Hooks>();
            hooks.Enabled = false;
            hooks.Enabled = true;
            gameObject.Active = false;

            Scene.Active.ApplyChanges();

            Assert.Empty(hooks.Calls);
        }

        [Fact]
        public void A_prefabs_copy_wakes_where_it_was_put()
        {
            var original = new GameObject("Thing");
            original.AddComponent<Hooks>();
            string folder = Path.Combine(Path.GetTempPath(), "VertexLifecycle" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                Prefab prefab = Prefab.Save(original, Path.Combine(folder, "Thing.prefab"), folder);
                original.Destroy();
                Scene.Active.Update();

                GameObject copy = prefab.Instantiate(new Vector3(3, 0, 0));

                Hooks hooks = copy.GetComponent<Hooks>()!;
                Assert.Equal(["Awake", "OnEnable"], hooks.Calls);
                Assert.Equal(new Vector3(3, 0, 0), hooks.WokenAt);
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }
}
