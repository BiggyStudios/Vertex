using System.Numerics;

using Silk.NET.Shaderc;

using Vertex.AI;
using Vertex.Physics;
using Vertex.Rendering;
using Vertex.Rendering.Shaders;
using Vertex.Rendering.Vulkan;
using Vertex.Serialization;

namespace Vertex.Tests
{
    /// <summary>Terrains: their heights and paint, how they're drawn, and walking on them.</summary>
    public class TerrainTests : EngineTest
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "VertexTerrainTests-" + Guid.NewGuid().ToString("N"));

        public TerrainTests() => Directory.CreateDirectory(_folder);

        public override void Dispose()
        {
            base.Dispose();
            try
            {
                Directory.Delete(_folder, recursive: true);
            }
            catch (IOException)
            {
                // Left for the system to tidy.
            }
        }

        private static Terrain MakeTerrain(TerrainData data, Vector3 position = default)
        {
            var gameObject = new GameObject("Terrain");
            gameObject.Transform.Position = position;
            Terrain terrain = gameObject.AddComponent<Terrain>();
            terrain.Data = data;
            return terrain;
        }

        /// <summary>A terrain 64 metres square, 65 points along each side (a metre apart), rising 0.5 m with every metre along X.</summary>
        private static TerrainData Slope()
        {
            var data = new TerrainData(65, 64f, 64f, 64);
            for (int z = 0; z < 65; z++)
            {
                for (int x = 0; x < 65; x++) data.SetHeight(x, z, x * 0.5f);
            }

            return data;
        }

        // ---------------------------------------------------------------- Heights

        [Fact]
        public void Heights_are_read_between_points_as_the_ground_is_drawn()
        {
            var data = new TerrainData(33, 32f, 32f);
            Assert.Equal(33, data.Resolution);
            Assert.Equal(new Vector2(1f), data.Spacing);

            data.SetHeight(1, 0, 2f);
            // Half-way along the first square's near edge, half its height; at its corners, theirs.
            Assert.Equal(1f, data.HeightAt(0.5f, 0f), 4);
            Assert.Equal(2f, data.HeightAt(1f, 0f), 4);
            Assert.Equal(0f, data.HeightAt(0f, 0f), 4);
            // Off the edge, the edge's.
            Assert.Equal(0f, data.HeightAt(-5f, -5f), 4);

            // Resolutions are always one more than a power of two.
            Assert.Equal(257, TerrainData.ValidResolution(200));
            Assert.Equal(33, TerrainData.ValidResolution(2));
        }

        [Fact]
        public void A_terrain_answers_how_high_the_ground_is_and_which_way_it_faces_in_the_world()
        {
            Terrain terrain = MakeTerrain(Slope(), new Vector3(100f, 10f, -20f));

            // 6 metres along X from its corner: 3 metres up, on top of its own 10.
            Assert.Equal(13f, terrain.HeightAt(new Vector3(106f, 500f, -10f)), 3);
            Vector3 normal = terrain.NormalAt(new Vector3(106f, 0f, -10f));
            Assert.Equal(Vector3.Normalize(new Vector3(-0.5f, 1f, 0f)).X, normal.X, 3);
            Assert.Equal(new Vector2(6f, 10f), terrain.ToTerrain(new Vector3(106f, 0f, -10f)));
        }

        [Fact]
        public void A_ray_finds_the_ground_and_passes_through_holes()
        {
            var data = new TerrainData(33, 32f, 32f);
            data.Flatten(2f);
            Terrain terrain = MakeTerrain(data, new Vector3(-16f, 0f, -16f));

            (Vector3 point, float distance)? hit = terrain.Raycast(new Vector3(0.5f, 10f, 0.5f), -Vector3.UnitY);
            Assert.NotNull(hit);
            Assert.Equal(2f, hit.Value.point.Y, 3);
            Assert.Equal(8f, hit.Value.distance, 3);

            // At a slant too.
            Assert.NotNull(terrain.Raycast(new Vector3(-10f, 10f, -10f), new Vector3(1f, -0.5f, 0.3f)));
            // Up, away from it: nothing.
            Assert.Null(terrain.Raycast(new Vector3(0.5f, 10f, 0.5f), Vector3.UnitY));

            data.SetHole(16, 16, true);
            Assert.Null(terrain.Raycast(new Vector3(0.5f, 10f, 0.5f), -Vector3.UnitY));
            Assert.NotNull(terrain.Raycast(new Vector3(1.5f, 10f, 0.5f), -Vector3.UnitY));
        }

        [Fact]
        public void Changing_the_resolution_keeps_the_shape()
        {
            TerrainData data = Slope();
            data.SetHole(10, 10, true);
            data.Resize(129);

            Assert.Equal(129, data.Resolution);
            Assert.Equal(new Vector2(0.5f), data.Spacing);
            Assert.Equal(5f, data.HeightAt(10f, 3f), 3);
            Assert.Equal(16f, data.HeightAt(32f, 50f), 3);
            // The hole covers the same ground, now four smaller squares.
            Assert.True(data.IsHole(20, 20) && data.IsHole(21, 21));
            Assert.False(data.IsHole(23, 20));
        }

        // ---------------------------------------------------------------- Brushes

        [Fact]
        public void Raising_lifts_the_middle_of_the_brush_most_and_leaves_beyond_it_alone()
        {
            var data = new TerrainData(65, 64f, 64f);
            int shape = data.ShapeVersion;
            TerrainArea area = TerrainBrush.Raise(data, new Vector2(32f, 32f), 8f, 2f, softness: 0.5f);

            Assert.Equal(2f, data.GetHeight(32, 32), 4);
            Assert.InRange(data.GetHeight(38, 32), 0.01f, 1.99f);
            Assert.Equal(0f, data.GetHeight(41, 32));
            Assert.Equal(new TerrainArea(24, 24, 40, 40), area);
            Assert.True(data.ShapeVersion > shape);

            // Lowering is raising by less than nothing.
            TerrainBrush.Raise(data, new Vector2(32f, 32f), 8f, -3f);
            Assert.Equal(-1f, data.GetHeight(32, 32), 4);

            // Off the terrain, nothing changes.
            Assert.True(TerrainBrush.Raise(data, new Vector2(-100f, 0f), 5f, 1f).IsEmpty);
        }

        [Fact]
        public void Flattening_brings_ground_to_a_height_and_smoothing_evens_out_a_spike()
        {
            TerrainData data = Slope();
            TerrainBrush.Flatten(data, new Vector2(20f, 20f), 6f, 4f, strength: 1f, softness: 0f);
            Assert.Equal(4f, data.GetHeight(18, 20), 4);
            Assert.Equal(4f, data.GetHeight(23, 22), 4);
            Assert.Equal(13f, data.GetHeight(26, 20), 4);

            var flat = new TerrainData(33, 32f, 32f);
            flat.SetHeight(16, 16, 9f);
            TerrainBrush.Smooth(flat, new Vector2(16f, 16f), 3f, strength: 1f, softness: 0f);
            Assert.Equal(1f, flat.GetHeight(16, 16), 4);
            Assert.Equal(1f, flat.GetHeight(17, 16), 4);
        }

        [Fact]
        public void Painting_a_layer_makes_the_others_give_way_and_always_adds_up()
        {
            var data = new TerrainData(33, 32f, 32f, paintResolution: 32);
            data.AddLayer(new TerrainLayer());
            data.AddLayer(new TerrainLayer());
            data.AddLayer(new TerrainLayer());
            int paint = data.Version;

            TerrainBrush.Paint(data, 1, new Vector2(16f, 16f), 4f, strength: 0.5f, softness: 0f);
            Assert.Equal(0.5f, data.GetWeight(1, 16, 16), 2);
            Assert.Equal(0.5f, data.GetWeight(0, 16, 16), 2);
            Assert.Equal(1f, data.GetWeight(0, 25, 16));
            Assert.True(data.Version > paint);

            TerrainBrush.Paint(data, 2, new Vector2(16f, 16f), 4f, strength: 0.5f, softness: 0f);
            // The layers already there shrink together, keeping their mix.
            Assert.Equal(0.25f, data.GetWeight(0, 16, 16), 2);
            Assert.Equal(0.25f, data.GetWeight(1, 16, 16), 2);
            Assert.Equal(0.5f, data.GetWeight(2, 16, 16), 2);
            for (int z = 0; z < 32; z++)
            {
                for (int x = 0; x < 32; x++)
                {
                    float total = 0f;
                    for (int layer = 0; layer < TerrainData.MaxLayers; layer++) total += data.GetWeight(layer, x, z);
                    Assert.Equal(1f, total, 3);
                }
            }

            // Taking a layer away moves the later ones' paint down with them.
            data.RemoveLayer(0);
            Assert.Equal(2, data.Layers.Count);
            Assert.Equal(1f / 3f, data.GetWeight(0, 16, 16), 1);
            Assert.Equal(2f / 3f, data.GetWeight(1, 16, 16), 1);
            Assert.Equal(1f, data.GetWeight(0, 25, 16) + data.GetWeight(1, 25, 16), 3);
        }

        [Fact]
        public void Holes_are_cut_round_the_brush_and_filled_back_in()
        {
            var data = new TerrainData(33, 32f, 32f);
            Assert.False(data.HasHoles);

            TerrainBrush.CutHoles(data, new Vector2(16f, 16f), 2f);
            Assert.True(data.HasHoles);
            Assert.True(data.IsHole(15, 15) && data.IsHole(16, 16));
            Assert.False(data.IsHole(19, 16));

            TerrainBrush.CutHoles(data, new Vector2(16f, 16f), 5f, hole: false);
            Assert.False(data.HasHoles);
        }

        // ---------------------------------------------------------------- Drawing

        private readonly RendererTests.RecordingBackend _backend = new();

        private List<DrawCall> Draw(Vector3 eye, Vector3 lookAt)
        {
            var camera = Scene.Active.Find("Eye") ?? new GameObject("Eye");
            Camera view = camera.GetComponent<Camera>() ?? camera.AddComponent<Camera>();
            view.FarPlane = 5000f;
            camera.Transform.Position = eye;
            camera.Transform.Rotation = Quaternion.CreateFromRotationMatrix(Matrix4x4.CreateWorld(Vector3.Zero, Vector3.Normalize(lookAt - eye), Vector3.UnitY));
            Camera.Main = view;
            var renderer = new Renderer(_backend);
            renderer.Resize(640, 360);
            Scene.Active.Update();
            renderer.Render(Scene.Active);
            return _backend.LastDraws.ToList();
        }

        [Fact]
        public void It_is_drawn_in_pieces_with_less_detail_further_away()
        {
            // 8 by 8 pieces of 32 squares, a metre each.
            var data = new TerrainData(257, 256f, 256f);
            Terrain terrain = MakeTerrain(data);

            List<DrawCall> draws = Draw(new Vector3(5f, 10f, 5f), new Vector3(128f, 0f, 128f));
            Assert.All(draws, draw => Assert.Same(terrain.Material, draw.Material));
            Assert.InRange(draws.Count, 20, 64);

            // The nearest piece in full detail (33 by 33 corners), the furthest in much less.
            int full = 33 * 33, least = draws.Min(d => d.Mesh.Vertices.Length);
            Assert.Contains(draws, draw => draw.Mesh.Vertices.Length >= full);
            Assert.True(least < full / 4, $"The furthest piece has {least} corners");

            // Every piece is shadowed and shadows, and sits where the terrain is.
            Assert.All(draws, draw => Assert.True(draw.CastShadows));
            Assert.All(draws, draw => Assert.Equal(Matrix4x4.Identity, draw.WorldMatrix));
        }

        [Fact]
        public void Changing_heights_makes_only_the_pieces_there_again()
        {
            var data = new TerrainData(129, 128f, 128f);
            MakeTerrain(data);
            Vector3 eye = new(64f, 300f, 64.1f);
            Dictionary<Vector3, Mesh> before = Draw(eye, new Vector3(64f, 0f, 64f)).ToDictionary(d => d.Mesh.BoundsCentre with { Y = 0f }, d => d.Mesh);
            Assert.Equal(16, before.Count);

            TerrainBrush.Raise(data, new Vector2(10f, 10f), 3f, 1f);
            List<DrawCall> after = Draw(eye, new Vector3(64f, 0f, 64f));
            int remade = after.Count(d => !before.ContainsValue(d.Mesh));
            Assert.Equal(1, remade);
        }

        [Fact]
        public void Its_material_blends_its_layers_by_their_paint()
        {
            var data = new TerrainData(33, 32f, 32f);
            Texture grass = new(4, 4, new byte[64]), rock = new(8, 8, Enumerable.Repeat((byte)200, 256).ToArray());
            data.AddLayer(new TerrainLayer { Texture = grass, TileSize = 3f, Roughness = 0.7f });
            data.AddLayer(new TerrainLayer { Texture = rock, Metallic = 0.2f, Tint = new Color(0.5f, 0.5f, 0.5f) });
            Terrain terrain = MakeTerrain(data);
            Draw(new Vector3(16f, 30f, -10f), new Vector3(16f, 0f, 16f));

            Material material = terrain.Material;
            Assert.Same(TerrainShader.Shader, material.Shader);
            Assert.Null(TerrainShader.Shader.Problem);
            Assert.Same(data.Paint0, material.GetTexture("Paint0"));
            Assert.Equal(new Vector4(3f, 0.7f, 0f, 0f), material.Get("Layer0"));
            Assert.Equal(2f, material.Get("LayerCount").X);
            Assert.Equal(new Vector4(32f, 32f, 0f, 0f), material.Get("TerrainSize"));
            Assert.Equal([grass, rock], material.LayerColors!.Textures);
            Assert.Equal(64, material.LayerColors.Size);

            // A tinted layer's picture is darker; a missing normal map is flat.
            Assert.Equal(100, material.LayerColors.Layer(1, 8)[0]);
            Assert.All(material.LayerNormals!.Layer(1, 4).Chunk(4), pixel => Assert.Equal([128, 128, 255, 255], pixel));

            // Holes are cut by its texture's alpha.
            Assert.Equal(0f, material.AlphaCutoff);
            data.SetHole(3, 3, true);
            Draw(new Vector3(16f, 30f, -10f), new Vector3(16f, 0f, 16f));
            Assert.Same(data.HoleMask, material.Texture);
            Assert.Equal(0.5f, material.AlphaCutoff);
            Assert.Equal(0, data.HoleMask!.Pixels[(3 * 32 + 3) * 4 + 3]);
        }

        [Fact]
        public void The_terrain_shader_compiles_for_vulkan()
        {
            using var compiler = new VkShaderCompiler(null!);
            Assert.NotEmpty(compiler.CompileNow("Terrain", ShaderKind.FragmentShader, ShaderLibrary.Build(ShaderLibrary.LitFragmentWith(TerrainShader.Shader))));
            Assert.NotEmpty(compiler.CompileNow("Terrain", ShaderKind.FragmentShader, ShaderLibrary.Build(ShaderLibrary.UnlitFragmentWith(TerrainShader.Shader))));
        }

        // ---------------------------------------------------------------- Walking on it

        [Fact]
        public void Its_collider_is_the_ground_as_it_is_shaped_with_holes_cut_out()
        {
            Terrain terrain = MakeTerrain(Slope(), new Vector3(-32f, 0f, -32f));
            terrain.AddComponent<TerrainCollider>();
            terrain.Data!.SetHole(40, 40, true);
            var loop = new GameLoop(new EmptyGame());
            loop.Load();
            RunFrames(loop, 2);

            // 12 metres along X from its corner: 6 up.
            Assert.True(Scene.Active.Physics.Raycast(new Vector3(-20f, 50f, 0.5f), -Vector3.UnitY, 100f, out RaycastHit hit));
            Assert.Same(terrain.GameObject, hit.GameObject);
            Assert.Equal(6f, hit.Point.Y, 2);

            // Straight through the hole; the squares beside it are still there.
            Assert.False(Scene.Active.Physics.Raycast(new Vector3(8.5f, 50f, 8.5f), -Vector3.UnitY, 100f, out _));
            Assert.True(Scene.Active.Physics.Raycast(new Vector3(9.5f, 50f, 8.5f), -Vector3.UnitY, 100f, out _));
            Assert.True(Scene.Active.Physics.Raycast(new Vector3(7.5f, 50f, 8.5f), -Vector3.UnitY, 100f, out _));
            Assert.True(Scene.Active.Physics.Raycast(new Vector3(8.5f, 50f, 7.5f), -Vector3.UnitY, 100f, out _));

            // Reshaped from the game: the next step has the new ground.
            TerrainBrush.Flatten(terrain.Data, new Vector2(32f, 32f), 100f, 1f, strength: 1f);
            RunFrames(loop, 1);
            Assert.True(Scene.Active.Physics.Raycast(new Vector3(-20f, 50f, 0.5f), -Vector3.UnitY, 100f, out hit));
            Assert.Equal(1f, hit.Point.Y, 2);
        }

        [Fact]
        public void Navmeshes_are_built_over_terrains()
        {
            Terrain terrain = MakeTerrain(Slope(), new Vector3(-32f, 0f, -32f));
            Scene.Active.ApplyChanges();
            Assert.Equal(1, NavMeshBuilder.CountObjects(Scene.Active));

            NavMesh navMesh = NavMesh.Build(Scene.Active);
            // The nearest point on the slope to a point just above it (a little uphill, being nearest).
            Assert.True(navMesh.SamplePosition(new Vector3(0f, 17f, 0f), 3f, out Vector3 onMesh));
            Assert.InRange(onMesh.Y, 15.5f, 17.5f);
            var path = new NavMeshPath();
            Assert.True(navMesh.FindPath(new Vector3(-20f, 6f, -20f), new Vector3(20f, 26f, 20f), path));
        }

        // ---------------------------------------------------------------- Files

        [Fact]
        public void A_terrain_file_keeps_its_heights_paint_holes_and_layers()
        {
            TerrainData data = Slope();
            data.AddLayer(new TerrainLayer { TileSize = 7f, Tint = new Color(0.2f, 0.4f, 0.6f), Roughness = 0.3f, Metallic = 0.1f, NormalStrength = 1.5f });
            data.AddLayer(new TerrainLayer());
            TerrainBrush.Paint(data, 1, new Vector2(10f, 10f), 4f, 1f);
            data.SetHole(5, 6, true);

            string path = Path.Combine(_folder, "Hills.terrain");
            data.Save(path);
            Assert.Equal(Path.GetFullPath(path), data.Source);

            TerrainData read = TerrainData.Load(path);
            Assert.Equal(65, read.Resolution);
            Assert.Equal(new Vector2(64f), read.Size);
            Assert.Equal(data.Heights.ToArray(), read.Heights.ToArray());
            Assert.Equal(data.GetWeight(1, 10, 10), read.GetWeight(1, 10, 10));
            Assert.True(read.IsHole(5, 6));
            Assert.Equal(2, read.Layers.Count);
            Assert.Equal(7f, read.Layers[0].TileSize);
            Assert.Equal(0.6f, read.Layers[0].Tint.B);
            Assert.Equal(1.5f, read.Layers[0].NormalStrength);
        }

        [Fact]
        public void Scenes_refer_to_the_terrain_file_and_share_it()
        {
            string path = Path.Combine(_folder, "Island.terrain");
            Slope().Save(path);
            Terrain terrain = MakeTerrain(Assets.LoadTerrain(path));
            terrain.CastShadows = false;
            terrain.AddComponent<TerrainCollider>();

            string json = SceneFile.Save(Scene.Active, [_folder]);
            Assert.Contains("\"terrain\": \"file:Island.terrain\"", json);

            var scene = new Scene();
            SceneFile.LoadJson(json, scene, _folder);
            scene.ApplyChanges();
            Terrain loaded = scene.FindComponents<Terrain>().Single();
            Assert.Same(terrain.Data, loaded.Data);
            Assert.False(loaded.CastShadows);
            Assert.NotNull(loaded.GetComponent<TerrainCollider>());
            scene.Unload();
            Assets.Forget(path);
        }
    }
}
