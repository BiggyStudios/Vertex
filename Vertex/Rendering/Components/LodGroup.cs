using System.Numerics;

namespace Vertex.Rendering
{
    /// <summary>
    /// Levels of detail: a detailed model up close, and simpler ones further away, where the detail can't be seen, so a
    /// big scene draws far fewer triangles. Put it on an object whose children are the levels, most detailed first
    /// ("Tree LOD0", "Tree LOD1", "Tree LOD2"; up to four). Each camera shows the one that fits how much of its picture
    /// the object takes up, and none once it's smaller than <see cref="CullBelow"/>. A model whose parts are named
    /// "_LOD0", "_LOD1"... gets one when it's loaded.
    /// </summary>
    public sealed class LodGroup : Component
    {
        /// <summary>The most levels a group has: its first four children.</summary>
        public const int MaxLevels = 4;

        /// <summary>
        /// Scales how soon every group switches to a simpler level: below 1 sooner (faster, for slower computers), above 1
        /// later (sharper). 1 to start with.
        /// </summary>
        public static float Bias { get; set; } = 1f;

        /// <summary>The second child takes over when the object is less than this much of the picture's height (0 to 1).</summary>
        [Range(0f, 1f)]
        [Tooltip("The second child takes over when the object is less than this much of the picture's height")]
        public float Level1Below { get; set; } = 0.4f;

        /// <summary>The third child takes over below this much of the picture's height.</summary>
        [Range(0f, 1f)]
        [Tooltip("The third child takes over below this much of the picture's height")]
        public float Level2Below { get; set; } = 0.15f;

        /// <summary>The fourth child takes over below this much of the picture's height.</summary>
        [Range(0f, 1f)]
        [Tooltip("The fourth child takes over below this much of the picture's height")]
        public float Level3Below { get; set; } = 0.06f;

        /// <summary>Nothing's drawn once it's less than this much of the picture's height: 0 to always draw the last level.</summary>
        [Range(0f, 1f)]
        [Tooltip("Nothing's drawn once it's less than this much of the picture's height (0 to always draw the last level)")]
        public float CullBelow { get; set; } = 0.01f;

        /// <summary>The level shown by the last camera that drew it (0 is the first child), or <see cref="MaxLevels"/> if none was.</summary>
        public int CurrentLevel { get; internal set; }

        /// <summary>The level to show when the object is <paramref name="screenHeight"/> of the picture's height, out of <paramref name="levels"/>.</summary>
        public int LevelFor(float screenHeight, int levels)
        {
            float height = screenHeight * MathF.Max(Bias, 0.01f);
            if (levels <= 0 || height < CullBelow) return MaxLevels;
            int level = height >= Level1Below ? 0 : height >= Level2Below ? 1 : height >= Level3Below ? 2 : 3;
            return Math.Min(level, levels - 1);
        }

        /// <summary>
        /// How much of a camera's picture height a box <paramref name="size"/> across at <paramref name="centre"/> takes up,
        /// seen from <paramref name="eye"/>.
        /// </summary>
        internal static float ScreenHeight(Camera camera, Vector3 eye, Vector3 centre, float size)
        {
            if (camera.Projection == CameraProjection.Orthographic) return size / MathF.Max(camera.OrthographicSize * 2f, 1e-4f);
            float distance = MathF.Max(Vector3.Distance(eye, centre), 1e-4f);
            float halfView = MathF.Tan(camera.FieldOfView * MathF.PI / 360f);
            return size / (2f * distance * halfView);
        }
    }
}
