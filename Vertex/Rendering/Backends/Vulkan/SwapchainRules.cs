using Silk.NET.Vulkan;

namespace Vertex.Rendering.Vulkan
{
    /// <summary>When the window's images are made again, and how many there are: what <see cref="VkSwapchain"/> decides by.</summary>
    internal sealed class SwapchainRules
    {
        private bool _tried;

        /// <summary>
        /// The driver says a frame was shown, but not in the best way it could be ("suboptimal"). Whether that's worth making
        /// the images again for: once, as that can put it right, and then not till <see cref="Changed"/>. Some drivers, mostly
        /// on Linux, go on saying it however often they're made again, and doing so every frame (waiting for the GPU to finish
        /// everything each time) halved the frame rate.
        /// </summary>
        public bool RemakeWhenSuboptimal()
        {
            if (_tried) return false;
            _tried = true;
            return true;
        }

        /// <summary>The window's size, or how frames are shown, is different: making them again may help once more.</summary>
        public void Changed() => _tried = false;

        /// <summary>
        /// How many images to ask for, where the driver allows from <paramref name="least"/> to <paramref name="most"/> (0 for
        /// no limit). In step with the screen, as few as it allows (two where it can): one on screen and one being drawn.
        /// Every extra one is another finished frame that can queue up in front of the screen, a whole refresh of input lag
        /// each. Without vsync none queue up, and there's one more than the least (three or more), so there's always one free
        /// to draw into: Linux desktops hold on to a frame or two while they show them, and drawing had to wait for those.
        /// </summary>
        public static uint ImageCount(PresentModeKHR mode, uint least, uint most)
        {
            uint count = mode == PresentModeKHR.FifoKhr ? Math.Max(least, 2) : Math.Max(least + 1, 3);
            return most > 0 ? Math.Min(count, most) : count;
        }
    }
}
