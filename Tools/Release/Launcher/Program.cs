using System.Diagnostics;
using System.Runtime.InteropServices;

// Starts the editor in the Data folder beside this program, with the same command line.
string editor = Path.Combine(AppContext.BaseDirectory, "Data", "Vertex.Editor.exe");
if (!File.Exists(editor))
{
    MessageBox(IntPtr.Zero, $"The editor's files aren't where they should be:\n\n{editor}\n\nUnpack the whole download again, keeping the Data folder beside Vertex.exe.", "Vertex", 0x10);
    return 1;
}

// Started from a terminal, it waits for the editor, so the editor's messages can go to that terminal too (the editor
// joins the terminal of the program that started it).
bool terminal = AttachConsole(-1);

var start = new ProcessStartInfo(editor) { UseShellExecute = false };
foreach (string argument in args) start.ArgumentList.Add(argument);
using Process process = Process.Start(start)!;
if (!terminal) return 0;
process.WaitForExit();
return process.ExitCode;

[DllImport("user32.dll", CharSet = CharSet.Unicode)]
static extern int MessageBox(IntPtr window, string text, string caption, uint type);

[DllImport("kernel32.dll")]
static extern bool AttachConsole(int processId);
