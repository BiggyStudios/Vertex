using System.Security.Cryptography;

using BCnEncoder.Encoder;
using BCnEncoder.Shared;

namespace Vertex.Rendering
{
    /// <summary>The block-compressed layouts textures are kept in on the graphics card (see <see cref="TextureCompression"/>).</summary>
    internal enum CompressedFormat
    {
        /// <summary>8 bytes per 4×4 pixels: colour, alpha on or off.</summary>
        Bc1,

        /// <summary>16 bytes per 4×4: colour, and smooth alpha.</summary>
        Bc3,

        /// <summary>16 bytes per 4×4: two channels (red and green), each kept sharp: normal maps.</summary>
        Bc5,

        /// <summary>16 bytes per 4×4: colour and alpha, close to the original.</summary>
        Bc7
    }

    /// <summary>A texture compressed for the graphics card: each mipmap level's blocks, the largest first.</summary>
    internal sealed class CompressedTexture(string key, CompressedFormat format, int width, int height, byte[][] levels)
    {
        /// <summary>What it was made from (see <see cref="TextureCompressor.Key"/>), so it isn't used for anything else.</summary>
        public string Key { get; } = key;
        public CompressedFormat Format { get; } = format;
        public int Width { get; } = width;
        public int Height { get; } = height;
        public byte[][] Levels { get; } = levels;
    }

    /// <summary>
    /// Makes textures' compressed copies (see <see cref="Texture.Compression"/>). Each is made once: kept in a folder of the
    /// user's (<see cref="CacheFolder"/>), and in a built game beside the texture ("Brick.png.compressed", made by the
    /// editor as it builds), so a game never waits for one. One that isn't there yet is made in the background, and the
    /// texture is drawn as it is until it's ready.
    /// </summary>
    internal static class TextureCompressor
    {
        /// <summary>The end of a compressed copy's name beside its texture in a built game.</summary>
        public const string BuiltExtension = ".compressed";

        // Goes up when copies are made differently, so old ones aren't used.
        private const int _version = 1;
        private static readonly byte[] _magic = "VXBC"u8.ToArray();

        /// <summary>Where compressed copies are kept between runs.</summary>
        public static string CacheFolder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vertex", "TextureCache");

        /// <summary>How many are being made in the background now.</summary>
        public static int Making => Volatile.Read(ref _making);
        private static int _making;

        /// <summary>The layout a texture is compressed to, for its settings and whether it has see-through pixels.</summary>
        public static CompressedFormat FormatFor(Texture texture) => FormatFor(texture.IsNormalMap, texture.Compression, texture.Pixels);

        private static CompressedFormat FormatFor(bool normalMap, TextureCompression compression, byte[] pixels)
        {
            if (normalMap) return CompressedFormat.Bc5;
            if (compression == TextureCompression.HighQuality) return CompressedFormat.Bc7;
            return IsOpaque(pixels) ? CompressedFormat.Bc1 : CompressedFormat.Bc3;
        }

        /// <summary>
        /// For building a game: the file holding texture file <paramref name="texturePath"/>'s compressed copy, as its
        /// settings say, made now if it isn't kept already (slow: seconds for a big one). Null if it isn't compressed. The
        /// game finds it beside the texture as "<c>Brick.png.compressed</c>".
        /// </summary>
        public static string? BuiltCopyFor(string texturePath)
        {
            TextureSettings settings = TextureSettings.For(texturePath);
            if (settings.Compression == TextureCompression.None) return null;

            (int width, int height, byte[] pixels) = Texture.Decode(texturePath, settings.MaxSize);
            CompressedFormat format = FormatFor(settings.NormalMap, settings.Compression, pixels);
            string key = Key(pixels, width, height, format, settings.Mipmaps);
            string path = CachePath(key);
            if (Read(path, key) == null) Write(path, Compress(pixels, width, height, format, settings.Mipmaps, key));
            return File.Exists(path) ? path : null;
        }

        private static bool IsOpaque(byte[] pixels)
        {
            for (int i = 3; i < pixels.Length; i += 4)
            {
                if (pixels[i] != 255) return false;
            }

            return true;
        }

        /// <summary>A name for these pixels compressed this way: the same pixels and settings always give the same one.</summary>
        public static string Key(byte[] pixels, int width, int height, CompressedFormat format, bool mipmaps)
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            hash.AppendData(pixels);
            hash.AppendData(BitConverter.GetBytes(width));
            hash.AppendData(BitConverter.GetBytes(height));
            hash.AppendData(BitConverter.GetBytes((int)format));
            hash.AppendData(BitConverter.GetBytes(mipmaps));
            hash.AppendData(BitConverter.GetBytes(_version));
            return Convert.ToHexString(hash.GetHashAndReset(), 0, 16);
        }

        /// <summary>
        /// Makes sure <paramref name="texture"/>'s compressed copy matches it: found where it's kept, or set going in the
        /// background. Called when it's loaded and when its pixels or settings change.
        /// </summary>
        public static void Request(Texture texture)
        {
            if (texture.Compression == TextureCompression.None || texture is RenderTexture || texture.Pixels.Length == 0)
            {
                texture.Compressed = null;
                return;
            }

            byte[] pixels = texture.Pixels;
            int width = texture.Width, height = texture.Height;
            bool mipmaps = texture.Mipmaps;
            CompressedFormat format = FormatFor(texture);
            string key = Key(pixels, width, height, format, mipmaps);
            if (texture.Compressed?.Key == key) return;

            texture.WantedCompression = key;
            if ((Read(texture.Source is { } source ? source + BuiltExtension : null, key) ?? Read(CachePath(key), key)) is { } found)
            {
                texture.Compressed = found;
                return;
            }

            // Drawn as it is until it's ready. The pixels are copied, in case they change meanwhile.
            texture.Compressed = null;
            byte[] copy = (byte[])pixels.Clone();
            Interlocked.Increment(ref _making);
            Task.Run(() =>
            {
                try
                {
                    CompressedTexture made = Compress(copy, width, height, format, mipmaps, key);
                    Write(CachePath(key), made);
                    if (texture.WantedCompression == key) texture.Compressed = made;
                }
                catch (Exception exception)
                {
                    Log.Warning($"Couldn't compress {(texture.Source != null ? Path.GetFileName(texture.Source) : "a texture")}: {exception.Message}");
                }
                finally
                {
                    Interlocked.Decrement(ref _making);
                }
            });
        }

        /// <summary>
        /// The compressed copy of <paramref name="texture"/> as its settings say, made now if it isn't kept already: for
        /// building a game. Null if it isn't to be compressed.
        /// </summary>
        public static CompressedTexture? CompressNow(Texture texture)
        {
            if (texture.Compression == TextureCompression.None || texture.Pixels.Length == 0) return null;
            CompressedFormat format = FormatFor(texture);
            string key = Key(texture.Pixels, texture.Width, texture.Height, format, texture.Mipmaps);
            if (Read(CachePath(key), key) is { } kept) return kept;

            CompressedTexture made = Compress(texture.Pixels, texture.Width, texture.Height, format, texture.Mipmaps, key);
            Write(CachePath(key), made);
            return made;
        }

        /// <summary>Compresses pixels, with their smaller copies if <paramref name="mipmaps"/>. Slow: seconds for a big one at high quality.</summary>
        public static CompressedTexture Compress(byte[] pixels, int width, int height, CompressedFormat format, bool mipmaps, string key)
        {
            var encoder = new BcEncoder();
            encoder.OutputOptions.GenerateMipMaps = mipmaps;
            encoder.OutputOptions.Quality = CompressionQuality.Balanced;
            encoder.OutputOptions.Format = format switch
            {
                CompressedFormat.Bc1 => CompressionFormat.Bc1,
                CompressedFormat.Bc3 => CompressionFormat.Bc3,
                CompressedFormat.Bc5 => CompressionFormat.Bc5,
                _ => CompressionFormat.Bc7
            };
            encoder.Options.IsParallel = true;
            byte[][] levels = encoder.EncodeToRawBytes(pixels, width, height, PixelFormat.Rgba32);
            return new CompressedTexture(key, format, width, height, levels);
        }

        private static string CachePath(string key) => Path.Combine(CacheFolder, key + ".bcn");

        /// <summary>Writes a compressed copy: "VXBC", the key, its layout and size, then each level's length and blocks.</summary>
        public static void Write(string path, CompressedTexture texture)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                string temporary = path + ".part";
                using (var writer = new BinaryWriter(File.Create(temporary)))
                {
                    writer.Write(_magic);
                    writer.Write(texture.Key);
                    writer.Write((int)texture.Format);
                    writer.Write(texture.Width);
                    writer.Write(texture.Height);
                    writer.Write(texture.Levels.Length);
                    foreach (byte[] level in texture.Levels)
                    {
                        writer.Write(level.Length);
                        writer.Write(level);
                    }
                }

                File.Move(temporary, path, overwrite: true);
            }
            catch (IOException exception)
            {
                Log.Warning($"Couldn't keep a compressed texture: {exception.Message}");
            }
            catch (UnauthorizedAccessException exception)
            {
                Log.Warning($"Couldn't keep a compressed texture: {exception.Message}");
            }
        }

        /// <summary>The compressed copy in <paramref name="path"/> (read through <see cref="AssetFiles"/>), if it's there and made from <paramref name="key"/>.</summary>
        public static CompressedTexture? Read(string? path, string key)
        {
            if (path == null || !AssetFiles.Exists(path)) return null;
            try
            {
                using var reader = new BinaryReader(AssetFiles.OpenRead(path));
                if (!reader.ReadBytes(4).AsSpan().SequenceEqual(_magic) || reader.ReadString() != key) return null;
                var format = (CompressedFormat)reader.ReadInt32();
                int width = reader.ReadInt32(), height = reader.ReadInt32();
                var levels = new byte[reader.ReadInt32()][];
                for (int i = 0; i < levels.Length; i++) levels[i] = reader.ReadBytes(reader.ReadInt32());
                return new CompressedTexture(key, format, width, height, levels);
            }
            catch (Exception exception) when (exception is IOException or EndOfStreamException or ArgumentException)
            {
                return null;
            }
        }
    }
}
