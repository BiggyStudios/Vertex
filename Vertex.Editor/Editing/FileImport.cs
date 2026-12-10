using Vertex.Editor.Panels;
using Vertex.Rendering;

namespace Vertex.Editor.Editing
{
    /// <summary>
    /// Brings files from elsewhere on the computer into the project: what dragging files or folders from Explorer or
    /// Finder onto the Assets panel does. They're copied, never moved, so the originals stay where they were. A name
    /// that's taken gets a number ("Brick 2.png"), a texture's settings file beside it comes along, and folders come
    /// with everything in them.
    /// </summary>
    public static class FileImport
    {
        /// <summary>
        /// Copies <paramref name="paths"/> (files or folders) into <paramref name="folder"/>. Returns where each one went;
        /// what couldn't be copied is in <paramref name="problems"/>, one line each.
        /// </summary>
        public static List<string> CopyInto(IEnumerable<string> paths, string folder, List<string> problems)
        {
            var copied = new List<string>();
            string target = Path.GetFullPath(folder);
            foreach (string given in paths)
            {
                string path = Path.GetFullPath(given).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string name = Path.GetFileName(path);
                try
                {
                    if (Directory.Exists(path))
                    {
                        // A folder can't go inside itself (dragged from the project onto one of its own folders).
                        if (IsInside(target, path))
                        {
                            problems.Add($"{name} can't go inside itself");
                            continue;
                        }

                        string into = AssetsPanel.Unique(Path.Combine(target, name), "");
                        CopyFolder(path, into);
                        copied.Add(into);
                    }
                    else if (File.Exists(path))
                    {
                        // Settings files come with their texture, not on their own.
                        if (AssetDatabase.IsSettingsFile(path)) continue;

                        // Already here: nothing to copy, but it's still what they asked for.
                        if (string.Equals(Path.GetDirectoryName(path), target, StringComparison.OrdinalIgnoreCase))
                        {
                            copied.Add(path);
                            continue;
                        }

                        string to = AssetsPanel.Unique(Path.Combine(target, Path.GetFileNameWithoutExtension(path)), Path.GetExtension(path));
                        File.Copy(path, to);
                        if (File.Exists(path + TextureSettings.Extension)) File.Copy(path + TextureSettings.Extension, to + TextureSettings.Extension);
                        copied.Add(to);
                    }
                    else problems.Add($"{name} isn't there any more");
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    problems.Add($"{name}: {exception.Message}");
                }
            }

            return copied;
        }

        private static void CopyFolder(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (string file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
            foreach (string inner in Directory.GetDirectories(from)) CopyFolder(inner, Path.Combine(to, Path.GetFileName(inner)));
        }

        /// <summary>Whether <paramref name="path"/> is <paramref name="folder"/> or somewhere inside it.</summary>
        private static bool IsInside(string path, string folder) =>
            string.Equals(path, folder, StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}
