using Vertex.Rendering;

namespace Vertex.Physics
{
    /// <summary>
    /// Makes the <see cref="Rendering.Terrain"/> on the same object solid, as it's shaped (holes and all), for characters to
    /// walk on and things to land on. It's scenery: it never moves, and a Rigidbody beside it is ignored. When the terrain's
    /// heights change (in the editor, or from the game's code), it's rebuilt at the next physics step.
    /// </summary>
    public class TerrainCollider : Collider
    {
        /// <summary>The terrain it makes solid: the one on its object.</summary>
        internal Terrain? Terrain => GetComponent<Terrain>();

        /// <summary>Its settings and the terrain's shape together, so the body's made again when either changes.</summary>
        internal override int Version => HashCode.Combine(base.Version, Terrain?.Data, Terrain?.Data?.ShapeVersion);
    }
}
