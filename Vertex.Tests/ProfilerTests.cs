using System.Diagnostics;
using System.Numerics;

using Vertex.Physics;

namespace Vertex.Tests
{
    /// <summary>The profiler: what each frame's time went on, kept for the editor's Profiler panel.</summary>
    public class ProfilerTests : EngineTest
    {
        /// <summary>Keeps the CPU busy for about <paramref name="milliseconds"/>, so there's time to measure.</summary>
        private static void Busy(double milliseconds)
        {
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed.TotalMilliseconds < milliseconds) {}
        }

        private sealed class Slow : Component
        {
            protected internal override void Start() => Busy(0.2);
            protected internal override void Update() => Busy(0.3);
        }

        private sealed class Quick : Component
        {
            protected internal override void Update() {}
        }

        private sealed class Planner : Component
        {
            protected internal override void Update()
            {
                using (Profiler.Sample("Plan")) Busy(0.3);
                using (Profiler.Sample("Look Around", ProfilerCategory.Physics)) Busy(0.4);
            }
        }

        private sealed class Thrower : Component
        {
            public bool Throw = true;

            protected internal override void Update()
            {
                if (!Throw) return;
                Throw = false;
                Profiler.BeginSample("Never ended");
                throw new InvalidOperationException("on purpose");
            }
        }

        private static ProfilerSample Find(ProfilerFrame frame, string name) =>
            frame.Samples.Single(sample => sample.Name == name);

        [Fact]
        public void Off_no_frames_are_kept()
        {
            new GameObject("Busy").AddComponent<Slow>();
            var loop = new GameLoop(new EmptyGame());
            loop.Load();
            RunFrames(loop, 3);

            using (Profiler.Sample("Not kept")) Busy(0.01);
            Assert.Empty(Profiler.Frames);
        }

        [Fact]
        public void Each_frame_times_scripts_added_up_by_kind_of_component_biggest_first()
        {
            for (int i = 0; i < 3; i++) new GameObject($"Slow {i}").AddComponent<Slow>();
            new GameObject("Quick").AddComponent<Quick>();
            var loop = new GameLoop(new EmptyGame());
            loop.Load();

            Profiler.Enabled = true;
            RunFrames(loop, 3);

            // The third frame is still going: it's kept once the next one starts.
            Assert.Equal(2, Profiler.Frames.Count);
            ProfilerFrame first = Profiler.Frames[0], second = Profiler.Frames[1];
            Assert.Equal(first.Number + 1, second.Number);

            ProfilerSample update = Find(second, "Update");
            Assert.Equal(0, update.Depth);
            Assert.Equal(ProfilerCategory.Scripts, update.Category);

            // Inside Update, one piece for each kind of component, with its calls added up and laid from Update's start.
            ProfilerSample slow = Find(second, nameof(Slow));
            Assert.Equal(1, slow.Depth);
            Assert.Equal(3, slow.Calls);
            Assert.True(slow.Milliseconds >= 0.9, $"Three calls of 0.3 ms took {slow.Milliseconds} ms");
            Assert.Equal(update.Start, slow.Start, 6);
            Assert.True(slow.Milliseconds <= update.Milliseconds);

            int slowAt = second.Samples.ToList().IndexOf(slow);
            ProfilerSample quick = Find(second, nameof(Quick));
            Assert.Equal(slowAt + 1, second.Samples.ToList().IndexOf(quick));
            Assert.Equal(slow.End, quick.Start, 6);

            // Starting is kept apart, in the frame that did it.
            Assert.Equal(3, Find(first, "Slow (Start)").Calls);
            Assert.DoesNotContain(second.Samples, sample => sample.Name == "Slow (Start)");

            Assert.True(second.TimeIn(ProfilerCategory.Scripts) >= 0.9);
            Assert.True(second.Milliseconds >= update.Milliseconds);
        }

        [Fact]
        public void A_games_own_samples_show_inside_the_call_they_are_in_and_count_in_their_own_category()
        {
            new GameObject("Brain").AddComponent<Planner>();
            var floor = new GameObject("Floor");
            floor.AddComponent<BoxCollider>().Size = new Vector3(10f, 1f, 10f);
            var box = new GameObject("Box");
            box.Transform.Position = new Vector3(0f, 3f, 0f);
            box.AddComponent<BoxCollider>();
            box.AddComponent<Rigidbody>();

            var loop = new GameLoop(new EmptyGame());
            loop.Load();
            Profiler.Enabled = true;
            RunFrames(loop, 3);
            ProfilerFrame frame = Profiler.Frames[^1];

            ProfilerSample planner = Find(frame, nameof(Planner));
            ProfilerSample plan = Find(frame, "Plan");
            ProfilerSample look = Find(frame, "Look Around");
            Assert.Equal(planner.Depth + 1, plan.Depth);
            Assert.Equal(planner.Depth + 1, look.Depth);
            Assert.Equal(ProfilerCategory.Physics, look.Category);

            // What's inside a sample isn't its own time: the looking around is physics, not the script's.
            Assert.True(frame.TimeIn(ProfilerCategory.Physics) >= look.Milliseconds);
            Assert.True(frame.TimeIn(ProfilerCategory.Scripts) < planner.Milliseconds - look.Milliseconds + 0.25,
                $"Scripts {frame.TimeIn(ProfilerCategory.Scripts)} ms, the planner {planner.Milliseconds} ms of which {look.Milliseconds} ms looking around");

            // The simulation's own step, inside the fixed steps.
            ProfilerSample steps = Find(frame, "Fixed Steps");
            Assert.Contains(frame.Samples, sample => sample.Name == "Physics" && sample.Category == ProfilerCategory.Physics && sample.Depth == steps.Depth + 1);

            // Every bit of the frame is counted once: the categories add up to the whole frame.
            double total = Enum.GetValues<ProfilerCategory>().Sum(frame.TimeIn);
            Assert.Equal(frame.Milliseconds, total, 3);
        }

        [Fact]
        public void Only_the_last_frames_are_kept_and_they_can_be_forgotten()
        {
            var loop = new GameLoop(new EmptyGame());
            loop.Load();
            Profiler.FramesKept = 5;
            Profiler.Enabled = true;
            RunFrames(loop, 12);

            Assert.Equal(5, Profiler.Frames.Count);
            Assert.Equal(Enumerable.Range(7, 5).Select(n => (long)n), Profiler.Frames.Select(frame => frame.Number - Profiler.Frames[0].Number + 7));
            Assert.True(Profiler.Frames[^1].Number - Profiler.Frames[0].Number == 4);

            int version = Profiler.Version;
            Profiler.Clear();
            Assert.Empty(Profiler.Frames);
            Assert.NotEqual(version, Profiler.Version);

            // Turned off, the frame in progress is dropped, and none come after.
            Profiler.Enabled = false;
            RunFrames(loop, 3);
            Assert.Empty(Profiler.Frames);
        }

        [Fact]
        public void Code_that_throws_with_a_sample_open_leaves_the_next_frames_as_they_should_be()
        {
            new GameObject("Thrower").AddComponent<Thrower>();
            var loop = new GameLoop(new EmptyGame());
            loop.Load();
            Profiler.Enabled = true;

            Assert.Throws<InvalidOperationException>(() => RunFrames(loop, 1));
            RunFrames(loop, 3);

            // The frame that threw ended with everything in it closed; the ones after start from the top again.
            Assert.True(Profiler.Frames.Count >= 3);
            foreach (ProfilerFrame frame in Profiler.Frames.Skip(1))
            {
                Assert.Equal(0, Find(frame, "Update").Depth);
                Assert.Equal(0, Find(frame, "Sound").Depth);
                Assert.All(frame.Samples, sample => Assert.True(sample.Milliseconds >= 0));
            }
        }

        [Fact]
        public void Samples_from_other_threads_are_left_out()
        {
            var loop = new GameLoop(new EmptyGame());
            loop.Load();
            Profiler.Enabled = true;
            RunFrames(loop, 1);

            // A thread of its own: a task waited on can run on the waiting thread.
            var worker = new Thread(() =>
            {
                using (Profiler.Sample("On a worker")) Busy(0.05);
            });
            worker.Start();
            worker.Join();
            using (Profiler.Sample("On the main thread")) Busy(0.05);
            RunFrames(loop, 1);

            ProfilerFrame frame = Profiler.Frames[^1];
            Assert.DoesNotContain(frame.Samples, sample => sample.Name == "On a worker");
            Assert.Contains(frame.Samples, sample => sample.Name == "On the main thread" && sample.Depth == 0);
        }

        [Fact]
        public void A_sample_left_open_ends_with_its_frame()
        {
            var loop = new GameLoop(new EmptyGame());
            loop.Load();
            Profiler.Enabled = true;
            RunFrames(loop, 1);

            Profiler.BeginSample("Left open");
            Busy(0.1);
            RunFrames(loop, 1);

            ProfilerSample open = Find(Profiler.Frames[^1], "Left open");
            Assert.True(open.Milliseconds >= 0.1);
            Assert.True(open.End <= Profiler.Frames[^1].Milliseconds + 1e-6);
        }
    }
}
