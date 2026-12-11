using Vertex.Physics;

namespace Vertex
{
    /// <summary>
    /// Base class for anything that can be attached to a GameObject (renderers, cameras, lights, your own scripts).
    /// </summary>
    public abstract class Component
    {
        public GameObject GameObject { get; internal set; } = null!;
        public Transform Transform => GameObject.Transform;
        /// <summary>
        /// Whether it runs: a disabled component gets no Update, LateUpdate or FixedUpdate. Switching it calls
        /// <see cref="OnEnable"/> or <see cref="OnDisable"/> while the game runs.
        /// </summary>
        public bool Enabled
        {
            get => _enabled;
            set
            {
                if (_enabled == value) return;
                _enabled = value;
                if (Awoken) Refresh();
            }
        }

        private bool _enabled = true;

        internal bool Started;

        /// <summary>Whether <see cref="Awake"/> has been called.</summary>
        internal bool Awoken;

        /// <summary>Whether <see cref="OnEnable"/> was the last of OnEnable and OnDisable to be called.</summary>
        internal bool EnableSent;

        /// <summary>Found by its scene's searches (<see cref="Scene.FindComponents"/>): on an object in the scene, and not taken off.</summary>
        internal bool Tracked;

        /// <summary>In its scene's list for its type, perhaps no longer <see cref="Tracked"/> (it's taken out of the list later, in a batch).</summary>
        internal bool Listed;

        /// <summary>
        /// Called once, as soon as the component is in a running game on an active object: when the scene opens, when it's
        /// added or its prefab is copied, or when its object is first switched on. It comes before <see cref="OnEnable"/>
        /// and before any <see cref="Start"/>, so it's where a component sets itself up; other components may not have
        /// woken yet, so leave looking at them to Start. Called even if the component is disabled.
        /// </summary>
        protected internal virtual void Awake() {}

        /// <summary>Called when the component starts running: after <see cref="Awake"/>, and whenever it or its object is switched back on.</summary>
        protected internal virtual void OnEnable() {}

        /// <summary>Called when the component stops running: disabled, its object switched off, or before <see cref="OnDestroy"/>.</summary>
        protected internal virtual void OnDisable() {}

        /// <summary>Called once, right before the first Update this component receives.</summary>
        protected internal virtual void Start() {}

        /// <summary>Called every frame while the component is enabled and its GameObject is active.</summary>
        protected internal virtual void Update() {}

        /// <summary>
        /// Called every frame after every Update and after animation has posed the objects: to change what an animation
        /// put somewhere (turn a character's head towards what it's looking at), or follow something that has moved.
        /// </summary>
        protected internal virtual void LateUpdate() {}

        /// <summary>
        /// Called every <see cref="Time.FixedDeltaTime"/> seconds, right before each physics step.
        /// Apply forces and set velocities here; read input in <see cref="Update"/>.
        /// </summary>
        protected internal virtual void FixedUpdate() {}

        /// <summary>Called when this object's collider starts touching another one.</summary>
        protected internal virtual void OnCollisionEnter(Collision collision) {}

        /// <summary>Called every physics step while this object's collider keeps touching another one.</summary>
        protected internal virtual void OnCollisionStay(Collision collision) {}

        /// <summary>Called when this object's collider stops touching another one.</summary>
        protected internal virtual void OnCollisionExit(Collision collision) {}

        /// <summary>Called when a collider enters a trigger, on both the trigger and the collider.</summary>
        protected internal virtual void OnTriggerEnter(Collider other) {}

        /// <summary>Called when a collider leaves a trigger, on both the trigger and the collider.</summary>
        protected internal virtual void OnTriggerExit(Collider other) {}

        /// <summary>Called when one of this object's joints breaks, pulled harder than its <see cref="Joint.BreakForce"/>.</summary>
        protected internal virtual void OnJointBreak(Joint joint) {}

        /// <summary>Called when the component or its GameObject is destroyed.</summary>
        protected internal virtual void OnDestroy() {}

        /// <summary>
        /// Called each time the editor's scene view is drawn, while editing and while playing, for lines that show what
        /// the component does: draw them with <see cref="Gizmos"/>. Never called in a built game.
        /// </summary>
        protected internal virtual void OnDrawGizmos() {}

        /// <summary>
        /// Like <see cref="OnDrawGizmos"/>, but only while this object, or one it's under, is selected: for lines that
        /// would clutter the view if every copy drew them (a hearing range, a patrol route).
        /// </summary>
        protected internal virtual void OnDrawGizmosSelected() {}

        /// <summary>
        /// Called when a network event arrives about this component's object (or about no object in particular: then every
        /// component hears it). Sent with <see cref="Networking.NetworkScene.SendEvent"/>; the C# side of a visual script's
        /// On Network Event.
        /// </summary>
        protected internal virtual void OnNetworkEvent(Networking.NetworkEvent networkEvent) {}

        /// <summary>Whether this machine is in charge of this object in a network game (see <see cref="GameObject.IsMine"/>).</summary>
        [HideInInspector]
        public bool IsMine => GameObject.IsMine;

        /// <summary>
        /// Calls this component's <paramref name="method"/> (marked <see cref="Networking.RpcAttribute"/>) with
        /// <paramref name="args"/> on the machines it's <paramref name="to"/>, the same component on each:
        /// <c>Rpc(nameof(Explode), NetworkTarget.Everyone, where)</c>. The object needs a
        /// <see cref="Networking.NetworkObject"/> (or one above it). See <see cref="Networking.NetworkScene.Rpc"/>.
        /// </summary>
        protected void Rpc(string method, Networking.NetworkTarget to, params object?[] args) => Networking.NetworkScene.Rpc(this, method, to, args);

        /// <summary>
        /// Starts a coroutine: a method that pauses at each <c>yield return</c> and carries on later, so something that
        /// takes time reads as one method rather than state kept between Updates.
        /// <code>
        /// IEnumerator Flash()
        /// {
        ///     light.Enabled = true;
        ///     yield return new WaitForSeconds(0.1f);
        ///     light.Enabled = false;
        /// }
        /// ...
        /// StartCoroutine(Flash());
        /// </code>
        /// It runs as far as its first <c>yield</c> straight away. See <see cref="Coroutine"/> for what it can wait for. It
        /// stops when this object is destroyed or made inactive, or this component is removed, but not when the component
        /// is disabled.
        /// </summary>
        public Coroutine StartCoroutine(System.Collections.IEnumerator routine)
        {
            ArgumentNullException.ThrowIfNull(routine);
            return GameObject.Scene.Coroutines.Start(this, routine);
        }

        /// <summary>Stops a coroutine this component started. One already finished is left as it is.</summary>
        public void StopCoroutine(Coroutine coroutine)
        {
            if (coroutine.Owner == this) coroutine.Stop();
        }

        /// <summary>Stops the coroutines this component started from <paramref name="routine"/> (the same object StartCoroutine was given).</summary>
        public void StopCoroutine(System.Collections.IEnumerator routine) => GameObject.Scene.Coroutines.Stop(this, routine);

        /// <summary>Stops every coroutine this component started.</summary>
        public void StopAllCoroutines() => GameObject.Scene.Coroutines.StopAll(this);

        /// <summary>
        /// Calls this component's method called <paramref name="methodName"/> (one that takes nothing, public or private)
        /// after <paramref name="delay"/> seconds of game time: <c>Invoke(nameof(Explode), 2f)</c>. Like a coroutine, it
        /// stops if the object is destroyed or switched off first; <see cref="CancelInvoke(string)"/> stops it too.
        /// </summary>
        public void Invoke(string methodName, float delay)
        {
            if (FindInvoked(methodName) is { } call) StartInvoke(methodName, call, delay, 0f);
        }

        /// <summary>Calls <paramref name="action"/> after <paramref name="delay"/> seconds of game time.</summary>
        public void Invoke(Action action, float delay) => StartInvoke(action.Method.Name, action, delay, 0f);

        /// <summary>
        /// Calls this component's method called <paramref name="methodName"/> after <paramref name="delay"/> seconds, then
        /// every <paramref name="repeatRate"/> seconds until <see cref="CancelInvoke(string)"/> (or the object's gone):
        /// <c>InvokeRepeating(nameof(SpawnEnemy), 1f, 5f)</c>.
        /// </summary>
        public void InvokeRepeating(string methodName, float delay, float repeatRate)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(repeatRate);
            if (FindInvoked(methodName) is { } call) StartInvoke(methodName, call, delay, repeatRate);
        }

        /// <summary>Calls <paramref name="action"/> after <paramref name="delay"/> seconds, then every <paramref name="repeatRate"/> seconds.</summary>
        public void InvokeRepeating(Action action, float delay, float repeatRate)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(repeatRate);
            StartInvoke(action.Method.Name, action, delay, repeatRate);
        }

        /// <summary>Stops every Invoke and InvokeRepeating this component started.</summary>
        public void CancelInvoke() => GameObject.Scene.Coroutines.CancelInvokes(this, null);

        /// <summary>Stops this component's Invokes and InvokeRepeatings of the method called <paramref name="methodName"/>.</summary>
        public void CancelInvoke(string methodName) => GameObject.Scene.Coroutines.CancelInvokes(this, methodName);

        /// <summary>Whether this component has an Invoke or InvokeRepeating still to come.</summary>
        public bool IsInvoking() => GameObject.Scene.Coroutines.HasInvokes(this, null);

        /// <summary>Whether this component has an Invoke or InvokeRepeating of the method called <paramref name="methodName"/> still to come.</summary>
        public bool IsInvoking(string methodName) => GameObject.Scene.Coroutines.HasInvokes(this, methodName);

        private Action? FindInvoked(string methodName)
        {
            Action? call = InvokeRoutine.Find(this, methodName);
            if (call == null) Log.Error($"Invoke: {GetType().Name} has no method called {methodName} that takes nothing.");
            return call;
        }

        private void StartInvoke(string name, Action call, float delay, float repeatRate) =>
            GameObject.Scene.Coroutines.Start(this, new InvokeRoutine(name, call, delay, repeatRate));

        /// <summary>Calls <see cref="Awake"/> if it hasn't been, then OnEnable or OnDisable if whether it runs has changed.</summary>
        internal void Wake()
        {
            if (!Awoken)
            {
                Awoken = true;
                Call(Awake, nameof(Awake));
            }

            Refresh();
        }

        /// <summary>Calls OnEnable or OnDisable if whether it runs has changed since the last was called.</summary>
        internal void Refresh()
        {
            bool on = Awoken && _enabled && GameObject is { IsDestroyed: false, ActiveInHierarchy: true };
            if (on == EnableSent) return;
            EnableSent = on;
            if (on) Call(OnEnable, nameof(OnEnable));
            else Call(OnDisable, nameof(OnDisable));
        }

        /// <summary>Calls OnDisable if OnEnable was the last called: as the component is taken off or destroyed.</summary>
        internal void Disable()
        {
            if (!EnableSent) return;
            EnableSent = false;
            Call(OnDisable, nameof(OnDisable));
        }

        // One that throws is logged, so the rest still wake.
        private void Call(Action hook, string name)
        {
            try
            {
                hook();
            }
            catch (Exception exception)
            {
                Log.Error($"{GetType().Name}.{name} on {GameObject?.Name} failed: {exception.Message}", exception);
            }
        }

        public T AddComponent<T>() where T : Component, new() => GameObject.AddComponent<T>();
        public T? GetComponent<T>() where T : Component => GameObject.GetComponent<T>();
    }
}
