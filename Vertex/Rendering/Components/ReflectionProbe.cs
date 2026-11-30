using System.Numerics;

namespace Vertex.Rendering
{
    /// <summary>When a <see cref="ReflectionProbe"/> takes its picture of what's round it.</summary>
    public enum ReflectionProbeMode
    {
        /// <summary>
        /// Of the static meshes in its box (see <see cref="MeshRenderer.Static"/>) and the sky, taken when it first appears
        /// and again whenever one of them, the lights or the sky changes. Costs nothing between. Things that move
        /// aren't in it, so they're never left behind in a reflection after they've gone.
        /// </summary>
        Static,

        /// <summary>Of everything, taken again every frame: for a mirror-like floor with things moving over it. Costs six extra small views a frame.</summary>
        Realtime
    }

    /// <summary>
    /// Takes a picture all the way round its position, which shiny surfaces inside its box reflect instead of the sky:
    /// so a room's floor reflects its walls and lamps, and nothing indoors reflects a bright sky it can't see. Put one in
    /// each room or area, with its box (<see cref="Size"/>) round it. Where boxes overlap, the smaller wins.
    /// </summary>
    public class ReflectionProbe : Component
    {
        /// <summary>The box it covers, centred on the object, in world units (the object's rotation and scale don't change it).</summary>
        [Tooltip("The box it covers, in world units, centred on the object")]
        public Vector3 Size { get; set; } = new(10f, 10f, 10f);

        /// <summary>How far in from the box's sides it fades in, so walking between rooms doesn't show a hard line.</summary>
        [Tooltip("How far in from the box's sides its reflections fade in")]
        public float BlendDistance { get; set; } = 1f;

        /// <summary>
        /// Reflections line up with the box's sides as if the room were the box, so a floor reflects the walls where they
        /// really are rather than as if they were far off. For rooms; off for open spaces.
        /// </summary>
        [Tooltip("Reflections line up with the box's sides as if the room were the box: on for rooms, off for open spaces")]
        public bool BoxProjection { get; set; } = true;

        /// <summary>How bright its reflections are: 1 as they are.</summary>
        public float Intensity { get; set; } = 1f;

        /// <summary>When it takes its picture: see <see cref="ReflectionProbeMode"/>.</summary>
        public ReflectionProbeMode Mode { get; set; } = ReflectionProbeMode.Static;

        /// <summary>Changed by <see cref="Redraw"/>, so a static probe's picture is taken again.</summary>
        internal int Requests { get; private set; }

        /// <summary>Takes its picture again next frame: for a static probe after something it doesn't notice has changed.</summary>
        public void Redraw() => Requests++;

        /// <summary>Its box in the world: the smallest and largest corners.</summary>
        public (Vector3 Min, Vector3 Max) Box
        {
            get
            {
                Vector3 centre = Transform.WorldPosition;
                Vector3 half = Vector3.Abs(Size) * 0.5f;
                return (centre - half, centre + half);
            }
        }
    }
}
