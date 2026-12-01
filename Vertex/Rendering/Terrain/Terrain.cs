using System.Numerics;

namespace Vertex.Rendering
{
    /// <summary>
    /// Ground shaped by a grid of heights and painted with layers (see <see cref="TerrainData"/>): hills, valleys, cliffs,
    /// paths and the rest of an outdoor level, sculpted and painted in the editor. It stretches from its object's position
    /// along X and Z by the data's size. Add a <see cref="Physics.TerrainCollider"/> to walk on it.
    /// <para>
    /// It's drawn in square pieces, each in less detail the further it is from the camera (see <see cref="Detail"/>), so
    /// big terrains cost little.
    /// </para>
    /// </summary>
    public class Terrain : Component
    {
        /// <summary>Its heights, paint and holes: a .terrain file, shared by every terrain that uses it.</summary>
        public TerrainData? Data { get; set; }

        /// <summary>Whether it blocks sunlight: hills shading the valleys behind them.</summary>
        public bool CastShadows { get; set; } = true;

        /// <summary>
        /// How far out it keeps its full detail: 1 as usual, more to keep detail further (more to draw), less to drop it
        /// sooner (faster).
        /// </summary>
        [Range(0.25f, 4f)]
        [Tooltip("How far out it keeps its full detail: more looks better far off, less is faster")]
        public float Detail { get; set; } = 1f;

        /// <summary>The fewest squares across a piece of it is drawn with, far away: full detail is <see cref="TerrainData.ChunkQuads"/>.</summary>
        private const int Levels = 4;

        /// <summary>One piece of the terrain, drawn as a mesh renderer of its own (but not on its object), at the detail its distance asks.</summary>
        private sealed class Chunk : MeshRenderer
        {
            public int X, Z;
            public int Version = -1;
            public float Low, High;
            public int Level;

            // Its meshes made so far, by level and how coarse each neighbour is.
            public readonly Dictionary<int, Mesh> Meshes = new();
        }

        private Chunk[] _chunks = [];
        private TerrainData? _chunksOf;
        private int _layoutVersion = -1;
        private readonly Material _material = new(new Color(0.5f, 0.52f, 0.48f)) { Roughness = 0.9f };
        private readonly TextureArray _colors = new(normalMaps: false), _normals = new(normalMaps: true);
        private int _layersStamp;

        /// <summary>The material it's drawn with: its layers blended by its paint (see <see cref="TerrainShader"/>).</summary>
        internal Material Material => _material;

        /// <summary>
        /// Adds the pieces of it to draw from <paramref name="eye"/> to the renderer's lists, each with its mesh at the
        /// detail its distance asks. Called by the renderer on the main thread.
        /// </summary>
        internal void Collect(Vector3 eye, List<MeshRenderer> renderers, List<Mesh> meshes)
        {
            if (Data is not { } data) return;
            Prepare(data);
            UpdateMaterial(data);

            Matrix4x4 world = Transform.WorldMatrix;
            Matrix4x4.Invert(world, out Matrix4x4 toLocal);
            Vector3 localEye = Vector3.Transform(eye, toLocal);
            // How far a level of detail lasts, in the terrain's own units: a piece's width at the usual detail.
            Vector2 spacing = data.Spacing;
            float reach = data.QuadsPerChunk * MathF.Max(spacing.X, spacing.Y) * Math.Clamp(Detail, 0.25f, 4f);
            float quadsX = data.QuadsPerChunk * spacing.X, quadsZ = data.QuadsPerChunk * spacing.Y;
            int maxLevel = MaxLevel(data);

            // First the detail each piece's distance asks...
            foreach (Chunk chunk in _chunks)
            {
                int version = data.ChunkVersion(chunk.X, chunk.Z);
                if (chunk.Version != version) Refresh(data, chunk, version);

                // The nearest point of the piece's box to the eye, in the terrain's own space.
                Vector3 min = new(chunk.X * quadsX, chunk.Low, chunk.Z * quadsZ);
                Vector3 max = new((chunk.X + 1) * quadsX, chunk.High, (chunk.Z + 1) * quadsZ);
                float distance = Vector3.Distance(Vector3.Clamp(localEye, min, max), localEye);
                int level = distance < reach ? 0 : Math.Min((int)MathF.Log2(distance / reach) + 1, Levels - 1);
                chunk.Level = Math.Min(level, maxLevel);
            }

            // ...then each piece's mesh, its edges matched to any coarser piece beside it, so they meet without cracks.
            int across = data.ChunksAcross;
            foreach (Chunk chunk in _chunks)
            {
                int west = Edge(chunk, chunk.X - 1, chunk.Z, across), east = Edge(chunk, chunk.X + 1, chunk.Z, across);
                int south = Edge(chunk, chunk.X, chunk.Z - 1, across), north = Edge(chunk, chunk.X, chunk.Z + 1, across);
                int key = chunk.Level | west << 2 | east << 4 | south << 6 | north << 8;
                if (!chunk.Meshes.TryGetValue(key, out Mesh? mesh))
                {
                    // Seldom more than a few kinds are wanted at once: the rest are let go rather than kept for ever.
                    if (chunk.Meshes.Count >= 6) Forget(chunk);
                    mesh = TerrainMesh.Build(data, chunk.X, chunk.Z, 1 << chunk.Level, 1 << west, 1 << east, 1 << south, 1 << north);
                    chunk.Meshes[key] = mesh;
                }

                chunk.Mesh = mesh;
                chunk.Material = _material;
                chunk.CastShadows = CastShadows;
                renderers.Add(chunk);
                meshes.Add(mesh);
            }
        }

        /// <summary>The level a piece's edge towards (<paramref name="x"/>, <paramref name="z"/>) is drawn at: the coarser of its own and that neighbour's.</summary>
        private int Edge(Chunk chunk, int x, int z, int across) =>
            x < 0 || z < 0 || x >= across || z >= across ? chunk.Level : Math.Max(chunk.Level, _chunks[z * across + x].Level);

        private static void Forget(Chunk chunk)
        {
            foreach (Mesh mesh in chunk.Meshes.Values) mesh.Dispose();
            chunk.Meshes.Clear();
        }

        /// <summary>The coarsest level a piece can have: one where it's still at least a square across.</summary>
        private static int MaxLevel(TerrainData data) => Math.Min(Levels - 1, (int)Math.Log2(data.QuadsPerChunk));

        /// <summary>Makes the pieces again when the data's layout has changed (or it's a different terrain's).</summary>
        private void Prepare(TerrainData data)
        {
            if (_chunksOf == data && _layoutVersion == data.LayoutVersion && _chunks.Length == data.ChunksAcross * data.ChunksAcross)
            {
                foreach (Chunk chunk in _chunks) chunk.GameObject = GameObject;
                return;
            }

            ForgetChunks();
            int across = data.ChunksAcross;
            _chunks = new Chunk[across * across];
            for (int z = 0; z < across; z++)
            {
                for (int x = 0; x < across; x++)
                {
                    // Static: they never move, so they hide what's behind them (occlusion culling) and go into probes' pictures.
                    _chunks[z * across + x] = new Chunk { X = x, Z = z, GameObject = GameObject, Static = true };
                }
            }

            _chunksOf = data;
            _layoutVersion = data.LayoutVersion;
        }

        /// <summary>A piece whose heights changed: its lowest and highest points again, and its meshes made again when next drawn.</summary>
        private static void Refresh(TerrainData data, Chunk chunk, int version)
        {
            Forget(chunk);

            int quads = data.QuadsPerChunk;
            float low = float.MaxValue, high = float.MinValue;
            for (int z = chunk.Z * quads; z <= (chunk.Z + 1) * quads; z++)
            {
                for (int x = chunk.X * quads; x <= (chunk.X + 1) * quads; x++)
                {
                    float height = data.GetHeight(x, z);
                    low = MathF.Min(low, height);
                    high = MathF.Max(high, height);
                }
            }

            chunk.Low = low;
            chunk.High = high;
            chunk.Version = version;
        }

        private void ForgetChunks()
        {
            foreach (Chunk chunk in _chunks) Forget(chunk);

            _chunks = [];
            _chunksOf = null;
        }

        /// <summary>Puts the data's layers, paint and holes into the material it's drawn with.</summary>
        private void UpdateMaterial(TerrainData data)
        {
            Material material = _material;
            material.Shader = TerrainShader.Shader;
            material.SetTexture("Paint0", data.Paint0);
            material.SetTexture("Paint1", data.Paint1);
            material.Texture = data.HoleMask;
            material.AlphaCutoff = data.HasHoles ? 0.5f : 0f;
            material.LayerColors = _colors;
            material.LayerNormals = _normals;

            int stamp = HashCode.Combine(data, data.Size, data.Layers.Count);
            foreach (TerrainLayer layer in data.Layers) stamp = HashCode.Combine(stamp, layer.Stamp());
            if (stamp == _layersStamp) return;
            _layersStamp = stamp;

            int count = Math.Min(data.Layers.Count, TerrainData.MaxLayers);
            var colors = new Texture?[count];
            var normals = new Texture?[count];
            var tints = new Color[count];
            for (int i = 0; i < count; i++)
            {
                TerrainLayer layer = data.Layers[i];
                colors[i] = layer.Texture;
                normals[i] = layer.NormalMap;
                tints[i] = layer.Tint;
                material.Set($"Layer{i}", new Vector4(MathF.Max(layer.TileSize, 0.01f), Math.Clamp(layer.Roughness, 0f, 1f), Math.Clamp(layer.Metallic, 0f, 1f),
                    layer.NormalMap != null ? MathF.Max(layer.NormalStrength, 0f) : 0f));
            }

            _colors.Set(colors, tints);
            _normals.Set(normals, tints);
            material.Set("TerrainSize", data.Size);
            material.Set("LayerCount", count);
        }

        protected internal override void OnDestroy() => ForgetChunks();

        // ---------------------------------------------------------------- Asking about the ground

        /// <summary>
        /// Where <paramref name="position"/> (in the world) is on the terrain, in metres from its corner along X and Z: what
        /// <see cref="TerrainBrush"/> and <see cref="TerrainData.HeightAt"/> take.
        /// </summary>
        public Vector2 ToTerrain(Vector3 position)
        {
            Matrix4x4.Invert(Transform.WorldMatrix, out Matrix4x4 toLocal);
            Vector3 local = Vector3.Transform(position, toLocal);
            return new Vector2(local.X, local.Z);
        }

        /// <summary>
        /// The height of the ground (in the world) straight above or below <paramref name="position"/>. Off the edge,
        /// the nearest edge's. Without data, the terrain's own height.
        /// </summary>
        public float HeightAt(Vector3 position)
        {
            if (Data is not { } data) return Transform.WorldPosition.Y;
            Matrix4x4 world = Transform.WorldMatrix;
            Matrix4x4.Invert(world, out Matrix4x4 toLocal);
            Vector3 local = Vector3.Transform(position, toLocal);
            return Vector3.Transform(new Vector3(local.X, data.HeightAt(local.X, local.Z), local.Z), world).Y;
        }

        /// <summary>Which way the ground faces (in the world) straight above or below <paramref name="position"/>.</summary>
        public Vector3 NormalAt(Vector3 position)
        {
            if (Data is not { } data) return Transform.Up;
            Matrix4x4 world = Transform.WorldMatrix;
            Matrix4x4.Invert(world, out Matrix4x4 toLocal);
            Vector3 local = Vector3.Transform(position, toLocal);
            Vector3 normal = data.NormalAt(local.X, local.Z);
            // Normals turn with the terrain but stay square to its surface however it's stretched.
            return Vector3.Normalize(Vector3.TransformNormal(normal, Matrix4x4.Transpose(toLocal)));
        }

        /// <summary>
        /// Where a ray first meets the ground (not through holes), and how far along it that is, in the world; null if it
        /// misses or goes further than <paramref name="maxDistance"/>.
        /// </summary>
        public (Vector3 Point, float Distance)? Raycast(Vector3 origin, Vector3 direction, float maxDistance = float.MaxValue)
        {
            if (Data is not { } data || direction.LengthSquared() < 1e-12f) return null;
            direction = Vector3.Normalize(direction);
            Matrix4x4 world = Transform.WorldMatrix;
            if (!Matrix4x4.Invert(world, out Matrix4x4 toLocal)) return null;

            Vector3 from = Vector3.Transform(origin, toLocal);
            Vector3 end = Vector3.Transform(origin + direction * MathF.Min(maxDistance, 1e7f), toLocal);
            if (TerrainMesh.Raycast(data, from, end) is not float along) return null;

            Vector3 local = Vector3.Lerp(from, end, along);
            Vector3 point = Vector3.Transform(local, world);
            return (point, Vector3.Distance(origin, point));
        }

        /// <summary>The box round it in the world, from its lowest point to its highest.</summary>
        public (Vector3 Min, Vector3 Max) Bounds
        {
            get
            {
                if (Data is not { } data) return (Transform.WorldPosition, Transform.WorldPosition);
                (float low, float high) = data.HeightRange();
                var centre = new Vector3(data.Size.X * 0.5f, (low + high) * 0.5f, data.Size.Y * 0.5f);
                var extents = new Vector3(data.Size.X * 0.5f, MathF.Max((high - low) * 0.5f, 0.01f), data.Size.Y * 0.5f);
                Matrix4x4 world = Transform.WorldMatrix;
                Vector3 worldCentre = Vector3.Transform(centre, world), worldExtents = Culling.Extend(extents, world);
                return (worldCentre - worldExtents, worldCentre + worldExtents);
            }
        }
    }
}
