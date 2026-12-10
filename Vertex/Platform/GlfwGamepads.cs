using System.Numerics;

using Silk.NET.GLFW;

using Vertex.Input;

namespace Vertex.Platform
{
    /// <summary>
    /// Reads gamepads through GLFW, which Silk's windows run on: on every system, with the layouts of SDL's controller
    /// database built into GLFW (a <c>gamecontrollerdb.txt</c> in the game's Assets adds more). On Windows, Xbox pads are
    /// left to <see cref="XInputPads"/>, which can rumble them. Other pads rumble through an <see cref="IPadRumble"/>: evdev on Linux,
    /// HID for PlayStation and Switch pads on Windows, the GameController framework on Mac.
    /// </summary>
    internal sealed class GlfwGamepads : IGamepadSource
    {
        // GLFW's ids start "xinput" for pads it reads through XInput.
        private const string XInputId = "78696e707574";

        private const int Joysticks = 16;

        private readonly Glfw _glfw = Glfw.GetApi();
        private readonly Gamepad?[] _pads = new Gamepad?[Joysticks];
        private readonly IPadRumble?[] _rumble = new IPadRumble?[Joysticks];
        private readonly bool _skipXInput;

        public GlfwGamepads(bool skipXInput)
        {
            _skipXInput = skipXInput;
            LoadMappings();
        }

        /// <summary>More pad layouts, from SDL's gamecontrollerdb.txt in the game's Assets, if it has one.</summary>
        private void LoadMappings()
        {
            try
            {
                string path = Application.AssetPath("gamecontrollerdb.txt");
                if (AssetFiles.Exists(path) && !_glfw.UpdateGamepadMappings(AssetFiles.ReadAllText(path))) Log.Warning("Some of gamecontrollerdb.txt's pad layouts couldn't be read.");
            }
            catch (Exception exception)
            {
                Log.Warning($"Couldn't read gamecontrollerdb.txt: {exception.Message}");
            }
        }

        public void Poll()
        {
            for (int id = 0; id < Joysticks; id++)
            {
                Gamepad? pad = _pads[id];
                if (!IsPad(id, pad != null, out GamepadState state))
                {
                    if (pad != null) Forget(id, pad);
                    continue;
                }

                if (pad == null)
                {
                    string guid = _glfw.GetJoystickGUID(id) ?? "";
                    string name = _glfw.GetGamepadName(id) ?? _glfw.GetJoystickName(id) ?? "Gamepad";
                    _rumble[id] = FindRumble(id, guid);
                    pad = _pads[id] = Gamepad.Connect(name, guid, this, id);
                    Log.Info($"Gamepad connected: {pad}{(pad.CanRumble ? ", can rumble" : "")}.");
                }

                Feed(pad, state);
                _rumble[id]?.Poll();
            }
        }

        /// <summary>What can shake this pad on this system, if anything can.</summary>
        private IPadRumble? FindRumble(int id, string guid)
        {
            if (OperatingSystem.IsLinux()) return LinuxRumble.Find(guid, _rumble);
            if (OperatingSystem.IsWindows()) return HidRumble.Find(guid, _rumble);
            if (OperatingSystem.IsMacOS()) return MacRumble.For(_glfw.GetJoystickName(id) ?? "", guid);
            return null;
        }

        private unsafe bool IsPad(int id, bool known, out GamepadState state)
        {
            state = default;
            if (!_glfw.JoystickPresent(id) || !_glfw.JoystickIsGamepad(id)) return false;
            if (!known && _skipXInput && (_glfw.GetJoystickGUID(id) ?? "").StartsWith(XInputId, StringComparison.Ordinal)) return false;
            return _glfw.GetGamepadState(id, out state);
        }

        private static unsafe void Feed(Gamepad pad, GamepadState state)
        {
            for (int i = 0; i < Gamepad.PhysicalButtons; i++) pad.Buttons[i] = state.Buttons[i] != 0;

            // GLFW's sticks have down positive, and its triggers rest at -1.
            pad.RawLeft = new Vector2(state.Axes[0], -state.Axes[1]);
            pad.RawRight = new Vector2(state.Axes[2], -state.Axes[3]);
            pad.RawLeftTrigger = (state.Axes[4] + 1f) * 0.5f;
            pad.RawRightTrigger = (state.Axes[5] + 1f) * 0.5f;
            pad.Refresh();
        }

        private void Forget(int id, Gamepad pad)
        {
            Gamepad.Disconnect(pad);
            _pads[id] = null;
            _rumble[id]?.Dispose();
            _rumble[id] = null;
            Log.Info($"Gamepad disconnected: {pad}.");
        }

        public bool CanRumble(Gamepad pad) => pad.Handle is int id && _rumble[id] is { Ready: true };

        public void Rumble(Gamepad pad, float low, float high)
        {
            if (pad.Handle is int id) _rumble[id]?.Set(low, high);
        }
    }
}
