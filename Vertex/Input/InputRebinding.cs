namespace Vertex.Input
{
    /// <summary>
    /// Waits for the player to press something and binds it: what a controls screen does when "Press a key..." shows.
    /// <code>
    /// if (clicked) InputRebinding.Start(controls["Jump"].BindingFor(gamepad: false)!);
    /// string shown = InputRebinding.Current?.Binding == binding ? "Press a key..." : binding.Shown();
    /// </code>
    /// It takes the first key, mouse button or pad control pressed, from the start of the next frame, on the binding's own
    /// kind of device (keyboard and mouse, or a pad; see <see cref="Gamepads"/>), and hides that press from the game.
    /// Escape cancels (<see cref="CancelKeys"/>). A key another binding in the map has gets this one's old key, so nothing
    /// is left doing two things. One rebinding runs at a time: starting another cancels it.
    /// </summary>
    public sealed class InputRebinding
    {
        private InputRebinding(InputBinding binding)
        {
            Binding = binding;
            Gamepads = binding.IsGamepad;
        }

        /// <summary>The rebinding waiting for a press, or null.</summary>
        public static InputRebinding? Current { get; private set; }

        /// <summary>Starts waiting for a press to bind to <paramref name="binding"/>.</summary>
        public static InputRebinding Start(InputBinding binding)
        {
            Current?.Cancel();
            Current = new InputRebinding(binding);
            return Current;
        }

        public InputBinding Binding { get; }

        /// <summary>Whether it takes pad controls (true) or keys and mouse buttons (false). The binding's own kind to start with.</summary>
        public bool Gamepads { get; set; }

        /// <summary>Keys that cancel rather than bind: Escape to start with. They can't be bound this way.</summary>
        public List<Key> CancelKeys { get; } = [Key.Escape];

        /// <summary>Whether a key already bound elsewhere in the map hands over this binding's old key (on by default).</summary>
        public bool SwapClashes { get; set; } = true;

        /// <summary>Keys it won't take (they're ignored, so the player can press something else).</summary>
        public HashSet<Key> NotAllowed { get; } = new();

        /// <summary>Whether it's still waiting.</summary>
        public bool IsWaiting => !IsDone;

        public bool IsDone { get; private set; }

        public bool WasCancelled { get; private set; }

        /// <summary>The key bound, once done (null if cancelled).</summary>
        public Key? Picked { get; private set; }

        /// <summary>The other binding that took this one's old key, if the key picked was already in use.</summary>
        public InputBinding? Swapped { get; private set; }

        /// <summary>Raised once when it's done, bound or cancelled.</summary>
        public event Action<InputRebinding>? Finished;

        /// <summary>Stops waiting, leaving the binding as it was.</summary>
        public void Cancel()
        {
            if (IsDone) return;
            WasCancelled = true;
            Finish();
        }

        private void Finish()
        {
            IsDone = true;
            if (Current == this) Current = null;
            Finished?.Invoke(this);
        }

        /// <summary>At the start of each frame: takes what was pressed, if anything.</summary>
        internal static void Check()
        {
            if (Current is not { } rebinding) return;

            Gamepad? only = rebinding.Binding.Action?.Map?.Gamepad;
            foreach (Key key in InputSystem.PressedNow(only))
            {
                if (rebinding.CancelKeys.Contains(key))
                {
                    InputSystem.Consume(key);
                    rebinding.Cancel();
                    return;
                }

                if ((InputSystem.DeviceOf(key) == InputDevice.Gamepad) != rebinding.Gamepads || rebinding.NotAllowed.Contains(key)) continue;

                InputSystem.Consume(key);
                rebinding.Bind(key);
                return;
            }
        }

        private void Bind(Key key)
        {
            Key old = Binding.Key;
            if (SwapClashes && Binding.Action?.Map?.BindingOn(key, Binding) is { } clash)
            {
                clash.Key = old;
                Swapped = clash;
            }

            Binding.Key = key;
            Picked = key;
            Finish();
        }
    }
}
