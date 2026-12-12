using Vertex.Rendering;

namespace Vertex.Editor
{
    // Tilemaps: the tools for painting them, and what's drawn over the scene view for them.
    public sealed partial class EditorContext
    {
        /// <summary>The tilemap tools and their brush: chosen in the inspector, used in the scene view.</summary>
        public SceneEditing.TilemapTools TilemapTools { get; } = new();

        private readonly List<WorldQuad> _sceneOverlay = new();

        /// <summary>
        /// What's drawn over the scene view's picture, in the world: the navmesh while the Navigation panel shows, and
        /// where the tilemap brush will paint.
        /// </summary>
        public IReadOnlyList<WorldQuad>? SceneOverlay
        {
            get
            {
                IReadOnlyList<WorldQuad>? navigation = NavigationOverlay;
                if (TilemapTools.Preview.Count == 0) return navigation;

                _sceneOverlay.Clear();
                if (navigation != null) _sceneOverlay.AddRange(navigation);
                _sceneOverlay.AddRange(TilemapTools.Preview);
                return _sceneOverlay;
            }
        }
    }
}
