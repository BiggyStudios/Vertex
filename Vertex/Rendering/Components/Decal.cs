using System.Numerics;

namespace Vertex.Rendering
{
    /// <summary>
    /// Paints a picture onto whatever surfaces are inside its box: bullet holes, blood, dirt, puddles, graffiti, signs on
    /// walls. The picture lies across the box's width and height and is pressed in along its depth, the way the object
    /// faces (its blue Z arrow points back out of the picture); turning, moving and stretching the object places it.
    /// Surfaces facing away from it, or seen edge-on to it, don't get it. Nothing is added to the scene's meshes, so a
    /// decal costs nothing to add or move; up to 64 are drawn at once, the nearest.
    /// </summary>
    public class Decal : Component
    {
        /// <summary>The most drawn in one view: the nearest to the camera, if there are more.</summary>
        public const int MaxInView = 64;

        /// <summary>The picture. Where it's see-through, the surface shows. Without one, the decal is a plain square of <see cref="Color"/>.</summary>
        public Texture? Texture { get; set; }

        /// <summary>Tints the picture; its alpha is how strongly it covers what's under it.</summary>
        public Color Color { get; set; } = Color.White;

        /// <summary>The box it paints within, in units (before the object's scale): width and height of the picture, and how deep it reaches.</summary>
        [Tooltip("The box it paints within: the picture's width and height, and how deep it reaches into surfaces")]
        public Vector3 Size { get; set; } = new(1f, 1f, 0.5f);

        /// <summary>How rough what it paints is, from 0 (shiny, as fresh blood or a puddle) to 1 (matt, as dust or chalk).</summary>
        [Range(0f, 1f)]
        public float Roughness { get; set; } = 0.6f;

        /// <summary>
        /// The layers it paints (see <see cref="GameObject.Layer"/>): everything to start with. Take a layer out to keep
        /// what's on it (the player, enemies walking through) clean.
        /// </summary>
        public LayerMask Layers { get; set; } = LayerMask.Everything;

        /// <summary>Which decals go over which where they overlap: higher on top. Equal ones go in the order they were made.</summary>
        public int SortingOrder { get; set; }

        /// <summary>From the world into the box, which is then from -0.5 to 0.5 every way.</summary>
        internal Matrix4x4 WorldToBox
        {
            get
            {
                Vector3 size = Vector3.Max(Vector3.Abs(Size), new Vector3(1e-4f));
                Matrix4x4 boxToWorld = Matrix4x4.CreateScale(size) * Transform.WorldMatrix;
                return Matrix4x4.Invert(boxToWorld, out Matrix4x4 inverse) ? inverse : Matrix4x4.Identity;
            }
        }

        /// <summary>The box's corners' bounds in the world: its centre, and half its size each way.</summary>
        internal (Vector3 Centre, Vector3 Extents) WorldBounds
        {
            get
            {
                Vector3 size = Vector3.Abs(Size);
                Culling.WorldBounds(Primitives.Cube, Matrix4x4.CreateScale(size) * Transform.WorldMatrix, out Vector3 centre, out Vector3 extents);
                return (centre, extents);
            }
        }
    }
}
