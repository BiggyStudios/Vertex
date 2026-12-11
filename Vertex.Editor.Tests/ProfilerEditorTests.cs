using System.Numerics;

using Vertex.Editor.Gui;
using Vertex.Editor.Panels;
using Vertex.Input;

namespace Vertex.Editor.Tests
{
    /// <summary>The Profiler panel: it times frames while it's shown, and a frame clicked in its chart is kept to look into.</summary>
    public class ProfilerEditorTests : EditorTest
    {
        /// <summary>Editor frames as the window runs them, each starting a profiler frame.</summary>
        private static void Frames(EditorApp app, int count)
        {
            for (int i = 0; i < count; i++)
            {
                Profiler.NextFrame();
                Frame(app);
            }
        }

        [Fact]
        public void It_records_only_while_it_is_shown()
        {
            var app = new EditorApp();
            Frames(app, 3);
            Assert.False(Profiler.Enabled);
            Assert.Empty(Profiler.Frames);

            app.Dock.Show("Profiler");
            Frames(app, 10);
            Assert.True(Profiler.Enabled);
            Assert.InRange(Profiler.Frames.Count, 8, 10);

            // Another tab in its place hides it, and it stops.
            app.Dock.Show("Console");
            Frames(app, 2);
            Assert.False(Profiler.Enabled);
            int kept = Profiler.Frames.Count;
            Frames(app, 5);
            Assert.Equal(kept, Profiler.Frames.Count);
        }

        [Fact]
        public void Clicking_a_frame_in_the_chart_stops_recording_and_keeps_that_frame_and_record_carries_on()
        {
            var app = new EditorApp();
            app.Dock.Show("Profiler");
            Frames(app, 30);
            ProfilerPanel panel = app.ProfilerPanel;
            Assert.True(panel.Recording);

            // The newest frames are on the right: a few columns in from the right edge.
            Rect chart = panel.ChartArea;
            float column = chart.Width / Profiler.FramesKept;
            InputSystem.MoveMouse(new Vector2(chart.Right - column * 4.5f, chart.Centre.Y));
            Frames(app, 2);
            InputSystem.PressButton(MouseButton.Left);
            Frames(app, 1);
            InputSystem.ReleaseButton(MouseButton.Left);
            Frames(app, 1);

            Assert.False(panel.Recording);
            Assert.False(Profiler.Enabled);
            long picked = Assert.IsType<long>(panel.PickedFrame);
            Assert.Contains(Profiler.Frames, frame => frame.Number == picked);
            Assert.True(Profiler.Frames[^1].Number - picked is >= 2 and <= 6, $"Picked {picked}, newest {Profiler.Frames[^1].Number}");

            // Stopped, nothing more is kept, and the picked frame stays.
            int kept = Profiler.Frames.Count;
            Frames(app, 10);
            Assert.Equal(kept, Profiler.Frames.Count);
            Assert.Equal(picked, panel.PickedFrame);
        }
    }
}
