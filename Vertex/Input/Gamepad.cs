using System.Numerics;

namespace Vertex.Input
{
    /// <summary>
    /// A gamepad's buttons, triggers and stick directions, named by where they are rather than what's printed on them:
    /// <see cref="South"/> is A on an Xbox pad, Cross on a PlayStation one and B on a Switch one. Each is also a
    /// <see cref="Key"/> (<see cref="Key.GamepadSouth"/> and on), for anything that takes keys.
    /// </summary>
    public enum GamepadButton
    {
        South,
        East,
        West,
        North,
        LeftShoulder,
        RightShoulder,

        /// <summary>The small button left of the middle: View on an Xbox pad, Share or Create on a PlayStation one, − on a Switch one.</summary>
        Select,

        /// <summary>The small button right of the middle: Menu, Options or +.</summary>
        Start,

        /// <summary>The logo button in the middle. Not every system lets games see it.</summary>
        Home,

        LeftStickPress,
        RightStickPress,
        DpadUp,
        DpadRight,
        DpadDown,
        DpadLeft,

        // The analog controls, as buttons held past halfway (Gamepad.Value gives how far).
        LeftTrigger,
        RightTrigger,
        LeftStickUp,
        LeftStickDown,
        LeftStickLeft,
        LeftStickRight,
        RightStickUp,
        RightStickDown,
        RightStickLeft,
        RightStickRight
    }

    /// <summary>Whose pad it is, by its maker, so prompts can show the buttons as printed on it.</summary>
    public enum GamepadKind
    {
        /// <summary>One we can't tell: shown with Xbox names, the most common layout.</summary>
        Other,
        Xbox,
        PlayStation,
        Switch
    }

    /// <summary>
    /// A connected gamepad: its sticks, triggers and buttons, which player's it is (<see cref="Index"/>) and rumble.
    /// <see cref="All"/> lists the connected ones and <see cref="Current"/> is the one used last. Pads work on Windows,
    /// Linux and Mac with the layouts of SDL's controller database (Xbox, PlayStation, Switch Pro and most others).
    /// <code>
    /// if (Gamepad.Current is { } pad)
    /// {
    ///     Vector2 move = pad.LeftStick;
    ///     if (pad.GetButtonDown(GamepadButton.South)) Jump();
    ///     if (hit) pad.Rumble(0.6f, 0.3f, 0.15f);
    /// }
    /// </code>
    /// For controls that can be rebound and read the same way from a keyboard, use an <see cref="InputAction"/>.
    /// </summary>
    public sealed class Gamepad
    {
        /// <summary>How many buttons, triggers and stick directions a pad has (<see cref="GamepadButton"/>'s values).</summary>
        public const int ButtonCount = (int)GamepadButton.RightStickRight + 1;

        /// <summary>How far a trigger or stick has to go before it counts as held as a button.</summary>
        public const float PressPoint = 0.5f;

        // The physical buttons (the analog ones are worked out from the axes).
        internal const int PhysicalButtons = (int)GamepadButton.DpadLeft + 1;

        private static readonly List<Gamepad> _all = new();
        private static readonly List<(string Id, int Index)> _indexesSeen = new();

        internal Gamepad(string name, string id, GamepadKind kind, IGamepadSource? source, object? handle)
        {
            Name = name;
            Id = id;
            Kind = kind;
            Source = source;
            Handle = handle;
        }

        /// <summary>The connected pads, the first player's first (by <see cref="Index"/>).</summary>
        public static IReadOnlyList<Gamepad> All => _all;

        /// <summary>The pad last pressed or moved, or the first one connected if none has been. Null with none connected.</summary>
        public static Gamepad? Current { get; private set; }

        /// <summary>The pad with this <see cref="Index"/> (0 for the first player's), or null if there isn't one.</summary>
        public static Gamepad? ForPlayer(int index) => _all.FirstOrDefault(pad => pad.Index == index);

        /// <summary>Raised when a pad is plugged in or turned on (and for each pad there when the game starts).</summary>
        public static event Action<Gamepad>? Connected;

        /// <summary>Raised when a pad is unplugged, runs flat or is turned off. It keeps its last state, all let go.</summary>
        public static event Action<Gamepad>? Disconnected;

        /// <summary>How far a stick must lean before it moves at all, from 0 to 1: worn sticks rest a little off the middle.</summary>
        public static float StickDeadZone { get; set; } = 0.18f;

        /// <summary>How far a trigger must be pulled before it reads above 0.</summary>
        public static float TriggerDeadZone { get; set; } = 0.06f;

        /// <summary>Scales every pad's rumble, from 0 (off) to 1: a setting for players who don't want it.</summary>
        public static float RumbleStrength { get; set; } = 1f;

        /// <summary>The pad's name, as the system gives it ("Xbox Controller", "PS5 Controller").</summary>
        public string Name { get; }

        /// <summary>
        /// What sort of pad it is, the same for every pad of that make and model (SDL's controller GUID), so a game can
        /// remember settings per model. Two pads of the same model have the same one: tell them apart by <see cref="Index"/>.
        /// </summary>
        public string Id { get; }

        /// <summary>Who made it, for button prompts: <see cref="InputSystem.NameOf(Key, GamepadKind)"/> names its buttons.</summary>
        public GamepadKind Kind { get; }

        /// <summary>
        /// Which player's pad it is: 0 for the first pad connected, 1 for the second... A pad that's unplugged and plugged
        /// back in gets its number back if no other pad has taken it, so local players keep their pads.
        /// </summary>
        public int Index { get; private set; }

        public bool IsConnected { get; private set; }

        /// <summary>Whether <see cref="Rumble"/> does anything on this pad and system.</summary>
        public bool CanRumble => Source?.CanRumble(this) ?? false;

        /// <summary>When it was last pressed or moved, in <see cref="Time.UnscaledTotalTime"/> seconds.</summary>
        public float LastUsed { get; private set; }

        /// <summary>The left stick, from -1 to 1 each way with up and right positive, past the dead zone and no longer than 1.</summary>
        public Vector2 LeftStick => InputSystem.Muted ? Vector2.Zero : _leftStick;

        /// <summary>The right stick, like <see cref="LeftStick"/>.</summary>
        public Vector2 RightStick => InputSystem.Muted ? Vector2.Zero : _rightStick;

        /// <summary>How far the left trigger's pulled, from 0 to 1.</summary>
        public float LeftTrigger => Value(GamepadButton.LeftTrigger);

        /// <summary>How far the right trigger's pulled, from 0 to 1.</summary>
        public float RightTrigger => Value(GamepadButton.RightTrigger);

        /// <summary>The d-pad as a direction: (1, 0) for right, (0, 1) for up.</summary>
        public Vector2 Dpad => new(Value(GamepadButton.DpadRight) - Value(GamepadButton.DpadLeft), Value(GamepadButton.DpadUp) - Value(GamepadButton.DpadDown));

        /// <summary>How far a button, trigger or stick direction is pressed, from 0 to 1 (buttons are 0 or 1).</summary>
        public float Value(GamepadButton button) => InputSystem.Muted ? 0f : _values[(int)button];

        public bool GetButton(GamepadButton button) => !InputSystem.Muted && _held[(int)button];
        public bool GetButtonDown(GamepadButton button) => !InputSystem.Muted && _pressed[(int)button];
        public bool GetButtonUp(GamepadButton button) => !InputSystem.Muted && _released[(int)button];

        /// <summary>
        /// Shakes the pad: <paramref name="low"/> is the heavy motor (a rumble), <paramref name="high"/> the light one (a
        /// buzz), each 0 to 1, for <paramref name="seconds"/>. A weaker shake while a stronger one's going doesn't cut it
        /// short. Scaled by <see cref="RumbleStrength"/>; nothing happens where the pad or system can't (<see cref="CanRumble"/>).
        /// </summary>
        public void Rumble(float low, float high, float seconds = 0.2f)
        {
            float now = Time.UnscaledTotalTime;
            low = Math.Clamp(low, 0f, 1f);
            high = Math.Clamp(high, 0f, 1f);
            if (low > 0f && (low >= _low || now >= _lowUntil))
            {
                _low = low;
                _lowUntil = now + seconds;
            }

            if (high > 0f && (high >= _high || now >= _highUntil))
            {
                _high = high;
                _highUntil = now + seconds;
            }

            SendRumble(now);
        }

        /// <summary>Stops any rumble at once.</summary>
        public void StopRumble()
        {
            _low = _high = 0f;
            _lowUntil = _highUntil = 0f;
            SendRumble(Time.UnscaledTotalTime);
        }

        /// <summary>How strong the rumble is now (heavy, light), after <see cref="RumbleStrength"/>: what the pad was last told.</summary>
        public (float Low, float High) RumbleNow => (_sentLow, _sentHigh);

        public override string ToString() => $"{Name} (player {Index + 1})";

        // ---------------------------------------------------------------- Fed by the system (or SimulatedInput)

        internal IGamepadSource? Source { get; }

        /// <summary>What the source knows the pad by (a GLFW joystick number, an XInput slot).</summary>
        internal object? Handle { get; }

        /// <summary>The physical buttons, in <see cref="GamepadButton"/> order up to the d-pad.</summary>
        internal readonly bool[] Buttons = new bool[PhysicalButtons];

        /// <summary>The sticks as they come (up positive, before the dead zone) and the triggers from 0 to 1.</summary>
        internal Vector2 RawLeft, RawRight;
        internal float RawLeftTrigger, RawRightTrigger;

        private readonly float[] _values = new float[ButtonCount];
        private readonly bool[] _held = new bool[ButtonCount];
        private readonly bool[] _pressed = new bool[ButtonCount];
        private readonly bool[] _released = new bool[ButtonCount];
        private Vector2 _leftStick, _rightStick;
        private float _low, _high, _lowUntil, _highUntil, _sentLow, _sentHigh;

        /// <summary>Works out the values, and what was pressed and let go, from the raw state just fed in.</summary>
        internal void Refresh()
        {
            _leftStick = DeadZoned(RawLeft);
            _rightStick = DeadZoned(RawRight);
            for (int i = 0; i < PhysicalButtons; i++) _values[i] = Buttons[i] ? 1f : 0f;
            _values[(int)GamepadButton.LeftTrigger] = Trigger(RawLeftTrigger);
            _values[(int)GamepadButton.RightTrigger] = Trigger(RawRightTrigger);
            Directions(_leftStick, GamepadButton.LeftStickUp);
            Directions(_rightStick, GamepadButton.RightStickUp);

            bool used = false;
            for (int i = 0; i < ButtonCount; i++)
            {
                bool held = _values[i] >= PressPoint;
                if (held && !_held[i]) _pressed[i] = used = true;
                if (!held && _held[i]) _released[i] = true;
                _held[i] = held;
            }

            if (used || _leftStick != Vector2.Zero || _rightStick != Vector2.Zero || _values[(int)GamepadButton.LeftTrigger] > 0f || _values[(int)GamepadButton.RightTrigger] > 0f)
            {
                LastUsed = Time.UnscaledTotalTime;
                Current = this;
                if (used || _leftStick.Length() > PressPoint || _rightStick.Length() > PressPoint) InputSystem.Used(InputDevice.Gamepad);
            }
        }

        private void Directions(Vector2 stick, GamepadButton up)
        {
            _values[(int)up] = MathF.Max(stick.Y, 0f);
            _values[(int)up + 1] = MathF.Max(-stick.Y, 0f);
            _values[(int)up + 2] = MathF.Max(-stick.X, 0f);
            _values[(int)up + 3] = MathF.Max(stick.X, 0f);
        }

        /// <summary>Round the middle: nothing within the dead zone, then rising from 0 so there's no jump at its edge.</summary>
        private static Vector2 DeadZoned(Vector2 stick)
        {
            float length = stick.Length();
            if (length <= StickDeadZone || length == 0f) return Vector2.Zero;
            float scaled = MathF.Min((length - StickDeadZone) / (1f - StickDeadZone), 1f);
            return stick / length * scaled;
        }

        private static float Trigger(float pulled) =>
            pulled <= TriggerDeadZone ? 0f : MathF.Min((pulled - TriggerDeadZone) / (1f - TriggerDeadZone), 1f);

        /// <summary>Marks this frame's press of <paramref name="button"/> as handled (see <see cref="InputSystem.Consume(Key)"/>).</summary>
        internal void Consume(GamepadButton button) => _pressed[(int)button] = false;

        internal void EndFrame()
        {
            Array.Clear(_pressed);
            Array.Clear(_released);

            // Rumble runs out on its own.
            float now = Time.UnscaledTotalTime;
            if ((_sentLow > 0f && now >= _lowUntil) || (_sentHigh > 0f && now >= _highUntil)) SendRumble(now);
        }

        private void SendRumble(float now)
        {
            float low = now < _lowUntil ? _low * RumbleStrength : 0f;
            float high = now < _highUntil ? _high * RumbleStrength : 0f;
            if (low == _sentLow && high == _sentHigh) return;

            _sentLow = low;
            _sentHigh = high;
            if (IsConnected) Source?.Rumble(this, low, high);
        }

        /// <summary>Lets go of everything, as when the game loses focus.</summary>
        internal void LetGo()
        {
            Array.Clear(Buttons);
            RawLeft = RawRight = Vector2.Zero;
            RawLeftTrigger = RawRightTrigger = 0f;
            Refresh();
        }

        // ---------------------------------------------------------------- Connecting

        /// <summary>Adds a pad that's just appeared, giving it the lowest free player number (its old one if it's free).</summary>
        internal static Gamepad Connect(string name, string id, IGamepadSource? source, object? handle, GamepadKind? kind = null)
        {
            var pad = new Gamepad(name, id, kind ?? KindOf(name, id), source, handle) { IsConnected = true };

            // Its number from before, if it was here and nothing's taken it since.
            int index = -1;
            foreach ((string seenId, int seenIndex) in _indexesSeen)
            {
                if (seenId == id && ForPlayer(seenIndex) == null)
                {
                    index = seenIndex;
                    break;
                }
            }

            if (index < 0)
            {
                index = 0;
                while (ForPlayer(index) != null) index++;
            }

            pad.Index = index;
            _indexesSeen.RemoveAll(seen => seen.Index == index);
            _indexesSeen.Add((id, index));

            _all.Add(pad);
            _all.Sort((a, b) => a.Index.CompareTo(b.Index));
            Current ??= pad;
            pad.Refresh();
            Connected?.Invoke(pad);
            return pad;
        }

        internal static void Disconnect(Gamepad pad)
        {
            if (!pad.IsConnected) return;

            pad.StopRumble();
            pad.LetGo();
            pad.IsConnected = false;
            _all.Remove(pad);
            if (Current == pad) Current = _all.OrderByDescending(other => other.LastUsed).FirstOrDefault();
            Disconnected?.Invoke(pad);
        }

        /// <summary>Who made a pad, from its name and the maker's USB number in its id.</summary>
        internal static GamepadKind KindOf(string name, string id)
        {
            string lower = name.ToLowerInvariant();
            if (lower.Contains("xbox") || lower.Contains("xinput")) return GamepadKind.Xbox;
            if (lower.Contains("ps3") || lower.Contains("ps4") || lower.Contains("ps5") || lower.Contains("playstation") || lower.Contains("dualshock") || lower.Contains("dualsense")) return GamepadKind.PlayStation;
            if (lower.Contains("switch") || lower.Contains("nintendo") || lower.Contains("joy-con") || lower.Contains("pro controller")) return GamepadKind.Switch;

            // SDL's ids hold the USB vendor in bytes 4 and 5, low byte first.
            if (id.Length >= 12)
            {
                string vendor = id.Substring(10, 2) + id.Substring(8, 2);
                switch (vendor.ToLowerInvariant())
                {
                    case "045e": return GamepadKind.Xbox;
                    case "054c": return GamepadKind.PlayStation;
                    case "057e": return GamepadKind.Switch;
                }
            }

            return GamepadKind.Other;
        }

        // ---------------------------------------------------------------- Every pad at once

        private static readonly List<IGamepadSource> _sources = new();

        /// <summary>Adds where pads come from (the window's GLFW, XInput on Windows).</summary>
        internal static void AddSource(IGamepadSource source)
        {
            if (!_sources.Contains(source)) _sources.Add(source);
        }

        internal static void RemoveSource(IGamepadSource source)
        {
            _sources.Remove(source);
            foreach (Gamepad pad in _all.Where(pad => pad.Source == source).ToList()) Disconnect(pad);
        }

        /// <summary>Reads every pad, at the start of a frame.</summary>
        internal static void Poll()
        {
            foreach (IGamepadSource source in _sources) source.Poll();
        }

        internal static void EndFrameAll()
        {
            foreach (Gamepad pad in _all) pad.EndFrame();
        }

        internal static void LetGoAll()
        {
            foreach (Gamepad pad in _all) pad.LetGo();
        }

        /// <summary>Forgets every pad, as if none had ever been connected. For tests.</summary>
        internal static void Reset()
        {
            foreach (Gamepad pad in _all.ToList()) Disconnect(pad);
            _indexesSeen.Clear();
            Current = null;
            StickDeadZone = 0.18f;
            TriggerDeadZone = 0.06f;
            RumbleStrength = 1f;
        }
    }

    /// <summary>Somewhere pads come from: it adds and removes them with <see cref="Gamepad.Connect"/> and feeds their state.</summary>
    internal interface IGamepadSource
    {
        /// <summary>Reads its pads' state into them and calls <see cref="Gamepad.Refresh"/>; connects and disconnects pads.</summary>
        void Poll();

        bool CanRumble(Gamepad pad) => false;

        /// <summary>Sets the pad's motors, each 0 to 1, until told otherwise.</summary>
        void Rumble(Gamepad pad, float low, float high) {}
    }
}
