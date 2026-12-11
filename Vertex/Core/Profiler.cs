using System.Diagnostics;

using Vertex.Rendering;

namespace Vertex
{
    /// <summary>What a stretch of a frame's time went on, for the colours of the editor's Profiler.</summary>
    public enum ProfilerCategory
    {
        /// <summary>Components' Start, Update, FixedUpdate and LateUpdate, coroutines, the game's own code.</summary>
        Scripts,
        /// <summary>Stepping the physics simulation.</summary>
        Physics,
        /// <summary>Animators posing their objects, and inverse kinematics.</summary>
        Animation,
        /// <summary>The CPU's side of drawing: gathering what's in view and handing it to the GPU.</summary>
        Rendering,
        /// <summary>Laying out and drawing the UI.</summary>
        UI,
        /// <summary>The editor's own work: its panels, the scene view's handles. Only in the editor.</summary>
        Editor,
        /// <summary>Everything else: sound, the network, loading scenes, and time no sample covers.</summary>
        Other,
        /// <summary>Waiting for the GPU to finish an earlier frame, or for the screen: not work, but where a frame's time goes when there's room to spare.</summary>
        Waiting
    }

    /// <summary>
    /// One timed stretch of a frame: when it started (milliseconds from the frame's start), how long it took, and how deep
    /// it is inside others (0 for those not inside any). Samples gathered from many calls, like every Update of one kind of
    /// component, have <see cref="Calls"/> above 1 and are laid one after another from where the one they're inside starts.
    /// </summary>
    public readonly record struct ProfilerSample(string Name, ProfilerCategory Category, int Depth, double Start, double Milliseconds, int Calls = 1)
    {
        public double End => Start + Milliseconds;
    }

    /// <summary>What one frame's time went on, kept by the <see cref="Profiler"/>.</summary>
    public sealed class ProfilerFrame
    {
        internal readonly List<ProfilerSample> SampleList = new();
        internal readonly List<GpuPassTime> GpuList = new();
        internal readonly double[] Totals = new double[Profiler.CategoryCount];

        /// <summary>Counts up from 1, one a frame, while the profiler records.</summary>
        public long Number { get; internal set; }

        /// <summary>The whole frame, from its start to the next one's: what the frame rate comes from.</summary>
        public double Milliseconds { get; internal set; }

        /// <summary>
        /// Every sample, each followed by those inside it (a sample's are the ones after it that are deeper, up to the next
        /// one as deep as it or shallower).
        /// </summary>
        public IReadOnlyList<ProfilerSample> Samples => SampleList;

        /// <summary>
        /// The GPU's time for each part of drawing. These come in a frame or two late, as the GPU finishes after the CPU
        /// has moved on, so they're the GPU's work for a frame just before this one.
        /// </summary>
        public IReadOnlyList<GpuPassTime> GpuPasses => GpuList;

        /// <summary>The GPU's time for the whole picture; 0 where it couldn't be measured.</summary>
        public double GpuMilliseconds
        {
            get
            {
                double total = 0;
                foreach (GpuPassTime pass in GpuList) total += pass.Milliseconds;
                return total;
            }
        }

        /// <summary>
        /// The frame's time in one category, not counting time inside samples of other categories (physics inside a
        /// script's call counts as physics). Time no sample covers is counted as <see cref="ProfilerCategory.Other"/>.
        /// </summary>
        public double TimeIn(ProfilerCategory category) => Totals[(int)category];

        /// <summary>The frame's time not spent waiting for the GPU or the screen.</summary>
        public double WorkMilliseconds => Math.Max(Milliseconds - TimeIn(ProfilerCategory.Waiting), 0);

        internal void Reset(long number)
        {
            Number = number;
            Milliseconds = 0;
            SampleList.Clear();
            GpuList.Clear();
            Array.Clear(Totals);
        }

        /// <summary>Works out each category's time: each sample's own, less the time of those inside it.</summary>
        internal void Total()
        {
            Array.Clear(Totals);
            Span<double> inside = SampleList.Count <= 512 ? stackalloc double[SampleList.Count] : new double[SampleList.Count];
            Span<int> open = SampleList.Count <= 512 ? stackalloc int[SampleList.Count] : new int[SampleList.Count];
            int depth = 0;
            double covered = 0;

            for (int i = 0; i < SampleList.Count; i++)
            {
                ProfilerSample sample = SampleList[i];
                while (depth > 0 && SampleList[open[depth - 1]].Depth >= sample.Depth) depth--;
                if (depth > 0) inside[open[depth - 1]] += sample.Milliseconds;
                else covered += sample.Milliseconds;
                open[depth++] = i;
            }

            for (int i = 0; i < SampleList.Count; i++)
            {
                ProfilerSample sample = SampleList[i];
                Totals[(int)sample.Category] += Math.Max(sample.Milliseconds - inside[i], 0);
            }

            Totals[(int)ProfilerCategory.Other] += Math.Max(Milliseconds - covered, 0);
        }
    }

    /// <summary>
    /// Times each frame while <see cref="Enabled"/>: what went on scripts, physics, animation, the UI and drawing, and
    /// on the GPU, kept for the last <see cref="FramesKept"/> frames for the editor's Profiler (View › Profiler) to show
    /// as a chart of frames and a timeline of the one picked. The engine times its own parts; a game can time its own
    /// code too, which shows inside whatever it's called from:
    /// <code>
    /// using (Profiler.Sample("Find a path"))
    /// {
    ///     path = navMesh.FindPath(from, to);
    /// }
    /// </code>
    /// Off, as it is unless the Profiler is open, samples cost next to nothing. Only the main thread's are kept.
    /// </summary>
    public static class Profiler
    {
        internal const int CategoryCount = 8;

        private static readonly double _ticksToMilliseconds = 1000.0 / Stopwatch.Frequency;

        // Frames done, oldest first; when full, the oldest is taken off and used again for the next.
        private static readonly List<ProfilerFrame> _frames = new();
        private static ProfilerFrame? _current;
        private static ProfilerFrame? _spare;
        private static long _currentStart;
        private static long _frameNumber;
        private static int _thread;
        private static bool _enabled;
        private static int _framesKept = 600;

        // What's open: a real sample (Sample is its index in the frame) or a gathered one (Node is its index in _nodes).
        private struct Open
        {
            public int Sample;
            public int Node;
            public long Start;
            public int NodesFrom;
        }

        private static Open[] _open = new Open[32];
        private static int _openCount;
        private static int _realDepth;

        // Gathered samples: many calls to one kind of thing added up (every Enemy's Update), as a tree under the real
        // sample they're inside. Kept only till that sample ends, then written out into the frame.
        private struct Node
        {
            public object Key;
            public int Kind;
            public int Parent;
            public ProfilerCategory Category;
            public long Ticks;
            public int Calls;
        }

        private static Node[] _nodes = new Node[64];
        private static int _nodeCount;
        private static int _gathering;
        private static readonly Dictionary<(int Parent, object Key, int Kind), int> _nodeLookup = new();
        private static readonly Dictionary<(Type, int), string> _typeNames = new();
        private static readonly List<int> _children = new();
        private static readonly Comparer<int> _biggestFirst = Comparer<int>.Create((a, b) => _nodes[b].Ticks.CompareTo(_nodes[a].Ticks));

        /// <summary>
        /// Whether frames are being timed. Turning it on starts with the next frame; turning it off drops the one in progress
        /// and keeps those already timed.
        /// </summary>
        public static bool Enabled
        {
            get => _enabled;
            set
            {
                if (_enabled == value) return;
                _enabled = value;
                _current = null;
                _openCount = 0;
                _realDepth = 0;
                _nodeCount = 0;
                _gathering = 0;
            }
        }

        /// <summary>How many frames are kept: 600 by default, ten seconds at 60 frames a second.</summary>
        public static int FramesKept
        {
            get => _framesKept;
            set
            {
                _framesKept = Math.Max(value, 1);
                if (_frames.Count > _framesKept) _frames.RemoveRange(0, _frames.Count - _framesKept);
            }
        }

        /// <summary>The frames timed so far, oldest first, up to <see cref="FramesKept"/>. The frame in progress isn't among them till it ends.</summary>
        public static IReadOnlyList<ProfilerFrame> Frames => _frames;

        /// <summary>Goes up whenever a frame is added or the frames are cleared, so a view of them knows when to look again.</summary>
        public static int Version { get; private set; }

        /// <summary>Forgets every frame timed.</summary>
        public static void Clear()
        {
            _frames.Clear();
            Version++;
        }

        /// <summary>
        /// Ends the frame in progress and starts the next. The engine's game loop and the editor call it at the start of
        /// every frame; something running frames of its own (a test) can too.
        /// </summary>
        public static void NextFrame()
        {
            long now = Stopwatch.GetTimestamp();
            if (_current != null)
            {
                // Anything left open (code that threw before its sample ended) ends with the frame.
                while (_openCount > 0) Close(now);
                _current.Milliseconds = (now - _currentStart) * _ticksToMilliseconds;
                _current.Total();
                _frames.Add(_current);
                if (_frames.Count > _framesKept)
                {
                    // The oldest goes, and is used again for the next frame.
                    _spare = _frames[0];
                    _frames.RemoveAt(0);
                }

                _current = null;
                Version++;
            }

            if (!_enabled) return;

            ProfilerFrame frame = _spare ?? new ProfilerFrame();
            _spare = null;

            frame.Reset(++_frameNumber);
            _current = frame;
            _currentStart = now;
            _thread = Environment.CurrentManagedThreadId;
        }

        /// <summary>
        /// Times what's done until the returned scope is disposed (the end of a <c>using</c>), as a sample named
        /// <paramref name="name"/> inside whatever sample it's called from.
        /// </summary>
        public static ProfilerScope Sample(string name, ProfilerCategory category = ProfilerCategory.Scripts)
        {
            if (!Recording) return default;
            Begin(name, category, null, 0);
            return new ProfilerScope(_openCount);
        }

        /// <summary>Starts a sample named <paramref name="name"/>, ended by <see cref="EndSample"/>. <see cref="Sample"/> can't be left unended.</summary>
        public static void BeginSample(string name, ProfilerCategory category = ProfilerCategory.Scripts)
        {
            if (Recording) Begin(name, category, null, 0);
        }

        /// <summary>Ends the last sample <see cref="BeginSample"/> started.</summary>
        public static void EndSample()
        {
            if (Recording && _openCount > 0) Close(Stopwatch.GetTimestamp());
        }

        /// <summary>Whether a sample started now would be kept: on, in a frame, on the main thread.</summary>
        internal static bool Recording => _current != null && Environment.CurrentManagedThreadId == _thread;

        /// <summary>
        /// Starts timing one call of <paramref name="type"/>'s code (a component's Update), added up with every other
        /// call of it in the sample it's inside. <paramref name="starting"/> keeps its Start calls apart. Returns what to
        /// hand <see cref="EndTo"/> once the call's done, which also ends any sample the call left open.
        /// </summary>
        internal static int BeginCall(Type type, bool starting)
        {
            if (!Recording) return 0;
            Begin(null, ProfilerCategory.Scripts, type, starting ? 1 : 0);
            return _openCount;
        }

        /// <summary>Ends samples till only <paramref name="depth"/> - 1 are open: a scope's end, closing whatever was left open inside it too.</summary>
        internal static void EndTo(int depth)
        {
            if (depth <= 0 || !Recording) return;
            long now = Stopwatch.GetTimestamp();
            while (_openCount >= depth) Close(now);
        }

        /// <summary>Hands the frame the GPU's times for its parts, as the renderer reads them.</summary>
        internal static void GpuTimes(IReadOnlyList<GpuPassTime> passes)
        {
            if (!Recording) return;
            _current!.GpuList.Clear();
            for (int i = 0; i < passes.Count; i++) _current.GpuList.Add(passes[i]);
        }

        private static void Begin(string? name, ProfilerCategory category, object? key, int kind)
        {
            long now = Stopwatch.GetTimestamp();
            if (_openCount == _open.Length) Array.Resize(ref _open, _open.Length * 2);

            // Inside a call being added up, samples are added up too, under it.
            if (key != null || _gathering > 0)
            {
                int parent = _gathering > 0 ? _open[_openCount - 1].Node : -1;
                int node = FindNode(parent, key ?? name!, kind, category);
                _open[_openCount++] = new Open { Sample = -1, Node = node, Start = now };
                _gathering++;
                return;
            }

            ProfilerFrame frame = _current!;
            frame.SampleList.Add(new ProfilerSample(name!, category, _realDepth, (now - _currentStart) * _ticksToMilliseconds, 0));
            _open[_openCount++] = new Open { Sample = frame.SampleList.Count - 1, Node = -1, Start = now, NodesFrom = _nodeCount };
            _realDepth++;
        }

        private static void Close(long now)
        {
            Open open = _open[--_openCount];
            if (open.Node >= 0)
            {
                ref Node node = ref _nodes[open.Node];
                node.Ticks += now - open.Start;
                node.Calls++;
                _gathering--;
                return;
            }

            _realDepth--;
            List<ProfilerSample> samples = _current!.SampleList;
            ProfilerSample sample = samples[open.Sample];
            samples[open.Sample] = sample with { Milliseconds = (now - open.Start) * _ticksToMilliseconds };

            if (_nodeCount > open.NodesFrom)
            {
                WriteNodes(-1, open.NodesFrom, sample.Depth + 1, sample.Start);
                _nodeCount = open.NodesFrom;
            }
        }

        private static int FindNode(int parent, object key, int kind, ProfilerCategory category)
        {
            // Lookups left from sample ends earlier this frame point past the end, or at a node used again for something else.
            if (_nodeLookup.TryGetValue((parent, key, kind), out int found) && found < _nodeCount &&
                _nodes[found].Parent == parent && ReferenceEquals(_nodes[found].Key, key) && _nodes[found].Kind == kind) return found;

            if (_nodeCount == _nodes.Length) Array.Resize(ref _nodes, _nodes.Length * 2);
            int index = _nodeCount++;
            _nodes[index] = new Node { Key = key, Kind = kind, Parent = parent, Category = category };
            _nodeLookup[(parent, key, kind)] = index;
            return index;
        }

        /// <summary>Writes the added-up children of <paramref name="parent"/> into the frame, biggest first, one after another from <paramref name="start"/>.</summary>
        private static void WriteNodes(int parent, int from, int depth, double start)
        {
            int first = _children.Count;
            for (int i = from; i < _nodeCount; i++)
            {
                if (_nodes[i].Parent == parent) _children.Add(i);
            }

            int count = _children.Count - first;
            if (count == 0) return;
            _children.Sort(first, count, _biggestFirst);

            double at = start;
            for (int c = 0; c < count; c++)
            {
                int index = _children[first + c];
                Node node = _nodes[index];
                double milliseconds = node.Ticks * _ticksToMilliseconds;
                _current!.SampleList.Add(new ProfilerSample(NameOf(node), node.Category, depth, at, milliseconds, node.Calls));
                WriteNodes(index, from, depth + 1, at);
                at += milliseconds;
            }

            _children.RemoveRange(first, count);
        }

        private static string NameOf(Node node)
        {
            if (node.Key is not Type type) return (string)node.Key;
            if (_typeNames.TryGetValue((type, node.Kind), out string? name)) return name;
            name = node.Kind == 1 ? $"{type.Name} (Start)" : type.Name;
            _typeNames[(type, node.Kind)] = name;
            return name;
        }
    }

    /// <summary>A sample being timed: see <see cref="Profiler.Sample"/>. Disposing it ends the sample.</summary>
    public readonly struct ProfilerScope : IDisposable
    {
        private readonly int _depth;

        internal ProfilerScope(int depth)
        {
            _depth = depth;
        }

        public void Dispose() => Profiler.EndTo(_depth);
    }
}
