using System.Runtime.InteropServices;
using Silk.NET.Core;
using Silk.NET.Windowing;

namespace Vertex.Platform
{
    /// <summary>
    /// Gives a window its icon. On Windows the icon is also given to the window's class: the taskbar falls back on the
    /// class's icon when it asks a busy window for its own and gets no answer (as while the renderer starts), and GLFW's
    /// class has Windows' plain "program" icon, which the taskbar could then keep showing.
    /// </summary>
    internal static partial class WindowIcon
    {
        public static void Set(IWindow window, RawImage icon)
        {
            window.SetWindowIcon(ref icon);
            if (!OperatingSystem.IsWindows() || window.Native?.Win32 is not { } win32) return;

            // GLFW made big and small icons from the picture and gave them to the window: the class gets the same ones.
            nint big = SendMessage(win32.Hwnd, _getIcon, _bigIcon, 0);
            nint small = SendMessage(win32.Hwnd, _getIcon, _smallIcon, 0);
            if (big != 0) SetClassLongPtr(win32.Hwnd, _classIcon, big);
            if (small != 0) SetClassLongPtr(win32.Hwnd, _classSmallIcon, small);
        }

        private const uint _getIcon = 0x007F;
        private const nint _smallIcon = 0, _bigIcon = 1;
        private const int _classIcon = -14, _classSmallIcon = -34;

        [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
        private static partial nint SendMessage(nint window, uint message, nint wParam, nint lParam);

        [LibraryImport("user32.dll", EntryPoint = "SetClassLongPtrW")]
        private static partial nint SetClassLongPtr(nint window, int index, nint value);
    }
}
