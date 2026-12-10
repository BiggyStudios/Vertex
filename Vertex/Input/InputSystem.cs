using System.Numerics;

namespace Vertex.Input
{
    /// <summary>
    /// What the keyboard, mouse and gamepads are doing. Whatever hosts the game (a window, an editor's game view) feeds
    /// it events through the internal Press/Release methods and pads through <see cref="Gamepad"/>; game code only reads it.
    /// For controls players can rebind, see <see cref="InputAction"/>.
    /// </summary>
    public static partial class InputSystem
    {
        private static IInputHost? _platform;

        private static readonly HashSet<Key> _keysHeld = new();
        private static readonly HashSet<Key> _keysPressed = new();
        private static readonly HashSet<Key> _keysReleased = new();
        private static readonly HashSet<MouseButton> _buttonsHeld = new();
        private static readonly HashSet<MouseButton> _buttonsPressed = new();
        private static readonly HashSet<MouseButton> _buttonsReleased = new();

        private static Vector2 _lastMousePosition;
        private static bool _hasMousePosition;
        private static bool _cursorLocked;
        private static bool _cursorFreed;
        private static readonly System.Text.StringBuilder _typedText = new();

        public static Vector2 MouseDelta { get => Muted ? Vector2.Zero : _mouseDelta; private set => _mouseDelta = value; }

        private static Vector2 _mouseDelta;
        private static float _scrollDelta;

        /// <summary>
        /// While true, reading input gives nothing pressed and no movement, though it carries on being tracked: an editor
        /// hides input from the game it's playing while the editor has it, and the other way round.
        /// </summary>
        internal static bool Muted { get; set; }

        /// <summary>
        /// The characters typed this frame, with Shift, accents and the keyboard layout already applied:
        /// use this for text boxes rather than reading keys. Doesn't include Enter, Backspace or other control keys.
        /// </summary>
        public static string TypedText => Muted ? "" : _typedText.ToString();

        /// <summary>The system clipboard's text, for copy and paste. Empty if there's nowhere to get it from.</summary>
        public static string ClipboardText
        {
            get => _platform?.ClipboardText ?? "";
            set
            {
                if (_platform != null) _platform.ClipboardText = value;
            }
        }

        public static float ScrollDelta { get => Muted ? 0f : _scrollDelta; private set => _scrollDelta = value; }

        /// <summary>The mouse pointer's position in window coordinates, from the top-left corner.</summary>
        public static Vector2 MousePosition { get; private set; }

        /// <summary>
        /// Puts the mouse pointer at <paramref name="position"/> (window coordinates, as <see cref="MousePosition"/>), moving
        /// the system's pointer too: a gamepad steering the pointer round a menu. It isn't a mouse movement (no
        /// <see cref="MouseDelta"/>, and <see cref="LastDevice"/> stays as it was). Does nothing while the cursor's locked.
        /// </summary>
        public static void MoveCursorTo(Vector2 position)
        {
            if (_cursorLocked && !_cursorFreed) return;

            MousePosition = position;
            _lastMousePosition = position;
            _hasMousePosition = true;
            _platform?.SetCursorPosition(position);
        }

        public static bool CursorLocked
        {
            get => _cursorLocked;
            set
            {
                if (_cursorLocked == value) return;

                _cursorLocked = value;
                if (!value) _cursorFreed = false;
                _platform?.SetCursorLocked(value);
                _hasMousePosition = false;
            }
        }

        /// <summary>
        /// While true, the cursor shows and moves about though the game still has it locked (<see cref="CursorLocked"/>
        /// stays true, and moving the mouse still moves <see cref="MouseDelta"/>): an editor lets it go like this while
        /// playing, so the game can still be steered and the cursor taken back with a click. Unlocking ends it.
        /// </summary>
        internal static bool CursorFreed
        {
            get => _cursorFreed;
            set
            {
                value &= _cursorLocked;
                if (_cursorFreed == value) return;

                _cursorFreed = value;
                _platform?.SetCursorLocked(!value);
                _hasMousePosition = false;
            }
        }

        /// <summary>What the mouse pointer looks like, such as a text cursor over a text box. Stays as set until changed.</summary>
        public static CursorShape CursorShape
        {
            get => _cursorShape;
            set
            {
                if (_cursorShape == value) return;

                _cursorShape = value;
                _platform?.SetCursorShape(value);
            }
        }

        private static CursorShape _cursorShape;

        /// <summary>Whether a key is held: on the keyboard, a mouse button, or a gamepad control on any pad (see <see cref="Key"/>).</summary>
        public static bool GetKey(Key key) => Held(key, null);

        /// <summary>Whether a key, mouse button or any pad's control was pressed this frame.</summary>
        public static bool GetKeyDown(Key key) => Down(key, null);

        /// <summary>
        /// How far a key is pressed, from 0 to 1: a trigger or stick direction part way, the strongest of any pad's;
        /// keys and buttons are 0 or 1.
        /// </summary>
        public static float GetKeyValue(Key key) => ValueOf(key, null);

        /// <summary>The pad control a <see cref="Key"/> stands for (<see cref="Key.GamepadSouth"/> and on), or null.</summary>
        public static GamepadButton? PadButtonOf(Key key) => key >= Key.GamepadSouth && key <= Key.GamepadRightStickRight ? (GamepadButton)(key - Key.GamepadSouth) : null;

        /// <summary>The <see cref="Key"/> for a pad control.</summary>
        public static Key KeyOf(GamepadButton button) => Key.GamepadSouth + (int)button;

        /// <summary>Which device a key is on: the keyboard, the mouse or a gamepad.</summary>
        public static InputDevice DeviceOf(Key key) => ButtonOf(key) != null ? InputDevice.Mouse : PadButtonOf(key) != null ? InputDevice.Gamepad : InputDevice.Keyboard;

        /// <summary>
        /// What the player used last: a gamepad, or the keyboard or mouse. Prompts can follow it ("Press A" or "Press F"),
        /// and menus can hide the cursor while a pad's in use.
        /// </summary>
        public static InputDevice LastDevice { get; private set; } = InputDevice.Keyboard;

        /// <summary>Whether a gamepad was used more recently than the keyboard and mouse.</summary>
        public static bool UsingGamepad => LastDevice == InputDevice.Gamepad;

        /// <summary>Raised when <see cref="LastDevice"/> changes between a gamepad and the keyboard and mouse.</summary>
        public static event Action<InputDevice>? DeviceChanged;

        internal static void Used(InputDevice device)
        {
            if (device == LastDevice) return;
            bool changes = (device == InputDevice.Gamepad) != UsingGamepad;
            LastDevice = device;
            if (changes) DeviceChanged?.Invoke(device);
        }

        // Reading a key, from any pad (pad null) or from one only. The keyboard and mouse aren't affected by the pad.
        internal static bool Held(Key key, Gamepad? pad)
        {
            if (Muted) return false;
            if (ButtonOf(key) is MouseButton button) return _buttonsHeld.Contains(button);
            if (PadButtonOf(key) is not GamepadButton padButton) return _keysHeld.Contains(key);
            if (pad != null) return pad.GetButton(padButton);
            foreach (Gamepad any in Gamepad.All)
            {
                if (any.GetButton(padButton)) return true;
            }

            return false;
        }

        internal static bool Down(Key key, Gamepad? pad)
        {
            if (Muted) return false;
            if (ButtonOf(key) is MouseButton button) return _buttonsPressed.Contains(button);
            if (PadButtonOf(key) is not GamepadButton padButton) return _keysPressed.Contains(key);
            if (pad != null) return pad.GetButtonDown(padButton);
            foreach (Gamepad any in Gamepad.All)
            {
                if (any.GetButtonDown(padButton)) return true;
            }

            return false;
        }

        internal static bool Up(Key key, Gamepad? pad)
        {
            if (Muted) return false;
            if (ButtonOf(key) is MouseButton button) return _buttonsReleased.Contains(button);
            if (PadButtonOf(key) is not GamepadButton padButton) return _keysReleased.Contains(key);
            if (pad != null) return pad.GetButtonUp(padButton);
            foreach (Gamepad any in Gamepad.All)
            {
                if (any.GetButtonUp(padButton)) return true;
            }

            return false;
        }

        internal static float ValueOf(Key key, Gamepad? pad)
        {
            if (PadButtonOf(key) is not GamepadButton padButton) return Held(key, null) ? 1f : 0f;
            if (pad != null) return pad.Value(padButton);
            float most = 0f;
            foreach (Gamepad any in Gamepad.All) most = MathF.Max(most, any.Value(padButton));
            return most;
        }

        /// <summary>Every key, mouse button and pad control (of one pad, or any) pressed this frame, keyboard first.</summary>
        internal static List<Key> PressedNow(Gamepad? pad)
        {
            var pressed = new List<Key>();
            if (Muted) return pressed;

            pressed.AddRange(_keysPressed.Order());
            foreach (MouseButton button in _buttonsPressed.Order())
            {
                if (button >= MouseButton.Left && button <= MouseButton.Button5) pressed.Add(Key.MouseLeft + (int)button);
            }

            foreach (Gamepad any in Gamepad.All)
            {
                if (pad != null && any != pad) continue;
                for (int i = 0; i < Gamepad.ButtonCount; i++)
                {
                    if (any.GetButtonDown((GamepadButton)i) && !pressed.Contains(KeyOf((GamepadButton)i))) pressed.Add(KeyOf((GamepadButton)i));
                }
            }

            return pressed;
        }

        /// <summary>The mouse button a <see cref="Key"/> stands for (<see cref="Key.MouseLeft"/> and on), or null for a key on the keyboard.</summary>
        public static MouseButton? ButtonOf(Key key) => key >= Key.MouseLeft && key <= Key.MouseForward ? (MouseButton)(key - Key.MouseLeft) : null;

        /// <summary>
        /// Marks this frame's press of <paramref name="key"/> as handled, so <see cref="GetKeyDown"/> is false for
        /// everything after: closing a menu with Escape shouldn't also open another one.
        /// </summary>
        public static void Consume(Key key)
        {
            if (ButtonOf(key) is MouseButton button) Consume(button);
            else if (PadButtonOf(key) is GamepadButton padButton)
            {
                foreach (Gamepad pad in Gamepad.All) pad.Consume(padButton);
            }
            else _keysPressed.Remove(key);
        }

        /// <summary>
        /// Marks this frame's press of <paramref name="button"/> as handled: nothing after sees it pressed, held or let go.
        /// An editor's click that takes the cursor back for the game shouldn't also fire its gun.
        /// </summary>
        internal static void Consume(MouseButton button)
        {
            if (_buttonsPressed.Remove(button)) _buttonsHeld.Remove(button);
        }

        /// <summary>Marks this frame's <see cref="TypedText"/> as handled, so nothing after receives it.</summary>
        public static void ConsumeTypedText() => _typedText.Clear();

        public static bool GetKeyUp(Key key) => Up(key, null);

        public static bool GetMouseButton(MouseButton button) => !Muted && _buttonsHeld.Contains(button);
        public static bool GetMouseButtonDown(MouseButton button) => !Muted && _buttonsPressed.Contains(button);
        public static bool GetMouseButtonUp(MouseButton button) => !Muted && _buttonsReleased.Contains(button);

        /// <summary>
        /// The value of the input axis called <paramref name="name"/> (see <see cref="InputAxes"/>): from -1 to 1 for
        /// keys, eased so it ramps up and back down (<c>GetAxis("Horizontal")</c> to steer), or how far the mouse moved
        /// this frame (<c>GetAxis("Mouse X")</c>).
        /// </summary>
        /// <exception cref="ArgumentException">There's no axis of that name.</exception>
        public static float GetAxis(string name) => InputAxes.Value(InputAxes.Find(name));

        /// <summary>The axis's value without easing: -1, 0 or 1 for keys.</summary>
        /// <exception cref="ArgumentException">There's no axis of that name.</exception>
        public static float GetAxisRaw(string name) => InputAxes.Find(name).Raw();

        /// <summary>Whether one of the input axis's keys is held: <c>GetButton("Fire1")</c>.</summary>
        /// <exception cref="ArgumentException">There's no axis of that name.</exception>
        public static bool GetButton(string name)
        {
            InputAxis axis = InputAxes.Find(name);
            return axis.Held(axis.Positive);
        }

        /// <summary>Whether one of the input axis's keys was pressed this frame: <c>GetButtonDown("Jump")</c>.</summary>
        /// <exception cref="ArgumentException">There's no axis of that name.</exception>
        public static bool GetButtonDown(string name)
        {
            foreach (Key key in InputAxes.Find(name).Positive)
            {
                if (GetKeyDown(key)) return true;
            }

            return false;
        }

        /// <summary>Whether one of the input axis's keys was let go this frame.</summary>
        /// <exception cref="ArgumentException">There's no axis of that name.</exception>
        public static bool GetButtonUp(string name)
        {
            foreach (Key key in InputAxes.Find(name).Positive)
            {
                if (GetKeyUp(key)) return true;
            }

            return false;
        }

        /// <summary>Connects the clipboard and cursor locking to whatever hosts the game. Null disconnects them.</summary>
        internal static void SetPlatform(IInputHost? platform)
        {
            // The old host's pads go with it, their rumble stopped.
            if (_platform != null && _platform != platform)
            {
                foreach (IGamepadSource pads in _platform.GamepadSources) Gamepad.RemoveSource(pads);
            }

            _platform = platform;
            if (platform != null && _cursorLocked && !_cursorFreed) platform.SetCursorLocked(true);
        }

        internal static void PressKey(Key key)
        {
            if (ButtonOf(key) is MouseButton button) PressButton(button);
            else if (PadButtonOf(key) is GamepadButton padButton) SimulatedInput.PressGamepadButton(Gamepad.Current ?? SimulatedInput.ConnectGamepad(), padButton);
            else if (_keysHeld.Add(key))
            {
                _keysPressed.Add(key);
                Used(InputDevice.Keyboard);
            }
        }

        internal static void ReleaseKey(Key key)
        {
            if (ButtonOf(key) is MouseButton button) ReleaseButton(button);
            else if (PadButtonOf(key) is GamepadButton padButton)
            {
                if (Gamepad.Current is { } pad) SimulatedInput.ReleaseGamepadButton(pad, padButton);
            }
            else if (_keysHeld.Remove(key)) _keysReleased.Add(key);
        }

        internal static void PressButton(MouseButton button)
        {
            if (_buttonsHeld.Add(button))
            {
                _buttonsPressed.Add(button);
                Used(InputDevice.Mouse);
            }
        }

        internal static void ReleaseButton(MouseButton button)
        {
            if (_buttonsHeld.Remove(button)) _buttonsReleased.Add(button);
        }

        private static readonly HashSet<MouseButton> _deferredPresses = new();

        /// <summary>
        /// Holds this frame's press of <paramref name="button"/> back until the next frame, as if it came a frame later:
        /// an editor finishing typing in a box clicked away from lets the box hand over its text before the click does anything.
        /// </summary>
        internal static void DeferPress(MouseButton button)
        {
            if (_buttonsPressed.Remove(button)) _deferredPresses.Add(button);
        }

        internal static void TypeCharacter(char character) => _typedText.Append(character);

        internal static void Scroll(float amount) => _scrollDelta += amount;

        internal static void MoveMouse(Vector2 position)
        {
            if (_hasMousePosition)
            {
                _mouseDelta += position - _lastMousePosition;

                // A real move, not a twitch, counts as using the mouse.
                if (_mouseDelta.LengthSquared() > 16f) Used(InputDevice.Mouse);
            }

            _lastMousePosition = position;
            _hasMousePosition = true;
            MousePosition = position;
        }

        /// <summary>Lets go of every key and button, for when the game stops receiving input (focus lost, play mode stopped).</summary>
        internal static void ReleaseAll()
        {
            foreach (Key key in _keysHeld) _keysReleased.Add(key);
            foreach (MouseButton button in _buttonsHeld) _buttonsReleased.Add(button);
            _keysHeld.Clear();
            _buttonsHeld.Clear();
            Gamepad.LetGoAll();
        }

        /// <summary>
        /// While true (the game's window isn't in front), pads are read as let go: GLFW still reads them, and a player
        /// using their pad in another program shouldn't steer the game.
        /// </summary>
        internal static bool InBackground { get; set; }

        /// <summary>At the start of a frame: reads the pads and lets a rebinding in progress take what was pressed.</summary>
        internal static void Poll()
        {
            if (InBackground) Gamepad.LetGoAll();
            else Gamepad.Poll();
            InputRebinding.Check();
        }

        internal static void EndFrame()
        {
            Gamepad.EndFrameAll();
            InputAxes.EndFrame();
            _keysPressed.Clear();
            _keysReleased.Clear();
            _buttonsPressed.Clear();
            _buttonsReleased.Clear();
            MouseDelta = Vector2.Zero;
            ScrollDelta = 0f;
            _typedText.Clear();

            // Presses held back a frame arrive now (let go already: the whole click arrives at once).
            foreach (MouseButton button in _deferredPresses)
            {
                _buttonsPressed.Add(button);
                if (!_buttonsHeld.Contains(button)) _buttonsReleased.Add(button);
            }

            _deferredPresses.Clear();
        }

        /// <summary>Forgets everything, as if the game had just started. For tests.</summary>
        internal static void Reset()
        {
            InputRebinding.Current?.Cancel();
            Gamepad.Reset();
            LastDevice = InputDevice.Keyboard;
            InBackground = false;
            _deferredPresses.Clear();
            EndFrame();
            InputAxes.Restore();
            _keysHeld.Clear();
            _buttonsHeld.Clear();
            _hasMousePosition = false;
            _cursorLocked = false;
            _cursorFreed = false;
            Muted = false;
            MousePosition = Vector2.Zero;
        }
    }

    /// <summary>Where input comes from: what <see cref="InputSystem.LastDevice"/> says was used last, and a binding's device.</summary>
    public enum InputDevice
    {
        Keyboard,
        Mouse,
        Gamepad
    }

    /// <summary>What the mouse pointer looks like, to hint at what clicking will do.</summary>
    public enum CursorShape
    {
        Arrow,

        /// <summary>The text cursor, over something to type in.</summary>
        IBeam,

        /// <summary>A pointing hand, over a link.</summary>
        Hand,

        /// <summary>Over something that drags left and right: a divider between panels, or a number to drag.</summary>
        ResizeHorizontal,

        /// <summary>Over something that drags up and down.</summary>
        ResizeVertical,

        Crosshair
    }

    /// <summary>The parts of input that need the host's help: the clipboard, capturing the cursor and its shape.</summary>
    internal interface IInputHost
    {
        string ClipboardText { get; set; }
        void SetCursorLocked(bool locked);
        void SetCursorShape(CursorShape shape) {}

        /// <summary>Moves the system's pointer to a window position.</summary>
        void SetCursorPosition(Vector2 position) {}

        /// <summary>Where the host's gamepads come from.</summary>
        IEnumerable<IGamepadSource> GamepadSources => [];
    }
}
