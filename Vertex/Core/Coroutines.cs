using System.Collections;

namespace Vertex
{
    /// <summary>
    /// Something a coroutine can wait for: <c>yield return new WaitForSeconds(2f);</c>. Make your own by overriding
    /// <see cref="KeepWaiting"/> (and <see cref="Begin"/> to note when the wait started).
    /// </summary>
    public abstract class YieldInstruction
    {
        /// <summary>True while the coroutine should stay paused. Asked once a frame, from the frame after it was yielded.</summary>
        public abstract bool KeepWaiting { get; }

        /// <summary>Called each time it's yielded, so one made once can be yielded again and again.</summary>
        protected internal virtual void Begin() {}
    }

    /// <summary>Waits this many seconds of game time, which <see cref="Time.Scale"/> slows down or speeds up (and pausing stops).</summary>
    public sealed class WaitForSeconds(float seconds) : YieldInstruction
    {
        private double _until;
        public float Seconds { get; } = seconds;
        public override bool KeepWaiting => Time.PreciseTotalTime < _until;
        protected internal override void Begin() => _until = Time.PreciseTotalTime + Seconds;
    }

    /// <summary>Waits this many seconds of real time, whatever <see cref="Time.Scale"/> is: for menus while the game is paused.</summary>
    public sealed class WaitForSecondsRealtime(float seconds) : YieldInstruction
    {
        private double _until;
        public float Seconds { get; } = seconds;
        public override bool KeepWaiting => Time.PreciseUnscaledTotalTime < _until;
        protected internal override void Begin() => _until = Time.PreciseUnscaledTotalTime + Seconds;
    }

    /// <summary>Waits until <paramref name="condition"/> is true, asking once a frame.</summary>
    public sealed class WaitUntil(Func<bool> condition) : YieldInstruction
    {
        public override bool KeepWaiting => !condition();
    }

    /// <summary>Waits while <paramref name="condition"/> is true, asking once a frame.</summary>
    public sealed class WaitWhile(Func<bool> condition) : YieldInstruction
    {
        public override bool KeepWaiting => condition();
    }

    /// <summary>Carries on right after the next physics step (after every FixedUpdate and the step itself): to push things with physics.</summary>
    public sealed class WaitForFixedUpdate : YieldInstruction
    {
        public override bool KeepWaiting => false;
    }

    /// <summary>Carries on at the end of this frame, after every LateUpdate, just before it's drawn.</summary>
    public sealed class WaitForEndOfFrame : YieldInstruction
    {
        public override bool KeepWaiting => false;
    }

    /// <summary>
    /// A coroutine: a method that runs a step at a time over several frames, pausing at each <c>yield return</c>. Started
    /// with <see cref="Component.StartCoroutine"/>, which gives this back to stop it with or wait for.
    /// <para>
    /// What it can yield: <c>null</c> to carry on next frame; a <see cref="YieldInstruction"/> (<see cref="WaitForSeconds"/>,
    /// <see cref="WaitUntil"/>...); another coroutine method's <see cref="IEnumerator"/>, which runs inside this one until
    /// it's done; a <see cref="Coroutine"/> already started, to wait for it to finish; or a <see cref="Task"/>, to wait for
    /// it to complete. It stops when it reaches its end, when it's stopped, and when its object is destroyed or made
    /// inactive or its component is removed.
    /// </para>
    /// </summary>
    public sealed class Coroutine
    {
        // The methods running, the innermost (a coroutine yielded by another) on top.
        private readonly Stack<IEnumerator> _running = new();

        internal Coroutine(Component owner, IEnumerator routine)
        {
            Owner = owner;
            Routine = routine;
            _running.Push(routine);
        }

        /// <summary>The component that started it.</summary>
        public Component Owner { get; }

        /// <summary>The coroutine method it runs.</summary>
        public IEnumerator Routine { get; }

        /// <summary>False once it's reached its end, been stopped, or its object's gone.</summary>
        public bool IsRunning { get; private set; } = true;

        // What it's waiting for, and the first pass of its kind that may carry it on.
        internal CoroutinePhase Phase;
        internal long ResumeAt;

        // The runner it belongs to: another one's once its object moves to another scene (see <see cref="GameObject.KeepOnLoad"/>).
        internal CoroutineRunner? Runner;
        private object? _waitingFor;

        internal void Stop()
        {
            IsRunning = false;
            _running.Clear();
            _waitingFor = null;
        }

        /// <summary>Whether what it's waiting for has happened.</summary>
        internal bool Ready => _waitingFor switch
        {
            YieldInstruction instruction => !instruction.KeepWaiting,
            Coroutine other => !other.IsRunning,
            Task task => task.IsCompleted,
            _ => true
        };

        /// <summary>Whether its object and component are still there and active, as it needs them to be to go on.</summary>
        internal bool OwnerAlive
        {
            get
            {
                GameObject? owner = Owner.GameObject;
                return owner != null && !owner.IsDestroyed && owner.ActiveInHierarchy && owner.ComponentList.Contains(Owner);
            }
        }

        /// <summary>Runs it to its next pause (or its end), and notes what it's waiting for then.</summary>
        internal void Step(CoroutineRunner runner)
        {
            while (_running.Count > 0)
            {
                IEnumerator top = _running.Peek();
                bool more;
                try
                {
                    more = top.MoveNext();
                }
                catch (Exception exception)
                {
                    Log.Error($"A coroutine of {Owner.GetType().Name} on '{Owner.GameObject?.Name}' failed and was stopped: {exception}");
                    Stop();
                    return;
                }

                // Stopped by what it just did (it loaded another scene, or destroyed its own object).
                if (!IsRunning) return;

                if (!more)
                {
                    // Done: the one that started it carries on straight away.
                    _running.Pop();
                    continue;
                }

                object? yielded = top.Current;
                if (yielded is IEnumerator inner)
                {
                    _running.Push(inner);
                    continue;
                }

                if (yielded is Coroutine other && other == this)
                {
                    Log.Error("A coroutine can't wait for itself.");
                    Stop();
                    return;
                }

                (yielded as YieldInstruction)?.Begin();
                _waitingFor = yielded;
                (Phase, ResumeAt) = yielded switch
                {
                    WaitForFixedUpdate => (CoroutinePhase.FixedUpdate, runner.FixedPasses),
                    WaitForEndOfFrame => (CoroutinePhase.EndOfFrame, runner.Frame),
                    _ => (CoroutinePhase.Frame, runner.Frame + 1)
                };
                return;
            }

            IsRunning = false;
        }
    }

    internal enum CoroutinePhase
    {
        /// <summary>After every Update, before animation and LateUpdate.</summary>
        Frame,

        /// <summary>After the physics step.</summary>
        FixedUpdate,

        /// <summary>After every LateUpdate.</summary>
        EndOfFrame
    }

    /// <summary>A scene's coroutines, carried on at their points in each frame (see <see cref="Coroutine"/>).</summary>
    internal sealed class CoroutineRunner
    {
        private List<Coroutine> _coroutines = new();
        private List<Coroutine> _spare = new();

        // The frame (counted from the scene's first) and how many physics steps have run: a coroutine that pauses carries on
        // next frame, after the next physics step, or at the end of this frame, as it asked.
        internal long Frame;
        internal long FixedPasses;

        public int Count => _coroutines.Count;

        /// <summary>Called as each frame starts.</summary>
        public void BeginFrame() => Frame++;

        public Coroutine Start(Component owner, IEnumerator routine)
        {
            var coroutine = new Coroutine(owner, routine);
            coroutine.Runner = this;
            _coroutines.Add(coroutine);

            // The first step runs straight away, as far as its first yield.
            coroutine.Step(this);
            return coroutine;
        }

        /// <summary>Carries on every coroutine waiting for <paramref name="phase"/> whose wait is over.</summary>
        public void Run(CoroutinePhase phase)
        {
            long pass = phase == CoroutinePhase.FixedUpdate ? FixedPasses : Frame;

            // Those started while this runs wait for the next pass. The list is held here, as one of them may load another
            // scene (unloading this one, and emptying the runner) or move objects to another scene.
            List<Coroutine> coroutines = _coroutines;
            int count = coroutines.Count;
            for (int i = 0; i < count; i++)
            {
                Coroutine coroutine = coroutines[i];
                if (!coroutine.IsRunning || coroutine.Runner != this) continue;
                if (!coroutine.OwnerAlive)
                {
                    coroutine.Stop();
                    continue;
                }

                if (coroutine.Phase == phase && pass >= coroutine.ResumeAt && coroutine.Ready) coroutine.Step(this);
            }

            if (phase == CoroutinePhase.FixedUpdate) FixedPasses++;

            // Those finished are let go.
            if (_coroutines.Exists(c => !c.IsRunning))
            {
                _spare.Clear();
                foreach (Coroutine coroutine in _coroutines) if (coroutine.IsRunning) _spare.Add(coroutine);
                (_coroutines, _spare) = (_spare, _coroutines);
            }
        }

        public void Stop(Component owner, IEnumerator routine)
        {
            foreach (Coroutine coroutine in _coroutines)
            {
                if (coroutine.Owner == owner && coroutine.Routine == routine) coroutine.Stop();
            }
        }

        public void StopAll(Component owner)
        {
            foreach (Coroutine coroutine in _coroutines)
            {
                // Invokes are stopped with CancelInvoke, as in Unity.
                if (coroutine.Owner == owner && coroutine.Routine is not InvokeRoutine) coroutine.Stop();
            }
        }

        /// <summary>Stops <paramref name="owner"/>'s invokes, those of the method called <paramref name="name"/> only if given.</summary>
        public void CancelInvokes(Component owner, string? name)
        {
            foreach (Coroutine coroutine in _coroutines)
            {
                if (coroutine.Owner == owner && coroutine.Routine is InvokeRoutine invoke && (name == null || invoke.Name == name)) coroutine.Stop();
            }
        }

        /// <summary>Whether <paramref name="owner"/> has invokes waiting, of the method called <paramref name="name"/> only if given.</summary>
        public bool HasInvokes(Component owner, string? name)
        {
            foreach (Coroutine coroutine in _coroutines)
            {
                if (coroutine.IsRunning && coroutine.Owner == owner && coroutine.Routine is InvokeRoutine invoke && (name == null || invoke.Name == name)) return true;
            }

            return false;
        }

        public void Clear()
        {
            foreach (Coroutine coroutine in _coroutines) coroutine.Stop();
            _coroutines = new List<Coroutine>();
        }

        /// <summary>
        /// Takes over <paramref name="other"/>'s coroutines started by components on <paramref name="owners"/>: objects moving
        /// to this scene. Each waits as long as it had left to wait.
        /// </summary>
        public void TakeFrom(CoroutineRunner other, HashSet<GameObject> owners)
        {
            var staying = new List<Coroutine>();
            foreach (Coroutine coroutine in other._coroutines)
            {
                if (!coroutine.IsRunning || !owners.Contains(coroutine.Owner.GameObject))
                {
                    staying.Add(coroutine);
                    continue;
                }

                coroutine.ResumeAt += coroutine.Phase == CoroutinePhase.FixedUpdate ? FixedPasses - other.FixedPasses : Frame - other.Frame;
                coroutine.Runner = this;
                _coroutines.Add(coroutine);
            }

            other._coroutines = staying;
        }
    }
}
