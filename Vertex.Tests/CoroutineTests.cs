using System.Collections;

namespace Vertex.Tests
{
    public class CoroutineTests : EngineTest
    {
        private sealed class Timer : Component
        {
            public int Rang;
            public int Ticks;
            private void Ring() => Rang++;
            public void Tick() => Ticks++;
        }

        [Fact]
        public void Invoke_calls_a_method_by_name_after_its_delay_and_can_be_cancelled()
        {
            GameLoop loop = Loop();
            Timer timer = new GameObject().AddComponent<Timer>();

            timer.Invoke("Ring", 0.5f);
            timer.InvokeRepeating(nameof(Timer.Tick), 0.2f, 0.2f);
            timer.StopAllCoroutines();
            Assert.True(timer.IsInvoking("Ring"));

            RunFrames(loop, 24, 0.02);
            Assert.Equal(0, timer.Rang);
            RunFrames(loop, 2, 0.02);
            Assert.Equal(1, timer.Rang);
            Assert.False(timer.IsInvoking("Ring"));
            Assert.Equal(2, timer.Ticks);

            timer.CancelInvoke(nameof(Timer.Tick));
            RunFrames(loop, 30, 0.02);
            Assert.Equal(2, timer.Ticks);
            Assert.False(timer.IsInvoking());
        }

        private sealed class Script : Component
        {
            public readonly List<string> Said = new();
            public void Say(string what) => Said.Add(what);
            protected internal override void Update() => Said.Add("update");
            protected internal override void LateUpdate() => Said.Add("late");
        }

        private static GameLoop Loop()
        {
            var loop = new GameLoop(new EmptyGame());
            loop.Load();
            return loop;
        }

        [Fact]
        public void A_coroutine_runs_to_its_first_yield_straight_away_then_a_step_each_frame_after_update()
        {
            GameLoop loop = Loop();
            Script script = new GameObject().AddComponent<Script>();

            IEnumerator Steps()
            {
                script.Say("one");
                yield return null;
                script.Say("two");
                yield return null;
                script.Say("three");
            }

            Coroutine coroutine = script.StartCoroutine(Steps());
            Assert.Equal(["one"], script.Said);

            RunFrames(loop, 1);
            Assert.Equal(["one", "update", "two", "late"], script.Said);
            RunFrames(loop, 2);
            Assert.Equal(["one", "update", "two", "late", "update", "three", "late", "update", "late"], script.Said);
            Assert.False(coroutine.IsRunning);
        }

        [Fact]
        public void One_started_in_update_carries_on_next_frame_not_the_same_one()
        {
            GameLoop loop = Loop();
            var starter = new GameObject().AddComponent<Starter>();
            RunFrames(loop, 1);
            Assert.Equal(["first"], starter.Said);
            RunFrames(loop, 1);
            Assert.Equal(["first", "second"], starter.Said);
        }

        private sealed class Starter : Component
        {
            public readonly List<string> Said = new();

            protected internal override void Start() => StartCoroutine(Run());

            private IEnumerator Run()
            {
                Said.Add("first");
                yield return null;
                Said.Add("second");
            }
        }

        [Fact]
        public void Wait_for_seconds_follows_game_time_and_realtime_doesnt()
        {
            GameLoop loop = Loop();
            Script script = new GameObject().AddComponent<Script>();
            bool game = false, real = false;

            IEnumerator Game() { yield return new WaitForSeconds(0.5f); game = true; }
            IEnumerator Real() { yield return new WaitForSecondsRealtime(0.5f); real = true; }
            script.StartCoroutine(Game());
            script.StartCoroutine(Real());

            Time.Scale = 0.5f;
            RunFrames(loop, 24, 0.02);
            Assert.False(game);
            Assert.False(real);

            RunFrames(loop, 2, 0.02);
            Assert.True(real);
            Assert.False(game);

            RunFrames(loop, 25, 0.02);
            Assert.True(game);
        }

        [Fact]
        public void Wait_until_and_wait_while_ask_each_frame()
        {
            GameLoop loop = Loop();
            Script script = new GameObject().AddComponent<Script>();
            bool open = false, until = false, whileDone = false;

            IEnumerator Until() { yield return new WaitUntil(() => open); until = true; }
            IEnumerator While() { yield return new WaitWhile(() => !open); whileDone = true; }
            script.StartCoroutine(Until());
            script.StartCoroutine(While());

            RunFrames(loop, 5);
            Assert.False(until || whileDone);

            open = true;
            RunFrames(loop, 1);
            Assert.True(until && whileDone);
        }

        [Fact]
        public void A_yielded_coroutine_method_runs_inside_and_a_started_one_is_waited_for()
        {
            GameLoop loop = Loop();
            Script script = new GameObject().AddComponent<Script>();

            IEnumerator Inner()
            {
                script.Say("inner 1");
                yield return null;
                script.Say("inner 2");
            }

            IEnumerator Slow()
            {
                yield return null;
                yield return null;
                yield return null;
                script.Say("slow done");
            }

            IEnumerator Outer()
            {
                yield return Inner();
                script.Say("after inner");
                yield return script.StartCoroutine(Slow());
                script.Say("after slow");
            }

            script.StartCoroutine(Outer());
            RunFrames(loop, 6);
            script.Said.RemoveAll(s => s is "update" or "late");
            Assert.Equal(["inner 1", "inner 2", "after inner", "slow done", "after slow"], script.Said);
        }

        [Fact]
        public void Stopping_destroying_and_deactivating_end_them_but_disabling_the_component_doesnt()
        {
            GameLoop loop = Loop();
            Script script = new GameObject().AddComponent<Script>();
            int ticks = 0;

            IEnumerator Forever() { while (true) { ticks++; yield return null; } }

            Coroutine stopped = script.StartCoroutine(Forever());
            script.StopCoroutine(stopped);
            Assert.False(stopped.IsRunning);

            IEnumerator routine = Forever();
            script.StartCoroutine(routine);
            script.StopCoroutine(routine);
            ticks = 0;
            RunFrames(loop, 2);
            Assert.Equal(0, ticks);

            Coroutine running = script.StartCoroutine(Forever());
            script.Enabled = false;
            ticks = 0;
            RunFrames(loop, 2);
            Assert.Equal(2, ticks);

            script.GameObject.Active = false;
            RunFrames(loop, 1);
            Assert.False(running.IsRunning);

            script.GameObject.Active = true;
            Coroutine destroyed = script.StartCoroutine(Forever());
            script.GameObject.Destroy();
            RunFrames(loop, 2);
            Assert.False(destroyed.IsRunning);

            Script other = new GameObject().AddComponent<Script>();
            Coroutine a = other.StartCoroutine(Forever()), b = other.StartCoroutine(Forever());
            other.StopAllCoroutines();
            Assert.False(a.IsRunning || b.IsRunning);
        }

        [Fact]
        public void Fixed_update_and_end_of_frame_waits_carry_on_at_their_points()
        {
            Time.FixedDeltaTime = 1f / 50f;
            GameLoop loop = Loop();
            Script script = new GameObject().AddComponent<Script>();
            RunFrames(loop, 1, 0.001);
            script.Said.Clear();

            IEnumerator EndOfFrame() { yield return new WaitForEndOfFrame(); script.Say("end"); }
            IEnumerator Fixed() { yield return new WaitForFixedUpdate(); script.Say("fixed"); }
            script.StartCoroutine(EndOfFrame());
            script.StartCoroutine(Fixed());

            // Not yet a physics step: the end of frame comes after LateUpdate, the fixed one waits.
            RunFrames(loop, 1, 0.001);
            Assert.Equal(["update", "late", "end"], script.Said);

            RunFrames(loop, 1, 0.02);
            Assert.Equal(["update", "late", "end", "fixed", "update", "late"], script.Said);
        }

        [Fact]
        public void A_coroutine_that_throws_is_logged_and_stopped()
        {
            GameLoop loop = Loop();
            Script script = new GameObject().AddComponent<Script>();

            IEnumerator Broken()
            {
                yield return null;
                throw new InvalidOperationException("broken");
            }

            Coroutine coroutine = script.StartCoroutine(Broken());
            RunFrames(loop, 2);
            Assert.False(coroutine.IsRunning);
        }

        [Fact]
        public void It_can_wait_for_a_task()
        {
            GameLoop loop = Loop();
            Script script = new GameObject().AddComponent<Script>();
            var source = new TaskCompletionSource();
            bool done = false;

            IEnumerator Wait() { yield return source.Task; done = true; }
            script.StartCoroutine(Wait());

            RunFrames(loop, 3);
            Assert.False(done);
            source.SetResult();
            RunFrames(loop, 1);
            Assert.True(done);
        }
    }
}
