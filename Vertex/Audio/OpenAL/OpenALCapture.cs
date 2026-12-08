using System.Runtime.InteropServices;

using Silk.NET.OpenAL;

namespace Vertex.Audio.OpenAL
{
    /// <summary>
    /// A microphone through OpenAL Soft's capture functions. Silk.NET's binding leaves them out, so they're looked up in the
    /// library by name. Samples are mono, 16-bit.
    /// </summary>
    internal sealed unsafe class OpenALCapture : IDisposable
    {
        private const int _captureDeviceSpecifier = 0x310;
        private const int _captureDefaultDeviceSpecifier = 0x311;
        private const int _captureSamples = 0x312;
        private const int _connected = 0x313;
        private const int _formatMono16 = 0x1101;

        private static ALContext? _alc;
        private static Functions? _functions;
        private static bool _loadFailed;

        private readonly void* _device;

        private OpenALCapture(void* device, string name, int sampleRate)
        {
            _device = device;
            Name = name;
            SampleRate = sampleRate;
        }

        /// <summary>The device's name, as <see cref="DeviceNames"/> lists it.</summary>
        public string Name { get; }

        public int SampleRate { get; }

        /// <summary>The microphones there are, by name. Empty if OpenAL can't be loaded or there are none.</summary>
        public static List<string> DeviceNames()
        {
            var names = new List<string>();
            if (Load() is not { } f) return names;

            // A list of names, each ending in a zero, with one more zero after the last.
            byte* text = f.GetString(null, _captureDeviceSpecifier);
            while (text != null && *text != 0)
            {
                string name = Marshal.PtrToStringUTF8((IntPtr)text) ?? "";
                names.Add(name);
                text += System.Text.Encoding.UTF8.GetByteCount(name) + 1;
            }

            return names;
        }

        /// <summary>The system's own choice of microphone, or "" if there's none.</summary>
        public static string DefaultName()
        {
            if (Load() is not { } f) return "";
            byte* text = f.GetString(null, _captureDefaultDeviceSpecifier);
            return text == null ? "" : Marshal.PtrToStringUTF8((IntPtr)text) ?? "";
        }

        /// <summary>Opens and starts the microphone called <paramref name="name"/> (the default for ""), or null if it can't.</summary>
        public static OpenALCapture? Open(string name, int sampleRate)
        {
            if (Load() is not { } f) return null;

            // Room for half a second, read far more often than that.
            int room = Math.Max(sampleRate / 2, 1024);
            void* device;
            if (name.Length == 0)
            {
                device = f.OpenDevice(null, (uint)sampleRate, _formatMono16, room);
            }
            else
            {
                byte* text = (byte*)Marshal.StringToCoTaskMemUTF8(name);
                try
                {
                    device = f.OpenDevice(text, (uint)sampleRate, _formatMono16, room);
                }
                finally
                {
                    Marshal.FreeCoTaskMem((IntPtr)text);
                }
            }

            if (device == null) return null;
            f.Start(device);
            return new OpenALCapture(device, name.Length > 0 ? name : DefaultName(), sampleRate);
        }

        /// <summary>How many samples have been heard and not read yet.</summary>
        public int Available
        {
            get
            {
                int count = 0;
                _functions!.GetIntegers(_device, _captureSamples, 1, &count);
                return Math.Max(count, 0);
            }
        }

        /// <summary>False once the device has gone (unplugged), where OpenAL can tell.</summary>
        public bool Connected
        {
            get
            {
                int connected = 1;
                _functions!.GetIntegers(_device, _connected, 1, &connected);
                return connected != 0;
            }
        }

        /// <summary>Reads as many waiting samples as fit in <paramref name="samples"/>; how many it read.</summary>
        public int Read(Span<short> samples)
        {
            int count = Math.Min(Available, samples.Length);
            if (count <= 0) return 0;
            fixed (short* into = samples) _functions!.ReadSamples(_device, into, count);
            return count;
        }

        public void Dispose()
        {
            _functions!.Stop(_device);
            _functions.CloseDevice(_device);
        }

        /// <summary>The capture functions, found the first time they're needed; null if OpenAL can't be loaded.</summary>
        private static Functions? Load()
        {
            if (_functions != null || _loadFailed) return _functions;
            try
            {
                ALContext alc = _alc ??= ALContext.GetApi(soft: true);
                IntPtr Find(string name)
                {
                    IntPtr found = alc.Context.GetProcAddress(name);
                    return found != IntPtr.Zero ? found : throw new EntryPointNotFoundException(name);
                }

                _functions = new Functions
                {
                    GetString = (delegate* unmanaged[Cdecl]<void*, int, byte*>)Find("alcGetString"),
                    GetIntegers = (delegate* unmanaged[Cdecl]<void*, int, int, int*, void>)Find("alcGetIntegerv"),
                    OpenDevice = (delegate* unmanaged[Cdecl]<byte*, uint, int, int, void*>)Find("alcCaptureOpenDevice"),
                    CloseDevice = (delegate* unmanaged[Cdecl]<void*, byte>)Find("alcCaptureCloseDevice"),
                    Start = (delegate* unmanaged[Cdecl]<void*, void>)Find("alcCaptureStart"),
                    Stop = (delegate* unmanaged[Cdecl]<void*, void>)Find("alcCaptureStop"),
                    ReadSamples = (delegate* unmanaged[Cdecl]<void*, void*, int, void>)Find("alcCaptureSamples")
                };
            }
            catch (Exception exception)
            {
                Log.Warning($"No microphones: {exception.Message}");
                _functions = null;
                _loadFailed = true;
            }

            return _functions;
        }

        private sealed class Functions
        {
            public delegate* unmanaged[Cdecl]<void*, int, byte*> GetString;
            public delegate* unmanaged[Cdecl]<void*, int, int, int*, void> GetIntegers;
            public delegate* unmanaged[Cdecl]<byte*, uint, int, int, void*> OpenDevice;
            public delegate* unmanaged[Cdecl]<void*, byte> CloseDevice;
            public delegate* unmanaged[Cdecl]<void*, void> Start;
            public delegate* unmanaged[Cdecl]<void*, void> Stop;
            public delegate* unmanaged[Cdecl]<void*, void*, int, void> ReadSamples;
        }
    }
}
