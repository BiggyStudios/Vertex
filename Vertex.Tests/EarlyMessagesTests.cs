using Vertex.Networking;

namespace Vertex.Tests
{
    /// <summary>
    /// Messages from someone in a Steam room that come before this machine knows they're in: kept and handed over once
    /// they are, in order, so a player sent early isn't lost (and left invisible).
    /// </summary>
    public class EarlyMessagesTests
    {
        [Fact]
        public void What_came_before_a_player_was_known_is_handed_over_in_order_once_they_are()
        {
            var early = new EarlyMessages();
            var player = new PeerId(7);
            var other = new PeerId(9);
            early.Hold(player, [1, 2]);
            early.Hold(other, [5]);
            early.Hold(player, [3]);

            IReadOnlyList<byte[]> released = early.Release(player);
            Assert.Equal(2, released.Count);
            Assert.Equal(new byte[] { 1, 2 }, released[0]);
            Assert.Equal(new byte[] { 3 }, released[1]);

            // Handed over once only, and nobody else's with them.
            Assert.Empty(early.Release(player));
            Assert.Equal(1, early.CountFrom(other));
        }

        [Fact]
        public void Someone_who_leaves_first_has_theirs_thrown_away_and_too_many_keeps_only_the_newest()
        {
            var early = new EarlyMessages();
            var gone = new PeerId(3);
            early.Hold(gone, [1]);
            early.Forget(gone);
            Assert.Empty(early.Release(gone));

            var chatty = new PeerId(4);
            for (int i = 0; i < EarlyMessages.MostPerSender + 5; i++) early.Hold(chatty, BitConverter.GetBytes(i));
            IReadOnlyList<byte[]> kept = early.Release(chatty);
            Assert.Equal(EarlyMessages.MostPerSender, kept.Count);
            Assert.Equal(5, BitConverter.ToInt32(kept[0]));

            // Only so many senders are kept at once.
            for (ulong i = 0; i < EarlyMessages.MostSenders + 3; i++) early.Hold(new PeerId(100 + i), [1]);
            Assert.Equal(0, early.CountFrom(new PeerId(100 + EarlyMessages.MostSenders)));
        }
    }
}
