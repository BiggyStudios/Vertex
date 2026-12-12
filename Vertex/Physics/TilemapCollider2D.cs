using Vertex.Rendering;

namespace Vertex.Physics
{
    /// <summary>
    /// Makes the solid tiles of the <see cref="Tilemap"/> on the same object solid: every tile but its tile set's
    /// passable ones. Neighbouring solid cells are joined into as few boxes as can cover them, so things slide along a
    /// floor of tiles without catching on the seams. It's rebuilt at the next physics step whenever tiles change. Add a
    /// <see cref="OneWayPlatform"/> beside it for a tilemap of ledges to jump up through.
    /// </summary>
    public sealed class TilemapCollider2D : Collider
    {
        private float _depth = 1f;

        [Tooltip("How deep it goes along Z, so things a little nearer or further still meet it")]
        public float Depth
        {
            get => _depth;
            set { _depth = value; Changed(); }
        }

        /// <summary>The tilemap it makes solid: the one on its object.</summary>
        internal Tilemap? Tilemap => GetComponent<Tilemap>();

        /// <summary>Its settings, the tiles and which of them are solid together, so the body's made again when any changes.</summary>
        internal override int Version => HashCode.Combine(base.Version, Tilemap, Tilemap?.Version, Tilemap?.Tiles, Tilemap?.Tiles?.SolidVersion);

        private List<(int X, int Y, int Width, int Height)>? _boxes;
        private int _boxesFor;

        /// <summary>The boxes, worked out again only when the tiles have changed.</summary>
        internal List<(int X, int Y, int Width, int Height)> CurrentBoxes
        {
            get
            {
                int version = Version;
                if (_boxes == null || _boxesFor != version) (_boxes, _boxesFor) = (Boxes(), version);
                return _boxes;
            }
        }

        /// <summary>
        /// The boxes covering the solid cells, as cells: each from (x, y), so many wide and high. Runs along each row,
        /// joined with the same run in the rows above.
        /// </summary>
        public List<(int X, int Y, int Width, int Height)> Boxes()
        {
            var boxes = new List<(int X, int Y, int Width, int Height)>();
            if (Tilemap is not { Bounds: { } bounds } tilemap) return boxes;

            TileSet? tiles = tilemap.Tiles;
            // Runs still growing upwards, by where they start and end along the row.
            var open = new Dictionary<(int From, int To), (int Y, int Height)>();
            var next = new Dictionary<(int From, int To), (int Y, int Height)>();
            for (int y = bounds.MinY; y <= bounds.MaxY + 1; y++)
            {
                next.Clear();
                if (y <= bounds.MaxY)
                {
                    int x = bounds.MinX;
                    while (x <= bounds.MaxX)
                    {
                        if (!Solid(tilemap, tiles, x, y))
                        {
                            x++;
                            continue;
                        }

                        int start = x;
                        while (x <= bounds.MaxX && Solid(tilemap, tiles, x, y)) x++;
                        (int, int) run = (start, x - 1);
                        next[run] = open.TryGetValue(run, out var below) ? (below.Y, below.Height + 1) : (y, 1);
                    }
                }

                foreach (((int from, int to), (int startY, int height)) in open)
                {
                    if (!next.ContainsKey((from, to))) boxes.Add((from, startY, to - from + 1, height));
                }

                (open, next) = (next, open);
            }

            return boxes;
        }

        private static bool Solid(Tilemap tilemap, TileSet? tiles, int x, int y)
        {
            int tile = tilemap.GetTile(x, y);
            return tile >= 0 && (tiles == null || tiles.IsSolid(tile));
        }
    }
}
