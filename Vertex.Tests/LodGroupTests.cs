using System.Numerics;

using Vertex.Rendering;

namespace Vertex.Tests
{
    public class LodGroupTests : EngineTest
    {
        private readonly RendererTests.RecordingBackend _backend = new();
        private readonly Renderer _renderer;
        private readonly Material _detailed = new(Color.Red), _simple = new(Color.Green), _simplest = new(Color.Blue);
        private readonly GameObject _eye;

        public LodGroupTests()
        {
            _renderer = new Renderer(_backend);
            _renderer.Resize(640, 360);
            _eye = new GameObject("Camera");
            _eye.AddComponent<Camera>();
        }

        /// <summary>A tree 2 units tall with three levels, each a cube of its own colour.</summary>
        private LodGroup Tree(Vector3 position)
        {
            var tree = new GameObject("Tree");
            tree.Transform.Position = position;
            LodGroup group = tree.AddComponent<LodGroup>();
            foreach ((string name, Material material) in new[] { ("LOD0", _detailed), ("LOD1", _simple), ("LOD2", _simplest) })
            {
                var level = new GameObject(name);
                level.Transform.Parent = tree.Transform;
                MeshRenderer renderer = level.AddComponent<MeshRenderer>();
                renderer.Mesh = Primitives.Cube;
                renderer.Material = material;
                renderer.Transform.Scale = new Vector3(2f);
            }

            return group;
        }

        private List<Material> DrawnFrom(float distance)
        {
            _eye.Transform.Position = new Vector3(0f, 0f, -distance);
            Scene.Active.Update();
            _renderer.Render(Scene.Active);
            return _backend.LastDraws.Select(d => d.Material).ToList();
        }

        [Fact]
        public void Each_camera_shows_the_level_that_fits_how_big_the_object_looks()
        {
            LodGroup tree = Tree(Vector3.Zero);

            // 2 units tall with a 60° view: half the picture's height at about 3.5 units away.
            Assert.Equal([_detailed], DrawnFrom(3f));
            Assert.Equal(0, tree.CurrentLevel);
            Assert.Equal([_simple], DrawnFrom(8f));
            Assert.Equal([_simplest], DrawnFrom(25f));
            Assert.Equal(2, tree.CurrentLevel);

            // Too small to see: nothing at all.
            Assert.Empty(DrawnFrom(400f));
            Assert.Equal(LodGroup.MaxLevels, tree.CurrentLevel);
        }

        [Fact]
        public void The_bias_keeps_detail_for_longer_or_drops_it_sooner()
        {
            Tree(Vector3.Zero);
            try
            {
                LodGroup.Bias = 3f;
                Assert.Equal([_detailed], DrawnFrom(8f));
                LodGroup.Bias = 0.3f;
                Assert.Equal([_simplest], DrawnFrom(8f));
            }
            finally
            {
                LodGroup.Bias = 1f;
            }
        }

        [Fact]
        public void Levels_also_decide_the_shadows()
        {
            Tree(Vector3.Zero);
            new GameObject("Sun").AddComponent<Light>().Type = LightType.Directional;
            DrawnFrom(25f);
            Assert.All(_backend.LastShadowCasters.SelectMany(c => c), d => Assert.Same(_simplest, d.Material));
        }

        [Fact]
        public void The_level_picked_is_by_how_much_of_the_picture_it_fills()
        {
            var group = new GameObject("Group").AddComponent<LodGroup>();
            Assert.Equal(0, group.LevelFor(0.5f, 4));
            Assert.Equal(1, group.LevelFor(0.3f, 4));
            Assert.Equal(2, group.LevelFor(0.1f, 4));
            Assert.Equal(3, group.LevelFor(0.03f, 4));
            Assert.Equal(1, group.LevelFor(0.03f, 2));
            Assert.Equal(LodGroup.MaxLevels, group.LevelFor(0.005f, 4));

            group.CullBelow = 0f;
            Assert.Equal(3, group.LevelFor(0.0001f, 4));
        }

        [Fact]
        public void A_models_parts_named_for_their_level_make_a_group_most_detailed_first()
        {
            var root = new GameObject("Rock");
            foreach (string name in new[] { "Rock_LOD2", "Rock_LOD0", "Rock_LOD1", "Moss" })
            {
                new GameObject(name).Transform.Parent = root.Transform;
            }

            Model.AddLodGroups(root);

            Assert.NotNull(root.GetComponent<LodGroup>());
            Assert.Equal(["Rock_LOD0", "Rock_LOD1", "Rock_LOD2", "Moss"], root.Transform.Children.Select(c => c.GameObject.Name));
        }
    }
}
