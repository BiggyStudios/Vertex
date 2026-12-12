using System.Numerics;

using Vertex.Rendering;

namespace Vertex.Tests
{
    /// <summary>The 2D toolkit's drawing: sliced and tiled sprites, sprite atlases, sprite clips and 2D lights.</summary>
    public class Sprite2DTests : EngineTest
    {
        private readonly RendererTests.RecordingBackend _backend = new();
        private readonly Renderer _renderer;

        public Sprite2DTests()
        {
            _renderer = new Renderer(_backend);
            _renderer.Resize(1280, 720);
            AddCamera();
        }

        private static void AddCamera()
        {
            var camera = new GameObject("Camera");
            camera.Transform.Position = new Vector3(0f, 0f, -10f);
            camera.AddComponent<Camera>().Projection = CameraProjection.Orthographic;
        }

        private List<WorldQuad> Draw()
        {
            Scene.Active.Update();
            _renderer.Render(Scene.Active);
            return _backend.LastWorldQuads;
        }

        private static Texture Plain(int width, int height, Color color)
        {
            var pixels = new byte[width * height * 4];
            for (int i = 0; i < width * height; i++)
            {
                pixels[i * 4] = (byte)(color.R * 255f);
                pixels[i * 4 + 1] = (byte)(color.G * 255f);
                pixels[i * 4 + 2] = (byte)(color.B * 255f);
                pixels[i * 4 + 3] = 255;
            }

            return new Texture(width, height, pixels);
        }

        private static SpriteRenderer Sprite(Texture? texture, float pixelsPerUnit = 10f)
        {
            SpriteRenderer sprite = new GameObject("Sprite").AddComponent<SpriteRenderer>();
            sprite.Texture = texture;
            sprite.PixelsPerUnit = pixelsPerUnit;
            return sprite;
        }

        private static void Near(Vector3 expected, Vector3 actual)
        {
            Assert.True(Vector3.Distance(expected, actual) < 1e-4f, $"Expected {expected}, got {actual}.");
        }

        private static void Near(Vector2 expected, Vector2 actual)
        {
            Assert.True(Vector2.Distance(expected, actual) < 1e-4f, $"Expected {expected}, got {actual}.");
        }

        [Fact]
        public void A_sliced_sprite_keeps_its_corners_their_size_and_stretches_the_middle()
        {
            // 30 pixels at 10 a unit: 3 units, with a 10-pixel border all round (a unit, a third of the picture).
            SpriteRenderer sprite = Sprite(Plain(30, 30, Color.White));
            sprite.DrawMode = SpriteDrawMode.Sliced;
            sprite.Border = new Vector4(10f);
            sprite.DrawSize = new Vector2(5f, 4f);

            List<WorldQuad> quads = Draw();

            Assert.Equal(9, quads.Count);
            // The bottom-left corner: a unit square at the bottom-left, showing the picture's bottom-left third.
            WorldQuad corner = quads[0];
            Near(new Vector3(-2.5f, -1f, 0f), corner.TopLeft);
            Near(new Vector3(-1.5f, -2f, 0f), corner.BottomRight);
            Near(new Vector2(0f, 2f / 3f), corner.UvMin);
            Near(new Vector2(1f / 3f, 1f), corner.UvMax);
            // The middle: stretched to 3 × 2, showing the picture's middle third.
            WorldQuad middle = quads[4];
            Near(new Vector3(-1.5f, 1f, 0f), middle.TopLeft);
            Near(new Vector3(1.5f, -1f, 0f), middle.BottomRight);
            Near(new Vector2(1f / 3f), middle.UvMin);
            Near(new Vector2(2f / 3f), middle.UvMax);
        }

        [Fact]
        public void A_sliced_sprite_smaller_than_its_borders_shrinks_them_together()
        {
            SpriteRenderer sprite = Sprite(Plain(30, 30, Color.White));
            sprite.DrawMode = SpriteDrawMode.Sliced;
            sprite.Border = new Vector4(10f);
            sprite.DrawSize = new Vector2(1f, 3f);

            List<WorldQuad> quads = Draw();

            // Across, the two borders share the one unit; there's no middle column left.
            Assert.Equal(6, quads.Count);
            Near(new Vector3(-0.5f, 1.5f, 0f), quads[2].TopLeft);
            Near(new Vector3(0f, 0.5f, 0f), quads[2].BottomRight);
        }

        [Fact]
        public void A_tiled_sprite_repeats_its_picture_and_cuts_the_last_copy_short()
        {
            SpriteRenderer sprite = Sprite(Plain(20, 10, Color.White));
            sprite.DrawMode = SpriteDrawMode.Tiled;
            sprite.DrawSize = new Vector2(5f, 1f);
            sprite.Pivot = Vector2.Zero;
            sprite.FlipX = true;

            List<WorldQuad> quads = Draw();

            Assert.Equal(3, quads.Count);
            Near(new Vector3(4f, 1f, 0f), quads[2].TopLeft);
            Near(new Vector3(5f, 0f, 0f), quads[2].BottomRight);
            // Flipped, each copy runs right to left; the last shows the first half of it that way, from its right edge.
            Near(new Vector2(1f, 0f), quads[0].UvMin);
            Near(new Vector2(0f, 1f), quads[0].UvMax);
            Near(new Vector2(1f, 0f), quads[2].UvMin);
            Near(new Vector2(0.5f, 1f), quads[2].UvMax);
        }

        [Fact]
        public void Sprites_of_pictures_in_an_atlas_draw_from_it_showing_the_same_pixels()
        {
            Texture red = Plain(8, 8, Color.Red), blue = Plain(4, 6, Color.Blue), loose = Plain(4, 4, Color.Green);
            var atlas = new SpriteAtlas { Pictures = [red, blue] };
            SpriteAtlas.Register(atlas);
            Sprite(red);
            Sprite(blue).FlipY = true;
            Sprite(loose);

            List<WorldQuad> quads = Draw();

            Texture packed = Assert.IsType<Texture>(atlas.Texture);
            Assert.Same(packed, quads[0].Texture);
            Assert.Same(packed, quads[1].Texture);
            Assert.Same(loose, quads[2].Texture);
            Assert.Equal(Color.Red, PixelAt(packed, (quads[0].UvMin + quads[0].UvMax) / 2f));
            Assert.Equal(Color.Blue, PixelAt(packed, (quads[1].UvMin + quads[1].UvMax) / 2f));
            // Its corners are the picture's own, a quarter of a pixel in, whichever way up it's drawn.
            Assert.Equal(Color.Blue, PixelAt(packed, quads[1].UvMin + (quads[1].UvMax - quads[1].UvMin) * 0.01f));
            Assert.Equal(Color.Blue, PixelAt(packed, quads[1].UvMax - (quads[1].UvMax - quads[1].UvMin) * 0.01f));
            Assert.Equal(new Vector2(4f, 6f) / new Vector2(packed.Width, packed.Height), Vector2.Abs(quads[1].UvMax - quads[1].UvMin));

            // A picture added to it is packed in from the next frame.
            atlas.Pictures.Add(loose);
            Assert.Same(atlas.Texture, Draw()[2].Texture);
        }

        private static Color PixelAt(Texture texture, Vector2 uv)
        {
            int x = Math.Clamp((int)(uv.X * texture.Width), 0, texture.Width - 1), y = Math.Clamp((int)(uv.Y * texture.Height), 0, texture.Height - 1);
            int i = (y * texture.Width + x) * 4;
            return Color.FromBytes(texture.Pixels[i], texture.Pixels[i + 1], texture.Pixels[i + 2], texture.Pixels[i + 3]);
        }

        [Fact]
        public void Sprite_clips_play_by_name_from_the_sheet_or_from_pictures_and_say_which_frame_they_show()
        {
            Texture sheet = Plain(40, 10, Color.White), a = Plain(2, 2, Color.Red), b = Plain(2, 2, Color.Blue);
            SpriteRenderer sprite = Sprite(sheet);
            sprite.Columns = 4;
            SpriteAnimator animator = sprite.GameObject.AddComponent<SpriteAnimator>();
            animator.Clips =
            [
                new SpriteClip { Name = "Idle", FirstFrame = 2, FrameCount = 2, FramesPerSecond = 10f },
                new SpriteClip { Name = "Hit", Pictures = [a, b], FramesPerSecond = 10f, Loop = false }
            ];
            animator.StartClip = "Idle";
            var shown = new List<int>();
            animator.FrameShown += shown.Add;

            var loop = new GameLoop(new EmptyGame());
            loop.Load();
            RunFrames(loop, 1, 0.01);
            Assert.Equal("Idle", animator.Clip);
            Assert.Equal(2, sprite.Frame);
            RunFrames(loop, 1, 0.1);
            Assert.Equal(3, sprite.Frame);

            // Asked again while it plays, it carries on rather than starting over.
            animator.Play("Idle");
            Assert.Equal(3, sprite.Frame);

            bool finished = false;
            animator.Finished += () => finished = true;
            animator.Play("Hit");
            Assert.Same(a, sprite.Texture);
            RunFrames(loop, 1, 0.1);
            Assert.Same(b, sprite.Texture);
            RunFrames(loop, 2, 0.1);
            Assert.True(finished);
            Assert.Same(b, sprite.Texture);

            // Back to the sheet: its own picture comes back.
            animator.Play("Idle");
            Assert.Same(sheet, sprite.Texture);
            Assert.Equal(2, sprite.Frame);
            Assert.Equal([0, 1, 0, 1, 0], shown);
        }

        private static TileSet Tiles()
        {
            // Four 8-pixel tiles across, two down, with a pixel between them.
            return new TileSet { Texture = Plain(35, 17, Color.White), TileSize = new Vector2(8f), Spacing = 1, PassableTiles = [5] };
        }

        [Fact]
        public void A_tilemap_keeps_its_tiles_through_a_scene_file_and_draws_each_from_its_place_in_the_tile_set()
        {
            TileSet tiles = Tiles();
            Assert.Equal(8, tiles.Count);
            var ground = new GameObject("Ground");
            Tilemap tilemap = ground.AddComponent<Tilemap>();
            tilemap.Tiles = tiles;
            tilemap.CellSize = new Vector2(0.5f);
            tilemap.SetTile(-1, -20, 6);
            tilemap.Fill(0, 0, 2, 1, 1);
            tilemap.ClearTile(1, 1);
            Assert.Equal(6, tilemap.TileCount);
            Assert.Equal((-1, -20, 2, 1), tilemap.Bounds);

            string saved = Serialization.SceneFile.SaveObjects([ground]);
            Scene.Active.Unload();
            Tilemap loaded = Serialization.SceneFile.LoadJson(saved, Scene.Active).Single().GetComponent<Tilemap>()!;
            loaded.Tiles = tiles;
            AddCamera();
            Assert.Equal(6, loaded.GetTile(-1, -20));
            Assert.Equal(1, loaded.GetTile(2, 1));
            Assert.Equal(-1, loaded.GetTile(1, 1));
            Assert.Equal(6, loaded.TileCount);
            Assert.Equal((1, 1), loaded.CellAt(new Vector3(0.7f, 0.9f, 3f)));
            Assert.Equal(new Vector3(0.75f, 0.75f, 0f), loaded.CellCentre(1, 1));

            List<WorldQuad> quads = Draw();

            // The far cell is out of view; the five near it are drawn, each half a unit.
            Assert.Equal(5, quads.Count);
            WorldQuad corner = quads.Single(q => q.BottomLeft == Vector3.Zero);
            Assert.Equal(new Vector3(0.5f, 0.5f, 0f), corner.TopRight);
            // Tile 1: the second along the top row, from pixel 9 to 17 of 35.
            Assert.Equal(new Vector2(9f / 35f, 0f), corner.UvMin);
            Assert.Equal(new Vector2(17f / 35f, 8f / 17f), corner.UvMax);
            Assert.True(corner.Pixelated && corner.Lit);
        }

        [Fact]
        public void The_sprite_shaders_with_2D_lights_compile_for_Vulkan()
        {
            using var compiler = new Rendering.Vulkan.VkShaderCompiler(null!);
            Assert.NotEmpty(compiler.CompileNow("sprite.vert", Silk.NET.Shaderc.ShaderKind.VertexShader, Rendering.Shaders.ShaderLibrary.Build(Rendering.Shaders.ShaderLibrary.SpriteVertex)));
            Assert.NotEmpty(compiler.CompileNow("sprite.frag", Silk.NET.Shaderc.ShaderKind.FragmentShader, Rendering.Shaders.ShaderLibrary.Build(Rendering.Shaders.ShaderLibrary.SpriteFragment)));
        }

        [Fact]
        public void Two_d_lights_fade_out_to_their_radius_and_spots_light_only_their_cone()
        {
            var lamp = new GameObject("Lamp");
            lamp.Transform.Position = new Vector3(2f, 0f, 0f);
            Light2D point = lamp.AddComponent<Light2D>();
            point.Radius = 4f;
            point.InnerRadius = 1f;

            Assert.Equal(1f, point.BrightnessAt(new Vector3(2.5f, 0f, 7f)), 4);
            Assert.Equal(0.5f, point.BrightnessAt(new Vector3(2f, 2.5f, 0f)), 4);
            Assert.Equal(0f, point.BrightnessAt(new Vector3(6.1f, 0f, 0f)), 4);
            // Twice the scale, twice the reach.
            lamp.Transform.Scale = new Vector3(2f);
            Assert.Equal(0.5f, point.BrightnessAt(new Vector3(2f, 5f, 0f)), 4);
            lamp.Transform.Scale = Vector3.One;

            point.Type = Light2DType.Spot;
            point.SpotAngle = 90f;
            point.SpotSoftness = 0f;
            // It points along the object's up: turned a quarter anticlockwise, that's to the left.
            lamp.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f);
            Assert.True(point.BrightnessAt(new Vector3(0f, 0.5f, 0f)) > 0.5f);
            Assert.Equal(0f, point.BrightnessAt(new Vector3(4f, 0f, 0f)), 4);
            Assert.Equal(0f, point.BrightnessAt(new Vector3(2f, -2f, 0f)), 4);
        }

        [Fact]
        public void A_view_gets_the_2D_lights_reaching_into_it_and_lit_sprites_say_so_with_their_layer()
        {
            SpriteRenderer sprite = Sprite(null);
            sprite.GameObject.Layer = 3;
            WorldQuad quad = Assert.Single(Draw());
            Assert.True(quad.Lit);
            Assert.Equal(3, quad.Layer);
            Assert.Equal(2 | (3 << 2), (int)quad.Flags);
            Assert.False(_backend.LastLighting2D);

            var sun = new GameObject("Moonlight").AddComponent<Light2D>();
            sun.Type = Light2DType.Global;
            sun.Intensity = 0.25f;
            var near = new GameObject("Torch").AddComponent<Light2D>();
            var far = new GameObject("Far torch").AddComponent<Light2D>();
            far.Transform.Position = new Vector3(500f, 0f, 0f);

            Draw();

            Assert.True(_backend.LastLighting2D);
            Assert.Equal(2, _backend.LastLights2D.Count);
            Assert.Contains(_backend.LastLights2D, l => l.Radius < 0f && MathF.Abs(l.Color.X - 0.25f) < 1e-4f);
            Assert.Contains(_backend.LastLights2D, l => l.Radius == 4f);
        }
    }
}
