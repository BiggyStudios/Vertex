namespace Vertex.Networking
{
    /// <summary>
    /// What this machine knows about another player's clock: how far ahead of ours it reads, how unevenly their messages
    /// arrive, and the round trip to them. Every message the engine stamps with the sender's time adds to it, so other
    /// players' things can be shown a steady moment behind, smoothly, however bumpily the messages come.
    /// </summary>
    internal sealed class PeerClock
    {
        /// <summary>Their time minus ours, as their quickest messages show it (a message can be late, never early).</summary>
        public double Offset;

        /// <summary>How late their messages usually are after the quickest (seconds, a running average).</summary>
        public double Jitter;

        /// <summary>The round trip to them and back, in seconds (a running average); negative until measured.</summary>
        public double RoundTrip = -1;

        /// <summary>How far behind they show this machine's things on top of the update gap (seconds), as they last said.</summary>
        public float TheirMargin = 0.03f;

        private bool _started;

        /// <summary>Nothing but messages later than <see cref="TooLate"/> for this long (seconds) is how the line is now, not a hitch.</summary>
        private const double SlowFor = 0.5;

        /// <summary>Later than this (seconds) is left out, as a hitch on one side or the other.</summary>
        private const double TooLate = 0.5;

        // While every message comes too late: since when (our clock), how many, and what the quickest of them shows.
        private double _lateSince, _lateOffset;
        private int _lateCount;

        /// <summary>Their clock, now.</summary>
        public double Now => NetworkScene.Now + Offset;

        /// <summary>
        /// How far behind their clock to show their things, sent <paramref name="interval"/> seconds apart: an update gap,
        /// plus room for the usual lateness (<see cref="Shown"/>), so the next one's nearly always in before it's needed.
        /// </summary>
        public double Behind(float interval) => interval + Shown;

        /// <summary>What should be added to the update gap: twice the usual lateness and a little over.</summary>
        public float Margin => (float)Math.Min(Jitter * 2.0 + 0.005, 0.4);

        /// <summary>
        /// What is added, following <see cref="Margin"/> gently (see <see cref="Advance"/>): each message nudges the margin,
        /// and following every nudge at once made things shown from them speed up and slow down by a fifth.
        /// </summary>
        public float Shown => (float)(Offset - _view);

        // Their clock minus ours, less the margin: where things from them are shown from, moving smoothly.
        private double _view = double.NaN;

        /// <summary>
        /// A frame of <paramref name="deltaTime"/> went by: what's shown of theirs moves towards where it should be, at
        /// most 6% faster or slower than time itself, or straight there if it's far out (their clock jumped).
        /// </summary>
        public void Advance(float deltaTime)
        {
            if (!_started) return;
            double wanted = Offset - Margin;
            double off = wanted - _view;
            if (double.IsNaN(_view) || Math.Abs(off) > 0.25) _view = wanted;
            else _view += Math.Clamp(off, -0.06 * deltaTime, 0.06 * deltaTime);
        }

        /// <summary>A message stamped <paramref name="sentAt"/> on their clock just arrived.</summary>
        public void Heard(double sentAt)
        {
            double offset = sentAt - NetworkScene.Now;
            if (!_started)
            {
                _started = true;
                Offset = offset;
                _view = Offset - Margin;
                return;
            }

            double late = Offset - offset;
            if (late >= TooLate)
            {
                WayLate(offset);
                return;
            }

            _lateCount = 0;
            if (late < -0.25)
            {
                // Far earlier than any before: their clock jumped. Start again from this one.
                Offset = offset;
                Jitter = 0;
            }
            else if (late < 0)
            {
                // Quicker than the quickest so far: move towards it fairly quickly.
                Offset += -late * 0.2;
            }
            else
            {
                // Late, as most are: the offset drifts down slowly (it may have been a lucky one), and the lateness counts.
                Offset -= late * 0.01;
                Jitter += (late - Jitter) * 0.05;
            }
        }

        /// <summary>
        /// A message came far later than usual. One, or a burst of them, is a hitch, and is left out. But when nothing else
        /// comes for a while, the line has got that much slower (or their clock stopped for a bit): start again from these.
        /// Left out for good, everything of theirs was shown too far ahead from then on, always guessing.
        /// </summary>
        private void WayLate(double offset)
        {
            if (_lateCount++ == 0)
            {
                _lateSince = NetworkScene.Now;
                _lateOffset = offset;
            }

            _lateOffset = Math.Max(_lateOffset, offset);
            if (_lateCount < 5 || NetworkScene.Now - _lateSince < SlowFor) return;

            Offset = _lateOffset;
            _lateCount = 0;
        }

        /// <summary>A reply to a ping sent at <paramref name="sentAt"/> (our clock) arrived.</summary>
        public void Answered(double sentAt)
        {
            double roundTrip = Math.Max(NetworkScene.Now - sentAt, 0);
            RoundTrip = RoundTrip < 0 ? roundTrip : RoundTrip + (roundTrip - RoundTrip) * 0.25;
        }
    }
}
