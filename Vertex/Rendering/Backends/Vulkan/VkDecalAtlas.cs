using Silk.NET.Vulkan;

namespace Vertex.Rendering.Vulkan
{
    /// <summary>
    /// The pictures of the decals in view (see <see cref="Decal"/>), each stretched to the same square and kept as a layer
    /// of one image array, so a shader can paint any of them. Made on first use; a picture keeps its layer while it's
    /// used, and the one used longest ago gives its layer up when a new one needs it.
    /// </summary>
    internal sealed unsafe class VkDecalAtlas(VkContext context)
    {
        /// <summary>How many pixels across each picture is kept.</summary>
        public const int Size = 512;

        /// <summary>How many different pictures can be in view at once; decals with more are left out.</summary>
        public const int Layers = 32;

        private sealed class Entry
        {
            public int Layer;
            public int Version;
            public long LastUsed;
        }

        private readonly Dictionary<Texture, Entry> _entries = new();
        private readonly Texture?[] _layers = new Texture?[Layers];

        /// <summary>The image array, once a decal with a picture has been drawn.</summary>
        public VkImageResource? Image { get; private set; }

        /// <summary>The layer holding <paramref name="texture"/>'s picture, or -1 if it has none (put there by <see cref="Prepare"/>).</summary>
        public int LayerOf(Texture? texture) => texture != null && _entries.TryGetValue(texture, out Entry? entry) ? entry.Layer : -1;

        /// <summary>
        /// Puts every picture <paramref name="decals"/> use into a layer, copying in those new or changed since. Copies
        /// can't happen while drawing, so this comes before the view's first pass.
        /// </summary>
        public void Prepare(CommandBuffer commands, IReadOnlyList<DecalData> decals, long frame, Action<Action> deleteLater)
        {
            foreach (DecalData decal in decals)
            {
                if (decal.Texture is not { } texture || texture is RenderTexture || texture.Pixels.Length == 0) continue;

                if (_entries.TryGetValue(texture, out Entry? entry))
                {
                    entry.LastUsed = frame;
                    if (entry.Version == texture.Version) continue;
                }
                else
                {
                    int layer = FreeLayer(frame);
                    if (layer < 0) continue;
                    if (_layers[layer] is { } old) _entries.Remove(old);
                    _layers[layer] = texture;
                    entry = new Entry { Layer = layer, LastUsed = frame };
                    _entries[texture] = entry;
                }

                entry.Version = texture.Version;
                Upload(commands, entry.Layer, texture.Resampled(Size), deleteLater);
            }
        }

        /// <summary>A texture that's gone: its layer is free.</summary>
        public void Forget(Texture texture)
        {
            if (!_entries.Remove(texture, out Entry? entry)) return;
            _layers[entry.Layer] = null;
        }

        // An empty layer, else the one used longest ago, if that wasn't this frame.
        private int FreeLayer(long frame)
        {
            int oldest = -1;
            long oldestUse = long.MaxValue;
            for (int i = 0; i < Layers; i++)
            {
                if (_layers[i] == null) return i;
                long used = _entries[_layers[i]!].LastUsed;
                if (used < oldestUse && used != frame)
                {
                    oldest = i;
                    oldestUse = used;
                }
            }

            return oldest;
        }

        private void Upload(CommandBuffer commands, int layer, byte[] pixels, Action<Action> deleteLater)
        {
            uint levels = (uint)Math.Log2(Size) + 1;
            if (Image == null)
            {
                Image = context.CreateImage(Size, Size, Format.R8G8B8A8Unorm,
                    ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.TransferSrcBit, levels, Layers);
                context.Transition(commands, Image, ImageLayout.TransferDstOptimal, Stage.None, Stage.TransferWrite, discard: true);
                ClearColorValue clear = new(0f, 0f, 0f, 0f);
                ImageSubresourceRange all = new(ImageAspectFlags.ColorBit, 0, levels, 0, Layers);
                context.Vk.CmdClearColorImage(commands, Image.Image, ImageLayout.TransferDstOptimal, &clear, 1, &all);
                // Cleared before the picture goes in over it.
                context.MemoryBarrier(commands, Stage.TransferWrite, Stage.TransferWrite);
            }
            else
            {
                context.Transition(commands, Image, ImageLayout.TransferDstOptimal, Stage.FragmentRead, Stage.TransferWrite);
            }

            VkBufferResource staging = context.CreateBuffer((ulong)pixels.Length, BufferUsageFlags.TransferSrcBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            pixels.AsSpan().CopyTo(new Span<byte>(staging.Mapped, pixels.Length));
            BufferImageCopy copy = new()
            {
                ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, (uint)layer, 1),
                ImageExtent = new Extent3D(Size, Size, 1)
            };
            context.Vk.CmdCopyBufferToImage(commands, staging.Buffer, Image.Image, ImageLayout.TransferDstOptimal, 1, &copy);
            context.MakeLayerMips(commands, Image, (uint)layer, 1);
            deleteLater(() => staging.Destroy(context));
        }

        public void Destroy() => Image?.Destroy(context);
    }
}
