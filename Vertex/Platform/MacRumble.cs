using System.Runtime.InteropServices;

using Vertex.Input;

namespace Vertex.Platform
{
    /// <summary>
    /// Rumbles pads on a Mac through Apple's GameController framework (macOS 11 and later), as GLFW reads pads through
    /// IOKit, which can't rumble them. GLFW's pad is matched to one of the framework's controllers by its device name, else by maker
    /// (the framework finds controllers a moment after they connect, so it keeps looking until one turns up). Each
    /// controller gets Core Haptics engines: one for each grip where it has them (the heavy motor on the left, the light
    /// one on the right, as Xbox and PlayStation pads have them), else one for the whole pad, each playing an endless
    /// buzz whose strength is changed as the rumble does. Spoken to through the Objective-C runtime, so nothing extra is
    /// needed to build for a Mac.
    /// </summary>
    internal sealed unsafe class MacRumble : IPadRumble
    {
        private const double LookEverySeconds = 0.5;

        private static bool _loaded, _broken;
        private static nint _send, _getClass, _selector, _poolPush, _poolPop;
        private static nint _controllerClass, _eventClass, _eventParameterClass, _dynamicParameterClass, _patternClass, _arrayClass;
        private static nint _whole, _leftGrip, _rightGrip, _continuous, _intensity, _intensityControl;
        private static float _forever;
        private static readonly HashSet<nint> _claimed = new();

        private readonly string _name;
        private readonly GamepadKind _kind;
        private nint _controller;
        private Motor? _heavy, _light;
        private double _lookAt;

        private MacRumble(string name, string guid)
        {
            _name = name;
            _kind = Gamepad.KindOf(name, guid);
        }

        /// <summary>A rumble for GLFW's pad called <paramref name="name"/>, which finds its controller when it can. Null where the framework isn't there.</summary>
        public static MacRumble? For(string name, string guid) => Load() ? new MacRumble(name, guid) : null;

        public bool Ready => Found();

        public void Set(float low, float high)
        {
            if (!Found()) return;

            nint pool = Pool();
            try
            {
                if (_light == null)
                {
                    // One engine for the whole pad: the stronger of the two.
                    _heavy?.Set(MathF.Max(low, high));
                }
                else
                {
                    _heavy?.Set(low);
                    _light.Set(high);
                }
            }
            finally
            {
                Unpool(pool);
            }
        }

        /// <summary>Whether it has its controller, looking for it now and then until it does.</summary>
        private bool Found()
        {
            if (_controller != 0) return true;
            if (_broken) return false;

            double now = Environment.TickCount64 / 1000.0;
            if (now < _lookAt) return false;
            _lookAt = now + LookEverySeconds;

            nint pool = Pool();
            try
            {
                nint controller = Match();
                if (controller == 0) return false;

                nint haptics = Send(controller, "haptics");
                bool grips = Flag(Send(haptics, "supportedLocalities"), "containsObject:", _leftGrip) != 0
                    && Flag(Send(haptics, "supportedLocalities"), "containsObject:", _rightGrip) != 0;
                _heavy = Motor.Make(haptics, grips ? _leftGrip : _whole);
                _light = grips ? Motor.Make(haptics, _rightGrip) : null;
                if (_heavy == null) return false;

                _controller = Send(controller, "retain");
                _claimed.Add(controller);
                Log.Info($"Gamepad {_name} rumbles through the GameController framework{(grips ? ", each grip on its own" : "")}.");
                return true;
            }
            catch (Exception exception)
            {
                Log.Warning($"Couldn't set up rumble for {_name}: {exception.Message}");
                _broken = true;
                return false;
            }
            finally
            {
                Unpool(pool);
            }
        }

        /// <summary>The framework's controller that's this pad: unclaimed, with haptics, and the same name, else the same maker, else the only one.</summary>
        private nint Match()
        {
            nint list = Send(_controllerClass, "controllers");
            ulong count = Count(list, "count");
            nint sameKind = 0, only = 0;
            int candidates = 0;
            for (ulong i = 0; i < count; i++)
            {
                nint controller = Send(list, "objectAtIndex:", (nint)i);
                if (_claimed.Contains(controller) || Flag(controller, "respondsToSelector:", Selector("haptics")) == 0 || Send(controller, "haptics") == 0) continue;

                string vendor = Text(Send(controller, "vendorName"));
                string category = Flag(controller, "respondsToSelector:", Selector("productCategory")) != 0 ? Text(Send(controller, "productCategory")) : "";
                if (string.Equals(vendor, _name, StringComparison.OrdinalIgnoreCase)) return controller;

                candidates++;
                only = controller;
                if (sameKind == 0 && _kind != GamepadKind.Other && Gamepad.KindOf($"{vendor} {category}", "") == _kind) sameKind = controller;
            }

            return sameKind != 0 ? sameKind : candidates == 1 && _kind == GamepadKind.Other ? only : 0;
        }

        public void Dispose()
        {
            if (_controller == 0) return;

            nint pool = Pool();
            try
            {
                _heavy?.Dispose();
                _light?.Dispose();
                _claimed.Remove(_controller);
                Send(_controller, "release");
            }
            finally
            {
                Unpool(pool);
            }

            _controller = 0;
            _heavy = _light = null;
        }

        /// <summary>One Core Haptics engine and the endless buzz it plays, started and stopped and turned up and down.</summary>
        private sealed class Motor : IDisposable
        {
            private readonly nint _engine, _player;
            private bool _playing;
            private float _strength;

            private Motor(nint engine, nint player)
            {
                _engine = engine;
                _player = player;
            }

            public static Motor? Make(nint haptics, nint locality)
            {
                nint engine = Send(haptics, "createEngineWithLocality:", locality);
                if (engine == 0) return null;
                engine = Send(engine, "retain");

                nint error = 0;
                if (Flag(engine, "startAndReturnError:", (nint)(&error)) == 0)
                {
                    Send(engine, "release");
                    return null;
                }

                // A buzz at full strength that goes on until stopped; its strength is turned down by a dynamic parameter.
                nint strength = Send(Send(_eventParameterClass, "alloc"), "initWithParameterID:value:", _intensity, 1f);
                nint parameters = Send(_arrayClass, "arrayWithObject:", strength);
                nint buzz = ((delegate* unmanaged<nint, nint, nint, nint, double, double, nint>)_send)(
                    Send(_eventClass, "alloc"), Selector("initWithEventType:parameters:relativeTime:duration:"), _continuous, parameters, 0.0, _forever);
                nint pattern = ((delegate* unmanaged<nint, nint, nint, nint, nint*, nint>)_send)(
                    Send(_patternClass, "alloc"), Selector("initWithEvents:parameters:error:"), Send(_arrayClass, "arrayWithObject:", buzz), Send(_arrayClass, "array"), &error);
                Send(strength, "release");
                Send(buzz, "release");
                if (pattern == 0)
                {
                    Send(engine, "release");
                    return null;
                }

                nint player = ((delegate* unmanaged<nint, nint, nint, nint*, nint>)_send)(engine, Selector("createPlayerWithPattern:error:"), pattern, &error);
                Send(pattern, "release");
                if (player == 0)
                {
                    Send(engine, "release");
                    return null;
                }

                return new Motor(engine, Send(player, "retain"));
            }

            public void Set(float strength)
            {
                if (strength == _strength && _playing == strength > 0f) return;
                _strength = strength;

                if (strength <= 0f)
                {
                    if (_playing) Timed(_player, "stopAtTime:error:");
                    _playing = false;
                    return;
                }

                // A parameter sent before the player starts would be lost, so it's sent after.
                if (!_playing)
                {
                    // The engine stops when the game's in the background: started again if so.
                    if (!Timed(_player, "startAtTime:error:"))
                    {
                        nint error = 0;
                        Flag(_engine, "startAndReturnError:", (nint)(&error));
                        if (!Timed(_player, "startAtTime:error:")) return;
                    }

                    _playing = true;
                }

                nint control = ((delegate* unmanaged<nint, nint, nint, float, double, nint>)_send)(
                    Send(_dynamicParameterClass, "alloc"), Selector("initWithParameterID:value:relativeTime:"), _intensityControl, strength, 0.0);
                nint controls = Send(_arrayClass, "arrayWithObject:", control);
                nint sendError = 0;
                ((delegate* unmanaged<nint, nint, nint, double, nint*, byte>)_send)(_player, Selector("sendParameters:atTime:error:"), controls, 0.0, &sendError);
                Send(control, "release");
            }

            private static bool Timed(nint player, string selector)
            {
                nint error = 0;
                return ((delegate* unmanaged<nint, nint, double, nint*, byte>)_send)(player, Selector(selector), 0.0, &error) != 0;
            }

            public void Dispose()
            {
                if (_playing) Timed(_player, "stopAtTime:error:");
                Send(_player, "release");
                ((delegate* unmanaged<nint, nint, nint, void>)_send)(_engine, Selector("stopWithCompletionHandler:"), 0);
                Send(_engine, "release");
            }
        }

        // ---------------------------------------------------------------- The Objective-C runtime

        /// <summary>Loads the runtime, the frameworks and the names used, once. False on other systems, or before macOS 11.</summary>
        private static bool Load()
        {
            if (_loaded) return !_broken;
            _loaded = true;
            _broken = true;
            if (!OperatingSystem.IsMacOSVersionAtLeast(11)) return false;

            try
            {
                nint objc = NativeLibrary.Load("/usr/lib/libobjc.A.dylib");
                _send = NativeLibrary.GetExport(objc, "objc_msgSend");
                _getClass = NativeLibrary.GetExport(objc, "objc_getClass");
                _selector = NativeLibrary.GetExport(objc, "sel_registerName");
                _poolPush = NativeLibrary.GetExport(objc, "objc_autoreleasePoolPush");
                _poolPop = NativeLibrary.GetExport(objc, "objc_autoreleasePoolPop");
                NativeLibrary.Load("/System/Library/Frameworks/Foundation.framework/Foundation");
                nint controllers = NativeLibrary.Load("/System/Library/Frameworks/GameController.framework/GameController");
                nint haptics = NativeLibrary.Load("/System/Library/Frameworks/CoreHaptics.framework/CoreHaptics");

                _controllerClass = Class("GCController");
                _eventClass = Class("CHHapticEvent");
                _eventParameterClass = Class("CHHapticEventParameter");
                _dynamicParameterClass = Class("CHHapticDynamicParameter");
                _patternClass = Class("CHHapticPattern");
                _arrayClass = Class("NSArray");

                _whole = *(nint*)NativeLibrary.GetExport(controllers, "GCHapticsLocalityDefault");
                _leftGrip = *(nint*)NativeLibrary.GetExport(controllers, "GCHapticsLocalityLeftHandle");
                _rightGrip = *(nint*)NativeLibrary.GetExport(controllers, "GCHapticsLocalityRightHandle");
                _forever = *(float*)NativeLibrary.GetExport(controllers, "GCHapticDurationInfinite");
                _continuous = *(nint*)NativeLibrary.GetExport(haptics, "CHHapticEventTypeHapticContinuous");
                _intensity = *(nint*)NativeLibrary.GetExport(haptics, "CHHapticEventParameterIDHapticIntensity");
                _intensityControl = *(nint*)NativeLibrary.GetExport(haptics, "CHHapticDynamicParameterIDHapticIntensityControl");

                _broken = _controllerClass == 0 || _eventClass == 0 || _patternClass == 0;
            }
            catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                Log.Warning($"Pads can't rumble: the GameController framework couldn't be loaded ({exception.Message}).");
            }

            return !_broken;
        }

        private static nint Class(string name)
        {
            nint text = Marshal.StringToCoTaskMemUTF8(name);
            try
            {
                return ((delegate* unmanaged<nint, nint>)_getClass)(text);
            }
            finally
            {
                Marshal.FreeCoTaskMem(text);
            }
        }

        private static readonly Dictionary<string, nint> _selectors = new();

        private static nint Selector(string name)
        {
            if (_selectors.TryGetValue(name, out nint selector)) return selector;

            nint text = Marshal.StringToCoTaskMemUTF8(name);
            try
            {
                return _selectors[name] = ((delegate* unmanaged<nint, nint>)_selector)(text);
            }
            finally
            {
                Marshal.FreeCoTaskMem(text);
            }
        }

        private static nint Send(nint target, string selector) =>
            target == 0 ? 0 : ((delegate* unmanaged<nint, nint, nint>)_send)(target, Selector(selector));

        private static nint Send(nint target, string selector, nint argument) =>
            target == 0 ? 0 : ((delegate* unmanaged<nint, nint, nint, nint>)_send)(target, Selector(selector), argument);

        private static nint Send(nint target, string selector, nint argument, float value) =>
            target == 0 ? 0 : ((delegate* unmanaged<nint, nint, nint, float, nint>)_send)(target, Selector(selector), argument, value);

        private static ulong Count(nint target, string selector) =>
            target == 0 ? 0 : ((delegate* unmanaged<nint, nint, ulong>)_send)(target, Selector(selector));

        // A BOOL answer: a signed char on Intel Macs, a bool on Apple silicon; either way 0 is NO.
        private static byte Flag(nint target, string selector, nint argument) =>
            target == 0 ? (byte)0 : ((delegate* unmanaged<nint, nint, nint, byte>)_send)(target, Selector(selector), argument);

        /// <summary>An NSString's text ("" for nil).</summary>
        private static string Text(nint text) => text == 0 ? "" : Marshal.PtrToStringUTF8(Send(text, "UTF8String")) ?? "";

        private static nint Pool() => ((delegate* unmanaged<nint>)_poolPush)();

        private static void Unpool(nint pool) => ((delegate* unmanaged<nint, void>)_poolPop)(pool);
    }
}
