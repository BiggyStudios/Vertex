using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vertex.Rendering
{
    /// <summary>What a texture does past its edges, where texture coordinates go below 0 or above 1.</summary>
    public enum TextureWrap
    {
        /// <summary>Tiles: the picture starts again (floors, walls, anything that repeats).</summary>
        Repeat,

        /// <summary>Its edge pixels carry on: for pictures that mustn't tile (decals, signs, skies), so no seam bleeds in from the far side.</summary>
        Clamp,

        /// <summary>Tiles, every other copy mirrored, so the seams match.</summary>
        Mirror
    }

    /// <summary>How a texture is smoothed between its pixels, and between its smaller copies (mipmaps) further away.</summary>
    public enum TextureFilter
    {
        /// <summary>Crisp square pixels, nothing blended: pixel art, the retro look.</summary>
        Point,

        /// <summary>Smoothed between pixels, each distance using its nearest smaller copy (a line can show where they change).</summary>
        Bilinear,

        /// <summary>Smoothed between pixels and between smaller copies too: the smoothest, for nearly everything.</summary>
        Trilinear
    }

    /// <summary>How a texture is kept on the graphics card (see <see cref="Texture.Compression"/>).</summary>
    public enum TextureCompression
    {
        /// <summary>As it is: 4 bytes a pixel, exact.</summary>
        None,

        /// <summary>
        /// A quarter to an eighth of the memory, a little blockier up close (BC1, or BC3 with see-through parts; BC5 for
        /// normal maps). Quick to make.
        /// </summary>
        Normal,

        /// <summary>A quarter of the memory and hard to tell from the original (BC7; BC5 for normal maps). Slower to make.</summary>
        HighQuality
    }

    /// <summary>
    /// A texture file's settings: kept in a small file beside it ("Brick.png.texture") and used whenever it's loaded, in the
    /// editor and in the built game. Changed in the editor by selecting the texture.
    /// </summary>
    public sealed class TextureSettings
    {
        /// <summary>The end of the settings file's name, after the texture's own ("Brick.png" + ".texture").</summary>
        public const string Extension = ".texture";

        /// <inheritdoc cref="Texture.Wrap"/>
        public TextureWrap Wrap { get; set; } = TextureWrap.Repeat;

        /// <inheritdoc cref="Texture.Filter"/>
        public TextureFilter Filter { get; set; } = TextureFilter.Trilinear;

        /// <inheritdoc cref="Texture.Anisotropy"/>
        [Range(1f, 16f)]
        public int Anisotropy { get; set; } = 8;

        /// <inheritdoc cref="Texture.Mipmaps"/>
        public bool Mipmaps { get; set; } = true;

        /// <inheritdoc cref="Texture.Compression"/>
        public TextureCompression Compression { get; set; } = TextureCompression.None;

        /// <inheritdoc cref="Texture.IsNormalMap"/>
        public bool NormalMap { get; set; }

        /// <summary>
        /// The most pixels it has across or down: a bigger picture is shrunk to fit when it's loaded, to save memory (a
        /// distant prop's 4096 texture at 1024, say). Its shape is kept.
        /// </summary>
        public int MaxSize
        {
            get => _maxSize;
            set => _maxSize = Math.Clamp(value, 1, 16384);
        }

        private int _maxSize = 8192;

        private static readonly JsonSerializerOptions _json = new()
        {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() }
        };

        /// <summary>Whether these are all as a texture starts, so no file is needed to keep them.</summary>
        [JsonIgnore, HideInInspector]
        public bool IsDefault => ToJson() == new TextureSettings().ToJson();

        public string ToJson() => JsonSerializer.Serialize(this, _json);

        public static TextureSettings FromJson(string json) => JsonSerializer.Deserialize<TextureSettings>(json, _json) ?? new TextureSettings();

        /// <summary>The settings for texture file <paramref name="texturePath"/>: from the file beside it, or as a texture starts if there's none.</summary>
        public static TextureSettings For(string texturePath)
        {
            string file = texturePath + Extension;
            if (!AssetFiles.Exists(file)) return new TextureSettings();
            try
            {
                return FromJson(AssetFiles.ReadAllText(file));
            }
            catch (Exception exception) when (exception is JsonException or IOException)
            {
                Log.Warning($"Couldn't read {Path.GetFileName(file)}: {exception.Message}. Using the usual settings.");
                return new TextureSettings();
            }
        }

        /// <summary>Saves these beside texture file <paramref name="texturePath"/>, or removes the file if they're all as a texture starts.</summary>
        public void Save(string texturePath)
        {
            string file = texturePath + Extension;
            if (IsDefault)
            {
                if (File.Exists(file)) File.Delete(file);
                return;
            }

            File.WriteAllText(file, ToJson());
        }

        /// <summary>Gives <paramref name="texture"/> these settings (all but <see cref="MaxSize"/>, which is for loading).</summary>
        public void ApplyTo(Texture texture)
        {
            texture.Wrap = Wrap;
            texture.Filter = Filter;
            texture.Anisotropy = Anisotropy;
            texture.Mipmaps = Mipmaps;
            texture.IsNormalMap = NormalMap;
            texture.Compression = Compression;
        }

        public TextureSettings Copy() => (TextureSettings)MemberwiseClone();
    }
}
