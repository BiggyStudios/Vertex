using Vertex.Editor.Editing;
using Vertex.Rendering;

namespace Vertex.Editor.Tests
{
    /// <summary>Textures' settings files: kept out of sight in Assets, and taken into built games with the compressed copies.</summary>
    public class TextureAssetTests : EditorTest
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "VertexEditorTests", Guid.NewGuid().ToString("N"));
        private static readonly string _cache = TextureCompressor.CacheFolder;

        public TextureAssetTests()
        {
            Directory.CreateDirectory(Path.Combine(_folder, "Assets"));
            TextureCompressor.CacheFolder = Path.Combine(_folder, "Cache");
        }

        public override void Dispose()
        {
            base.Dispose();
            TextureCompressor.CacheFolder = _cache;
            try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
        }

        private string Picture(string name)
        {
            string path = Path.Combine(_folder, "Assets", name);
            using var writer = new BinaryWriter(File.Create(path));
            writer.Write(new byte[] { 0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
            writer.Write((short)8);
            writer.Write((short)8);
            writer.Write((byte)32);
            writer.Write((byte)0x28);
            for (int i = 0; i < 64; i++) writer.Write(new byte[] { (byte)(i * 4), 90, 200, 255 });
            return path;
        }

        [Fact]
        public void Settings_files_are_hidden_and_builds_take_them_with_the_compressed_copies()
        {
            string brick = Picture("Brick.tga");
            new TextureSettings { Compression = TextureCompression.HighQuality, Wrap = TextureWrap.Clamp }.Save(brick);
            Picture("Plain.tga");

            using var assets = new AssetDatabase(Path.Combine(_folder, "Assets"));
            Assert.Equal(["Brick.tga", "Plain.tga"], assets.List(assets.Root).Select(e => e.Name));
            Assert.DoesNotContain(assets.AllFiles(), e => e.Path.EndsWith(TextureSettings.Extension));

            string build = Path.Combine(_folder, "Build");
            GameBuilder.CopyAssets(assets.Root, build);
            Assert.Equal(["Brick.tga", "Brick.tga.compressed", "Brick.tga.texture", "Plain.tga"],
                Directory.GetFiles(build).Select(Path.GetFileName).Order());
        }
    }
}
