using System.Numerics;
using System.Text.Json;

namespace Vertex.Input
{
    /// <summary>What an <see cref="InputAction"/> gives.</summary>
    public enum InputActionType
    {
        /// <summary>Pressed or not (Jump, Fire), with how far as <see cref="InputAction.Value"/> for a trigger.</summary>
        Button,

        /// <summary>One way or the other, from -1 to 1 (Zoom, Lean): bindings marked <see cref="BindingPart.Positive"/> and <see cref="BindingPart.Negative"/>.</summary>
        Axis,

        /// <summary>A direction (Move, Look): bindings for <see cref="BindingPart.Up"/>, Down, Left and Right, such as WASD and a stick.</summary>
        Vector
    }

    /// <summary>Which part of an action a binding drives.</summary>
    public enum BindingPart
    {
        /// <summary>The whole of a <see cref="InputActionType.Button"/> action.</summary>
        Whole,
        Positive,
        Negative,
        Up,
        Down,
        Left,
        Right
    }

    /// <summary>
    /// One key, mouse button or pad control that drives an <see cref="InputAction"/> (or one part of it). Its
    /// <see cref="Key"/> can be changed by the player (see <see cref="InputRebinding"/>); <see cref="DefaultKey"/> is
    /// what the game gave it.
    /// </summary>
    public sealed class InputBinding
    {
        private Key _key;

        public InputBinding(Key key, BindingPart part = BindingPart.Whole)
        {
            _key = key;
            DefaultKey = key;
            Part = part;
        }

        /// <summary>The key it's bound to now.</summary>
        public Key Key
        {
            get => _key;
            set
            {
                if (_key == value) return;
                _key = value;
                Action?.Map?.Changed();
            }
        }

        /// <summary>The key the game bound it to, which <see cref="Reset"/> puts back.</summary>
        public Key DefaultKey { get; }

        public BindingPart Part { get; }

        /// <summary>The action it belongs to.</summary>
        public InputAction? Action { get; internal set; }

        /// <summary>The keyboard, the mouse or a gamepad, by its key now.</summary>
        public InputDevice Device => InputSystem.DeviceOf(Key);

        /// <summary>Whether it's a pad control, rather than a key or mouse button.</summary>
        public bool IsGamepad => Device == InputDevice.Gamepad;

        /// <summary>Whether the player has changed it.</summary>
        public bool IsChanged => Key != DefaultKey;

        /// <summary>Puts back the key the game gave it.</summary>
        public void Reset() => Key = DefaultKey;

        /// <summary>Its key's name for showing ("Space", "Left Mouse", "A" or "Cross" for that kind of pad).</summary>
        public string Shown(GamepadKind kind = GamepadKind.Other) => InputSystem.NameOf(Key, kind);

        public override string ToString() => Part == BindingPart.Whole ? Key.ToString() : $"{Part}: {Key}";
    }

    /// <summary>
    /// A named thing the player does (Jump, Fire, Move), bound to keys, mouse buttons and pad controls, so the game reads
    /// "Jump" rather than Space and the player can rebind it. Put actions in an <see cref="InputActionMap"/>:
    /// <code>
    /// var controls = new InputActionMap("Player");
    /// controls.Add("Jump").Bind(Key.Space).Bind(Key.GamepadSouth);
    /// controls.Add("Move", InputActionType.Vector).BindKeys(Key.W, Key.S, Key.A, Key.D).BindStick(right: false);
    ///
    /// if (controls["Jump"].WasPressed) Jump();
    /// Vector2 move = controls["Move"].Vector;
    /// </code>
    /// </summary>
    public sealed class InputAction
    {
        private readonly List<InputBinding> _bindings = new();

        public InputAction(string name, InputActionType type = InputActionType.Button)
        {
            Name = name;
            Type = type;
        }

        public string Name { get; }

        public InputActionType Type { get; }

        /// <summary>The map it's in, which says which devices and pad it reads.</summary>
        public InputActionMap? Map { get; internal set; }

        /// <summary>Its bindings, in the order they were added.</summary>
        public IReadOnlyList<InputBinding> Bindings => _bindings;

        /// <summary>A short note for a controls screen ("Fire the gun in hand"), if the game gives one.</summary>
        public string Description { get; set; } = "";

        /// <summary>Adds a binding: a key, mouse button or pad control, for the whole action or one part of it.</summary>
        public InputAction Bind(Key key, BindingPart part = BindingPart.Whole)
        {
            _bindings.Add(new InputBinding(key, part) { Action = this });
            Map?.Changed();
            return this;
        }

        /// <summary>Adds a pair of keys for an <see cref="InputActionType.Axis"/> action: one each way.</summary>
        public InputAction BindAxis(Key positive, Key negative) => Bind(positive, BindingPart.Positive).Bind(negative, BindingPart.Negative);

        /// <summary>Adds four keys for a <see cref="InputActionType.Vector"/> action: <c>BindKeys(Key.W, Key.S, Key.A, Key.D)</c>.</summary>
        public InputAction BindKeys(Key up, Key down, Key left, Key right) =>
            Bind(up, BindingPart.Up).Bind(down, BindingPart.Down).Bind(left, BindingPart.Left).Bind(right, BindingPart.Right);

        /// <summary>Binds a pad's stick to a <see cref="InputActionType.Vector"/> action, the left one unless <paramref name="right"/>.</summary>
        public InputAction BindStick(bool right = false) => right
            ? BindKeys(Key.GamepadRightStickUp, Key.GamepadRightStickDown, Key.GamepadRightStickLeft, Key.GamepadRightStickRight)
            : BindKeys(Key.GamepadLeftStickUp, Key.GamepadLeftStickDown, Key.GamepadLeftStickLeft, Key.GamepadLeftStickRight);

        /// <summary>Binds a pad's d-pad to a <see cref="InputActionType.Vector"/> action.</summary>
        public InputAction BindDpad() => BindKeys(Key.GamepadDpadUp, Key.GamepadDpadDown, Key.GamepadDpadLeft, Key.GamepadDpadRight);

        /// <summary>The <paramref name="nth"/> binding for <paramref name="part"/> on a device (keyboard and mouse count as one), or null.</summary>
        public InputBinding? BindingFor(bool gamepad, BindingPart part = BindingPart.Whole, int nth = 0)
        {
            foreach (InputBinding binding in _bindings)
            {
                if (binding.Part == part && binding.IsGamepad == gamepad && nth-- == 0) return binding;
            }

            return null;
        }

        /// <summary>Puts back every binding's key as the game gave it.</summary>
        public void ResetBindings()
        {
            foreach (InputBinding binding in _bindings) binding.Reset();
        }

        // ---------------------------------------------------------------- Reading

        /// <summary>Whether any of its bindings is held (for a direction, any way).</summary>
        public bool IsPressed
        {
            get
            {
                foreach (InputBinding binding in _bindings)
                {
                    if (Reads(binding) && InputSystem.Held(binding.Key, Map?.Gamepad)) return true;
                }

                return false;
            }
        }

        /// <summary>Whether one of its bindings was pressed this frame.</summary>
        public bool WasPressed
        {
            get
            {
                foreach (InputBinding binding in _bindings)
                {
                    if (Reads(binding) && InputSystem.Down(binding.Key, Map?.Gamepad)) return true;
                }

                return false;
            }
        }

        /// <summary>Whether it was let go this frame: a binding let go, and none held.</summary>
        public bool WasReleased
        {
            get
            {
                foreach (InputBinding binding in _bindings)
                {
                    if (Reads(binding) && InputSystem.Up(binding.Key, Map?.Gamepad)) return !IsPressed;
                }

                return false;
            }
        }

        /// <summary>
        /// A button's value, 0 to 1 (a trigger part way); an axis's, -1 to 1; a direction's length. Keys are all or nothing.
        /// </summary>
        public float Value => Type switch
        {
            InputActionType.Axis => Strongest(BindingPart.Positive) - Strongest(BindingPart.Negative),
            InputActionType.Vector => Vector.Length(),
            _ => Strongest(BindingPart.Whole)
        };

        /// <summary>
        /// A direction action's value: x right, y up, each -1 to 1 and no longer than 1 together (a stick part way gives
        /// part). An axis action gives its value in x.
        /// </summary>
        public Vector2 Vector
        {
            get
            {
                if (Type == InputActionType.Axis) return new Vector2(Value, 0f);

                var vector = new Vector2(Strongest(BindingPart.Right) - Strongest(BindingPart.Left), Strongest(BindingPart.Up) - Strongest(BindingPart.Down));
                float length = vector.Length();
                return length > 1f ? vector / length : vector;
            }
        }

        private float Strongest(BindingPart part)
        {
            float most = 0f;
            foreach (InputBinding binding in _bindings)
            {
                if (binding.Part == part && Reads(binding)) most = MathF.Max(most, InputSystem.ValueOf(binding.Key, Map?.Gamepad));
            }

            return most;
        }

        /// <summary>Whether its map reads this binding's device at the moment.</summary>
        private bool Reads(InputBinding binding)
        {
            if (Map == null) return true;
            if (!Map.Enabled) return false;
            return binding.IsGamepad ? Map.UsesGamepads : Map.UsesKeyboardAndMouse;
        }

        // ---------------------------------------------------------------- Showing

        /// <summary>
        /// What to press, for a prompt: its bindings on the pad if one's in use (<see cref="InputSystem.UsingGamepad"/>),
        /// else on the keyboard and mouse, named as printed on the pad in use. A whole stick or d-pad shows as one
        /// ("Left Stick"); otherwise names are joined with "/". Empty if it has none there.
        /// </summary>
        public string Shown() => Shown(InputSystem.UsingGamepad, (Map?.Gamepad ?? Gamepad.Current)?.Kind ?? GamepadKind.Other);

        /// <summary>What to press on the pad or on the keyboard and mouse (see <see cref="Shown()"/>).</summary>
        public string Shown(bool gamepad, GamepadKind kind = GamepadKind.Other)
        {
            // Directions read up, left, down, right, so four letters come out as "WASD".
            var keys = _bindings.Where(binding => binding.IsGamepad == gamepad).OrderBy(binding => binding.Part switch
            {
                BindingPart.Left => BindingPart.Down,
                BindingPart.Down => BindingPart.Left,
                var part => part
            }).Select(binding => binding.Key).ToList();
            if (keys.Count == 0) return "";
            if (Type == InputActionType.Vector && keys.Count == 4 && keys.All(key => InputSystem.NameOf(key).Length == 1))
            {
                return string.Concat(keys.Select(key => InputSystem.NameOf(key)));
            }

            var names = new List<string>();
            if (ContainsAll(keys, Key.GamepadLeftStickUp)) names.Add("Left Stick");
            if (ContainsAll(keys, Key.GamepadRightStickUp)) names.Add("Right Stick");
            if (ContainsAll(keys, Key.GamepadDpadUp, dpad: true)) names.Add("D-Pad");
            foreach (Key key in keys)
            {
                if (names.Contains(Whole(key))) continue;
                string name = InputSystem.NameOf(key, kind);
                if (!names.Contains(name)) names.Add(name);
            }

            return string.Join("/", names);
        }

        private static bool ContainsAll(List<Key> keys, Key up, bool dpad = false) => dpad
            ? keys.Contains(Key.GamepadDpadUp) && keys.Contains(Key.GamepadDpadDown) && keys.Contains(Key.GamepadDpadLeft) && keys.Contains(Key.GamepadDpadRight)
            : keys.Contains(up) && keys.Contains(up + 1) && keys.Contains(up + 2) && keys.Contains(up + 3);

        // The whole stick or d-pad a direction belongs to, by the name shown for it.
        private static string Whole(Key key) => key switch
        {
            >= Key.GamepadLeftStickUp and <= Key.GamepadLeftStickRight => "Left Stick",
            >= Key.GamepadRightStickUp and <= Key.GamepadRightStickRight => "Right Stick",
            >= Key.GamepadDpadUp and <= Key.GamepadDpadLeft => "D-Pad",
            _ => ""
        };

        public override string ToString() => $"{Name} ({string.Join(", ", _bindings)})";
    }

    /// <summary>
    /// A set of <see cref="InputAction"/>s read together: one player's controls. It says whether they're read at all
    /// (<see cref="Enabled"/>), from the keyboard and mouse, and from which pad (<see cref="Gamepad"/>: any, or one
    /// player's own for local multiplayer). The player's changed bindings save as text with <see cref="SaveBindings()"/>
    /// and load back with <see cref="LoadBindings"/>.
    /// </summary>
    public sealed class InputActionMap
    {
        private readonly List<InputAction> _actions = new();

        public InputActionMap(string name = "")
        {
            Name = name;
        }

        public string Name { get; }

        public IReadOnlyList<InputAction> Actions => _actions;

        /// <summary>While false, every action in it reads as nothing pressed: a menu can switch the player's controls off.</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>Whether it reads the keyboard and mouse. A second local player on a pad turns it off.</summary>
        public bool UsesKeyboardAndMouse { get; set; } = true;

        /// <summary>Whether it reads gamepads at all.</summary>
        public bool UsesGamepads { get; set; } = true;

        /// <summary>The one pad it reads, for a local player of their own; null reads every pad.</summary>
        public Gamepad? Gamepad { get; set; }

        /// <summary>Goes up whenever a binding changes, so a controls screen knows to redraw or save.</summary>
        public int Version { get; private set; }

        internal void Changed() => Version++;

        /// <summary>Adds an action. Its name must be new to the map.</summary>
        /// <exception cref="ArgumentException">There's already an action of that name.</exception>
        public InputAction Add(string name, InputActionType type = InputActionType.Button)
        {
            if (Find(name) != null) throw new ArgumentException($"There's already an action called \"{name}\" in this map.", nameof(name));

            var action = new InputAction(name, type) { Map = this };
            _actions.Add(action);
            Changed();
            return action;
        }

        /// <summary>The action called <paramref name="name"/> (any case), or null.</summary>
        public InputAction? Find(string name) => _actions.FirstOrDefault(action => string.Equals(action.Name, name, StringComparison.OrdinalIgnoreCase));

        /// <summary>The action called <paramref name="name"/>.</summary>
        /// <exception cref="KeyNotFoundException">There's no action of that name.</exception>
        public InputAction this[string name] => Find(name) ?? throw new KeyNotFoundException($"There's no action called \"{name}\" in this map.");

        /// <summary>
        /// The binding of another action (or another binding of the same one) on <paramref name="key"/>, other than
        /// <paramref name="except"/>: what a rebinding would clash with.
        /// </summary>
        public InputBinding? BindingOn(Key key, InputBinding? except = null)
        {
            foreach (InputAction action in _actions)
            {
                foreach (InputBinding binding in action.Bindings)
                {
                    if (binding != except && binding.Key == key) return binding;
                }
            }

            return null;
        }

        /// <summary>Puts back every key as the game gave it.</summary>
        public void ResetBindings()
        {
            foreach (InputAction action in _actions) action.ResetBindings();
        }

        /// <summary>
        /// The bindings the player has changed, as JSON text to keep in their settings: only changed ones, so bindings
        /// the game changes later still reach players who left them alone.
        /// </summary>
        public string SaveBindings()
        {
            var changed = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (InputAction action in _actions)
            {
                for (int i = 0; i < action.Bindings.Count; i++)
                {
                    if (action.Bindings[i].IsChanged) changed[$"{action.Name}/{i}"] = action.Bindings[i].Key.ToString();
                }
            }

            return JsonSerializer.Serialize(changed);
        }

        /// <summary>Writes <see cref="SaveBindings()"/> to a file.</summary>
        public void SaveBindings(string path)
        {
            string? folder = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
            File.WriteAllText(path, SaveBindings());
        }

        /// <summary>
        /// Puts back bindings saved by <see cref="SaveBindings()"/>, from the game's own first: anything not in the text
        /// keeps the game's key. Actions or keys it no longer knows are skipped. Returns false if the text couldn't be read.
        /// </summary>
        public bool LoadBindings(string json)
        {
            ResetBindings();
            if (string.IsNullOrWhiteSpace(json)) return true;

            Dictionary<string, string>? saved;
            try
            {
                saved = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
            }
            catch (JsonException)
            {
                return false;
            }

            foreach ((string where, string keyName) in saved ?? new())
            {
                int slash = where.LastIndexOf('/');
                if (slash < 0 || !int.TryParse(where[(slash + 1)..], out int index)) continue;
                if (Find(where[..slash]) is not { } action || index < 0 || index >= action.Bindings.Count) continue;
                if (Enum.TryParse(keyName, out Key key) && Enum.IsDefined(key)) action.Bindings[index].Key = key;
            }

            return true;
        }

        /// <summary>Reads bindings written by <see cref="SaveBindings(string)"/>; with no file there, the game's own.</summary>
        public bool LoadBindingsFrom(string path)
        {
            try
            {
                return LoadBindings(File.Exists(path) ? File.ReadAllText(path) : "");
            }
            catch (IOException)
            {
                return false;
            }
        }
    }
}
