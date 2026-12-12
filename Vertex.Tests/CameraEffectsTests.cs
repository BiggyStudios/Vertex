using System.Numerics;
using System.Runtime.CompilerServices;

using Vertex.Rendering;
using Vertex.Rendering.Shaders;
using Vertex.Serialization;

namespace Vertex.Tests
{
    /// <summary>
    /// Temporal anti-aliasing, motion blur, depth of field and screen-space reflections (see Lighting): what each view
    /// remembers from the frame before, the jitter, and the settings handed to the passes.
    /// </summary>
    public class CameraEffectsTests : EngineTest
    {
        private readonly Camera _camera;

        public CameraEffectsTests()
        {
            var camera = new GameObject("Camera");
            _camera = camera.AddComponent<Camera>();
        }

        private RenderFrame FrameFrom(Vector3 position, Vector3 eulerAngles, double time = 0.0, int width = 1280, int height = 720)
        {
            _camera.Transform.Position = position;
            _camera.Transform.EulerAngles = eulerAngles;
            return new RenderFrame
            {
                Width = width,
                Height = height,
                ViewMatrix = _camera.ViewMatrix,
                ProjectionMatrix = _camera.GetProjectionMatrix((float)width / height),
                CameraPosition = position,
                RealTime = time
            };
        }

        private static Vector3 OnScreen(Vector3 world, RenderFrame frame)
        {
            Vector4 clip = Vector4.Transform(new Vector4(world, 1f), frame.ViewMatrix * frame.ProjectionMatrix);
            return new Vector3(clip.X, clip.Y, clip.Z) / clip.W;
        }

        [Fact]
        public void Each_point_on_screen_is_taken_back_to_where_it_was_last_frame_even_far_from_the_worlds_middle()
        {
            var history = new ViewHistory();
            Vector3 far = new(5000f, 20f, -7000f);
            RenderFrame before = FrameFrom(far, new Vector3(5f, 30f, 0f), 1.0);
            history.Prepare(before, 10, jitter: false);
            Vector3 point = far + new Vector3(3f, -1f, 12f);
            Vector3 then = OnScreen(point, before);

            // The camera steps sideways and turns a little.
            RenderFrame after = FrameFrom(far + new Vector3(0.4f, 0f, 0.1f), new Vector3(6f, 33f, 0f), 1.016);
            history.Prepare(after, 11, jitter: false);
            Vector3 now = OnScreen(point, after);

            Assert.True(history.HasHistory);
            Vector4 back = Vector4.Transform(new Vector4(now, 1f), history.Reproject);
            Assert.Equal(then.X, back.X / back.W, 3);
            Assert.Equal(then.Y, back.Y / back.W, 3);
            Assert.NotEqual(then.X, now.X, 2);
            Assert.Equal(0.016f, history.FrameSeconds, 3);

            // And for the shaders that start from the world.
            Vector4 seen = Vector4.Transform(new Vector4(point, 1f), history.PreviousViewProjection);
            Assert.Equal(then.X, seen.X / seen.W, 3);
        }

        [Fact]
        public void A_still_camera_finds_everything_where_it_was()
        {
            var history = new ViewHistory();
            history.Prepare(FrameFrom(new Vector3(1f, 2f, 3f), new Vector3(10f, 40f, 0f)), 1, jitter: true);
            history.Prepare(FrameFrom(new Vector3(1f, 2f, 3f), new Vector3(10f, 40f, 0f)), 2, jitter: true);

            Vector4 back = Vector4.Transform(new Vector4(0.3f, -0.6f, 0.9f, 1f), history.Reproject);
            Assert.Equal(0.3f, back.X / back.W, 4);
            Assert.Equal(-0.6f, back.Y / back.W, 4);
        }

        [Fact]
        public void A_view_that_missed_a_frame_or_changed_size_starts_over()
        {
            var history = new ViewHistory();
            history.Prepare(FrameFrom(Vector3.Zero, Vector3.Zero), 1, jitter: false);
            Assert.False(history.HasHistory);
            history.Prepare(FrameFrom(Vector3.Zero, Vector3.Zero), 2, jitter: false);
            Assert.True(history.HasHistory);

            history.Prepare(FrameFrom(Vector3.Zero, Vector3.Zero), 4, jitter: false);
            Assert.False(history.HasHistory);
            Assert.Equal(Matrix4x4.Identity, history.Reproject);

            history.Prepare(FrameFrom(Vector3.Zero, Vector3.Zero, width: 640, height: 360), 5, jitter: false);
            Assert.False(history.HasHistory);

            history.Forget();
            history.Prepare(FrameFrom(Vector3.Zero, Vector3.Zero, width: 640, height: 360), 6, jitter: false);
            Assert.False(history.HasHistory);
        }

        [Fact]
        public void The_jitter_spreads_over_the_pixel_and_moves_everything_the_same_whatever_its_depth()
        {
            var places = Enumerable.Range(0, ViewHistory.JitterCount).Select(ViewHistory.JitterAt).ToList();
            Assert.Equal(ViewHistory.JitterCount, places.Distinct().Count());
            Assert.All(places, p => Assert.InRange(p.X, -0.5f, 0.5f));
            Assert.All(places, p => Assert.InRange(p.Y, -0.5f, 0.5f));
            Assert.InRange(places.Average(p => p.X), -0.07f, 0.07f);
            Assert.InRange(places.Average(p => p.Y), -0.07f, 0.07f);
            Assert.Equal(places[0], ViewHistory.JitterAt(ViewHistory.JitterCount));

            RenderFrame frame = FrameFrom(Vector3.Zero, Vector3.Zero);
            Matrix4x4 moved = ViewHistory.Jittered(frame.ProjectionMatrix, new Vector2(0.5f, -0.25f), 1280, 720);
            foreach (float distance in new[] { 0.5f, 10f, 400f })
            {
                Vector4 point = Vector4.Transform(new Vector4(1f, 0.5f, distance, 1f), frame.ViewMatrix);
                Vector4 plain = Vector4.Transform(point, frame.ProjectionMatrix), shifted = Vector4.Transform(point, moved);
                Assert.Equal(0.5f * 2f / 1280f, shifted.X / shifted.W - plain.X / plain.W, 5);
                Assert.Equal(-0.25f * 2f / 720f, shifted.Y / shifted.W - plain.Y / plain.W, 5);
                Assert.Equal(plain.Z / plain.W, shifted.Z / shifted.W, 5);
            }

            // Only with temporal anti-aliasing; the shaders get the moved view.
            var history = new ViewHistory();
            history.Prepare(frame, 1, jitter: false);
            Assert.Equal(Vector2.Zero, history.Jitter);
            history.Prepare(frame, 2, jitter: true);
            Assert.NotEqual(Vector2.Zero, history.Jitter);
            FrameUniforms uniforms = FrameUniforms.Create(frame, null);
            history.Apply(ref uniforms, frame);
            Assert.Equal(ViewHistory.Jittered(frame.ProjectionMatrix, history.Jitter, 1280, 720), uniforms.Projection);
        }

        [Fact]
        public void The_passes_settings_fit_what_every_GPU_takes_and_say_how_far_things_blur()
        {
            Assert.Equal(128, Unsafe.SizeOf<TemporalUniforms>());
            Assert.True(Unsafe.SizeOf<FrameUniforms>() <= 16384);

            // In focus nothing blurs; far behind, the blur set; close up, up to twice that.
            Assert.Equal(0f, TemporalUniforms.BlurAt(10f, 10f, 6f));
            Assert.Equal(6f, TemporalUniforms.BlurAt(100000f, 10f, 6f), 2);
            Assert.Equal(3f, TemporalUniforms.BlurAt(20f, 10f, 6f), 3);
            Assert.Equal(12f, TemporalUniforms.BlurAt(0.5f, 10f, 6f));
            Vector4 focus = TemporalUniforms.DepthOfFieldSettings(new EnvironmentData { FocusDistance = 4f, DepthOfFieldBlur = 6f }, 2160, 3);
            Assert.Equal(new Vector4(4f, 12f, 3f, 0f), focus);

            // A full shutter is a thirtieth of a second, however fast the frames come.
            var blur = new EnvironmentData { MotionBlur = 1f, MotionBlurIgnoreNear = 0.8f };
            Assert.Equal(2f, TemporalUniforms.MotionBlurSettings(blur, 1f / 60f, 720, 0).X, 3);
            Assert.Equal(4f, TemporalUniforms.MotionBlurSettings(blur, 1f / 120f, 720, 0).X, 3);
            Assert.Equal(0f, TemporalUniforms.MotionBlurSettings(blur, 0f, 720, 0).X);
            Assert.Equal(0.8f, TemporalUniforms.MotionBlurSettings(blur, 1f / 60f, 720, 0).Y);
            Assert.Equal(TemporalUniforms.LongestBlur * 720f, TemporalUniforms.MotionBlurSettings(blur, 1f / 60f, 720, 0).Z, 3);
        }

        [Fact]
        public void The_settings_are_kept_in_range_and_saved_with_the_scene()
        {
            Lighting lighting = Scene.Active.Lighting;
            lighting.AntiAliasingMethod = AntiAliasingMethod.Temporal;
            lighting.DepthOfField = true;
            lighting.FocusDistance = 3.5f;
            lighting.DepthOfFieldBlur = 99f;
            lighting.MotionBlur = 2f;
            lighting.MotionBlurIgnoreNear = 1.2f;
            lighting.ScreenSpaceReflections = 0.6f;
            lighting.ReflectionDistance = 0f;

            EnvironmentData environment = EnvironmentData.From(lighting);
            Assert.Equal(AntiAliasingMethod.Temporal, environment.AntiAliasingMethod);
            Assert.Equal(24f, environment.DepthOfFieldBlur);
            Assert.Equal(1f, environment.MotionBlur);
            Assert.Equal(1f, environment.ReflectionDistance);
            Assert.False(EnvironmentData.From(new Lighting { DepthOfField = true, DepthOfFieldBlur = 0f }).DepthOfField);

            string json = SceneFile.Save(Scene.Active, [Path.GetTempPath()]);
            var scene = new Scene();
            SceneFile.LoadJson(json, scene, Path.GetTempPath());
            Assert.Equal(AntiAliasingMethod.Temporal, scene.Lighting.AntiAliasingMethod);
            Assert.True(scene.Lighting.DepthOfField);
            Assert.Equal(3.5f, scene.Lighting.FocusDistance);
            Assert.Equal(1.2f, scene.Lighting.MotionBlurIgnoreNear);
            Assert.Equal(0.6f, scene.Lighting.ScreenSpaceReflections);

            // Off by default, so scenes made before look as they did.
            var fresh = new Lighting();
            Assert.Equal(AntiAliasingMethod.Fast, fresh.AntiAliasingMethod);
            Assert.False(fresh.DepthOfField);
            Assert.Equal(0f, fresh.MotionBlur);
            Assert.Equal(0f, fresh.ScreenSpaceReflections);
        }

        [Fact]
        public void Pictures_to_go_over_something_else_have_none_of_them()
        {
            var backend = new RendererTests.RecordingBackend();
            var renderer = new Renderer(backend);
            renderer.Resize(1280, 720);

            var stage = new Scene();
            stage.Lighting.DepthOfField = true;
            stage.Lighting.MotionBlur = 1f;
            stage.Lighting.ScreenSpaceReflections = 1f;
            var camera = new GameObject("Camera", stage).AddComponent<Camera>();
            stage.ApplyChanges();

            renderer.Render(Scene.Active, Camera.Main, [new RenderView(camera, new RenderTexture(64, 64), Scene: stage, Transparent: true)]);

            (EnvironmentData environment, bool transparent) = backend.Settings[0];
            Assert.True(transparent);
            Assert.False(environment.DepthOfField);
            Assert.Equal(0f, environment.MotionBlur);
            Assert.Equal(0f, environment.ScreenSpaceReflections);
        }
    }
}
