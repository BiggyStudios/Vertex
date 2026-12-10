using System.Numerics;

using Vertex.Input;
using Vertex.UI;

namespace Vertex.Tests
{
    public class GamepadTests : EngineTest
    {
        [Fact]
        public void A_pads_buttons_sticks_and_triggers_read_as_keys_and_drive_the_axes_without_easing()
        {
            var loop = new GameLoop(new EmptyGame());
            loop.Load();
            RunFrames(loop, 1, 0.1);
            Gamepad pad = SimulatedInput.ConnectGamepad();

            SimulatedInput.PressGamepadButton(pad, GamepadButton.South);
            Assert.True(pad.GetButtonDown(GamepadButton.South));
            Assert.True(InputSystem.GetKeyDown(Key.GamepadSouth));
            Assert.True(InputSystem.GetButtonDown("Jump"));
            Assert.Equal(InputDevice.Gamepad, InputSystem.LastDevice);
            RunFrames(loop, 1, 0.1);
            Assert.False(InputSystem.GetKeyDown(Key.GamepadSouth));
            Assert.True(InputSystem.GetKey(Key.GamepadSouth));
            SimulatedInput.ReleaseGamepadButton(pad, GamepadButton.South);
            Assert.True(InputSystem.GetKeyUp(Key.GamepadSouth));

            // A stick within its dead zone is still; past it, it rises from 0 and reaches the axis at once.
            SimulatedInput.MoveGamepadStick(pad, right: false, new Vector2(0.1f, 0.05f));
            Assert.Equal(Vector2.Zero, pad.LeftStick);
            SimulatedInput.MoveGamepadStick(pad, right: false, new Vector2(0.59f, 0f));
            Assert.Equal(0.5f, pad.LeftStick.X, 0.001f);
            Assert.Equal(0.5f, InputSystem.GetKeyValue(Key.GamepadLeftStickRight), 0.001f);
            SimulatedInput.MoveGamepadStick(pad, right: false, new Vector2(0.4f, 0f));
            Assert.False(InputSystem.GetKey(Key.GamepadLeftStickRight));
            SimulatedInput.MoveGamepadStick(pad, right: false, new Vector2(0.59f, 0f));
            Assert.Equal(0.5f, InputSystem.GetAxisRaw("Horizontal"), 0.001f);
            Assert.Equal(0.5f, InputSystem.GetAxis("Horizontal"), 0.001f);

            // Keys still ease, and the further of the two wins.
            SimulatedInput.MoveGamepadStick(pad, right: false, Vector2.Zero);
            RunFrames(loop, 1, 0.1);
            InputSystem.PressKey(Key.A);
            Assert.Equal(-0.3f, InputSystem.GetAxis("Horizontal"), 0.001f);
            Assert.Equal(InputDevice.Keyboard, InputSystem.LastDevice);

            // A trigger part way reads part way, and is held as a button past halfway.
            SimulatedInput.PullGamepadTrigger(pad, right: true, 0.3f);
            Assert.InRange(pad.RightTrigger, 0.25f, 0.26f);
            Assert.False(InputSystem.GetButton("Fire1"));
            SimulatedInput.PullGamepadTrigger(pad, right: true, 0.9f);
            Assert.True(InputSystem.GetButtonDown("Fire1"));

            // Muted, a pad reads as nothing too.
            InputSystem.Muted = true;
            Assert.False(InputSystem.GetKey(Key.GamepadRightTrigger));
            Assert.Equal(0f, pad.RightTrigger);
        }

        [Fact]
        public void Each_pad_keeps_its_players_number_and_gets_it_back_when_plugged_in_again()
        {
            var connected = new List<Gamepad>();
            var disconnected = new List<Gamepad>();
            Gamepad.Connected += connected.Add;
            Gamepad.Disconnected += disconnected.Add;
            try
            {
                Gamepad first = SimulatedInput.ConnectGamepad("Xbox Controller", id: "a");
                Gamepad second = SimulatedInput.ConnectGamepad("PS5 Controller", GamepadKind.PlayStation, id: "b");
                Assert.Equal([0, 1], Gamepad.All.Select(pad => pad.Index));
                Assert.Same(second, Gamepad.ForPlayer(1));
                Assert.Same(first, Gamepad.Current);

                SimulatedInput.PressGamepadButton(second, GamepadButton.East);
                Assert.Same(second, Gamepad.Current);

                SimulatedInput.DisconnectGamepad(first);
                Assert.Single(Gamepad.All);
                Assert.Null(Gamepad.ForPlayer(0));
                Assert.Same(first, disconnected.Single());

                // Back in, it's player 1's pad again; a new pad takes the next free number.
                Gamepad again = SimulatedInput.ConnectGamepad("Xbox Controller", id: "a");
                Assert.Equal(0, again.Index);
                Gamepad third = SimulatedInput.ConnectGamepad("Pro Controller", id: "c");
                Assert.Equal(2, third.Index);
                Assert.Equal(4, connected.Count);

                // Reading from one pad doesn't see another's buttons.
                Assert.True(InputSystem.Held(Key.GamepadEast, second));
                Assert.False(InputSystem.Held(Key.GamepadEast, third));
                Assert.True(InputSystem.GetKey(Key.GamepadEast));
            }
            finally
            {
                Gamepad.Connected -= connected.Add;
                Gamepad.Disconnected -= disconnected.Add;
            }
        }

        [Fact]
        public void Pads_say_who_made_them_and_their_buttons_are_named_as_printed()
        {
            Assert.Equal(GamepadKind.PlayStation, Gamepad.KindOf("Wireless Controller", "030000004c050000e60c000000000000"));
            Assert.Equal(GamepadKind.PlayStation, Gamepad.KindOf("PS4 Controller", ""));
            Assert.Equal(GamepadKind.Switch, Gamepad.KindOf("Nintendo Switch Pro Controller", ""));
            Assert.Equal(GamepadKind.Xbox, Gamepad.KindOf("Controller", "030000005e0400008e02000000000000"));
            Assert.Equal(GamepadKind.Other, Gamepad.KindOf("Some Pad", "03000000aaaa0000bbbb000000000000"));

            Assert.Equal("A", InputSystem.NameOf(Key.GamepadSouth));
            Assert.Equal("Cross", InputSystem.NameOf(Key.GamepadSouth, GamepadKind.PlayStation));
            Assert.Equal("B", InputSystem.NameOf(Key.GamepadSouth, GamepadKind.Switch));
            Assert.Equal("ZR", InputSystem.NameOf(Key.GamepadRightTrigger, GamepadKind.Switch));
            Assert.Equal("Left Mouse", InputSystem.NameOf(Key.MouseLeft));
            Assert.Equal("1", InputSystem.NameOf(Key.Number1));
            Assert.Equal("Left Shift", InputSystem.NameOf(Key.ShiftLeft));
            Assert.Equal(InputDevice.Gamepad, InputSystem.DeviceOf(Key.GamepadLeftStickUp));
            Assert.Equal(InputDevice.Mouse, InputSystem.DeviceOf(Key.MouseRight));
        }

        [Fact]
        public void A_rumble_runs_for_its_time_and_a_weaker_one_doesnt_cut_a_stronger_short()
        {
            var loop = new GameLoop(new EmptyGame());
            loop.Load();
            Gamepad pad = SimulatedInput.ConnectGamepad();
            Assert.True(pad.CanRumble);

            pad.Rumble(0.8f, 0.4f, 0.5f);
            Assert.Equal((0.8f, 0.4f), pad.RumbleNow);
            pad.Rumble(0.2f, 0.1f, 2f);
            Assert.Equal((0.8f, 0.4f), pad.RumbleNow);

            RunFrames(loop, 4, 0.2);
            Assert.Equal(0f, pad.RumbleNow.Low);

            Gamepad.RumbleStrength = 0.5f;
            pad.Rumble(1f, 1f, 1f);
            Assert.Equal((0.5f, 0.5f), pad.RumbleNow);
            pad.StopRumble();
            Assert.Equal((0f, 0f), pad.RumbleNow);
        }

        private static InputActionMap Controls()
        {
            var controls = new InputActionMap("Player");
            controls.Add("Jump").Bind(Key.Space).Bind(Key.GamepadSouth);
            controls.Add("Fire").Bind(Key.MouseLeft).Bind(Key.GamepadRightTrigger);
            controls.Add("Use").Bind(Key.F).Bind(Key.GamepadWest);
            controls.Add("Move", InputActionType.Vector).BindKeys(Key.W, Key.S, Key.A, Key.D).BindStick();
            controls.Add("Zoom", InputActionType.Axis).BindAxis(Key.E, Key.Q).BindAxis(Key.GamepadDpadUp, Key.GamepadDpadDown);
            return controls;
        }

        [Fact]
        public void Actions_read_their_keys_mouse_and_pad_and_a_map_can_keep_to_one_pad()
        {
            InputActionMap controls = Controls();
            Gamepad pad = SimulatedInput.ConnectGamepad();

            InputSystem.PressKey(Key.Space);
            Assert.True(controls["Jump"].WasPressed);
            Assert.True(controls["jump"].IsPressed);
            InputSystem.EndFrame();
            SimulatedInput.PressGamepadButton(pad, GamepadButton.South);
            InputSystem.ReleaseKey(Key.Space);
            Assert.False(controls["Jump"].WasReleased);
            SimulatedInput.ReleaseGamepadButton(pad, GamepadButton.South);
            Assert.True(controls["Jump"].WasReleased);

            // A trigger gives part of a button's value; a direction comes from keys and the stick together, no longer than 1.
            SimulatedInput.PullGamepadTrigger(pad, right: true, 0.6f);
            Assert.Equal(0.574f, controls["Fire"].Value, 0.001f);
            Assert.True(controls["Fire"].IsPressed);
            InputSystem.PressKey(Key.W);
            InputSystem.PressKey(Key.D);
            Assert.Equal(1f, controls["Move"].Vector.Length(), 0.001f);
            InputSystem.ReleaseKey(Key.W);
            InputSystem.ReleaseKey(Key.D);
            SimulatedInput.MoveGamepadStick(pad, right: false, new Vector2(-0.59f, 0f));
            Assert.Equal(-0.5f, controls["Move"].Vector.X, 0.001f);
            InputSystem.PressKey(Key.Q);
            Assert.Equal(-1f, controls["Zoom"].Value);

            // Kept to another pad, this one's stick does nothing; without the keyboard, Q does nothing.
            Gamepad other = SimulatedInput.ConnectGamepad(id: "other");
            controls.Gamepad = other;
            Assert.Equal(Vector2.Zero, controls["Move"].Vector);
            controls.UsesKeyboardAndMouse = false;
            Assert.Equal(0f, controls["Zoom"].Value);
            SimulatedInput.PressGamepadButton(other, GamepadButton.DpadUp);
            Assert.Equal(1f, controls["Zoom"].Value);

            controls.Enabled = false;
            Assert.Equal(0f, controls["Zoom"].Value);
            Assert.Throws<KeyNotFoundException>(() => controls["Nothing"]);
            Assert.Throws<ArgumentException>(() => controls.Add("Jump"));
        }

        [Fact]
        public void Prompts_show_what_to_press_on_the_device_in_use_as_printed_on_the_pad()
        {
            InputActionMap controls = Controls();
            Assert.Equal("Space", controls["Jump"].Shown());
            Assert.Equal("WASD", controls["Move"].Shown());

            Gamepad pad = SimulatedInput.ConnectGamepad("DualSense", GamepadKind.PlayStation);
            SimulatedInput.PressGamepadButton(pad, GamepadButton.South);
            Assert.True(InputSystem.UsingGamepad);
            Assert.Equal("Cross", controls["Jump"].Shown());
            Assert.Equal("Left Stick", controls["Move"].Shown());
            Assert.Equal("R2", controls["Fire"].Shown());
            Assert.Equal("Left Mouse", controls["Fire"].Shown(gamepad: false));
        }

        [Fact]
        public void Rebinding_takes_the_next_press_hides_it_from_the_game_and_swaps_a_clash()
        {
            var loop = new GameLoop(new EmptyGame());
            loop.Load();
            InputActionMap controls = Controls();
            InputBinding jump = controls["Jump"].BindingFor(gamepad: false)!;

            // Escape cancels and leaves it as it was.
            InputRebinding cancelled = InputRebinding.Start(jump);
            InputSystem.PressKey(Key.Escape);
            RunFrames(loop, 1);
            Assert.True(cancelled.WasCancelled);
            Assert.Null(InputRebinding.Current);
            Assert.Equal(Key.Space, jump.Key);

            // A pad press is ignored while rebinding a key; the next key is taken, and the game doesn't see it.
            InputRebinding rebinding = InputRebinding.Start(jump);
            Gamepad pad = SimulatedInput.ConnectGamepad();
            SimulatedInput.PressGamepadButton(pad, GamepadButton.North);
            RunFrames(loop, 1);
            Assert.True(rebinding.IsWaiting);
            InputSystem.PressKey(Key.G);
            bool seen = true;
            loop = new GameLoop(new SeeKey(Key.G, down => seen = down));
            loop.Load();
            RunFrames(loop, 1);
            Assert.False(seen);
            Assert.Equal(Key.G, rebinding.Picked);
            Assert.Equal(Key.G, jump.Key);
            Assert.True(jump.IsChanged);

            // Use's F onto Jump: Use takes Jump's old G.
            InputRebinding.Start(jump);
            InputSystem.PressKey(Key.F);
            RunFrames(loop, 1);
            Assert.Equal(Key.F, jump.Key);
            Assert.Equal(Key.G, controls["Use"].BindingFor(gamepad: false)!.Key);

            // A pad binding takes pad presses only, a stick direction included.
            InputBinding padFire = controls["Fire"].BindingFor(gamepad: true)!;
            InputRebinding.Start(padFire);
            InputSystem.PressKey(Key.H);
            SimulatedInput.PressGamepadButton(pad, GamepadButton.RightShoulder);
            RunFrames(loop, 1);
            Assert.Equal(Key.GamepadRightShoulder, padFire.Key);

            // Saved, only what changed; loaded into a fresh map, the same keys; bad text leaves the game's own.
            string saved = controls.SaveBindings();
            Assert.DoesNotContain("Space", saved);
            Assert.DoesNotContain("Move", saved);
            InputActionMap fresh = Controls();
            Assert.True(fresh.LoadBindings(saved));
            Assert.Equal(Key.F, fresh["Jump"].Bindings[0].Key);
            Assert.Equal(Key.G, fresh["Use"].Bindings[0].Key);
            Assert.Equal(Key.GamepadRightShoulder, fresh["Fire"].Bindings[1].Key);
            Assert.False(fresh.LoadBindings("not json"));
            Assert.True(fresh.LoadBindings("{\"Nothing/0\":\"F\",\"Jump/9\":\"F\",\"Use/0\":\"NoSuchKey\"}"));
            Assert.Equal(Key.Space, fresh["Jump"].Bindings[0].Key);

            int version = controls.Version;
            controls.ResetBindings();
            Assert.True(controls.Version > version);
            Assert.Equal(Key.Space, jump.Key);
        }

        [Fact]
        public void A_pad_can_steer_the_pointer_without_it_counting_as_the_mouse()
        {
            Gamepad pad = SimulatedInput.ConnectGamepad();
            InputSystem.MoveMouse(new Vector2(100f, 100f));
            SimulatedInput.PressGamepadButton(pad, GamepadButton.South);
            InputSystem.EndFrame();

            InputSystem.MoveCursorTo(new Vector2(300f, 200f));
            Assert.Equal(new Vector2(300f, 200f), InputSystem.MousePosition);
            Assert.Equal(Vector2.Zero, InputSystem.MouseDelta);

            // The system's own move event that follows is no move at all.
            InputSystem.MoveMouse(new Vector2(300f, 200f));
            Assert.Equal(Vector2.Zero, InputSystem.MouseDelta);
            Assert.True(InputSystem.UsingGamepad);

            InputSystem.CursorLocked = true;
            InputSystem.MoveCursorTo(new Vector2(10f, 10f));
            Assert.Equal(new Vector2(300f, 200f), InputSystem.MousePosition);
        }

        [Fact]
        public void Every_pad_control_key_and_mouse_button_has_an_icon_on_every_kind_of_pad()
        {
            Key[] keys = [.. Enumerable.Range((int)Key.GamepadSouth, Gamepad.ButtonCount).Select(i => (Key)i), Key.MouseLeft, Key.MouseRight, Key.MouseMiddle, Key.MouseBack, Key.F, Key.Space, Key.ShiftLeft];
            foreach (GamepadKind kind in Enum.GetValues<GamepadKind>())
            {
                foreach (Key key in keys)
                {
                    Canvas.BeginFrame(1280, 720, 720);
                    float width = GamepadIcons.Draw(key, kind, new Vector2(10f, 10f), 30f, Color.White, new Color(0f, 0f, 0f, 0.5f));
                    Canvas.EndFrame();
                    Assert.Equal(GamepadIcons.Width(key, kind, 30f), width);
                    Assert.True(width >= 20f, $"{key} on a {kind} pad is {width} wide");
                    Assert.True(Canvas.ReadyQuads.Count >= 2, $"{key} on a {kind} pad drew {Canvas.ReadyQuads.Count} pieces");
                }
            }

            // A long key's cap grows to fit its name; bumpers are wider than face buttons.
            Assert.True(GamepadIcons.Width(Key.ShiftLeft, GamepadKind.Other, 30f) > GamepadIcons.Width(Key.F, GamepadKind.Other, 30f));
            Assert.True(GamepadIcons.Width(Key.GamepadLeftShoulder, GamepadKind.Xbox, 30f) > GamepadIcons.Width(Key.GamepadSouth, GamepadKind.Xbox, 30f));

            // An action shows its keys on the device in use: WASD as four caps, the stick as one.
            var move = new InputAction("Move", InputActionType.Vector).BindKeys(Key.W, Key.S, Key.A, Key.D).BindStick();
            Assert.Equal(4f * 30f + 3f * 30f * 0.18f, GamepadIcons.ActionWidth(move, 30f), 0.01f);
            Gamepad pad = SimulatedInput.ConnectGamepad();
            SimulatedInput.PressGamepadButton(pad, GamepadButton.South);
            Assert.Equal(30f, GamepadIcons.ActionWidth(move, 30f));
            Canvas.BeginFrame(1280, 720, 720);
            Assert.Equal(30f, GamepadIcons.DrawAction(move, Vector2.Zero, 30f, Color.White));
            Canvas.EndFrame();
        }

        private sealed class SeeKey(Key key, Action<bool> seen) : Game
        {
            public override void Update() => seen(InputSystem.GetKeyDown(key));
        }
    }
}
