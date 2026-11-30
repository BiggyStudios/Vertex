using Vertex.Rendering.Vulkan;

namespace Vertex.Rendering
{
    /// <summary>Makes the backend the engine renders with.</summary>
    public static class RenderBackends
    {
        /// <summary>
        /// Vulkan, which Vertex renders with everywhere: Windows and Linux through the graphics driver, and macOS through
        /// MoltenVK (Vulkan on top of Metal), which comes with the engine. Throws a
        /// <see cref="PlatformNotSupportedException"/>, with a message for players, on a computer whose GPU or driver
        /// can't run it.
        /// </summary>
        public static IRenderBackend CreateDefault()
        {
            if (VulkanRenderBackend.IsSupported(out string reason)) return new VulkanRenderBackend();

            throw new PlatformNotSupportedException(
                $"This needs a graphics card and driver with Vulkan 1.3 ({reason}). Updating the graphics driver may fix it.");
        }
    }
}
