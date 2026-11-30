using Vertex.Editor.Editing;
using Vertex.Editor.Gui;
using Vertex.Rendering;

namespace Vertex.Editor.Tests
{
    /// <summary>
    /// Textures' settings files: kept out of sight in Assets, taken into built games with the compressed copies, and
    /// shown in the inspector's picture as they're changed.
    /// </summary>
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

        [Fact]
        public void The_inspectors_picture_follows_the_settings_as_theyre_changed()
        {
            string path = Picture("Shell.tga");
            Project.Create(Path.Combine(_folder, "Game" + Project.Extension), "Game");
            var app = new EditorApp();
            app.Context.OpenProject(_folder);
            app.Context.Selection.SelectAsset(new AssetEntry(path, AssetKind.Texture));

            Texture Shown(Func<Texture, bool> done, string what)
            {
                var waited = System.Diagnostics.Stopwatch.StartNew();
                while (true)
                {
                    Frame(app);
                    if (Thumbnails.Get(path) is { } picture && done(picture)) return picture;
                    Assert.True(waited.Elapsed < TimeSpan.FromSeconds(10), what);
                    Thread.Sleep(5);
                }
            }

            Texture smooth = Shown(_ => true, "It wasn't shown.");
            Assert.Equal(8, smooth.Width);
            Assert.NotEqual(TextureFilter.Point, smooth.Filter);

            TextureSettings settings = app.Inspector.TextureSettingsShown(path)!;
            SetValue.Apply(app.Context.History, "Set Filter", settings, typeof(TextureSettings).GetProperty(nameof(TextureSettings.Filter))!, TextureFilter.Point);
            Shown(p => p.Filter == TextureFilter.Point, "Set to Point, it wasn't drawn with square pixels.");

            SetValue.Apply(app.Context.History, "Set Max Size", settings, typeof(TextureSettings).GetProperty(nameof(TextureSettings.MaxSize))!, 4);
            Shown(p => p.Width == 4, "Given a Max Size of 4, it wasn't shown halved.");

            // Undone, it's as it was.
            app.Context.History.Undo();
            app.Context.History.Undo();
            Shown(p => p.Width == 8 && p.Filter != TextureFilter.Point, "Undone, it wasn't shown as it was.");
        }
    }
}
