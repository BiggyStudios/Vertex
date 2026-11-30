using System.Runtime.InteropServices;

namespace Vertex.Platform
{
    /// <summary>
    /// Tells a player why a game can't start when there's no window to say it in (no GPU that can render it): the system's
    /// own message box on Windows, otherwise the terminal, where a game started from one shows it.
    /// </summary>
    internal static partial class ErrorBox
    {
        public static void Show(string title, string message)
        {
            Console.Error.WriteLine($"{title}: {message}");
            if (OperatingSystem.IsWindows()) _ = MessageBox(0, message, title, 0x10); // MB_ICONERROR
        }

        [LibraryImport("user32.dll", EntryPoint = "MessageBoxW", StringMarshalling = StringMarshalling.Utf16)]
        private static partial int MessageBox(nint owner, string text, string caption, uint type);
    }
}
