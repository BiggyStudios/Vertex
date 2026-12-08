using Vertex.Audio.OpenAL;

namespace Vertex.Audio
{
    /// <summary>
    /// Records from a microphone: pick one from <see cref="Devices"/> (or the system's own), <see cref="Start"/> it, then
    /// <see cref="Read"/> what it heard each frame, as mono 16-bit samples. One microphone records at a time. For voice
    /// chat, say, played on another machine with an <see cref="AudioStream"/>.
    /// </summary>
    public static class Microphone
    {
        private static OpenALCapture? _capture;

        /// <summary>The microphones there are, by name, asked afresh each time (one may have been plugged in). Empty if there are none.</summary>
        public static IReadOnlyList<string> Devices => OpenALCapture.DeviceNames();

        /// <summary>The name of the microphone the system has chosen, or "" if there's none.</summary>
        public static string DefaultDevice => OpenALCapture.DefaultName();

        /// <summary>Whether a microphone is recording. Goes false if it's unplugged.</summary>
        public static bool IsRecording => _capture != null;

        /// <summary>The name of the microphone recording, or "" if none is.</summary>
        public static string Device => _capture?.Name ?? "";

        /// <summary>Samples a second of the recording.</summary>
        public static int SampleRate => _capture?.SampleRate ?? 0;

        /// <summary>
        /// Starts recording from the microphone called <paramref name="device"/> (as <see cref="Devices"/> names it; null or
        /// "" for the system's own) at <paramref name="sampleRate"/> samples a second, stopping any other first. False if it
        /// couldn't be opened: there's no such microphone, or it's in use.
        /// </summary>
        public static bool Start(string? device = null, int sampleRate = 48000)
        {
            Stop();
            _capture = OpenALCapture.Open(device ?? "", Math.Clamp(sampleRate, 8000, 48000));
            if (_capture == null) Log.Warning($"Couldn't open the microphone{(string.IsNullOrEmpty(device) ? "" : $" \"{device}\"")}.");
            return _capture != null;
        }

        /// <summary>Stops recording. What was heard and not read is let go.</summary>
        public static void Stop()
        {
            _capture?.Dispose();
            _capture = null;
        }

        /// <summary>How many samples have been heard and not read yet.</summary>
        public static int Available => _capture?.Available ?? 0;

        /// <summary>
        /// Copies what's been heard since the last read into <paramref name="samples"/>, as much as fits, and returns how many
        /// samples that was (0 when nothing's recording).
        /// </summary>
        public static int Read(Span<short> samples)
        {
            if (_capture == null) return 0;
            if (!_capture.Connected)
            {
                Log.Warning($"The microphone \"{_capture.Name}\" has gone.");
                Stop();
                return 0;
            }

            return _capture.Read(samples);
        }
    }
}
