namespace Vertex.Networking
{
    /// <summary>
    /// Game messages from someone in the room that came before this machine knew they were in: kept, in order, and
    /// handed over once they are. With three or more players on Steam everyone sends to everyone directly, so what a
    /// player already in sends a newcomer (the moment the room's owner says the newcomer's in) can beat the owner's
    /// welcome to the newcomer; and what the newcomer sends the others can beat the owner's word that they're in. Dropped,
    /// that was a player nobody spawned: someone invisible till they left and came back.
    /// </summary>
    internal sealed class EarlyMessages
    {
        /// <summary>The most kept from any one sender: past it, the oldest go.</summary>
        public const int MostPerSender = 1024;

        /// <summary>How many senders' messages are kept at once: more than a room holds.</summary>
        public const int MostSenders = 16;

        private readonly Dictionary<PeerId, Queue<byte[]>> _held = new();

        /// <summary>Keeps <paramref name="message"/> from <paramref name="from"/> till they're known.</summary>
        public void Hold(PeerId from, ReadOnlySpan<byte> message)
        {
            if (!_held.TryGetValue(from, out Queue<byte[]>? queue))
            {
                if (_held.Count >= MostSenders) return;
                queue = new Queue<byte[]>();
                _held[from] = queue;
            }

            if (queue.Count >= MostPerSender) queue.Dequeue();
            queue.Enqueue(message.ToArray());
        }

        /// <summary>How many are kept from <paramref name="from"/>.</summary>
        public int CountFrom(PeerId from) => _held.TryGetValue(from, out Queue<byte[]>? queue) ? queue.Count : 0;

        /// <summary>Everything kept from <paramref name="from"/>, oldest first, now they're known; none are kept after.</summary>
        public IReadOnlyList<byte[]> Release(PeerId from)
        {
            if (!_held.Remove(from, out Queue<byte[]>? queue)) return [];
            return queue.ToArray();
        }

        /// <summary>Throws away what's kept from <paramref name="from"/> (they left, or were kept out).</summary>
        public void Forget(PeerId from) => _held.Remove(from);

        /// <summary>Throws everything away (this machine left the room).</summary>
        public void Clear() => _held.Clear();
    }
}
