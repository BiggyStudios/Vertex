using Vertex.Splines;

namespace Vertex.Editor
{
    // Splines: their editing tools, and keeping the meshes made along them in step while the scene isn't running.
    public sealed partial class EditorContext
    {
        /// <summary>Editing the selected spline's knots and handles in the scene view.</summary>
        public SceneEditing.SplineTools SplineTools { get; } = new();

        /// <summary>
        /// Makes the meshes along splines again where their spline or settings have changed: in the game they do it
        /// themselves each frame, but the editor's scene isn't run.
        /// </summary>
        private void RefreshSplineMeshes()
        {
            if (Play.Playing) return;
            foreach (SplineExtrude extrude in Scene.FindComponents<SplineExtrude>()) extrude.UpdateMesh();
        }
    }
}
