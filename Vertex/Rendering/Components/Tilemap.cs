using System.IO.Compression;
using System.Numerics;

namespace Vertex.Rendering
{
    /// <summary>
    /// A grid of tiles from a <see cref="TileSet"/>, painted in the scene view (select it, pick a tile in the inspector,
    /// and paint) or set from code with <see cref="SetTile"/>: a 2D game's ground, walls and scenery. It lies in its
    /// object's X-Y plane, cell (0, 0) at the object's position, x to the right and y up, each cell
    /// <see cref="CellSize"/> big. Add a <see cref="Physics.TilemapCollider2D"/> to make its solid tiles solid. Several
    /// tilemaps on top of each other (background, ground, details) sort by <see cref="FlatRenderer.SortingOrder"/>.
    /// </summary>
    public sealed class Tilemap : FlatRenderer
    {
        /// <summary>How many cells a side the tiles are kept and drawn in pieces of.</summary>
        internal const int ChunkSize = 16;

        [Tooltip("The tiles it's painted with")]
        public TileSet? Tiles { get; set; }

        [Tooltip("How big each cell is, in units, before the object's scale")]
        public Vector2 CellSize
        {
            get => _cellSize;
            set
            {
                if (_cellSize == value) return;
                _cellSize = value;
                Version++;
            }
        }

        [Tooltip("Multiplied with every tile: white leaves them as they are. Its alpha fades them")]
        public Color Color { get; set; } = Color.White;

        [Tooltip("Draws tiles with sharp, square pixels, and no edge of the next tile in the picture creeping in: for pixel art")]
        public bool Pixelated { get; set; } = true;

        [Tooltip("Lit by the scene's 2D lights (see Light2D), dark where none reach. In a scene without 2D lights it's drawn as it is")]
        public bool Lit { get; set; } = true;

        /// <summary>Goes up whenever a cell (or the cell size) changes.</summary>
        public int Version { get; private set; }

        private Vector2 _cellSize = Vector2.One;

        /// <summary>A square of cells: each one's tile plus one (0 for empty).</summary>
        private sealed class Chunk
        {
            public readonly ushort[] Cells = new ushort[ChunkSize * ChunkSize];
            public int Filled;
        }

        private readonly Dictionary<(int X, int Y), Chunk> _chunks = new();

        private static (int Chunk, int Inside) Split(int cell)
        {
            int chunk = (int)MathF.Floor(cell / (float)ChunkSize);
            return (chunk, cell - chunk * ChunkSize);
        }

        /// <summary>The tile in cell (<paramref name="x"/>, <paramref name="y"/>), or -1 if it's empty.</summary>
        public int GetTile(int x, int y)
        {
            (int cx, int ix) = Split(x);
            (int cy, int iy) = Split(y);
            return _chunks.TryGetValue((cx, cy), out Chunk? chunk) ? chunk.Cells[iy * ChunkSize + ix] - 1 : -1;
        }

        /// <summary>Puts tile <paramref name="tile"/> in cell (<paramref name="x"/>, <paramref name="y"/>); -1 empties it.</summary>
        public void SetTile(int x, int y, int tile)
        {
            tile = Math.Clamp(tile, -1, ushort.MaxValue - 1);
            (int cx, int ix) = Split(x);
            (int cy, int iy) = Split(y);
            if (!_chunks.TryGetValue((cx, cy), out Chunk? chunk))
            {
                if (tile < 0) return;
                _chunks[(cx, cy)] = chunk = new Chunk();
            }

            int i = iy * ChunkSize + ix;
            var value = (ushort)(tile + 1);
            if (chunk.Cells[i] == value) return;
            if (chunk.Cells[i] == 0) chunk.Filled++;
            if (value == 0) chunk.Filled--;
            chunk.Cells[i] = value;
            if (chunk.Filled == 0) _chunks.Remove((cx, cy));
            Version++;
        }

        /// <summary>Empties cell (<paramref name="x"/>, <paramref name="y"/>).</summary>
        public void ClearTile(int x, int y) => SetTile(x, y, -1);

        /// <summary>Fills every cell from (<paramref name="x0"/>, <paramref name="y0"/>) to (<paramref name="x1"/>, <paramref name="y1"/>), both included, with <paramref name="tile"/> (-1 empties them).</summary>
        public void Fill(int x0, int y0, int x1, int y1, int tile)
        {
            for (int y = Math.Min(y0, y1); y <= Math.Max(y0, y1); y++)
            {
                for (int x = Math.Min(x0, x1); x <= Math.Max(x0, x1); x++) SetTile(x, y, tile);
            }
        }

        /// <summary>Empties every cell.</summary>
        public void Clear()
        {
            if (_chunks.Count == 0) return;
            _chunks.Clear();
            Version++;
        }

        /// <summary>How many cells have a tile.</summary>
        public int TileCount => _chunks.Values.Sum(c => c.Filled);

        /// <summary>Every cell with a tile, and the tile, in no particular order.</summary>
        public IEnumerable<(int X, int Y, int Tile)> AllTiles()
        {
            foreach (((int cx, int cy), Chunk chunk) in _chunks)
            {
                for (int i = 0; i < chunk.Cells.Length; i++)
                {
                    if (chunk.Cells[i] != 0) yield return (cx * ChunkSize + i % ChunkSize, cy * ChunkSize + i / ChunkSize, chunk.Cells[i] - 1);
                }
            }
        }

        /// <summary>The smallest box of cells holding every tile (min and max, both included), or null if it's empty.</summary>
        public (int MinX, int MinY, int MaxX, int MaxY)? Bounds
        {
            get
            {
                if (_chunks.Count == 0) return null;
                int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
                foreach ((int x, int y, _) in AllTiles())
                {
                    minX = Math.Min(minX, x);
                    minY = Math.Min(minY, y);
                    maxX = Math.Max(maxX, x);
                    maxY = Math.Max(maxY, y);
                }

                return (minX, minY, maxX, maxY);
            }
        }

        /// <summary>The cell a point in the world is over (or under), seen straight along the object's Z.</summary>
        public (int X, int Y) CellAt(Vector3 world)
        {
            Matrix4x4.Invert(Transform.WorldMatrix, out Matrix4x4 toLocal);
            Vector3 local = Vector3.Transform(world, toLocal);
            Vector2 size = SafeCellSize;
            return ((int)MathF.Floor(local.X / size.X), (int)MathF.Floor(local.Y / size.Y));
        }

        /// <summary>The middle of cell (<paramref name="x"/>, <paramref name="y"/>) in the world.</summary>
        public Vector3 CellCentre(int x, int y)
        {
            Vector2 size = SafeCellSize;
            return Vector3.Transform(new Vector3((x + 0.5f) * size.X, (y + 0.5f) * size.Y, 0f), Transform.WorldMatrix);
        }

        internal Vector2 SafeCellSize => Vector2.Max(Vector2.Abs(CellSize), new Vector2(1e-4f));

        // ---- Saving ------------------------------------------------------------------------------------------------

        private string? _saved;
        private int _savedVersion = -1;

        /// <summary>
        /// The cells as they're kept in scene files: each piece with a tile in it, packed. Setting it replaces them all.
        /// </summary>
        [HideInInspector]
        public string Cells
        {
            get
            {
                if (_savedVersion == Version && _saved != null) return _saved;
                _saved = Pack();
                _savedVersion = Version;
                return _saved;
            }
            set
            {
                _chunks.Clear();
                Version++;
                if (!string.IsNullOrEmpty(value)) Unpack(value);
                _saved = null;
            }
        }

        private string Pack()
        {
            if (_chunks.Count == 0) return "";
            using var bytes = new MemoryStream();
            using (var zip = new DeflateStream(bytes, CompressionLevel.Optimal, leaveOpen: true))
            using (var writer = new BinaryWriter(zip))
            {
                writer.Write(_chunks.Count);
                foreach (((int cx, int cy), Chunk chunk) in _chunks.OrderBy(c => c.Key.Y).ThenBy(c => c.Key.X))
                {
                    writer.Write(cx);
                    writer.Write(cy);
                    foreach (ushort cell in chunk.Cells) writer.Write(cell);
                }
            }

            return "1:" + Convert.ToBase64String(bytes.ToArray());
        }

        private void Unpack(string saved)
        {
            if (!saved.StartsWith("1:", StringComparison.Ordinal)) throw new InvalidDataException("These tiles were saved by a newer Vertex.");
            using var zip = new DeflateStream(new MemoryStream(Convert.FromBase64String(saved[2..])), CompressionMode.Decompress);
            using var reader = new BinaryReader(zip);
            int count = reader.ReadInt32();
            for (int c = 0; c < count; c++)
            {
                int cx = reader.ReadInt32(), cy = reader.ReadInt32();
                var chunk = new Chunk();
                for (int i = 0; i < chunk.Cells.Length; i++)
                {
                    chunk.Cells[i] = reader.ReadUInt16();
                    if (chunk.Cells[i] != 0) chunk.Filled++;
                }

                if (chunk.Filled > 0) _chunks[(cx, cy)] = chunk;
            }
        }

        // ---- Drawing -----------------------------------------------------------------------------------------------

        internal override void Collect(List<WorldQuad> into, in ViewAxes view) => Gather(into, view, null);

        internal override void Collect(List<WorldQuad> into, in ViewAxes view, in Frustum frustum) => Gather(into, view, frustum);

        private void Gather(List<WorldQuad> into, in ViewAxes view, Frustum? frustum)
        {
            if (_chunks.Count == 0 || Tiles is not { } tiles) return;

            Matrix4x4 world = DrawMatrix(view);
            Vector2 size = SafeCellSize;
            Texture? texture = tiles.Texture;
            int count = Math.Max(tiles.Count, 1);

            // Packed into an atlas: the same share of the atlas's rectangle for it.
            Texture? drawn = texture;
            Vector2 atlasMin = Vector2.Zero, atlasSize = Vector2.One;
            if (texture != null && SpriteAtlas.Find(texture) is { } packed)
            {
                drawn = packed.Atlas;
                atlasMin = packed.Min;
                atlasSize = packed.Size;
            }

            // Smoothed, each tile's picture is taken from half a pixel in, so the next tile's edge doesn't creep in.
            Vector2 inset = !Pixelated && texture is { Width: > 0, Height: > 0 } ? new Vector2(0.5f / texture.Width, 0.5f / texture.Height) : Vector2.Zero;
            int layer = GameObject.Layer;

            foreach (((int cx, int cy), Chunk chunk) in _chunks)
            {
                if (frustum is { } seen)
                {
                    var low = new Vector3(cx * ChunkSize * size.X, cy * ChunkSize * size.Y, 0f);
                    var high = low + new Vector3(ChunkSize * size.X, ChunkSize * size.Y, 0f);
                    (Vector3 centre, Vector3 extents) = WorldBox(world, low, high);
                    if (!seen.Intersects(centre, extents)) continue;
                }

                for (int i = 0; i < chunk.Cells.Length; i++)
                {
                    int tile = chunk.Cells[i] - 1;
                    if (tile < 0) continue;

                    (Vector2 uvMin, Vector2 uvMax) = tiles.UvOf(tile % count);
                    uvMin = atlasMin + (uvMin + inset) * atlasSize;
                    uvMax = atlasMin + (uvMax - inset) * atlasSize;

                    float left = (cx * ChunkSize + i % ChunkSize) * size.X, bottom = (cy * ChunkSize + i / ChunkSize) * size.Y;
                    float right = left + size.X, top = bottom + size.Y;
                    into.Add(new WorldQuad(drawn,
                        Vector3.Transform(new Vector3(left, top, 0f), world),
                        Vector3.Transform(new Vector3(right, top, 0f), world),
                        Vector3.Transform(new Vector3(right, bottom, 0f), world),
                        Vector3.Transform(new Vector3(left, bottom, 0f), world),
                        uvMin, uvMax, Color) { Pixelated = Pixelated, Lit = Lit, Layer = layer });
                }
            }
        }

        private static (Vector3 Centre, Vector3 Extents) WorldBox(in Matrix4x4 world, Vector3 low, Vector3 high)
        {
            Vector3 min = new(float.MaxValue), max = new(float.MinValue);
            for (int corner = 0; corner < 4; corner++)
            {
                var point = new Vector3((corner & 1) == 0 ? low.X : high.X, (corner & 2) == 0 ? low.Y : high.Y, 0f);
                Vector3 at = Vector3.Transform(point, world);
                min = Vector3.Min(min, at);
                max = Vector3.Max(max, at);
            }

            return ((min + max) * 0.5f, (max - min) * 0.5f);
        }
    }
}
