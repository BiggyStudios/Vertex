using System.Runtime.InteropServices;

namespace Vertex.Platform
{
    /// <summary>
    /// Rumbles a pad on Linux through its evdev device (<c>/dev/input/eventN</c>), which GLFW reads it from but can't
    /// rumble: found by the USB vendor and product in GLFW's id, opened for writing, given one rumble effect that's
    /// changed and played as the strength changes. Pads whose device can't be written to (or that have no motors) don't rumble.
    /// </summary>
    internal sealed partial class LinuxRumble : IDisposable
    {
        private const int ReadWrite = 2, NonBlocking = 0x800;
        private const ushort EvFf = 0x15, FfRumble = 0x50;

        // ioctl requests for 64-bit Linux: EVIOCGID, EVIOCGBIT(EV_FF, 16), EVIOCSFF (a 48-byte ff_effect), EVIOCRMFF.
        private const ulong GetId = 0x80084502, GetEffects = 0x80104535, SetEffect = 0x40304580, RemoveEffect = 0x40044581;

        private readonly int _file;
        private readonly string _path;
        private short _effect = -1;

        private LinuxRumble(int file, string path)
        {
            _file = file;
            _path = path;
        }

        /// <summary>
        /// The rumble for a pad with GLFW id <paramref name="guid"/>: the first event device with its vendor and product
        /// that can rumble and isn't already taken by another pad. Null if there's none, or it can't be opened.
        /// </summary>
        public static LinuxRumble? Find(string guid, IEnumerable<LinuxRumble?> taken)
        {
            // GLFW's Linux ids hold the bus, vendor, product and version as little-endian pairs of hex digits.
            if (guid.Length < 20 || !TryHex(guid, 8, out ushort vendor) || !TryHex(guid, 16, out ushort product)) return null;

            try
            {
                var used = taken.Where(rumble => rumble != null).Select(rumble => rumble!._path).ToHashSet();
                foreach (string path in Directory.GetFiles("/dev/input", "event*").Order())
                {
                    if (used.Contains(path)) continue;
                    int file = Open(path, ReadWrite | NonBlocking);
                    if (file < 0) continue;

                    if (Matches(file, vendor, product) && CanRumble(file)) return new LinuxRumble(file, path);
                    Close(file);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException)
            {
                Log.Warning($"Couldn't look for a pad to rumble: {exception.Message}");
            }

            return null;
        }

        private static bool TryHex(string guid, int at, out ushort value)
        {
            value = 0;
            if (!byte.TryParse(guid.AsSpan(at, 2), System.Globalization.NumberStyles.HexNumber, null, out byte low)) return false;
            if (!byte.TryParse(guid.AsSpan(at + 2, 2), System.Globalization.NumberStyles.HexNumber, null, out byte high)) return false;
            value = (ushort)(low | high << 8);
            return true;
        }

        private static unsafe bool Matches(int file, ushort vendor, ushort product)
        {
            ushort* id = stackalloc ushort[4];
            return Control(file, GetId, id) >= 0 && id[1] == vendor && id[2] == product;
        }

        private static unsafe bool CanRumble(int file)
        {
            byte* bits = stackalloc byte[16];
            new Span<byte>(bits, 16).Clear();
            return Control(file, GetEffects, bits) >= 0 && (bits[FfRumble / 8] & (1 << (FfRumble % 8))) != 0;
        }

        /// <summary>Sets both motors (each 0 to 1); 0 and 0 stops it.</summary>
        public unsafe void Set(float low, float high)
        {
            if (low <= 0f && high <= 0f)
            {
                Play(0);
                return;
            }

            // struct ff_effect: type, id, direction, trigger, replay (length 0 = until stopped), then the rumble at 16.
            byte* effect = stackalloc byte[48];
            var bytes = new Span<byte>(effect, 48);
            bytes.Clear();
            *(ushort*)effect = FfRumble;
            *(short*)(effect + 2) = _effect;
            *(ushort*)(effect + 16) = (ushort)(low * 65535f);
            *(ushort*)(effect + 18) = (ushort)(high * 65535f);
            if (Control(_file, SetEffect, effect) < 0) return;

            _effect = *(short*)(effect + 2);
            Play(1);
        }

        private unsafe void Play(int value)
        {
            if (_effect < 0) return;

            // struct input_event: a timeval (16 bytes), type, code, value.
            byte* play = stackalloc byte[24];
            new Span<byte>(play, 24).Clear();
            *(ushort*)(play + 16) = EvFf;
            *(ushort*)(play + 18) = (ushort)_effect;
            *(int*)(play + 20) = value;
            Write(_file, play, 24);
        }

        public unsafe void Dispose()
        {
            if (_effect >= 0)
            {
                Play(0);
                Control(_file, RemoveEffect, (void*)_effect);
            }

            Close(_file);
        }

        [LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8)]
        private static partial int Open(string path, int flags);

        [LibraryImport("libc", EntryPoint = "close")]
        private static partial int Close(int file);

        [LibraryImport("libc", EntryPoint = "ioctl")]
        private static unsafe partial int Control(int file, ulong request, void* argument);

        [LibraryImport("libc", EntryPoint = "write")]
        private static unsafe partial nint Write(int file, void* data, nint length);
    }
}
