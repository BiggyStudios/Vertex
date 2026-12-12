using System.Numerics;

namespace Vertex.Rendering
{
    /// <summary>
    /// The tiles a <see cref="Tilemap"/> is painted with: one picture with the tiles on it in a grid, each
    /// <see cref="TileSize"/> pixels. Tiles are numbered from 0 at the top-left, along each row. Every tile is solid to a
    /// <see cref="Physics.TilemapCollider2D"/> unless it's listed in <see cref="PassableTiles"/>. Make one in the editor
    /// with Create › Data Asset › Tile Set.
    /// </summary>
    public sealed class TileSet : DataAsset
    {
        [Tooltip("The picture with the tiles on it, in a grid")]
        public Texture? Texture { get; set; }

        [Tooltip("How big each tile is in the picture, in pixels")]
        public Vector2 TileSize { get; set; } = new(16f);

        [Tooltip("Pixels between tiles in the picture")]
        public int Spacing { get; set; }

        [Tooltip("Pixels round the picture's edge before the first tiles")]
        public int Margin { get; set; }

        [Tooltip("Tiles that things pass through (grass, signs, background), by number. The rest are solid")]
        public List<int> PassableTiles { get; set; } = new();

        /// <summary>How many tiles across the picture holds.</summary>
        public int Columns => Fit(Texture?.Width ?? 0, TileSize.X);

        /// <summary>How many tiles down the picture holds.</summary>
        public int Rows => Fit(Texture?.Height ?? 0, TileSize.Y);

        /// <summary>How many tiles it has.</summary>
        public int Count => Columns * Rows;

        private int Fit(int pixels, float tile)
        {
            int size = Math.Max((int)MathF.Round(tile), 1), spacing = Math.Max(Spacing, 0);
            int usable = pixels - Math.Max(Margin, 0) * 2 + spacing;
            return Math.Max(usable / (size + spacing), 0);
        }

        /// <summary>Where tile <paramref name="tile"/> is in the picture: its top-left and size, in pixels.</summary>
        public (int X, int Y, int Width, int Height) PixelsOf(int tile)
        {
            int columns = Math.Max(Columns, 1);
            int width = Math.Max((int)MathF.Round(TileSize.X), 1), height = Math.Max((int)MathF.Round(TileSize.Y), 1);
            int spacing = Math.Max(Spacing, 0), margin = Math.Max(Margin, 0);
            int column = tile % columns, row = tile / columns;
            return (margin + column * (width + spacing), margin + row * (height + spacing), width, height);
        }

        /// <summary>Tile <paramref name="tile"/>'s top-left and bottom-right in the picture, as shares of it.</summary>
        public (Vector2 UvMin, Vector2 UvMax) UvOf(int tile)
        {
            if (Texture is not { Width: > 0, Height: > 0 } texture) return (Vector2.Zero, Vector2.One);
            (int x, int y, int width, int height) = PixelsOf(tile);
            var size = new Vector2(texture.Width, texture.Height);
            return (new Vector2(x, y) / size, new Vector2(x + width, y + height) / size);
        }

        /// <summary>Whether tile <paramref name="tile"/> is solid: not one of <see cref="PassableTiles"/>.</summary>
        public bool IsSolid(int tile) => !PassableTiles.Contains(tile);

        /// <summary>Changes as which tiles are solid does, so colliders know to rebuild.</summary>
        internal int SolidVersion
        {
            get
            {
                var hash = new HashCode();
                foreach (int tile in PassableTiles) hash.Add(tile);
                return hash.ToHashCode();
            }
        }
    }
}
