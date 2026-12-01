using Silk.NET.Vulkan;

namespace Vertex.Rendering.Vulkan
{
    /// <summary>
    /// The graphics card's copies of <see cref="TextureArray"/>s (a terrain's layers): one image with a layer for each
    /// picture, copied up again whenever any picture or tint changes. One that hasn't been drawn for a while (its terrain's
    /// gone) is let go.
    /// </summary>
    internal sealed unsafe class VkTextureArrays(VkContext context)
    {
        private sealed class Entry
        {
            public required VkImageResource Image;
            public int Stamp;
            public long LastUsed;
        }

        // Frames an array can go undrawn before its copy is let go.
        private const long _keepFor = 600;

        private readonly Dictionary<TextureArray, Entry> _entries = new();
        private readonly List<TextureArray> _gone = new();

        /// <summary>The copy of <paramref name="array"/> (put there by <see cref="Prepare"/>), or null if it has none.</summary>
        public VkImageResource? ImageOf(TextureArray array) => _entries.TryGetValue(array, out Entry? entry) ? entry.Image : null;

        /// <summary>Copies <paramref name="array"/>'s layers up if they're new or changed. Before the view's first pass, as copies can't happen while drawing.</summary>
        public void Prepare(CommandBuffer commands, TextureArray array, long frame, Action<Action> deleteLater)
        {
            int stamp = array.Stamp, size = array.Size, layers = array.LayerCount;
            if (_entries.TryGetValue(array, out Entry? entry))
            {
                entry.LastUsed = frame;
                if (entry.Stamp == stamp) return;
            }

            uint levels = (uint)Math.Log2(size) + 1;
            bool fresh = entry == null || entry.Image.Width != size || entry.Image.Layers != layers;
            if (fresh)
            {
                if (entry != null)
                {
                    VkImageResource old = entry.Image;
                    deleteLater(() => old.Destroy(context));
                }

                VkImageResource image = context.CreateImage(size, size, Format.R8G8B8A8Unorm,
                    ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.TransferSrcBit, levels, (uint)layers);
                entry = new Entry { Image = image, LastUsed = frame };
                _entries[array] = entry;
                context.Transition(commands, image, ImageLayout.TransferDstOptimal, Stage.None, Stage.TransferWrite, discard: true);
            }
            else
            {
                context.Transition(commands, entry!.Image, ImageLayout.TransferDstOptimal, Stage.FragmentRead, Stage.TransferWrite);
            }

            entry.Stamp = stamp;
            int layerBytes = size * size * 4;
            VkBufferResource staging = context.CreateBuffer((ulong)(layerBytes * layers), BufferUsageFlags.TransferSrcBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            for (int layer = 0; layer < layers; layer++)
            {
                array.Layer(layer, size).AsSpan().CopyTo(new Span<byte>((byte*)staging.Mapped + (long)layer * layerBytes, layerBytes));
            }

            BufferImageCopy copy = new()
            {
                ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, (uint)layers),
                ImageExtent = new Extent3D((uint)size, (uint)size, 1)
            };
            context.Vk.CmdCopyBufferToImage(commands, staging.Buffer, entry.Image.Image, ImageLayout.TransferDstOptimal, 1, &copy);
            context.MakeLayerMips(commands, entry.Image, 0, (uint)layers);
            deleteLater(() => staging.Destroy(context));
        }

        /// <summary>Lets go of the copies not drawn for a while (their terrains are gone): now and then, not every frame.</summary>
        public void Sweep(long frame, Action<Action> deleteLater)
        {
            if (frame % 120 != 0 || _entries.Count == 0) return;
            foreach ((TextureArray key, Entry kept) in _entries)
            {
                if (frame - kept.LastUsed > _keepFor) _gone.Add(key);
            }

            foreach (TextureArray key in _gone)
            {
                VkImageResource old = _entries[key].Image;
                _entries.Remove(key);
                deleteLater(() => old.Destroy(context));
            }

            _gone.Clear();
        }

        public void Destroy()
        {
            foreach (Entry entry in _entries.Values) entry.Image.Destroy(context);
            _entries.Clear();
        }
    }
}
