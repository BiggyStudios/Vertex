using System.Numerics;
using System.Runtime.CompilerServices;

namespace Vertex.Rendering
{
    /// <summary>
    /// A sky made from a panorama picture (<see cref="SkyStyle.Texture"/>): its light in linear floats, and the soft light
    /// it gives from above and below, worked out once for each version of the picture.
    /// </summary>
    internal static class SkyPicture
    {
        /// <summary>The light a sky picture gives, averaged (linear): what surfaces facing up and down get, and the sky at the horizon and overhead.</summary>
        internal readonly record struct Light(Vector3 Above, Vector3 Below, Vector3 Horizon, Vector3 Zenith);

        private sealed record Measured(int Version, Light Light);

        private static readonly ConditionalWeakTable<Texture, Measured> _measured = new();
        private static readonly Lock _lock = new();

        /// <summary>The light <paramref name="texture"/> gives as a sky, measured the first time it's asked for and again when it changes.</summary>
        public static Light Of(Texture texture)
        {
            lock (_lock)
            {
                if (_measured.TryGetValue(texture, out Measured? known) && known.Version == texture.Version) return known.Light;
                Light light = Measure(texture.Width, texture.Height, LinearPixels(texture));
                _measured.AddOrUpdate(texture, new Measured(texture.Version, light));
                return light;
            }
        }

        /// <summary>
        /// The picture's light as linear RGB floats, three to a pixel, top row first: an HDR file's as it is, an ordinary
        /// picture's colours taken out of sRGB.
        /// </summary>
        public static float[] LinearPixels(Texture texture)
        {
            if (texture.HdrPixels is { } hdr) return hdr;

            byte[] pixels = texture.Pixels;
            float[] linear = new float[texture.Width * texture.Height * 3];
            Span<float> table = stackalloc float[256];
            for (int i = 0; i < 256; i++) table[i] = MathF.Pow(i / 255f, 2.2f);
            for (int i = 0, count = Math.Min(linear.Length / 3, pixels.Length / 4); i < count; i++)
            {
                linear[i * 3] = table[pixels[i * 4]];
                linear[i * 3 + 1] = table[pixels[i * 4 + 1]];
                linear[i * 3 + 2] = table[pixels[i * 4 + 2]];
            }

            return linear;
        }

        /// <summary>
        /// The light from a panorama (rows from straight up to straight down): above and below are what a surface facing
        /// that way gets (the average of the half of the sky it faces, each part counted by how squarely it shines on it);
        /// the horizon and overhead are the plain average of the sky there.
        /// </summary>
        internal static Light Measure(int width, int height, float[] pixels)
        {
            Vector3 above = Vector3.Zero, below = Vector3.Zero, horizon = Vector3.Zero, zenith = Vector3.Zero;
            float aboveWeight = 0f, belowWeight = 0f, horizonWeight = 0f, zenithWeight = 0f;
            for (int y = 0; y < height; y++)
            {
                // Rows near the top and bottom are squeezed into less of the sky: each pixel counts for as much as it covers.
                float polar = (y + 0.5f) / height * MathF.PI;
                float up = MathF.Cos(polar), area = MathF.Sin(polar);

                Vector3 row = Vector3.Zero;
                for (int x = 0, i = y * width * 3; x < width; x++, i += 3)
                {
                    row += new Vector3(SafeLight(pixels[i]), SafeLight(pixels[i + 1]), SafeLight(pixels[i + 2]));
                }

                row /= width;
                float facing = MathF.Abs(up) * area;
                if (up >= 0f)
                {
                    above += row * facing;
                    aboveWeight += facing;
                }
                else
                {
                    below += row * facing;
                    belowWeight += facing;
                }

                if (MathF.Abs(up) < 0.1f)
                {
                    horizon += row * area;
                    horizonWeight += area;
                }

                if (up > 0.9f)
                {
                    zenith += row * area;
                    zenithWeight += area;
                }
            }

            static Vector3 Average(Vector3 sum, float weight) => weight > 0f ? sum / weight : Vector3.Zero;
            return new Light(Average(above, aboveWeight), Average(below, belowWeight), Average(horizon, horizonWeight), Average(zenith, zenithWeight));
        }

        // Broken files can hold infinities and NaNs, which would spread through everything lit.
        private static float SafeLight(float value) => float.IsFinite(value) ? MathF.Max(value, 0f) : 0f;
    }
}
