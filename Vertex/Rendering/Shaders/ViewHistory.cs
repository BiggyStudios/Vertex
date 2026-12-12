using System.Numerics;

namespace Vertex.Rendering.Shaders
{
    /// <summary>
    /// What one view needs to remember from the frame before: where its camera was and how it saw, so each pixel can find
    /// where it was on screen last frame (temporal anti-aliasing, motion blur, screen-space reflections), and which of the
    /// few places within a pixel the view is moved to this frame for temporal anti-aliasing. Each backend keeps one with
    /// each view's images.
    /// </summary>
    internal sealed class ViewHistory
    {
        /// <summary>How many places within a pixel the view moves round before it starts again.</summary>
        public const int JitterCount = 8;

        private Matrix4x4 _view, _projection;
        private double _time;
        private long _drawn = long.MinValue;
        private int _width, _height;

        /// <summary>Whether last frame's view is known: the view was drawn the frame before, at the same size.</summary>
        public bool HasHistory { get; private set; }

        /// <summary>Counts the frames the view's been drawn, for jitter and for noise that changes each frame.</summary>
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

        /// <summary>How far the view is moved this frame, in pixels, -0.5 to 0.5 each way; nothing without jitter.</summary>
        public Vector2 Jitter { get; private set; }

        /// <summary>
        /// Takes in this frame of the view: works out what's needed from the last (see <see cref="HasHistory"/>) and
        /// remembers this one for the next. <paramref name="drawnFrame"/> counts the backend's frames, so a view that missed
        /// one starts over; <paramref name="jitter"/> moves it within a pixel this frame.
        /// </summary>
        public void Prepare(RenderFrame frame, long drawnFrame, bool jitter)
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
            Jitter = jitter ? JitterAt(Frame) : Vector2.Zero;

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

        /// <summary>
        /// The place within a pixel the view is moved to on frame <paramref name="frame"/>, -0.5 to 0.5 each way: the Halton
        /// sequence in bases 2 and 3, which spreads any run of them evenly over the pixel.
        /// </summary>
        public static Vector2 JitterAt(int frame)
        {
            int i = frame % JitterCount + 1;
            return new Vector2(Halton(i, 2) - 0.5f, Halton(i, 3) - 0.5f);
        }

        private static float Halton(int index, int radix)
        {
            float result = 0f, fraction = 1f / radix;
            while (index > 0)
            {
                result += index % radix * fraction;
                index /= radix;
                fraction /= radix;
            }
            return result;
        }

        /// <summary>
        /// <paramref name="projection"/> with the picture moved <paramref name="pixels"/> across a view
        /// <paramref name="width"/> by <paramref name="height"/>: whatever a point's depth, it lands that much further over.
        /// </summary>
        public static Matrix4x4 Jittered(Matrix4x4 projection, Vector2 pixels, int width, int height)
        {
            float x = pixels.X * 2f / Math.Max(width, 1), y = pixels.Y * 2f / Math.Max(height, 1);
            // A point's x and y on screen are divided by its w; adding w times the move to them moves it the same at any depth.
            projection.M11 += x * projection.M14;
            projection.M21 += x * projection.M24;
            projection.M31 += x * projection.M34;
            projection.M41 += x * projection.M44;
            projection.M12 += y * projection.M14;
            projection.M22 += y * projection.M24;
            projection.M32 += y * projection.M34;
            projection.M42 += y * projection.M44;
            return projection;
        }

        /// <summary>
        /// Puts this frame's jitter into <paramref name="uniforms"/>, so everything the view draws moves with it, and last
        /// frame's view for the shaders that look back.
        /// </summary>
        public void Apply(ref FrameUniforms uniforms, RenderFrame frame)
        {
            if (Jitter != Vector2.Zero)
            {
                uniforms.Projection = Jittered(frame.ProjectionMatrix, Jitter, frame.Width, frame.Height);
                Matrix4x4.Invert(frame.ViewMatrix * uniforms.Projection, out Matrix4x4 inverse);
                uniforms.InverseViewProjection = inverse;
            }
        }
    }
}
