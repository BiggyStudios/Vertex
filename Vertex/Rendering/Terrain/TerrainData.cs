using System.IO.Compression;
using System.Numerics;

namespace Vertex.Rendering
{
    /// <summary>
    /// What a <see cref="Terrain"/> is made of: a grid of heights, the layers it's painted with (see
    /// <see cref="TerrainLayer"/>) and how much of each is painted where, and the holes cut in it. Kept in a .terrain file
    /// of its own (see <see cref="Assets.LoadTerrain"/>), which scenes refer to; changing one changes every terrain using it.
    /// <para>
    /// Heights are in metres, at <see cref="Resolution"/> points along each side, spread evenly over <see cref="Size"/>.
    /// Point (0, 0) is the terrain's corner at its object's position, x goes along X and z along Z.
    /// </para>
    /// </summary>
    public sealed class TerrainData
    {
        /// <summary>How many layers it can be painted with.</summary>
        public const int MaxLayers = 8;

        /// <summary>What terrain files end with.</summary>
        public const string Extension = ".terrain";

        /// <summary>How many squares across each piece the terrain is drawn in is, at full detail.</summary>
        internal const int ChunkQuads = 32;

        private const string Magic = "VXTRN";
        private const int FormatVersion = 1;

        private float[] _heights;
        private byte[] _holes;
        private int[] _chunkVersions;
        private Vector2 _size;

        /// <summary>A flat terrain with <paramref name="resolution"/> heights along each side, <paramref name="width"/> by <paramref name="length"/> metres.</summary>
        public TerrainData(int resolution = 257, float width = 256f, float length = 256f, int paintResolution = 512)
        {
            Resolution = ValidResolution(resolution);
            _size = new Vector2(MathF.Max(width, 1f), MathF.Max(length, 1f));
            _heights = new float[Resolution * Resolution];
            _holes = new byte[(Resolution - 1) * (Resolution - 1)];
            _chunkVersions = new int[ChunksAcross * ChunksAcross];
            PaintResolution = Math.Clamp(paintResolution, 16, 4096);
            (Paint0, Paint1) = MakePaint(PaintResolution);
        }

        /// <summary>The .terrain file it was loaded from or saved to, if it's been either.</summary>
        public string? Source { get; internal set; }

        /// <summary>How many heights there are along each side: one more than a power of two (33, 65, 129, 257, 513, 1025, 2049).</summary>
        public int Resolution { get; private set; }

        /// <summary>How big it is, in metres: X across, Y along Z.</summary>
        public Vector2 Size
        {
            get => _size;
            set
            {
                Vector2 size = Vector2.Max(value, Vector2.One);
                if (size == _size) return;
                _size = size;
                ChangedEverywhere();
            }
        }

        /// <summary>How far apart the heights are, in metres, along X and Z.</summary>
        public Vector2 Spacing => _size / (Resolution - 1);

        /// <summary>The layers it's painted with, at most <see cref="MaxLayers"/>. The first covers everything to start with.</summary>
        public List<TerrainLayer> Layers { get; } = new();

        /// <summary>How many paint samples there are along each side: how fine painting can be.</summary>
        public int PaintResolution { get; private set; }

        /// <summary>How much of layers 0 to 3 is painted at each point, in red, green, blue and alpha (all eight add up to 255).</summary>
        internal Texture Paint0 { get; private set; }

        /// <summary>How much of layers 4 to 7 is painted at each point.</summary>
        internal Texture Paint1 { get; private set; }

        /// <summary>The holes, as a picture with nothing (alpha 0) where one is cut, one pixel to a square; null while there are none.</summary>
        internal Texture? HoleMask { get; private set; }

        /// <summary>Whether any holes are cut in it.</summary>
        public bool HasHoles => HoleMask != null;

        /// <summary>Counts changes to anything: heights, paint, holes or size. For an editor, to know when to save it.</summary>
        public int Version { get; private set; }

        /// <summary>Counts changes to the heights, holes, size or resolution: for a collider to know when to rebuild itself.</summary>
        public int ShapeVersion { get; private set; }

        /// <summary>Counts changes that make every piece drawn out of date (size, resolution).</summary>
        internal int LayoutVersion { get; private set; }

        /// <summary>How many pieces it's drawn in along each side.</summary>
        internal int ChunksAcross => (Resolution - 1 + ChunkQuads - 1) / ChunkQuads;

        /// <summary>How many squares across each piece is at full detail: fewer than <see cref="ChunkQuads"/> for a tiny terrain.</summary>
        internal int QuadsPerChunk => Math.Min(ChunkQuads, Resolution - 1);

        /// <summary>Counts changes to piece (<paramref name="x"/>, <paramref name="z"/>), so it's made again when it's next drawn.</summary>
        internal int ChunkVersion(int x, int z) => _chunkVersions[z * ChunksAcross + x];

        /// <summary>The nearest resolution it can have to <paramref name="resolution"/>: one more than a power of two, from 33 to 4097.</summary>
        public static int ValidResolution(int resolution)
        {
            int quads = (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)Math.Clamp(resolution - 1, 32, 4096));
            return quads + 1;
        }

        // ---------------------------------------------------------------- Heights

        /// <summary>The height at point (<paramref name="x"/>, <paramref name="z"/>), in metres; points off the edge are the nearest edge's.</summary>
        public float GetHeight(int x, int z)
        {
            x = Math.Clamp(x, 0, Resolution - 1);
            z = Math.Clamp(z, 0, Resolution - 1);
            return _heights[z * Resolution + x];
        }

        /// <summary>Sets the height at point (<paramref name="x"/>, <paramref name="z"/>), in metres.</summary>
        public void SetHeight(int x, int z, float height)
        {
            if ((uint)x >= Resolution || (uint)z >= Resolution) return;
            _heights[z * Resolution + x] = height;
            ChangedHeights(x, z, x, z);
        }

        /// <summary>Every height, a row of <see cref="Resolution"/> at a time from z = 0.</summary>
        public ReadOnlySpan<float> Heights => _heights;

        /// <summary>
        /// Sets a rectangle of heights from point (<paramref name="x"/>, <paramref name="z"/>), <paramref name="width"/>
        /// across: a row at a time, from the lowest z. Parts off the edge are left out.
        /// </summary>
        public void SetHeights(int x, int z, int width, ReadOnlySpan<float> heights)
        {
            if (width <= 0) return;
            int rows = heights.Length / width;
            for (int row = 0; row < rows; row++)
            {
                int atZ = z + row;
                if ((uint)atZ >= Resolution) continue;
                for (int column = 0; column < width; column++)
                {
                    int atX = x + column;
                    if ((uint)atX < Resolution) _heights[atZ * Resolution + atX] = heights[row * width + column];
                }
            }

            ChangedHeights(x, z, x + width - 1, z + rows - 1);
        }

        /// <summary>The heights to change in place, for brushes: say which changed with <see cref="ChangedHeights"/>.</summary>
        internal float[] HeightArray => _heights;

        /// <summary>
        /// Says the heights from point (<paramref name="x0"/>, <paramref name="z0"/>) to (<paramref name="x1"/>,
        /// <paramref name="z1"/>) changed, so the pieces drawn there (and their neighbours' shading) are made again.
        /// </summary>
        internal void ChangedHeights(int x0, int z0, int x1, int z1)
        {
            // A point's shading comes from the points either side of it, so the pieces next to it change too.
            int quads = QuadsPerChunk;
            int fromX = Math.Clamp((x0 - 2) / quads, 0, ChunksAcross - 1), toX = Math.Clamp((x1 + 1) / quads, 0, ChunksAcross - 1);
            int fromZ = Math.Clamp((z0 - 2) / quads, 0, ChunksAcross - 1), toZ = Math.Clamp((z1 + 1) / quads, 0, ChunksAcross - 1);
            for (int cz = fromZ; cz <= toZ; cz++)
            {
                for (int cx = fromX; cx <= toX; cx++) _chunkVersions[cz * ChunksAcross + cx]++;
            }

            Version++;
            ShapeVersion++;
        }

        private void ChangedEverywhere()
        {
            for (int i = 0; i < _chunkVersions.Length; i++) _chunkVersions[i]++;
            LayoutVersion++;
            Version++;
            ShapeVersion++;
        }

        /// <summary>
        /// The ground's height at <paramref name="x"/>, <paramref name="z"/> metres from its corner, between the points
        /// round it as the triangles drawn there have it. Off the edge, the nearest edge's.
        /// </summary>
        public float HeightAt(float x, float z)
        {
            Vector2 spacing = Spacing;
            float fx = Math.Clamp(x / spacing.X, 0f, Resolution - 1), fz = Math.Clamp(z / spacing.Y, 0f, Resolution - 1);
            int ix = Math.Min((int)fx, Resolution - 2), iz = Math.Min((int)fz, Resolution - 2);
            float tx = fx - ix, tz = fz - iz;
            float a = _heights[iz * Resolution + ix], b = _heights[iz * Resolution + ix + 1];
            float c = _heights[(iz + 1) * Resolution + ix], d = _heights[(iz + 1) * Resolution + ix + 1];

            // Each square is two triangles split from (x + 1, z) to (x, z + 1).
            return tx + tz <= 1f ? a + (b - a) * tx + (c - a) * tz : d + (c - d) * (1f - tx) + (b - d) * (1f - tz);
        }

        /// <summary>Which way the ground faces at point (<paramref name="x"/>, <paramref name="z"/>), from the heights either side: smooth across the triangles.</summary>
        internal Vector3 NormalAtPoint(int x, int z)
        {
            Vector2 spacing = Spacing;
            float left = GetHeight(x - 1, z), right = GetHeight(x + 1, z), back = GetHeight(x, z - 1), front = GetHeight(x, z + 1);
            float spanX = (Math.Min(x + 1, Resolution - 1) - Math.Max(x - 1, 0)) * spacing.X;
            float spanZ = (Math.Min(z + 1, Resolution - 1) - Math.Max(z - 1, 0)) * spacing.Y;
            return Vector3.Normalize(new Vector3(-(right - left) / spanX, 1f, -(front - back) / spanZ));
        }

        /// <summary>Which way the ground faces <paramref name="x"/>, <paramref name="z"/> metres from its corner, blended between the points round it.</summary>
        public Vector3 NormalAt(float x, float z)
        {
            Vector2 spacing = Spacing;
            float fx = Math.Clamp(x / spacing.X, 0f, Resolution - 1), fz = Math.Clamp(z / spacing.Y, 0f, Resolution - 1);
            int ix = Math.Min((int)fx, Resolution - 2), iz = Math.Min((int)fz, Resolution - 2);
            float tx = fx - ix, tz = fz - iz;
            Vector3 near = Vector3.Lerp(NormalAtPoint(ix, iz), NormalAtPoint(ix + 1, iz), tx);
            Vector3 far = Vector3.Lerp(NormalAtPoint(ix, iz + 1), NormalAtPoint(ix + 1, iz + 1), tx);
            return Vector3.Normalize(Vector3.Lerp(near, far, tz));
        }

        /// <summary>The lowest and highest heights.</summary>
        public (float Min, float Max) HeightRange()
        {
            if (_rangeVersion == ShapeVersion) return _range;
            float min = float.MaxValue, max = float.MinValue;
            foreach (float height in _heights)
            {
                min = MathF.Min(min, height);
                max = MathF.Max(max, height);
            }

            _range = (min, max);
            _rangeVersion = ShapeVersion;
            return _range;
        }

        private (float Min, float Max) _range;
        private int _rangeVersion = -1;

        /// <summary>
        /// Changes how many heights there are along each side (see <see cref="ValidResolution"/>), keeping its shape: the
        /// heights are worked out again between the old ones. Holes are kept where they were.
        /// </summary>
        public void Resize(int resolution)
        {
            resolution = ValidResolution(resolution);
            if (resolution == Resolution) return;

            int old = Resolution;
            float[] heights = new float[resolution * resolution];
            float scale = (old - 1f) / (resolution - 1f);
            for (int z = 0; z < resolution; z++)
            {
                for (int x = 0; x < resolution; x++)
                {
                    float fx = x * scale, fz = z * scale;
                    int ix = Math.Min((int)fx, old - 2), iz = Math.Min((int)fz, old - 2);
                    float tx = fx - ix, tz = fz - iz;
                    float near = _heights[iz * old + ix] * (1f - tx) + _heights[iz * old + ix + 1] * tx;
                    float far = _heights[(iz + 1) * old + ix] * (1f - tx) + _heights[(iz + 1) * old + ix + 1] * tx;
                    heights[z * resolution + x] = near * (1f - tz) + far * tz;
                }
            }

            byte[] holes = new byte[(resolution - 1) * (resolution - 1)];
            if (HasHoles)
            {
                for (int z = 0; z < resolution - 1; z++)
                {
                    for (int x = 0; x < resolution - 1; x++)
                    {
                        int ox = Math.Min((int)((x + 0.5f) * scale), old - 2), oz = Math.Min((int)((z + 0.5f) * scale), old - 2);
                        holes[z * (resolution - 1) + x] = _holes[oz * (old - 1) + ox];
                    }
                }
            }

            Resolution = resolution;
            _heights = heights;
            _holes = holes;
            _chunkVersions = new int[ChunksAcross * ChunksAcross];
            HoleMask = null;
            RebuildHoleMask();
            ChangedEverywhere();
        }

        /// <summary>Puts every height to <paramref name="height"/> metres.</summary>
        public void Flatten(float height)
        {
            Array.Fill(_heights, height);
            ChangedHeights(0, 0, Resolution - 1, Resolution - 1);
        }

        // ---------------------------------------------------------------- Paint

        private static (Texture, Texture) MakePaint(int size)
        {
            byte[] first = new byte[size * size * 4];
            // All of the first layer, to start with.
            for (int i = 0; i < first.Length; i += 4) first[i] = 255;
            return (MakePaintTexture(size, first), MakePaintTexture(size, new byte[size * size * 4]));
        }

        private static Texture MakePaintTexture(int size, byte[] pixels) => new(size, size, pixels)
        {
            Wrap = TextureWrap.Clamp,
            Filter = TextureFilter.Bilinear,
            Anisotropy = 1
        };

        /// <summary>How much of layer <paramref name="layer"/> is painted at paint sample (<paramref name="x"/>, <paramref name="z"/>), from 0 to 1.</summary>
        public float GetWeight(int layer, int x, int z)
        {
            if ((uint)layer >= MaxLayers) return 0f;
            x = Math.Clamp(x, 0, PaintResolution - 1);
            z = Math.Clamp(z, 0, PaintResolution - 1);
            byte[] pixels = layer < 4 ? Paint0.Pixels : Paint1.Pixels;
            return pixels[(z * PaintResolution + x) * 4 + layer % 4] / 255f;
        }

        /// <summary>
        /// Paints paint sample (<paramref name="x"/>, <paramref name="z"/>) towards layer <paramref name="layer"/> by
        /// <paramref name="amount"/> (0 to 1, all of it at 1), taking the same from the others so they still add up.
        /// </summary>
        public void Paint(int layer, int x, int z, float amount)
        {
            if ((uint)x >= PaintResolution || (uint)z >= PaintResolution || (uint)layer >= MaxLayers) return;
            PaintSample(layer, z * PaintResolution + x, amount);
            PaintChanged();
        }

        /// <summary>Paints one sample (see <see cref="Paint"/>) without saying so: brushes say once when they're done (see <see cref="PaintChanged"/>).</summary>
        internal void PaintSample(int layer, int index, float amount)
        {
            amount = Math.Clamp(amount, 0f, 1f);
            if (amount <= 0f) return;

            Span<float> weights = stackalloc float[MaxLayers];
            byte[] first = Paint0.Pixels, second = Paint1.Pixels;
            for (int i = 0; i < 4; i++)
            {
                weights[i] = first[index * 4 + i] / 255f;
                weights[i + 4] = second[index * 4 + i] / 255f;
            }

            // The others shrink together, so the rest keep their mix.
            float others = 0f;
            for (int i = 0; i < MaxLayers; i++) if (i != layer) others += weights[i];
            float target = MathF.Min(weights[layer] + amount, 1f);
            float keep = others > 1e-6f ? (1f - target) / others : 0f;
            for (int i = 0; i < MaxLayers; i++) weights[i] = i == layer ? target : weights[i] * keep;
            WriteWeights(index, weights);
        }

        /// <summary>Writes a sample's eight weights (adding up to about 1) as bytes that add up to exactly 255.</summary>
        private void WriteWeights(int index, ReadOnlySpan<float> weights)
        {
            Span<byte> bytes = stackalloc byte[MaxLayers];
            int total = 0, biggest = 0;
            for (int i = 0; i < MaxLayers; i++)
            {
                bytes[i] = (byte)Math.Clamp((int)MathF.Round(weights[i] * 255f), 0, 255);
                total += bytes[i];
                if (bytes[i] > bytes[biggest]) biggest = i;
            }

            // Rounding left it a little over or under: the biggest takes up the difference.
            bytes[biggest] = (byte)Math.Clamp(bytes[biggest] + 255 - total, 0, 255);
            byte[] first = Paint0.Pixels, second = Paint1.Pixels;
            for (int i = 0; i < 4; i++)
            {
                first[index * 4 + i] = bytes[i];
                second[index * 4 + i] = bytes[i + 4];
            }
        }

        /// <summary>Says the paint changed, so it's copied to the graphics card again.</summary>
        internal void PaintChanged()
        {
            Paint0.PixelsChanged();
            Paint1.PixelsChanged();
            Version++;
        }

        /// <summary>Both paint pictures' pixels, for undoing a brush stroke: layers 0 to 3, then 4 to 7.</summary>
        internal byte[] PaintPixels(bool second) => second ? Paint1.Pixels : Paint0.Pixels;

        /// <summary>Adds a layer at the end, if there's room. The first one added covers the ground where nothing else is painted.</summary>
        public bool AddLayer(TerrainLayer layer)
        {
            if (Layers.Count >= MaxLayers) return false;
            Layers.Add(layer);
            Version++;
            return true;
        }

        /// <summary>
        /// Takes layer <paramref name="index"/> away, and its paint: where it was painted, the layers left show as they're
        /// painted there (or the first, where nothing else is).
        /// </summary>
        public void RemoveLayer(int index)
        {
            if ((uint)index >= Layers.Count) return;
            Layers.RemoveAt(index);

            byte[] first = Paint0.Pixels, second = Paint1.Pixels;
            Span<float> weights = stackalloc float[MaxLayers];
            int samples = PaintResolution * PaintResolution;
            for (int s = 0; s < samples; s++)
            {
                for (int i = 0; i < 4; i++)
                {
                    weights[i] = first[s * 4 + i] / 255f;
                    weights[i + 4] = second[s * 4 + i] / 255f;
                }

                // The later layers' paint moves down one.
                for (int i = index; i < MaxLayers - 1; i++) weights[i] = weights[i + 1];
                weights[MaxLayers - 1] = 0f;

                float total = 0f;
                foreach (float weight in weights) total += weight;
                if (total < 1e-4f) weights[0] = 1f;
                else for (int i = 0; i < MaxLayers; i++) weights[i] /= total;
                WriteWeights(s, weights);
            }

            PaintChanged();
        }

        /// <summary>Changes how many paint samples there are along each side, keeping what's painted (blended between the old samples).</summary>
        public void ResizePaint(int resolution)
        {
            resolution = Math.Clamp(resolution, 16, 4096);
            if (resolution == PaintResolution) return;

            Texture old0 = Paint0, old1 = Paint1;
            byte[] first = new byte[resolution * resolution * 4], second = new byte[resolution * resolution * 4];
            Resample(old0.Pixels, PaintResolution, first, resolution);
            Resample(old1.Pixels, PaintResolution, second, resolution);
            PaintResolution = resolution;
            Paint0 = MakePaintTexture(resolution, first);
            Paint1 = MakePaintTexture(resolution, second);

            // Blending can leave the eight a little off adding up: put them right.
            Span<float> weights = stackalloc float[MaxLayers];
            for (int s = 0; s < resolution * resolution; s++)
            {
                float total = 0f;
                for (int i = 0; i < 4; i++)
                {
                    weights[i] = first[s * 4 + i] / 255f;
                    weights[i + 4] = second[s * 4 + i] / 255f;
                    total += weights[i] + weights[i + 4];
                }

                if (total < 1e-4f) weights[0] = 1f;
                else for (int i = 0; i < MaxLayers; i++) weights[i] /= total;
                WriteWeights(s, weights);
            }

            old0.Dispose();
            old1.Dispose();
            Version++;
        }

        private static void Resample(byte[] from, int fromSize, byte[] to, int toSize)
        {
            for (int y = 0; y < toSize; y++)
            {
                float fy = Math.Clamp((y + 0.5f) * fromSize / toSize - 0.5f, 0f, fromSize - 1f);
                int y0 = (int)fy, y1 = Math.Min(y0 + 1, fromSize - 1);
                float ty = fy - y0;
                for (int x = 0; x < toSize; x++)
                {
                    float fx = Math.Clamp((x + 0.5f) * fromSize / toSize - 0.5f, 0f, fromSize - 1f);
                    int x0 = (int)fx, x1 = Math.Min(x0 + 1, fromSize - 1);
                    float tx = fx - x0;
                    for (int c = 0; c < 4; c++)
                    {
                        float near = from[(y0 * fromSize + x0) * 4 + c] * (1f - tx) + from[(y0 * fromSize + x1) * 4 + c] * tx;
                        float far = from[(y1 * fromSize + x0) * 4 + c] * (1f - tx) + from[(y1 * fromSize + x1) * 4 + c] * tx;
                        to[(y * toSize + x) * 4 + c] = (byte)(near * (1f - ty) + far * ty + 0.5f);
                    }
                }
            }
        }

        // ---------------------------------------------------------------- Holes

        /// <summary>Whether a hole is cut in square (<paramref name="x"/>, <paramref name="z"/>): the one from point (x, z) to (x + 1, z + 1).</summary>
        public bool IsHole(int x, int z) => (uint)x < Resolution - 1 && (uint)z < Resolution - 1 && _holes[z * (Resolution - 1) + x] != 0;

        /// <summary>Cuts a hole in square (<paramref name="x"/>, <paramref name="z"/>), or fills it back in: for cave mouths and tunnels.</summary>
        public void SetHole(int x, int z, bool hole)
        {
            if (SetHoleQuietly(x, z, hole)) HolesChanged(x, z, x, z);
        }

        /// <summary>Cuts or fills one square without saying so; true if it changed. Brushes say once, with <see cref="HolesChanged"/>.</summary>
        internal bool SetHoleQuietly(int x, int z, bool hole)
        {
            if ((uint)x >= Resolution - 1 || (uint)z >= Resolution - 1) return false;
            byte value = hole ? (byte)1 : (byte)0;
            int index = z * (Resolution - 1) + x;
            if (_holes[index] == value) return false;
            _holes[index] = value;
            return true;
        }

        /// <summary>The holes, a byte a square (1 where one's cut): for undoing a brush stroke.</summary>
        internal byte[] HoleArray => _holes;

        /// <summary>Says the holes from square (<paramref name="x0"/>, <paramref name="z0"/>) to (<paramref name="x1"/>, <paramref name="z1"/>) changed.</summary>
        internal void HolesChanged(int x0, int z0, int x1, int z1)
        {
            RebuildHoleMask();
            ChangedHeights(x0, z0, x1 + 1, z1 + 1);
        }

        private void RebuildHoleMask()
        {
            int squares = Resolution - 1;
            bool any = Array.IndexOf(_holes, (byte)1) >= 0;
            if (!any)
            {
                HoleMask?.Dispose();
                HoleMask = null;
                return;
            }

            byte[] pixels = HoleMask?.Pixels is { } existing && existing.Length == squares * squares * 4 ? existing : new byte[squares * squares * 4];
            for (int i = 0; i < _holes.Length; i++)
            {
                pixels[i * 4] = pixels[i * 4 + 1] = pixels[i * 4 + 2] = 255;
                pixels[i * 4 + 3] = _holes[i] != 0 ? (byte)0 : (byte)255;
            }

            if (HoleMask != null && HoleMask.Pixels == pixels)
            {
                HoleMask.PixelsChanged();
                return;
            }

            HoleMask?.Dispose();
            // Squares are holes or not, sharply, and never blur away in the distance.
            HoleMask = new Texture(squares, squares, pixels) { Wrap = TextureWrap.Clamp, Filter = TextureFilter.Point, Mipmaps = false, Anisotropy = 1 };
        }

        // ---------------------------------------------------------------- Snapshots

        /// <summary>Everything it holds at a moment, copied: for an editor to undo changes to the whole of it (its size, resolution or layers).</summary>
        internal sealed record State(int Resolution, Vector2 Size, int PaintResolution, float[] Heights, byte[] Paint0, byte[] Paint1, byte[] Holes, TerrainLayer[] Layers);

        internal State Capture() => new(Resolution, _size, PaintResolution, (float[])_heights.Clone(), (byte[])Paint0.Pixels.Clone(), (byte[])Paint1.Pixels.Clone(),
            (byte[])_holes.Clone(), Layers.ToArray());

        /// <summary>Puts back everything as <paramref name="state"/> has it.</summary>
        internal void Restore(State state)
        {
            Resolution = state.Resolution;
            _size = state.Size;
            _heights = (float[])state.Heights.Clone();
            _holes = (byte[])state.Holes.Clone();
            _chunkVersions = new int[ChunksAcross * ChunksAcross];
            if (PaintResolution != state.PaintResolution)
            {
                Paint0.Dispose();
                Paint1.Dispose();
                PaintResolution = state.PaintResolution;
                Paint0 = MakePaintTexture(PaintResolution, (byte[])state.Paint0.Clone());
                Paint1 = MakePaintTexture(PaintResolution, (byte[])state.Paint1.Clone());
            }
            else
            {
                state.Paint0.CopyTo(Paint0.Pixels, 0);
                state.Paint1.CopyTo(Paint1.Pixels, 0);
                PaintChanged();
            }

            Layers.Clear();
            Layers.AddRange(state.Layers);
            HoleMask?.Dispose();
            HoleMask = null;
            RebuildHoleMask();
            ChangedEverywhere();
        }

        // ---------------------------------------------------------------- Files

        /// <summary>Reads a .terrain file (see <see cref="Save"/>). Its layers' pictures are loaded as it's read.</summary>
        public static TerrainData Load(string path)
        {
            using Stream file = AssetFiles.OpenRead(path);
            using var unzip = new ZLibStream(file, CompressionMode.Decompress);
            using var reader = new BinaryReader(unzip);
            if (new string(reader.ReadChars(Magic.Length)) != Magic) throw new InvalidDataException("It isn't a terrain file.");
            int version = reader.ReadInt32();
            if (version > FormatVersion) throw new InvalidDataException("It was saved by a newer Vertex.");

            int resolution = reader.ReadInt32();
            float width = reader.ReadSingle(), length = reader.ReadSingle();
            int paintResolution = reader.ReadInt32();
            if (resolution != ValidResolution(resolution) || paintResolution is < 16 or > 4096) throw new InvalidDataException("Its sizes don't make sense.");

            var data = new TerrainData(resolution, width, length, paintResolution) { Source = Path.GetFullPath(path) };
            int layers = Math.Min(reader.ReadInt32(), MaxLayers);
            for (int i = 0; i < layers; i++)
            {
                var layer = new TerrainLayer
                {
                    Texture = LoadTexture(reader.ReadString()),
                    NormalMap = LoadTexture(reader.ReadString()),
                    TileSize = reader.ReadSingle(),
                    Tint = new Color(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
                    Roughness = reader.ReadSingle(),
                    Metallic = reader.ReadSingle(),
                    NormalStrength = reader.ReadSingle()
                };
                data.Layers.Add(layer);
            }

            ReadExactly(reader, System.Runtime.InteropServices.MemoryMarshal.AsBytes(data._heights.AsSpan()));
            ReadExactly(reader, data.Paint0.Pixels);
            ReadExactly(reader, data.Paint1.Pixels);
            ReadExactly(reader, data._holes);
            data.RebuildHoleMask();
            data.Version = 0;
            return data;
        }

        private static void ReadExactly(BinaryReader reader, Span<byte> into)
        {
            int read = 0;
            while (read < into.Length)
            {
                int got = reader.Read(into[read..]);
                if (got == 0) throw new EndOfStreamException("The file ends too soon.");
                read += got;
            }
        }

        private static Texture? LoadTexture(string saved)
        {
            if (saved.Length == 0) return null;
            if (Assets.FindFile(saved) is { } path) return Assets.LoadTexture(path);
            Log.Warning($"A terrain layer's picture wasn't found: {saved}");
            return null;
        }

        /// <summary>Writes it to a .terrain file (compressed), which becomes its <see cref="Source"/>.</summary>
        public void Save(string path)
        {
            using (var memory = new MemoryStream())
            {
                using (var zip = new ZLibStream(memory, CompressionLevel.Fastest, leaveOpen: true))
                using (var writer = new BinaryWriter(zip))
                {
                    writer.Write(Magic.ToCharArray());
                    writer.Write(FormatVersion);
                    writer.Write(Resolution);
                    writer.Write(_size.X);
                    writer.Write(_size.Y);
                    writer.Write(PaintResolution);
                    writer.Write(Layers.Count);
                    foreach (TerrainLayer layer in Layers)
                    {
                        writer.Write(layer.Texture?.Source is { } texture ? Assets.RelativePath(texture) : "");
                        writer.Write(layer.NormalMap?.Source is { } normalMap ? Assets.RelativePath(normalMap) : "");
                        writer.Write(layer.TileSize);
                        writer.Write(layer.Tint.R);
                        writer.Write(layer.Tint.G);
                        writer.Write(layer.Tint.B);
                        writer.Write(layer.Tint.A);
                        writer.Write(layer.Roughness);
                        writer.Write(layer.Metallic);
                        writer.Write(layer.NormalStrength);
                    }

                    writer.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(_heights.AsSpan()));
                    writer.Write(Paint0.Pixels);
                    writer.Write(Paint1.Pixels);
                    writer.Write(_holes);
                }

                // Written whole at once, so a game or editor reading it never sees half a file.
                File.WriteAllBytes(path, memory.ToArray());
            }

            Source = Path.GetFullPath(path);
        }

        /// <summary>A number that changes when anything kept in its file does, layers' settings included: for an editor, to know when to save it.</summary>
        public int SavedStamp()
        {
            var hash = new HashCode();
            hash.Add(Version);
            foreach (TerrainLayer layer in Layers) hash.Add(layer.Stamp());
            return hash.ToHashCode();
        }
    }
}
