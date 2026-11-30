using System.Runtime.InteropServices;

using Silk.NET.Core.Loader;
using Silk.NET.Vulkan;

namespace Vertex.Rendering.Vulkan
{
    /// <summary>
    /// Vulkan on macOS, which has none of its own: MoltenVK, which comes with the engine, turns it into Metal. Silk.NET
    /// finds it by itself (it looks for <c>libMoltenVK.dylib</c> when there's no Vulkan loader), but the window library,
    /// GLFW, only looks for a Vulkan loader installed on the system. Before it starts, it's handed the Vulkan Silk.NET
    /// found, so windows can be drawn into with it.
    /// </summary>
    internal static unsafe class MacVulkan
    {
        private static bool _done;

        /// <summary>Gives GLFW the engine's Vulkan, once, before the first window is made. Does nothing off macOS.</summary>
        public static void PrepareWindows()
        {
            if (!OperatingSystem.IsMacOS() || _done) return;
            _done = true;

            try
            {
                Vk vk = Vk.GetApi();
                if (!vk.Context.TryGetProcAddress("vkGetInstanceProcAddr", out nint getInstanceProcAddress) || getInstanceProcAddress == 0) return;

                // The same file Silk.NET will open for the window, so the setting is there when it starts GLFW.
                foreach (string path in PathResolver.Default.EnumeratePossibleLibraryLoadTargets("libglfw.3.dylib"))
                {
                    if (!NativeLibrary.TryLoad(path, out nint glfw)) continue;

                    // GLFW 3.4's: which vkGetInstanceProcAddr to use, set before glfwInit.
                    if (NativeLibrary.TryGetExport(glfw, "glfwInitVulkanLoader", out nint initVulkanLoader))
                        ((delegate* unmanaged[Cdecl]<nint, void>)initVulkanLoader)(getInstanceProcAddress);
                    return;
                }
            }
            catch (Exception exception)
            {
                Log.Warning($"Couldn't hand MoltenVK to the window library: {exception.Message}");
            }
        }
    }
}
