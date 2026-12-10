
namespace Vertex.Input
{
    /// <summary>Where an <see cref="InputAxis"/> gets its value.</summary>
    public enum AxisSource
    {
        /// <summary>Its keys: +1 while a positive one's held, -1 while a negative one is, eased between by gravity and sensitivity.</summary>
        Keys,

        /// <summary>How far the mouse moved across this frame (right is positive).</summary>
        MouseX,

        /// <summary>How far the mouse moved up this frame (up is positive).</summary>
        MouseY,

        /// <summary>How far the scroll wheel turned this frame (away from you is positive).</summary>
        ScrollWheel
    }

    /// <summary>
    /// A named input a game reads by name rather than by key, so what drives it can change without changing the game:
    /// <c>InputSystem.GetAxis("Horizontal")</c>, <c>InputSystem.GetButtonDown("Jump")</c>. See <see cref="InputAxes"/>
    /// for those there to start with, and to make more.
    /// </summary>
    public sealed class InputAxis
    {
        public InputAxis(string name) => Name = name;

        public string Name { get; }

        public AxisSource Source { get; set; } = AxisSource.Keys;

        /// <summary>
        /// The keys that push it to +1, and that count as pressing it as a button. Mouse buttons and pad controls are keys
        /// too (<see cref="Key.MouseLeft"/>, <see cref="Key.GamepadSouth"/>): a stick direction or trigger gives how far
        /// it's pushed, straight away rather than eased.
        /// </summary>
        public List<Key> Positive { get; set; } = new();

        /// <summary>The keys that push it to -1.</summary>
        public List<Key> Negative { get; set; } = new();

        /// <summary>How fast it moves towards ±1 while a key's held, in units per second. 0 or less jumps straight there.</summary>
        public float Sensitivity { get; set; } = 3f;

        /// <summary>How fast it falls back to 0 once the keys are let go, in units per second. 0 or less drops straight there.</summary>
        public float Gravity { get; set; } = 3f;

        /// <summary>Whether pressing the opposite way starts from 0 rather than easing back through it first.</summary>
        public bool Snap { get; set; } = true;

        /// <summary>For the mouse and scroll wheel: what the movement is multiplied by.</summary>
        public float Scale { get; set; } = 0.1f;

        /// <summary>Whether the value is turned the other way.</summary>
        public bool Invert { get; set; }

        // The value (eased keys, or a pad's analog value if that's further), the keys' eased part, and the input frame
        // they were last brought up to date in.
        internal float Value;
        internal float Eased;
        internal long SteppedAt = -1;

        /// <summary>The value straight from the keys or mouse, without easing.</summary>
        internal float Raw()
        {
            float raw = Source switch
            {
                AxisSource.MouseX => InputSystem.MouseDelta.X * Scale,
                AxisSource.MouseY => -InputSystem.MouseDelta.Y * Scale,
                AxisSource.ScrollWheel => InputSystem.ScrollDelta * Scale,
                _ => Furthest(KeysRaw(), PadRaw())
            };

            return Invert ? -raw : raw;
        }

        /// <summary>Eases <see cref="Value"/> towards the keys' value over <paramref name="seconds"/>.</summary>
        internal void Step(float seconds)
        {
            if (Source != AxisSource.Keys)
            {
                Value = Raw();
                return;
            }

            // The keys ease; a pad's stick or trigger is already analog, so it's taken as it is when it's further.
            float keys = Invert ? -KeysRaw() : KeysRaw();
            if (Snap && keys != 0f && MathF.Sign(keys) != MathF.Sign(Eased)) Eased = 0f;
            float speed = keys == 0f ? Gravity : Sensitivity;
            Eased = speed <= 0f ? keys : MoveTowards(Eased, keys, speed * seconds);
            Value = Furthest(Eased, Invert ? -PadRaw() : PadRaw());
        }

        /// <summary>+1, -1 or 0 from the keyboard and mouse buttons (and pad buttons, as on or off).</summary>
        private float KeysRaw() => (HeldOff(Positive) ? 1f : 0f) - (HeldOff(Negative) ? 1f : 0f);

        /// <summary>How far the pads' triggers and sticks among its keys push it, from -1 to 1.</summary>
        private float PadRaw() => Strongest(Positive) - Strongest(Negative);

        private static float Furthest(float a, float b) => MathF.Abs(b) > MathF.Abs(a) ? b : a;

        // Held, leaving out the analog pad controls (they come in through PadRaw).
        private static bool HeldOff(List<Key> keys)
        {
            foreach (Key key in keys)
            {
                if (!IsAnalog(key) && InputSystem.GetKey(key)) return true;
            }

            return false;
        }

        private static float Strongest(List<Key> keys)
        {
            float most = 0f;
            foreach (Key key in keys)
            {
                if (IsAnalog(key)) most = MathF.Max(most, InputSystem.GetKeyValue(key));
            }

            return most;
        }

        private static bool IsAnalog(Key key) => key >= Key.GamepadLeftTrigger && key <= Key.GamepadRightStickRight;

        internal bool Held(List<Key> keys)
        {
            foreach (Key key in keys)
            {
                if (InputSystem.GetKey(key)) return true;
            }

            return false;
        }

        private static float MoveTowards(float from, float to, float by) =>
            MathF.Abs(to - from) <= by ? to : from + MathF.Sign(to - from) * by;
    }

    /// <summary>
    /// The named inputs <see cref="InputSystem.GetAxis"/> and <see cref="InputSystem.GetButton(string)"/> read. There to
    /// start with, as in Unity:
    /// <list type="bullet">
    /// <item>Horizontal (A and D, the left and right arrows, or a pad's left stick or d-pad) and Vertical (S and W, down
    /// and up, or the stick or d-pad), easing between -1 and 1 for keys, following the stick as it is;</item>
    /// <item>Mouse X, Mouse Y and Mouse ScrollWheel, how far the mouse moved or the wheel turned this frame;</item>
    /// <item>buttons: Fire1 (left mouse button, left Ctrl, a pad's right trigger), Fire2 (right mouse button, left Alt,
    /// left trigger), Fire3 (middle mouse button, left Shift, the pad's west button: X on an Xbox pad), Jump (Space, the
    /// south button: A), Submit (Enter, south) and Cancel (Escape, east: B).</item>
    /// </list>
    /// Change one by getting it (<see cref="Get"/>) and changing its keys, or add your own with <see cref="Define(string, Key[], Key[])"/>.
    /// </summary>
    public static class InputAxes
    {
        private static readonly Dictionary<string, InputAxis> _axes = new(StringComparer.OrdinalIgnoreCase);

        static InputAxes() => Restore();

        /// <summary>Every axis there is.</summary>
        public static IEnumerable<InputAxis> All => _axes.Values;

        /// <summary>The axis called <paramref name="name"/> (any case), or null.</summary>
        public static InputAxis? Get(string name) => _axes.GetValueOrDefault(name);

        /// <summary>
        /// Adds an axis (or replaces the one of that name), driven by keys:
        /// <c>InputAxes.Define("Lean", positive: [Key.E], negative: [Key.Q])</c>. One with no negative keys is a button.
        /// </summary>
        public static InputAxis Define(string name, Key[] positive, Key[]? negative = null)
        {
            var axis = new InputAxis(name) { Positive = [.. positive], Negative = [.. negative ?? []] };
            _axes[name] = axis;
            return axis;
        }

        /// <summary>Adds an axis (or replaces the one of that name) of its own kind, set up by the game.</summary>
        public static InputAxis Define(InputAxis axis)
        {
            _axes[axis.Name] = axis;
            return axis;
        }

        /// <summary>Takes away the axis called <paramref name="name"/>.</summary>
        public static bool Remove(string name) => _axes.Remove(name);

        /// <summary>Puts back the axes there to start with, and only them.</summary>
        public static void Restore()
        {
            _axes.Clear();
            Define("Horizontal", [Key.D, Key.Right, Key.GamepadLeftStickRight, Key.GamepadDpadRight], [Key.A, Key.Left, Key.GamepadLeftStickLeft, Key.GamepadDpadLeft]);
            Define("Vertical", [Key.W, Key.Up, Key.GamepadLeftStickUp, Key.GamepadDpadUp], [Key.S, Key.Down, Key.GamepadLeftStickDown, Key.GamepadDpadDown]);
            Define("Fire1", [Key.MouseLeft, Key.ControlLeft, Key.GamepadRightTrigger]);
            Define("Fire2", [Key.MouseRight, Key.AltLeft, Key.GamepadLeftTrigger]);
            Define("Fire3", [Key.MouseMiddle, Key.ShiftLeft, Key.GamepadWest]);
            Define("Jump", [Key.Space, Key.GamepadSouth]);
            Define("Submit", [Key.Enter, Key.KeypadEnter, Key.GamepadSouth]);
            Define("Cancel", [Key.Escape, Key.GamepadEast]);
            Define(new InputAxis("Mouse X") { Source = AxisSource.MouseX });
            Define(new InputAxis("Mouse Y") { Source = AxisSource.MouseY });
            Define(new InputAxis("Mouse ScrollWheel") { Source = AxisSource.ScrollWheel });
        }

        internal static InputAxis Find(string name) =>
            Get(name) ?? throw new ArgumentException($"There's no input axis called \"{name}\". Add it with InputAxes.Define.", nameof(name));

        // Counts input frames, so each axis eases once a frame however often it's read.
        private static long _frame;

        /// <summary>The axis's eased value, brought up to date for this frame first.</summary>
        internal static float Value(InputAxis axis)
        {
            if (axis.SteppedAt != _frame)
            {
                axis.SteppedAt = _frame;
                axis.Step(Time.UnscaledDeltaTime);
            }

            return axis.Value;
        }

        /// <summary>At the end of each frame: eases the axes not read this frame too, so they keep up while not looked at.</summary>
        internal static void EndFrame()
        {
            foreach (InputAxis axis in _axes.Values) Value(axis);
            _frame++;
        }

        /// <summary>Puts every axis back to 0, for tests and a new game.</summary>
        internal static void Reset()
        {
            foreach (InputAxis axis in _axes.Values) axis.Value = axis.Eased = 0f;
        }
    }
}
