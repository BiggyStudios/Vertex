namespace Vertex.Rendering
{
    /// <summary>
    /// Several pictures stretched to the same square and kept together as layers of one image on the graphics card, so a
    /// shader can pick between them per pixel: a terrain's paint layers. Each layer is a texture (null for a plain one)
    /// times a tint. The renderer copies them up again when any of them changes.
    /// </summary>
    internal sealed class TextureArray
    {
        /// <summary>What a missing picture is: white for colours, a flat normal map for normal maps.</summary>
        private readonly byte[] _plain;

        public TextureArray(bool normalMaps)
        {
            IsNormalMaps = normalMaps;
            _plain = normalMaps ? [128, 128, 255, 255] : [255, 255, 255, 255];
        }

        /// <summary>Whether the layers are normal maps (a missing one is flat) rather than colours (a missing one is white).</summary>
        public bool IsNormalMaps { get; }

        /// <summary>The layers' pictures, in order.</summary>
        public Texture?[] Textures { get; private set; } = [];

        /// <summary>Each layer's tint, multiplied into its picture's colours.</summary>
        public Color[] Tints { get; private set; } = [];

        /// <summary>
        /// How many layers the graphics card's copy has: at least two, so it's always seen as an array, as the shaders read
        /// it.
        /// </summary>
        public int LayerCount => Math.Max(Textures.Length, 2);

        /// <summary>How many pixels across each layer is kept: the biggest picture's size, as a power of two from 64 to 1024.</summary>
        public int Size
        {
            get
            {
                int biggest = 64;
                foreach (Texture? texture in Textures)
                {
                    if (texture != null) biggest = Math.Max(biggest, Math.Max(texture.Width, texture.Height));
                }

                return (int)Math.Min(1024u, System.Numerics.BitOperations.RoundUpToPowerOf2((uint)biggest));
            }
        }

        /// <summary>Changes the layers. Nothing's copied to the graphics card until they're next drawn.</summary>
        public void Set(Texture?[] textures, Color[] tints)
        {
            Textures = textures;
            Tints = tints;
        }

        /// <summary>A number that changes when any layer's picture, its pixels or its tint do: the renderer copies them up again then.</summary>
        public int Stamp
        {
            get
            {
                var hash = new HashCode();
                hash.Add(Textures.Length);
                for (int i = 0; i < Textures.Length; i++)
                {
                    hash.Add(Textures[i]);
                    hash.Add(Textures[i]?.Version);
                    hash.Add(i < Tints.Length ? Tints[i] : Color.White);
                }

                return hash.ToHashCode();
            }
        }

        /// <summary>Layer <paramref name="index"/>'s pixels at <paramref name="size"/> square (RGBA, top row first), tinted.</summary>
        public byte[] Layer(int index, int size)
        {
            Texture? texture = index < Textures.Length ? Textures[index] : null;
            byte[] pixels;
            if (texture == null || texture is RenderTexture || texture.Pixels.Length < texture.Width * texture.Height * 4)
            {
                pixels = new byte[size * size * 4];
                for (int i = 0; i < pixels.Length; i += 4) _plain.CopyTo(pixels, i);
            }
            else
            {
                pixels = texture.Resampled(size);
            }

            Color tint = index < Tints.Length ? Tints[index] : Color.White;
            if (!IsNormalMaps && !tint.Equals(Color.White))
            {
                for (int i = 0; i < pixels.Length; i += 4)
                {
                    pixels[i] = (byte)(pixels[i] * Math.Clamp(tint.R, 0f, 1f) + 0.5f);
                    pixels[i + 1] = (byte)(pixels[i + 1] * Math.Clamp(tint.G, 0f, 1f) + 0.5f);
                    pixels[i + 2] = (byte)(pixels[i + 2] * Math.Clamp(tint.B, 0f, 1f) + 0.5f);
                }
            }

            return pixels;
        }
    }
}
