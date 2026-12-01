using StbImageSharp;

namespace Vertex.Rendering
{
    /// <summary>
    /// A 2D RGBA texture. Pure data: the active renderer makes its own GPU copy the first time it is used.
    /// </summary>
    public class Texture : IDisposable
    {
        public int Width { get; private protected set; }
        public int Height { get; private protected set; }

        /// <summary>Width * Height * 4 bytes (RGBA), top row first. Empty for a <see cref="RenderTexture"/>, which only exists on the GPU.</summary>
        public byte[] Pixels { get; private set; }

        /// <summary>
        /// For an HDR file (.hdr): its light as it really is, linear RGB floats (Width * Height * 3, top row first), as
        /// bright as the sun where the sun is. <see cref="Pixels"/> has it squeezed into ordinary colours for drawing on
        /// things; a sky made from it (see <see cref="Lighting.SkyTexture"/>) shows and lights with this. Null otherwise.
        /// </summary>
        public float[]? HdrPixels { get; private set; }

        /// <summary>Raised by <see cref="Dispose"/> so renderers can free their GPU copy.</summary>
        public event Action<Texture>? Disposed;

        /// <summary>Bumped by <see cref="SetPixels"/> (or a render texture's resize), so renderers know to update their copy.</summary>
        public int Version { get; private protected set; }

        /// <param name="rgbaPixels">Width * Height * 4 bytes, top row first.</param>
        public Texture(int width, int height, byte[] rgbaPixels)
        {
            if (rgbaPixels.Length != width * height * 4)
                throw new ArgumentException("Pixel data must be width * height * 4 bytes.", nameof(rgbaPixels));

            Width = width;
            Height = height;
            Pixels = rgbaPixels;
        }

        /// <summary>For textures drawn into by the GPU (see <see cref="RenderTexture"/>), which have no pixels here.</summary>
        private protected Texture(int width, int height)
        {
            Width = width;
            Height = height;
            Pixels = [];
        }

        /// <summary>
        /// Loads a PNG, JPG, BMP, TGA, GIF or HDR file, with the settings kept beside it (see <see cref="TextureSettings"/>):
        /// shrunk to its <see cref="TextureSettings.MaxSize"/>, wrapped, smoothed and compressed as they say.
        /// </summary>
        public static Texture Load(string path)
        {
            TextureSettings settings = TextureSettings.For(path);
            (int width, int height, byte[] pixels, float[]? hdr) = DecodeAny(path, settings.MaxSize);
            var texture = new Texture(width, height, pixels) { Source = Path.GetFullPath(path), HdrPixels = hdr };
            settings.ApplyTo(texture);
            return texture;
        }

        /// <summary>
        /// The picture in <paramref name="path"/> as <see cref="Decode"/> has it, and for an HDR file its real light too
        /// (see <see cref="HdrPixels"/>), with the ordinary copy made from that.
        /// </summary>
        internal static (int Width, int Height, byte[] Pixels, float[]? Hdr) DecodeAny(string path, int maxSize)
        {
            if (!IsHdrFile(path))
            {
                (int width, int height, byte[] pixels) = Decode(path, maxSize);
                return (width, height, pixels, null);
            }

            (int hdrWidth, int hdrHeight, float[] hdr) = DecodeHdr(path, maxSize);
            return (hdrWidth, hdrHeight, Squeeze(hdr), hdr);
        }

        /// <summary>Whether a file holds light brighter than white (a Radiance .hdr), read into <see cref="HdrPixels"/>.</summary>
        public static bool IsHdrFile(string path) => path.EndsWith(".hdr", StringComparison.OrdinalIgnoreCase);

        /// <summary>An HDR file's light, linear RGB floats, halved until neither side is over <paramref name="maxSize"/>.</summary>
        internal static (int Width, int Height, float[] Pixels) DecodeHdr(string path, int maxSize)
        {
            using Stream stream = AssetFiles.OpenRead(path);
            ImageResultFloat image = ImageResultFloat.FromStream(stream, ColorComponents.RedGreenBlue);
            int width = image.Width, height = image.Height;
            float[] pixels = image.Data;
            while ((width > maxSize || height > maxSize) && (width > 1 || height > 1)) (width, height, pixels) = HalveHdr(width, height, pixels);
            return (width, height, pixels);
        }

        /// <summary>Linear RGB floats half the size each way, each the average of the (up to) four it covers.</summary>
        internal static (int Width, int Height, float[] Pixels) HalveHdr(int width, int height, float[] pixels)
        {
            int halfWidth = Math.Max(width / 2, 1), halfHeight = Math.Max(height / 2, 1);
            float[] half = new float[halfWidth * halfHeight * 3];
            for (int y = 0; y < halfHeight; y++)
            {
                int y0 = Math.Min(y * 2, height - 1), y1 = Math.Min(y * 2 + 1, height - 1);
                for (int x = 0; x < halfWidth; x++)
                {
                    int x0 = Math.Min(x * 2, width - 1), x1 = Math.Min(x * 2 + 1, width - 1);
                    for (int c = 0; c < 3; c++)
                    {
                        half[(y * halfWidth + x) * 3 + c] = 0.25f * (pixels[(y0 * width + x0) * 3 + c] + pixels[(y0 * width + x1) * 3 + c] +
                                                                     pixels[(y1 * width + x0) * 3 + c] + pixels[(y1 * width + x1) * 3 + c]);
                    }
                }
            }

            return (halfWidth, halfHeight, half);
        }

        /// <summary>
        /// Its pixels stretched or shrunk to <paramref name="size"/> square (RGBA, top row first): halved while it's at
        /// least twice as big, so detail averages out rather than sparkling, then sampled smoothly between pixels. For
        /// putting different pictures side by side in one image (decals).
        /// </summary>
        internal byte[] Resampled(int size)
        {
            int width = Width, height = Height;
            byte[] pixels = Pixels;
            if (pixels.Length < width * height * 4 || width <= 0 || height <= 0) return new byte[size * size * 4];
            while (width >= size * 2 || height >= size * 2) (width, height, pixels) = Halve(width, height, pixels);

            byte[] result = new byte[size * size * 4];
            for (int y = 0; y < size; y++)
            {
                float fy = Math.Clamp((y + 0.5f) * height / size - 0.5f, 0f, height - 1f);
                int y0 = (int)fy, y1 = Math.Min(y0 + 1, height - 1);
                float ty = fy - y0;
                for (int x = 0; x < size; x++)
                {
                    float fx = Math.Clamp((x + 0.5f) * width / size - 0.5f, 0f, width - 1f);
                    int x0 = (int)fx, x1 = Math.Min(x0 + 1, width - 1);
                    float tx = fx - x0;
                    for (int c = 0; c < 4; c++)
                    {
                        float top = pixels[(y0 * width + x0) * 4 + c] * (1f - tx) + pixels[(y0 * width + x1) * 4 + c] * tx;
                        float bottom = pixels[(y1 * width + x0) * 4 + c] * (1f - tx) + pixels[(y1 * width + x1) * 4 + c] * tx;
                        result[(y * size + x) * 4 + c] = (byte)(top * (1f - ty) + bottom * ty + 0.5f);
                    }
                }
            }

            return result;
        }

        /// <summary>Linear light squeezed into ordinary sRGB pixels: anything brighter than white is white.</summary>
        private static byte[] Squeeze(float[] hdr)
        {
            int count = hdr.Length / 3;
            byte[] pixels = new byte[count * 4];
            for (int i = 0; i < count; i++)
            {
                for (int c = 0; c < 3; c++) pixels[i * 4 + c] = (byte)(MathF.Pow(Math.Clamp(hdr[i * 3 + c], 0f, 1f), 1f / 2.2f) * 255f + 0.5f);
                pixels[i * 4 + 3] = 255;
            }

            return pixels;
        }

        /// <summary>The picture in <paramref name="path"/>, halved until neither side is over <paramref name="maxSize"/>.</summary>
        internal static (int Width, int Height, byte[] Pixels) Decode(string path, int maxSize)
        {
            using Stream stream = AssetFiles.OpenRead(path);
            ImageResult image = ImageResult.FromStream(stream, ColorComponents.RedGreenBlueAlpha);
            int width = image.Width, height = image.Height;
            byte[] pixels = image.Data;
            while ((width > maxSize || height > maxSize) && (width > 1 || height > 1)) (width, height, pixels) = Halve(width, height, pixels);
            return (width, height, pixels);
        }

        /// <summary>A picture half the size each way, each pixel the average of the (up to) four it covers.</summary>
        internal static (int Width, int Height, byte[] Pixels) Halve(int width, int height, byte[] pixels)
        {
            int halfWidth = Math.Max(width / 2, 1), halfHeight = Math.Max(height / 2, 1);
            byte[] half = new byte[halfWidth * halfHeight * 4];
            for (int y = 0; y < halfHeight; y++)
            {
                int y0 = Math.Min(y * 2, height - 1), y1 = Math.Min(y * 2 + 1, height - 1);
                for (int x = 0; x < halfWidth; x++)
                {
                    int x0 = Math.Min(x * 2, width - 1), x1 = Math.Min(x * 2 + 1, width - 1);
                    for (int c = 0; c < 4; c++)
                    {
                        int sum = pixels[(y0 * width + x0) * 4 + c] + pixels[(y0 * width + x1) * 4 + c] +
                                  pixels[(y1 * width + x0) * 4 + c] + pixels[(y1 * width + x1) * 4 + c];
                        half[(y * halfWidth + x) * 4 + c] = (byte)((sum + 2) / 4);
                    }
                }
            }

            return (halfWidth, halfHeight, half);
        }

        /// <summary>
        /// Reads the texture's file again with new <paramref name="settings"/>: for an editor, when its largest size
        /// changes. Everything using it sees the change.
        /// </summary>
        public void Reload(TextureSettings settings)
        {
            if (Source == null || this is RenderTexture) return;
            (int width, int height, byte[] pixels, float[]? hdr) = DecodeAny(Source, settings.MaxSize);
            Width = width;
            Height = height;
            Pixels = pixels;
            HdrPixels = hdr;
            Version++;
            settings.ApplyTo(this);
            TextureCompressor.Request(this);
        }

        /// <summary>What it does past its edges: tiles (Repeat), stretches its edge pixels (Clamp) or tiles mirrored (Mirror).</summary>
        public TextureWrap Wrap { get; set; } = TextureWrap.Repeat;

        /// <summary>How it's smoothed: crisp pixels (Point), or smoothed (Bilinear, or Trilinear, the smoothest).</summary>
        public TextureFilter Filter { get; set; } = TextureFilter.Trilinear;

        /// <summary>
        /// How sharp it stays seen at a slant (a floor stretching away), from 1 (blurry) to 16 (sharpest, a little more
        /// work for the graphics card). 8 to start with.
        /// </summary>
        public int Anisotropy
        {
            get => _anisotropy;
            set => _anisotropy = Math.Clamp(value, 1, 16);
        }

        private int _anisotropy = 8;

        /// <summary>
        /// Whether it has smaller copies of itself for far away (mipmaps), so distant surfaces don't shimmer. On for
        /// nearly everything; off for a picture only ever seen at its own size.
        /// </summary>
        public bool Mipmaps
        {
            get => _mipmaps;
            set
            {
                if (_mipmaps == value) return;
                _mipmaps = value;
                TextureCompressor.Request(this);
            }
        }

        private bool _mipmaps = true;

        /// <summary>
        /// Whether it's a normal map (see <see cref="Material.NormalMap"/>): then it's compressed as one, keeping the two
        /// directions it needs sharp.
        /// </summary>
        public bool IsNormalMap
        {
            get => _isNormalMap;
            set
            {
                if (_isNormalMap == value) return;
                _isNormalMap = value;
                TextureCompressor.Request(this);
            }
        }

        private bool _isNormalMap;

        /// <summary>
        /// How it's kept on the graphics card: as it is, or compressed to a quarter of the memory or less (see
        /// <see cref="TextureCompression"/>). Compressing takes a moment, so it's done in the background the first time
        /// and kept, so it's quick after that; built games have theirs done when they're built. Until it's ready the
        /// texture is drawn as it is, as it is on graphics cards without the usual compression.
        /// </summary>
        public TextureCompression Compression
        {
            get => _compression;
            set
            {
                if (_compression == value) return;
                _compression = value;
                TextureCompressor.Request(this);
            }
        }

        private TextureCompression _compression;

        /// <summary>The compressed copy for the graphics card, once it's made: null until then, and when it isn't compressed.</summary>
        internal CompressedTexture? Compressed
        {
            get => Volatile.Read(ref _compressed);
            set => Volatile.Write(ref _compressed, value);
        }

        private CompressedTexture? _compressed;

        /// <summary>The compressed copy last asked for (its key), so one finished after the texture changed again isn't used.</summary>
        internal string? WantedCompression
        {
            get => Volatile.Read(ref _wantedCompression);
            set => Volatile.Write(ref _wantedCompression, value);
        }

        private string? _wantedCompression;

        /// <summary>
        /// The file the texture was loaded from, so a saved scene can refer to it instead of keeping its pixels. Null for
        /// textures made in code, which are saved whole.
        /// </summary>
        public string? Source { get; set; }

        /// <summary>Decodes an encoded image (PNG, JPG, ...) held in memory.</summary>
        public static Texture FromMemory(byte[] encodedImage)
        {
            ImageResult image = ImageResult.FromMemory(encodedImage, ColorComponents.RedGreenBlueAlpha);
            return new Texture(image.Width, image.Height, image.Data);
        }

        /// <summary>A checkerboard, handy for prototyping floors and walls.</summary>
        public static Texture CreateCheckerboard(Color a, Color b, int squares = 8, int squareSize = 16)
        {
            int size = squares * squareSize;
            byte[] pixels = new byte[size * size * 4];

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    Color c = ((x / squareSize) + (y / squareSize)) % 2 == 0 ? a : b;
                    int i = (y * size + x) * 4;
                    pixels[i] = (byte)(c.R * 255);
                    pixels[i + 1] = (byte)(c.G * 255);
                    pixels[i + 2] = (byte)(c.B * 255);
                    pixels[i + 3] = (byte)(c.A * 255);
                }
            }

            return new Texture(size, size, pixels);
        }

        /// <summary>
        /// A normal map (see <see cref="Material.NormalMap"/>) from a height map: brighter is higher, by its red channel.
        /// Light catches the slopes between high and low as if they were really there. <paramref name="strength"/> is
        /// how steep they look. The map repeats at its edges, so it tiles if the height map does.
        /// </summary>
        public static Texture CreateNormalMap(Texture heightMap, float strength = 2f)
        {
            int width = heightMap.Width, height = heightMap.Height;
            byte[] heights = heightMap.Pixels;
            float Height(int x, int y) => heights[(((y + height) % height) * width + (x + width) % width) * 4] / 255f;

            byte[] pixels = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    // How the height changes across (u) and down (v, the way the rows go), and the surface tilted to match.
                    float slopeU = (Height(x + 1, y) - Height(x - 1, y)) * strength;
                    float slopeV = (Height(x, y + 1) - Height(x, y - 1)) * strength;
                    var normal = System.Numerics.Vector3.Normalize(new System.Numerics.Vector3(-slopeU, -slopeV, 1f));

                    int i = (y * width + x) * 4;
                    pixels[i] = (byte)MathF.Round((normal.X * 0.5f + 0.5f) * 255f);
                    pixels[i + 1] = (byte)MathF.Round((normal.Y * 0.5f + 0.5f) * 255f);
                    pixels[i + 2] = (byte)MathF.Round((normal.Z * 0.5f + 0.5f) * 255f);
                    pixels[i + 3] = 255;
                }
            }

            return new Texture(width, height, pixels);
        }

        /// <summary>
        /// Replaces a rectangle of pixels (RGBA, top row first). The renderer re-uploads the texture before it's next drawn.
        /// </summary>
        public void SetPixels(int x, int y, int width, int height, ReadOnlySpan<byte> rgbaPixels)
        {
            if (this is RenderTexture) throw new InvalidOperationException("A render texture's pixels are drawn by a camera, not set.");

            if (x < 0 || y < 0 || x + width > Width || y + height > Height)
                throw new ArgumentOutOfRangeException(nameof(x), "The rectangle must fit inside the texture.");
            if (rgbaPixels.Length != width * height * 4)
                throw new ArgumentException("Pixel data must be width * height * 4 bytes.", nameof(rgbaPixels));

            for (int row = 0; row < height; row++)
            {
                rgbaPixels.Slice(row * width * 4, width * 4).CopyTo(Pixels.AsSpan(((y + row) * Width + x) * 4));
            }

            Version++;
            if (Compression != TextureCompression.None) TextureCompressor.Request(this);
        }

        /// <summary>Says <see cref="Pixels"/> were changed in place (a terrain's paint), so it's uploaded again before it's next drawn.</summary>
        internal void PixelsChanged()
        {
            Version++;
            if (Compression != TextureCompression.None) TextureCompressor.Request(this);
        }

        /// <summary>Frees the GPU copy. The texture is uploaded again if it is used afterwards.</summary>
        public void Dispose()
        {
            Disposed?.Invoke(this);
            Disposed = null;
        }
    }
}
