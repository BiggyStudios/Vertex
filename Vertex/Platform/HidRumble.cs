using System.Runtime.InteropServices;

namespace Vertex.Platform
{
    /// <summary>
    /// Rumbles PlayStation and Switch pads on Windows, which GLFW reads through DirectInput but can't rumble: the pad's
    /// HID device is found by the USB vendor and product in GLFW's id, opened beside DirectInput, and sent the pad's own
    /// output reports (as SDL and Steam do). DualShock 4 and DualSense pads rumble over USB (and Sony's wireless
    /// adapter); over Bluetooth they'd have to be switched to reports DirectInput can't read, which would stop the pad's
    /// buttons working, so they don't rumble there. Switch Pro Controllers and Joy-Cons rumble over Bluetooth, told
    /// again every 30 ms as they want. Reports are written on a pool thread, as a write to a Bluetooth pad can take a while.
    /// </summary>
    internal sealed unsafe partial class HidRumble : IPadRumble
    {
        // Switch pads stop shaking unless they're told again this often.
        private const long SwitchRefreshMilliseconds = 30;

        private readonly nint _file;
        private readonly string _path;
        private readonly RumbleKind _kind;
        private readonly int _reportLength;
        private readonly object _lock = new();
        private byte[]? _first, _pending;
        private bool _writing, _closed;
        private int _counter;
        private float _low, _high;
        private long _sentAt;

        private HidRumble(nint file, string path, RumbleKind kind, int reportLength)
        {
            _file = file;
            _path = path;
            _kind = kind;
            _reportLength = reportLength;

            if (kind == RumbleKind.Switch)
            {
                // Its motors are off until it's told to turn them on.
                byte[] enable = new byte[reportLength];
                RumbleReports.SwitchEnable(enable, _counter++);
                _first = enable;
                Start();
            }
        }

        /// <summary>
        /// The rumble for a pad with GLFW id <paramref name="guid"/>, if it's a PlayStation or Switch pad that can rumble
        /// here: the first matching HID device not already taken by another pad. Null otherwise.
        /// </summary>
        public static HidRumble? Find(string guid, IEnumerable<IPadRumble?> taken)
        {
            if (!RumbleReports.VendorAndProduct(guid, out ushort vendor, out ushort product)) return null;
            RumbleKind kind = RumbleReports.KindOf(vendor, product);
            if (kind == RumbleKind.None) return null;

            try
            {
                var used = taken.OfType<HidRumble>().Select(rumble => rumble._path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (string path in DevicePaths())
                {
                    if (used.Contains(path) || !Matches(path, vendor, product)) continue;

                    // Over Bluetooth, a PlayStation pad's rumble report would switch what it sends to what DirectInput can't read.
                    bool bluetooth = path.Contains("00001124-0000-1000-8000-00805f9b34fb", StringComparison.OrdinalIgnoreCase);
                    if (bluetooth && kind != RumbleKind.Switch) continue;

                    nint file = CreateFile(path, GenericRead | GenericWrite, ShareRead | ShareWrite, 0, OpenExisting, 0, 0);
                    if (file == Invalid) continue;

                    int length = OutputLength(file);
                    int needed = kind switch
                    {
                        RumbleKind.PlayStation4 => 32,
                        RumbleKind.PlayStation5 => 48,
                        _ => 12
                    };

                    if (length >= needed) return new HidRumble(file, path, kind, length);
                    CloseHandle(file);
                }
            }
            catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
            {
                Log.Warning($"Couldn't look for a pad to rumble: {exception.Message}");
            }

            return null;
        }

        public void Set(float low, float high)
        {
            _low = low;
            _high = high;
            Send();
        }

        public void Poll()
        {
            if (_kind == RumbleKind.Switch && (_low > 0f || _high > 0f) && Environment.TickCount64 - _sentAt >= SwitchRefreshMilliseconds) Send();
        }

        private void Send()
        {
            byte[] report = new byte[_reportLength];
            switch (_kind)
            {
                case RumbleKind.PlayStation4:
                    RumbleReports.PlayStation4(report, _low, _high);
                    break;
                case RumbleKind.PlayStation5:
                    RumbleReports.PlayStation5(report, _low, _high);
                    break;
                default:
                    RumbleReports.Switch(report, _counter++, _low, _high);
                    break;
            }

            _sentAt = Environment.TickCount64;
            lock (_lock)
            {
                if (_closed) return;
                _pending = report;
            }

            Start();
        }

        /// <summary>Writes what's waiting on a pool thread, unless one's already writing (it'll take the newest when it's done).</summary>
        private void Start()
        {
            lock (_lock)
            {
                if (_writing || _closed) return;
                _writing = true;
            }

            ThreadPool.UnsafeQueueUserWorkItem(_ => Drain(), null);
        }

        private void Drain()
        {
            while (true)
            {
                byte[]? report;
                lock (_lock)
                {
                    report = _first ?? _pending;
                    if (_first != null) _first = null;
                    else _pending = null;

                    if (report == null || _closed)
                    {
                        _writing = false;
                        Monitor.PulseAll(_lock);
                        return;
                    }
                }

                Write(report);
            }
        }

        private void Write(byte[] report)
        {
            fixed (byte* data = report) WriteFile(_file, data, (uint)report.Length, out _, 0);
        }

        public void Dispose()
        {
            lock (_lock)
            {
                _closed = true;
                _first = _pending = null;
                for (int i = 0; _writing && i < 3; i++) Monitor.Wait(_lock, 200);
            }

            // Still, so a pad that's still there doesn't keep shaking.
            _low = _high = 0f;
            byte[] still = new byte[_reportLength];
            if (_kind == RumbleKind.PlayStation4) RumbleReports.PlayStation4(still, 0f, 0f);
            else if (_kind == RumbleKind.PlayStation5) RumbleReports.PlayStation5(still, 0f, 0f);
            else RumbleReports.Switch(still, _counter++, 0f, 0f);
            Write(still);
            CloseHandle(_file);
        }

        // ---------------------------------------------------------------- Finding HID devices

        private static readonly nint Invalid = -1;
        private const uint GenericRead = 0x80000000, GenericWrite = 0x40000000, ShareRead = 1, ShareWrite = 2, OpenExisting = 3;
        private const uint Present = 0x02, DeviceInterface = 0x10;
        private const int CapsSuccess = 0x00110000;

        /// <summary>The paths of the HID devices plugged in now.</summary>
        private static List<string> DevicePaths()
        {
            var paths = new List<string>();
            GetHidGuid(out Guid hid);
            nint set = SetupDiGetClassDevs(&hid, null, 0, Present | DeviceInterface);
            if (set == Invalid) return paths;

            try
            {
                var data = new InterfaceData { Size = (uint)sizeof(InterfaceData) };
                byte* detail = stackalloc byte[1024];
                for (uint index = 0; SetupDiEnumDeviceInterfaces(set, 0, &hid, index, &data) != 0; index++)
                {
                    // SP_DEVICE_INTERFACE_DETAIL_DATA_W: its size (8 on 64-bit) then the path.
                    *(uint*)detail = nint.Size == 8 ? 8u : 6u;
                    if (SetupDiGetDeviceInterfaceDetail(set, &data, detail, 1024, out _, 0) == 0) continue;
                    paths.Add(new string((char*)(detail + 4)));
                }
            }
            finally
            {
                SetupDiDestroyDeviceInfoList(set);
            }

            return paths;
        }

        /// <summary>Whether the device at <paramref name="path"/> is this vendor's product (asked without opening it to read or write).</summary>
        private static bool Matches(string path, ushort vendor, ushort product)
        {
            nint file = CreateFile(path, 0, ShareRead | ShareWrite, 0, OpenExisting, 0, 0);
            if (file == Invalid) return false;

            try
            {
                var attributes = new Attributes { Size = (uint)sizeof(Attributes) };
                return GetAttributes(file, &attributes) != 0 && attributes.Vendor == vendor && attributes.Product == product;
            }
            finally
            {
                CloseHandle(file);
            }
        }

        /// <summary>How long the device's output reports are, its report number included; 0 if it can't say.</summary>
        private static int OutputLength(nint file)
        {
            if (GetPreparsedData(file, out nint parsed) == 0) return 0;

            try
            {
                // HIDP_CAPS: usage, usage page, input report length, output report length, ... (64 bytes in all).
                byte* caps = stackalloc byte[64];
                return GetCaps(parsed, caps) == CapsSuccess ? *(ushort*)(caps + 6) : 0;
            }
            finally
            {
                FreePreparsedData(parsed);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct InterfaceData
        {
            public uint Size;
            public Guid ClassGuid;
            public uint Flags;
            public nuint Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Attributes
        {
            public uint Size;
            public ushort Vendor;
            public ushort Product;
            public ushort Version;
        }

        [LibraryImport("hid.dll", EntryPoint = "HidD_GetHidGuid")]
        private static partial void GetHidGuid(out Guid guid);

        [LibraryImport("hid.dll", EntryPoint = "HidD_GetAttributes")]
        private static partial byte GetAttributes(nint file, Attributes* attributes);

        [LibraryImport("hid.dll", EntryPoint = "HidD_GetPreparsedData")]
        private static partial byte GetPreparsedData(nint file, out nint parsed);

        [LibraryImport("hid.dll", EntryPoint = "HidD_FreePreparsedData")]
        private static partial byte FreePreparsedData(nint parsed);

        [LibraryImport("hid.dll", EntryPoint = "HidP_GetCaps")]
        private static partial int GetCaps(nint parsed, byte* caps);

        [LibraryImport("setupapi.dll", EntryPoint = "SetupDiGetClassDevsW")]
        private static partial nint SetupDiGetClassDevs(Guid* classGuid, char* enumerator, nint parent, uint flags);

        [LibraryImport("setupapi.dll", EntryPoint = "SetupDiEnumDeviceInterfaces")]
        private static partial int SetupDiEnumDeviceInterfaces(nint set, nint device, Guid* classGuid, uint index, InterfaceData* data);

        [LibraryImport("setupapi.dll", EntryPoint = "SetupDiGetDeviceInterfaceDetailW")]
        private static partial int SetupDiGetDeviceInterfaceDetail(nint set, InterfaceData* data, byte* detail, uint size, out uint needed, nint device);

        [LibraryImport("setupapi.dll", EntryPoint = "SetupDiDestroyDeviceInfoList")]
        private static partial int SetupDiDestroyDeviceInfoList(nint set);

        [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16)]
        private static partial nint CreateFile(string path, uint access, uint share, nint security, uint disposition, uint flags, nint template);

        [LibraryImport("kernel32.dll", EntryPoint = "WriteFile")]
        private static partial int WriteFile(nint file, byte* data, uint length, out uint written, nint overlapped);

        [LibraryImport("kernel32.dll", EntryPoint = "CloseHandle")]
        private static partial int CloseHandle(nint file);
    }
}
