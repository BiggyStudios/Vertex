namespace Vertex.Rendering
{
    /// <summary>
    /// One of the surfaces a <see cref="Terrain"/> is painted with: grass, rock, sand, snow, a path. Its picture repeats
    /// across the ground every <see cref="TileSize"/> metres, wherever it's painted.
    /// </summary>
    public sealed class TerrainLayer
    {
        /// <summary>The picture, repeated across the ground. Without one, the layer is a plain <see cref="Tint"/>.</summary>
        public Texture? Texture { get; set; }

        /// <summary>Optional bumps and grooves for it (see <see cref="Material.NormalMap"/>), repeated with the picture.</summary>
        public Texture? NormalMap { get; set; }

        /// <summary>How many metres one repeat of the picture covers: bigger for a coarser, less repetitive look.</summary>
        [Tooltip("How many metres one repeat of the picture covers")]
        public float TileSize { get; set; } = 4f;

        /// <summary>Multiplied with the picture's colours.</summary>
        public Color Tint { get; set; } = Color.White;

        /// <summary>From 0 (polished, wet) to 1 (chalky, dry): see <see cref="Material.Roughness"/>.</summary>
        [Range(0f, 1f)]
        public float Roughness { get; set; } = 0.85f;

        /// <summary>1 for metal, 0 for anything else (nearly every ground).</summary>
        [Range(0f, 1f)]
        public float Metallic { get; set; }

        /// <summary>How deep the <see cref="NormalMap"/>'s bumps look: 1 as made, 0 flat.</summary>
        [Range(0f, 2f)]
        public float NormalStrength { get; set; } = 1f;

        /// <summary>A name to show for it: its picture's file name, or "Layer".</summary>
        public string Name => Texture?.Source is { } source ? Path.GetFileNameWithoutExtension(source) : "Layer";

        /// <summary>A copy with the same settings.</summary>
        public TerrainLayer Copy() => (TerrainLayer)MemberwiseClone();

        /// <summary>A number that changes when any of its settings do.</summary>
        internal int Stamp() => HashCode.Combine(Texture, Texture?.Version, NormalMap, NormalMap?.Version, TileSize, Tint, Roughness, HashCode.Combine(Metallic, NormalStrength));
    }
}
