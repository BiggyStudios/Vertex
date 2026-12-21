using Silk.NET.Vulkan;

using Vertex.Rendering.Vulkan;

namespace Vertex.Tests
{
    public class SwapchainRulesTests
    {
        [Fact]
        public void A_driver_that_always_says_suboptimal_has_the_images_made_again_once_not_every_frame()
        {
            var rules = new SwapchainRules();
            Assert.Equal(1, Enumerable.Range(0, 1000).Count(_ => rules.RemakeWhenSuboptimal()));

            // Resized (or vsync turned on or off): worth one more try.
            rules.Changed();
            Assert.Equal(1, Enumerable.Range(0, 1000).Count(_ => rules.RemakeWhenSuboptimal()));
        }

        [Theory]
        [InlineData(PresentModeKHR.FifoKhr, 1, 0, 2)]
        [InlineData(PresentModeKHR.FifoKhr, 2, 8, 2)]
        [InlineData(PresentModeKHR.FifoKhr, 3, 0, 3)]
        [InlineData(PresentModeKHR.ImmediateKhr, 2, 8, 3)]
        [InlineData(PresentModeKHR.ImmediateKhr, 3, 0, 4)]
        [InlineData(PresentModeKHR.MailboxKhr, 1, 0, 3)]
        [InlineData(PresentModeKHR.MailboxKhr, 4, 0, 5)]
        [InlineData(PresentModeKHR.MailboxKhr, 3, 3, 3)]
        public void Without_vsync_there_is_an_image_to_spare_and_with_it_as_few_as_can_be(PresentModeKHR mode, uint least, uint most, uint count) =>
            Assert.Equal(count, SwapchainRules.ImageCount(mode, least, most));
    }
}
