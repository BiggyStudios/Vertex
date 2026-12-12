using System.Numerics;

namespace Vertex.Rendering.Shaders
{
    /// <summary>
    /// What one view needs to remember from the frame before: where its camera was and how it saw, so each pixel can find
    /// where it was on screen last frame (motion blur, screen-space reflections). Each backend keeps one with each view's
    /// images.
    /// </summary>
    internal sealed class ViewHistory
    {
        private Matrix4x4 _view, _projection;
        private double _time;
        private long _drawn = long.MinValue;
        private int _width, _height;

        /// <summary>Whether last frame's view is known: the view was drawn the frame before, at the same size.</summary>
        public bool HasHistory { get; private set; }

        /// <summary>Counts the frames the view's been drawn, for noise that changes each frame.</summary>
        public int Frame { get; private set; }

        /// <summary>
        /// From where a point is on screen this frame (x and y from -1 to 1, depth as the projection gives it) to where it
        /// was last frame, from how the camera moved. Things that moved on their own aren't known.
        /// </summary>
        public Matrix4x4 Reproject { get; private set; } = Matrix4x4.Identity;

        /// <summary>From the world to where things were on screen last frame.</summary>
        public Matrix4x4 PreviousViewProjection { get; private set; } = Matrix4x4.Identity;

        /// <summary>How long, in real seconds, since the view was last drawn; 0 without history.</summary>
        public float FrameSeconds { get; private set; }

        /// <summary>
        /// Takes in this frame of the view: works out what's needed from the last (see <see cref="HasHistory"/>) and
        /// remembers this one for the next. <paramref name="drawnFrame"/> counts the backend's frames, so a view that missed
        /// one starts over.
        /// </summary>
        public void Prepare(RenderFrame frame, long drawnFrame)
        {
            Matrix4x4 view = frame.ViewMatrix, projection = frame.ProjectionMatrix;
            Vector3 camera = frame.CameraPosition;
            HasHistory = drawnFrame == _drawn + 1 && frame.Width == _width && frame.Height == _height;

            // Worked out round this frame's camera, so the big numbers far from the world's middle cancel before they're
            // multiplied: a point relative to the camera is moved back to where the camera is, then seen as last frame.
            Matrix4x4 around = Matrix4x4.CreateTranslation(camera);
            // A camera that sees nothing (squashed flat, say) can't be undone: then there's no history to go back to either.
            if (HasHistory && Matrix4x4.Invert(around * view * projection, out Matrix4x4 fromScreen) && Finite(fromScreen))
            {
                PreviousViewProjection = _view * _projection;
                FrameSeconds = (float)Math.Max(frame.RealTime - _time, 0.0);
                Reproject = fromScreen * (around * _view * _projection);
            }
            else
            {
                HasHistory = false;
                PreviousViewProjection = view * projection;
                FrameSeconds = 0f;
                Reproject = Matrix4x4.Identity;
            }

            Frame = (Frame + 1) % 1024;

            _view = view;
            _projection = projection;
            _time = frame.RealTime;
            _drawn = drawnFrame;
            _width = frame.Width;
            _height = frame.Height;
        }

        private static bool Finite(Matrix4x4 m) =>
            float.IsFinite(m.M11 + m.M12 + m.M13 + m.M14 + m.M21 + m.M22 + m.M23 + m.M24 + m.M31 + m.M32 + m.M33 + m.M34 + m.M41 + m.M42 + m.M43 + m.M44);

        /// <summary>The images were made again: there's nothing from before to carry on from.</summary>
        public void Forget() => _drawn = long.MinValue;
    }
}
