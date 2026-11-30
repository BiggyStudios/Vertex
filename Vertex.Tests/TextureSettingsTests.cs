using Vertex.Rendering;

namespace Vertex.Tests
{
    public class TextureSettingsTests : EngineTest
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "VertexTests", Guid.NewGuid().ToString("N"));
        private static readonly string _cache = TextureCompressor.CacheFolder;

        public TextureSettingsTests()
        {
            Directory.CreateDirectory(_folder);
            TextureCompressor.CacheFolder = Path.Combine(_folder, "Cache");
        }

        public override void Dispose()
        {
            base.Dispose();
            TextureCompressor.CacheFolder = _cache;
            try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
        }

        /// <summary>A picture file (uncompressed TGA, top row first) of <paramref name="size"/> square, see-through where <paramref name="clear"/> says.</summary>
        private string Picture(string name, int size, Func<int, int, bool>? clear = null)
        {
            string path = Path.Combine(_folder, name);
            using var writer = new BinaryWriter(File.Create(path));
            writer.Write(new byte[] { 0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
            writer.Write((short)size);
            writer.Write((short)size);
            writer.Write((byte)32);
            writer.Write((byte)0x28);
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    // Blue, green, red, alpha.
                    writer.Write((byte)(x * 255 / Math.Max(size - 1, 1)));
                    writer.Write((byte)(y * 255 / Math.Max(size - 1, 1)));
                    writer.Write((byte)128);
                    writer.Write(clear?.Invoke(x, y) == true ? (byte)0 : (byte)255);
                }
            }

            return path;
        }

        [Fact]
        public void A_textures_settings_are_kept_beside_it_and_used_when_its_loaded()
        {
            string path = Picture("Brick.tga", 64);
            Texture plain = Texture.Load(path);
            Assert.Equal((TextureWrap.Repeat, TextureFilter.Trilinear, 8, true, TextureCompression.None), (plain.Wrap, plain.Filter, plain.Anisotropy, plain.Mipmaps, plain.Compression));

            new TextureSettings { Wrap = TextureWrap.Clamp, Filter = TextureFilter.Point, Anisotropy = 2, Mipmaps = false, MaxSize = 16 }.Save(path);
            Assert.True(File.Exists(path + TextureSettings.Extension));

            Texture loaded = Texture.Load(path);
            Assert.Equal((TextureWrap.Clamp, TextureFilter.Point, 2, false), (loaded.Wrap, loaded.Filter, loaded.Anisotropy, loaded.Mipmaps));
            Assert.Equal((16, 16), (loaded.Width, loaded.Height));

            // All back as they start: no file is kept.
            new TextureSettings().Save(path);
            Assert.False(File.Exists(path + TextureSettings.Extension));
        }

        [Fact]
        public void A_texture_reloads_at_a_new_largest_size()
        {
            string path = Picture("Big.tga", 64);
            Texture texture = Texture.Load(path);
            int version = texture.Version;

            texture.Reload(new TextureSettings { MaxSize = 20 });

            Assert.Equal((16, 16), (texture.Width, texture.Height));
            Assert.Equal(16 * 16 * 4, texture.Pixels.Length);
            Assert.True(texture.Version > version);
        }

        [Fact]
        public void Halving_averages_each_four_pixels()
        {
            byte[] pixels = [0, 0, 0, 255, 100, 0, 0, 255, 0, 200, 0, 255, 0, 0, 40, 255];
            (int width, int height, byte[] half) = Texture.Halve(2, 2, pixels);
            Assert.Equal((1, 1), (width, height));
            Assert.Equal([25, 50, 10, 255], half);
        }

        [Fact]
        public void Compression_picks_its_layout_by_settings_and_see_through_pixels()
        {
            var opaque = new Texture(8, 8, Enumerable.Repeat((byte)255, 8 * 8 * 4).ToArray());
            var clear = new Texture(8, 8, new byte[8 * 8 * 4]);
            Assert.Equal(CompressedFormat.Bc1, TextureCompressor.FormatFor(opaque));
            Assert.Equal(CompressedFormat.Bc3, TextureCompressor.FormatFor(clear));

            opaque.IsNormalMap = true;
            Assert.Equal(CompressedFormat.Bc5, TextureCompressor.FormatFor(opaque));
            clear.Compression = TextureCompression.HighQuality;
            Assert.Equal(CompressedFormat.Bc7, TextureCompressor.FormatFor(clear));
        }

        [Fact]
        public void A_compressed_copy_has_every_level_of_blocks_and_is_kept_for_next_time()
        {
            string path = Picture("Tiles.tga", 32);
            new TextureSettings { Compression = TextureCompression.Normal }.Save(path);

            Texture texture = Texture.Load(path);
            Assert.Equal(TextureCompression.Normal, texture.Compression);
            for (int i = 0; i < 500 && texture.Compressed == null; i++) Thread.Sleep(10);

            CompressedTexture compressed = Assert.IsType<CompressedTexture>(texture.Compressed);
            Assert.Equal(CompressedFormat.Bc1, compressed.Format);
            // 32, 16, 8, 4, 2 and 1 across: 8 bytes for every 4 x 4 block (and a whole block for the smallest).
            Assert.Equal([512, 128, 32, 8, 8, 8], compressed.Levels.Select(l => l.Length));

            // Loaded again, it's there straight away.
            Texture again = Texture.Load(path);
            Assert.NotNull(again.Compressed);
            Assert.Equal(compressed.Key, again.Compressed!.Key);

            // Without mipmaps, it's another copy: one level.
            again.Mipmaps = false;
            for (int i = 0; i < 500 && again.Compressed?.Levels.Length != 1; i++) Thread.Sleep(10);
            Assert.Single(again.Compressed!.Levels);
        }

        [Fact]
        public void A_built_game_finds_the_compressed_copy_made_for_it_beside_the_texture()
        {
            string path = Picture("Leaves.tga", 16, (x, y) => x < 8);
            new TextureSettings { Compression = TextureCompression.Normal }.Save(path);

            string made = Assert.IsType<string>(TextureCompressor.BuiltCopyFor(path));
            File.Copy(made, path + TextureCompressor.BuiltExtension);
            Directory.Delete(TextureCompressor.CacheFolder, recursive: true);

            Texture texture = Texture.Load(path);
            Assert.Equal(CompressedFormat.Bc3, texture.Compressed?.Format);
            Assert.Null(TextureCompressor.BuiltCopyFor(Picture("Plain.tga", 8)));
        }
    }
}
