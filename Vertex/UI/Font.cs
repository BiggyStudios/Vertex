using System.Drawing;
using System.Numerics;

using FontStashSharp;
using FontStashSharp.Interfaces;

using Vertex.Rendering;

namespace Vertex.UI
{
    /// <summary>
    /// A TrueType or OpenType font for <see cref="Canvas.DrawText"/>, sharp at any size. Letters are drawn into a
    /// texture the first time each one is used at each size, so any character the font has just works. Characters it
    /// hasn't got come from the fonts the <see cref="Localization"/> tables give the current language (and then the other
    /// languages), the one nearest its weight first, and last from the engine's Noto Sans (bold behind a bold font).
    /// </summary>
    public sealed class Font : IDisposable
    {
        // Its own files: the font, then any fallbacks it was loaded with.
        private readonly byte[][] _files;

        // Its letters' sets, one for each set of fallback fonts it's been drawn with (a language's), made when first needed.
        private readonly Dictionary<string, FontSystem> _systems = new(StringComparer.Ordinal);
        private FontSystem? _fonts;
        private string? _fontsKey;

        private Font(byte[][] files)
        {
            _files = files;
            Weight = WeightOf(files[0]);
        }

        /// <summary>
        /// Loads a .ttf or .otf file. Fallback files are used for characters the first one doesn't have,
        /// such as a Japanese font behind a Latin one.
        /// </summary>
        public static Font Load(string path, params string[] fallbackPaths) =>
            new([AssetFiles.ReadAllBytes(path), .. fallbackPaths.Select(AssetFiles.ReadAllBytes)]) { Source = Path.GetFullPath(path) };

        /// <summary>A font from the bytes of a .ttf or .otf file.</summary>
        public static Font FromBytes(byte[] file) => new([file]);

        /// <summary>The file it was loaded from, if it was: how saved scenes refer to it.</summary>
        public string? Source { get; internal set; }

        /// <summary>How heavy it is, as its file says: 400 regular, 700 bold.</summary>
        public int Weight { get; }

        /// <summary>A font file's weight (its OS/2 table's), 400 if it doesn't say.</summary>
        internal static int WeightOf(byte[] file)
        {
            try
            {
                // The table directory: how many tables, then 16 bytes each (tag, checksum, offset, length). A collection's first font.
                int start = file[0] == 't' && file[1] == 't' && file[2] == 'c' && file[3] == 'f' ? Big32(file, 12) : 0;
                int tables = Big16(file, start + 4);
                for (int i = 0; i < tables; i++)
                {
                    int entry = start + 12 + i * 16;
                    if (file[entry] != 'O' || file[entry + 1] != 'S' || file[entry + 2] != '/' || file[entry + 3] != '2') continue;
                    int weight = Big16(file, Big32(file, entry + 8) + 4);
                    return weight is >= 100 and <= 1000 ? weight : 400;
                }
            }
            catch (IndexOutOfRangeException)
            {
                // Not a font file that can be read into: taken as regular.
            }

            return 400;
        }

        private static int Big16(byte[] bytes, int at) => (bytes[at] << 8) | bytes[at + 1];
        private static int Big32(byte[] bytes, int at) => (bytes[at] << 24) | (bytes[at + 1] << 16) | (bytes[at + 2] << 8) | bytes[at + 3];

        /// <summary>Its letters' set for the language now: its own files, the languages' fonts, then Noto Sans.</summary>
        private FontSystem Fonts
        {
            get
            {
                string key = Localization.FontsKey;
                if (_fonts != null && key == _fontsKey) return _fonts;
                _fontsKey = key;
                if (_systems.TryGetValue(key, out FontSystem? made)) return _fonts = made;

                var fonts = new FontSystem();
                foreach (byte[] file in _files) fonts.AddFont(file);
                foreach (byte[] file in Localization.FallbackFonts(Weight)) fonts.AddFont(file);
                // The engine's Noto Sans last, bold behind a heavy font, so Greek and Cyrillic keep their weight.
                byte[] noto = Weight >= 600 ? NotoSansBold() : NotoSans();
                if (!_files.Contains(noto)) fonts.AddFont(noto);
                _systems[key] = fonts;
                return _fonts = fonts;
            }
        }

        private static Font? _default, _defaultBold;

        /// <summary>
        /// Noto Sans, which comes with the engine: for text with no font of its own (a UI text that hasn't been given
        /// one), so there's always something to draw with. Under the SIL Open Font License (see UI/Fonts/OFL.txt).
        /// </summary>
        public static Font Default => _default ??= FromBytes(NotoSans());

        /// <summary>The bold Noto Sans that comes with the engine.</summary>
        public static Font DefaultBold => _defaultBold ??= FromBytes(NotoSansBold());

        private static byte[]? _notoSans, _notoSansBold;

        private static byte[] NotoSansBold() => _notoSansBold ??= EmbeddedFile("NotoSans-Bold.ttf");

        /// <summary>The engine's Noto Sans file: the last fallback of every font.</summary>
        private static byte[] NotoSans() => _notoSans ??= EmbeddedFile("NotoSans-Regular.ttf");

        private static byte[] EmbeddedFile(string name)
        {
            using Stream stream = typeof(Font).Assembly.GetManifestResourceStream("Vertex.Fonts." + name)
                                  ?? throw new InvalidOperationException($"The engine's font {name} is missing.");
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return memory.ToArray();
        }

        /// <summary>The width and height of <paramref name="text"/> at <paramref name="size"/> pixels.</summary>
        public Vector2 Measure(string text, float size) => string.IsNullOrEmpty(text) ? Vector2.Zero : Fonts.GetFont(size).MeasureString(text);

        /// <summary>How far apart lines of text are at <paramref name="size"/> pixels.</summary>
        public float LineHeight(float size) => Fonts.GetFont(size).LineHeight;

        internal void Draw(string text, Vector2 position, Vector4 premultipliedColor, float size)
        {
            var color = new FSColor(premultipliedColor.X, premultipliedColor.Y, premultipliedColor.Z, premultipliedColor.W);
            Fonts.GetFont(size).DrawText(FontRenderer.Instance, text, position, color);
        }

        /// <summary>
        /// One letter laid out by <see cref="Layout"/>: its corners in pixels from the line's top-left (y down), and where
        /// it is in the letters' texture. The texture is premultiplied, white where there's ink.
        /// </summary>
        internal readonly record struct Glyph(Texture Texture, Vector2 TopLeft, Vector2 TopRight, Vector2 BottomRight, Vector2 BottomLeft, Vector2 UvMin, Vector2 UvMax);

        /// <summary>
        /// Lays out one line of <paramref name="text"/> at <paramref name="size"/> pixels into <paramref name="into"/>, without
        /// drawing it: for text placed in the world rather than on the screen.
        /// </summary>
        internal void Layout(string text, float size, List<Glyph> into)
        {
            if (string.IsNullOrEmpty(text)) return;

            GlyphCollector.Instance.Into = into;
            Fonts.GetFont(size).DrawText(GlyphCollector.Instance, text, Vector2.Zero, FSColor.White);
            GlyphCollector.Instance.Into = null;
        }

        public void Dispose()
        {
            foreach (FontSystem fonts in _systems.Values) fonts.Dispose();
            _systems.Clear();
            _fonts = null;
        }

        /// <summary>Takes the letters FontStashSharp lays out as glyphs, rather than canvas quads. Shares the canvas's textures.</summary>
        private sealed class GlyphCollector : IFontStashRenderer2
        {
            public static readonly GlyphCollector Instance = new();

            public List<Glyph>? Into;

            public ITexture2DManager TextureManager => FontRenderer.Instance;

            public void DrawQuad(object texture, ref VertexPositionColorTexture topLeft, ref VertexPositionColorTexture topRight,
                ref VertexPositionColorTexture bottomLeft, ref VertexPositionColorTexture bottomRight)
            {
                Into?.Add(new Glyph((Texture)texture, Flat(topLeft), Flat(topRight), Flat(bottomRight), Flat(bottomLeft),
                    topLeft.TextureCoordinate, bottomRight.TextureCoordinate));
            }

            private static Vector2 Flat(in VertexPositionColorTexture vertex) => new(vertex.Position.X, vertex.Position.Y);
        }

        /// <summary>
        /// How FontStashSharp gets at the engine: its glyph textures are ordinary <see cref="Texture"/>s,
        /// and each letter it lays out becomes a quad on the <see cref="Canvas"/>.
        /// </summary>
        private sealed class FontRenderer : IFontStashRenderer2, ITexture2DManager
        {
            public static readonly FontRenderer Instance = new();

            public ITexture2DManager TextureManager => this;

            public object CreateTexture(int width, int height) => new Texture(width, height, new byte[width * height * 4]);

            public Point GetTextureSize(object texture)
            {
                var t = (Texture)texture;
                return new Point(t.Width, t.Height);
            }

            public void SetTextureData(object texture, Rectangle bounds, byte[] data)
            {
                // FontStashSharp reuses one buffer for every glyph, so it's often bigger than this one needs.
                ((Texture)texture).SetPixels(bounds.X, bounds.Y, bounds.Width, bounds.Height, data.AsSpan(0, bounds.Width * bounds.Height * 4));
            }

            public void DrawQuad(object texture, ref VertexPositionColorTexture topLeft, ref VertexPositionColorTexture topRight,
                ref VertexPositionColorTexture bottomLeft, ref VertexPositionColorTexture bottomRight)
            {
                Canvas.AddQuad(new CanvasQuad((Texture)texture, ToVertex(topLeft), ToVertex(topRight), ToVertex(bottomRight), ToVertex(bottomLeft)));
            }

            private static CanvasVertex ToVertex(in VertexPositionColorTexture vertex) =>
                new(new Vector2(vertex.Position.X, vertex.Position.Y), vertex.TextureCoordinate, vertex.Color.ToVector4());
        }
    }
}
