using System.Numerics;

namespace Vertex.Rendering
{
    /// <summary>How a <see cref="SpriteRenderer"/> fills its size with its picture.</summary>
    public enum SpriteDrawMode
    {
        /// <summary>The whole picture, as big as its pixels make it, stretched only by the object's scale.</summary>
        Simple,

        /// <summary>
        /// Drawn <see cref="SpriteRenderer.DrawSize"/> big, its corners and edges (the <see cref="SpriteRenderer.Border"/>)
        /// kept their size and only the middle stretched: one picture for panels, platforms and frames of any size.
        /// </summary>
        Sliced,

        /// <summary>Drawn <see cref="SpriteRenderer.DrawSize"/> big by repeating the picture (between its borders) rather than stretching it.</summary>
        Tiled
    }

    /// <summary>
    /// Cuts a picture into the quads that draw it: whole, sliced into nine (corners kept their size) or tiled, flipped, and
    /// from a <see cref="SpriteAtlas"/> when one has packed it. Shared by sprites and tilemaps.
    /// </summary>
    internal static class SpritePieces
    {
        /// <summary>One stretch along an axis: from where to where (units), showing which share of the picture (0 to 1).</summary>
        private readonly record struct Piece(float From, float To, float PictureFrom, float PictureTo);

        [ThreadStatic] private static List<Piece>? _across, _up;

        /// <summary>
        /// Adds the quads drawing <paramref name="uvMin"/>-<paramref name="uvMax"/> of <paramref name="texture"/> (its top-left
        /// and bottom-right) over <paramref name="size"/> units from <paramref name="corner"/> (bottom-left, in the
        /// renderer's own space), turned into the world by <paramref name="world"/>.
        /// </summary>
        /// <param name="pictureSize">How big the whole picture is in units, which sets how often a tiled one repeats.</param>
        /// <param name="border">The edges kept their size (left, bottom, right, top) as shares of the picture.</param>
        public static void Add(List<WorldQuad> into, Texture? texture, Vector2 uvMin, Vector2 uvMax, Vector2 corner, Vector2 size, Vector2 pictureSize,
            SpriteDrawMode mode, Vector4 border, bool flipX, bool flipY, in Matrix4x4 world, Color color, bool pixelated, bool lit, int layer)
        {
            // Flipped, the right edge's border shows on the left.
            if (flipX) (border.X, border.Z) = (border.Z, border.X);
            if (flipY) (border.Y, border.W) = (border.W, border.Y);

            List<Piece> across = _across ??= new List<Piece>();
            List<Piece> up = _up ??= new List<Piece>();
            Cut(across, mode, size.X, pictureSize.X, border.X, border.Z);
            Cut(up, mode, size.Y, pictureSize.Y, border.Y, border.W);

            // Packed into an atlas: the same share of the atlas's rectangle for it.
            Texture? drawn = texture;
            Vector2 atlasMin = Vector2.Zero, atlasSize = Vector2.One;
            if (texture != null && SpriteAtlas.Find(texture) is { } packed)
            {
                drawn = packed.Atlas;
                atlasMin = packed.Min;
                atlasSize = packed.Size;
            }

            foreach (Piece x in across)
            {
                float u0 = Across(x.PictureFrom, flipX), u1 = Across(x.PictureTo, flipX);
                foreach (Piece y in up)
                {
                    // Up the picture is up the texture's rows backwards: its bottom is uvMax.Y.
                    float bottom = Up(y.PictureFrom, flipY), top = Up(y.PictureTo, flipY);
                    var topLeftUv = atlasMin + new Vector2(u0, top) * atlasSize;
                    var bottomRightUv = atlasMin + new Vector2(u1, bottom) * atlasSize;

                    float left = corner.X + x.From, right = corner.X + x.To;
                    float low = corner.Y + y.From, high = corner.Y + y.To;
                    into.Add(new WorldQuad(drawn,
                        Vector3.Transform(new Vector3(left, high, 0f), world),
                        Vector3.Transform(new Vector3(right, high, 0f), world),
                        Vector3.Transform(new Vector3(right, low, 0f), world),
                        Vector3.Transform(new Vector3(left, low, 0f), world),
                        topLeftUv, bottomRightUv, color) { Pixelated = pixelated, Lit = lit, Layer = layer });
                }
            }

            float Across(float share, bool flip) => Lerp(uvMin.X, uvMax.X, flip ? 1f - share : share);
            float Up(float share, bool flip) => Lerp(uvMax.Y, uvMin.Y, flip ? 1f - share : share);
        }

        private static float Lerp(float a, float b, float t) => a + (b - a) * t;

        /// <summary>
        /// The stretches along one axis <paramref name="length"/> units long, with borders <paramref name="low"/> and
        /// <paramref name="high"/> (shares of the picture) at either end.
        /// </summary>
        private static void Cut(List<Piece> into, SpriteDrawMode mode, float length, float picture, float low, float high)
        {
            into.Clear();
            if (length <= 0f) return;
            low = Math.Clamp(low, 0f, 1f);
            high = Math.Clamp(high, 0f, 1f - low);
            if (mode == SpriteDrawMode.Simple || (low <= 0f && high <= 0f && mode == SpriteDrawMode.Sliced))
            {
                into.Add(new Piece(0f, length, 0f, 1f));
                return;
            }

            // The borders in units, shrunk together if they don't both fit.
            float lowUnits = low * picture, highUnits = high * picture;
            if (lowUnits + highUnits > length)
            {
                float shrink = length / (lowUnits + highUnits);
                lowUnits *= shrink;
                highUnits *= shrink;
            }

            if (lowUnits > 0f) into.Add(new Piece(0f, lowUnits, 0f, low));

            float middleFrom = lowUnits, middleTo = length - highUnits;
            float tile = (1f - low - high) * picture;
            if (mode == SpriteDrawMode.Tiled && tile > 1e-4f && middleTo > middleFrom)
            {
                // Whole copies, the last cut short where the middle ends. Far too many would be a mistake, not a picture.
                float at = middleFrom;
                for (int i = 0; at < middleTo - 1e-5f && i < 4096; i++)
                {
                    float end = MathF.Min(at + tile, middleTo);
                    into.Add(new Piece(at, end, low, low + (1f - low - high) * (end - at) / tile));
                    at = end;
                }
            }
            else if (middleTo > middleFrom)
            {
                into.Add(new Piece(middleFrom, middleTo, low, 1f - high));
            }

            if (highUnits > 0f) into.Add(new Piece(length - highUnits, length, 1f - high, 1f));
        }
    }
}
