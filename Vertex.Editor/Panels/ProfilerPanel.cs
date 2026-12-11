using System.Numerics;

using Vertex.Editor.Gui;
using Vertex.Input;
using Vertex.Rendering;

namespace Vertex.Editor.Panels
{
    /// <summary>
    /// Where each frame's time goes (View › Profiler): a chart of the last frames, each bar coloured by what its time went
    /// on (scripts, physics, animation, rendering, the UI, the editor itself, waiting), and a timeline of the one picked,
    /// with the GPU's parts under it. Click a frame (a spike stands out, marked in red) to stop recording and look into it;
    /// scroll over the timeline to zoom, drag to move along it, double-click a piece to fit it. It records while it's shown
    /// and Record is on.
    /// </summary>
    public sealed class ProfilerPanel : IDockPanel
    {
        private static readonly (ProfilerCategory Category, string Name, Color Color)[] _categories =
        [
            (ProfilerCategory.Scripts, "Scripts", Theme.Hex(0x4C8DF6)),
            (ProfilerCategory.Physics, "Physics", Theme.Hex(0xE8913A)),
            (ProfilerCategory.Animation, "Animation", Theme.Hex(0xA77BEB)),
            (ProfilerCategory.Rendering, "Rendering", Theme.Hex(0x4FB86A)),
            (ProfilerCategory.UI, "UI", Theme.Hex(0x3BB7C4)),
            (ProfilerCategory.Editor, "Editor", Theme.Hex(0x7D8799)),
            (ProfilerCategory.Other, "Other", Theme.Hex(0x5C6068)),
            (ProfilerCategory.Waiting, "Waiting", new Color(1f, 1f, 1f, 0.09f))
        ];

        private static readonly Color _gpuColor = Theme.Hex(0xE26BA8);
        private static readonly Color _spikeColor = Theme.Danger;

        // Steps the chart's height snaps to, in milliseconds: a frame at 240, 120, 60 and 30 a second, and slower.
        private static readonly double[] _chartScales = [4.17, 8.33, 16.67, 33.33, 50, 100, 200, 500, 1000, 2000, 5000];

        private const float _rowHeight = 18f;
        private const float _rowStep = 20f;
        private const float _rulerHeight = 20f;
        private const float _listWidth = 250f;

        private readonly EditorContext _context;
        private bool _recording = true;

        // The frame looked at (its number), or null to follow the newest; and the piece of it picked, if any.
        private long? _picked;
        private long _sampleFrame = -1;
        private int _sample = -1;

        // The stretch of the frame the timeline shows, in milliseconds from its start, once zoomed or moved.
        private double _viewStart, _viewLength;
        private bool _zoomed;
        private long _viewFor = -1;
        private float _dragged;

        // Worked out again when the frames change: the chart's height and the usual frame's length.
        private int _chartVersion = -1;
        private double _scale = 16.67, _usualWork;

        // The selected frame's samples added up by name, biggest own time first.
        private readonly List<(string Name, ProfilerCategory Category, double Own, double Total, int Calls)> _biggest = new();
        private long _biggestFor = -1;

        public ProfilerPanel(EditorContext context)
        {
            _context = context;
        }

        public string Title => "Profiler";
        public Icon Icon => Icons.Profiler;

        /// <summary>The editor frame it was last drawn in: while it isn't shown, the editor stops the profiler.</summary>
        public int ShownFrame { get; private set; } = -1;

        public static Color ColorOf(ProfilerCategory category) => _categories[(int)category].Color;

        // For tests: where the chart of frames was drawn, the frame picked, and whether it's recording.
        internal Rect ChartArea { get; private set; }
        internal long? PickedFrame => _picked;
        internal bool Recording => _recording;

        public void Draw(Rect rect)
        {
            ShownFrame = Ui.Frame;
            Profiler.Enabled = _recording;

            Rect content = PanelFrame.Draw(rect, Title, Icon);
            Rect bar = new(PanelFrame.TitleRight, rect.Y, rect.Right - PanelFrame.TitleRight, PanelFrame.HeaderHeight);
            if (bar.Width < 330f)
            {
                bar = content.TakeTop(34f).Shrink(4f, 0f);
                content = content.CutTop(32f);
            }

            IReadOnlyList<ProfilerFrame> frames = Profiler.Frames;
            ProfilerFrame? frame = Picked(frames);
            DrawHeader(bar, frames);

            Rect inner = content.Shrink(Theme.Padding, 6f);
            if (frames.Count == 0 || frame == null)
            {
                string note = _recording
                    ? "Frames show here as they're timed, the editor's own and the game's while it plays."
                    : "Press Record to time frames: what each one's time goes on, with the slowest standing out.";
                Ui.Text(inner, note, Theme.TextDim, align: 0.5f);
                return;
            }

            float chartHeight = Math.Clamp(inner.Height * 0.32f, 60f, 150f);
            Rect chart = inner.TakeTop(chartHeight);
            Rect legend = inner.CutTop(chartHeight + 4f).TakeTop(24f);
            Rect lower = inner.CutTop(chartHeight + 32f);

            DrawChart(chart, frames, frame);
            DrawLegend(legend, frame);

            if (lower.Width > 700f)
            {
                Rect list = lower.TakeRight(_listWidth);
                lower = lower.CutRight(_listWidth, 10f);
                DrawBiggest(list, frame);
            }

            DrawTimeline(lower, frame);
        }

        /// <summary>The frame being looked at: the picked one while it's still kept, otherwise the newest.</summary>
        private ProfilerFrame? Picked(IReadOnlyList<ProfilerFrame> frames)
        {
            if (frames.Count == 0) return null;
            if (_picked is { } number)
            {
                for (int i = frames.Count - 1; i >= 0; i--)
                {
                    if (frames[i].Number == number) return frames[i];
                }

                _picked = null;
            }

            return frames[^1];
        }

        private void Pick(ProfilerFrame frame)
        {
            _picked = frame.Number;
            _recording = false;
            Profiler.Enabled = false;
        }

        // ---------------------------------------------------------------- The header

        private void DrawHeader(Rect bar, IReadOnlyList<ProfilerFrame> frames)
        {
            var clear = new Rect(bar.Right - Theme.Padding - 26f, bar.Centre.Y - 13f, 26f, 26f);
            if (Widgets.IconButton(Ui.Id("profiler.clear"), clear, Icons.Trash, "Forget the frames timed so far"))
            {
                Profiler.Clear();
                _picked = null;
                _sample = -1;
            }

            var slowest = new Rect(clear.X - 6f - 112f, bar.Centre.Y - 13f, 112f, 26f);
            if (Widgets.Button(Ui.Id("profiler.slowest"), slowest, "Slowest Frame", ButtonStyle.Subtle,
                    "Stops recording and shows the frame kept that did the most work (time spent waiting for the GPU or the screen left out)") && frames.Count > 0)
            {
                ProfilerFrame worst = frames[0];
                foreach (ProfilerFrame candidate in frames)
                {
                    if (candidate.WorkMilliseconds > worst.WorkMilliseconds) worst = candidate;
                }

                Pick(worst);
            }

            var record = new Rect(slowest.X - 6f - 96f, bar.Centre.Y - 13f, 96f, 26f);
            int recordId = Ui.Id("profiler.record");
            Interaction interaction = Ui.Interact(recordId, record);
            Color background = _recording ? _spikeColor.WithAlpha(interaction.Hovered ? 0.3f : 0.22f) : interaction.Hovered ? Theme.ControlHover : Theme.Control;
            Ui.Rect(record, Ui.Smooth(recordId, background, 24f), Theme.ControlRadius);
            Color dot = _recording ? _spikeColor.WithAlpha(0.7f + 0.3f * (0.5f + 0.5f * MathF.Sin(Ui.Time * 5f))) : Theme.TextDim;
            Icons.Record(new Vector2(record.X + 14f, record.Centre.Y), 18f, dot);
            Ui.Text(record.CutLeft(26f), _recording ? "Recording" : "Record", _recording ? Theme.Text : Theme.TextDim);
            Ui.Tooltip(recordId, _recording ? "Stops timing frames, to look at those kept" : "Times frames again, following the newest");
            if (interaction.Clicked)
            {
                _recording = !_recording;
                Profiler.Enabled = _recording;
                if (_recording) _picked = null;
            }
        }

        // ---------------------------------------------------------------- The chart of frames

        private void Measure(IReadOnlyList<ProfilerFrame> frames)
        {
            if (_chartVersion == Profiler.Version) return;
            _chartVersion = Profiler.Version;

            if (frames.Count == 0) return;
            var lengths = new double[frames.Count];
            var work = new double[frames.Count];
            for (int i = 0; i < frames.Count; i++)
            {
                lengths[i] = frames[i].Milliseconds;
                work[i] = frames[i].WorkMilliseconds;
            }

            Array.Sort(lengths);
            Array.Sort(work);
            _usualWork = work[work.Length / 2];

            // Tall enough for every frame, unless one dwarfs the rest (a scene loading): then it's cut off with a mark, so the rest still show.
            double most = lengths[^1], nearlyAll = lengths[Math.Min((int)(lengths.Length * 0.98), lengths.Length - 1)];
            double tall = (most <= nearlyAll * 3 ? most : nearlyAll) * 1.08;
            _scale = _chartScales[^1];
            foreach (double scale in _chartScales)
            {
                if (scale >= tall)
                {
                    _scale = scale;
                    break;
                }
            }
        }

        /// <summary>
        /// Whether a frame did enough more work than usual to stand out as a hitch. Waiting doesn't count: with vsync a frame
        /// can wait longer for the screen without anything being wrong.
        /// </summary>
        private bool IsSpike(ProfilerFrame frame) => frame.WorkMilliseconds > Math.Max(_usualWork * 1.8, _usualWork + 3.0);

        private void DrawChart(Rect chart, IReadOnlyList<ProfilerFrame> frames, ProfilerFrame shown)
        {
            ChartArea = chart;
            Measure(frames);
            Ui.Rect(chart, Theme.Field, Theme.ControlRadius);
            float height = Ui.Smooth(Ui.Id("profiler.scale"), (float)_scale, 14f);
            float perMillisecond = (chart.Height - 4f) / height;
            float column = chart.Width / Profiler.FramesKept;
            float barWidth = column > 3f ? column - 1f : MathF.Max(column, 1f);

            Ui.PushClip(chart);

            // Lines at a frame for 60 and 30 a second, where there's room for them.
            foreach ((double milliseconds, string label) in new[] { (16.67, "16.7 ms · 60 fps"), (33.33, "33.3 ms · 30 fps"), (8.33, "8.3 ms · 120 fps") })
            {
                float y = chart.Bottom - (float)milliseconds * perMillisecond;
                if (y < chart.Y + 12f) continue;
                Ui.Rect(new Rect(chart.X, y, chart.Width, 1f), Theme.BorderStrong);
                Ui.Text(label, new Vector2(chart.X + 6f, y - 14f), Theme.TextFaint, Theme.SmallTextSize - 1f);
            }

            int count = frames.Count;
            for (int i = 0; i < count; i++)
            {
                ProfilerFrame frame = frames[i];
                float x = chart.Right - (count - i) * column;
                float bottom = chart.Bottom;
                foreach ((ProfilerCategory category, _, Color color) in _categories)
                {
                    float h = (float)frame.TimeIn(category) * perMillisecond;
                    if (h < 0.25f) continue;
                    Ui.Rect(new Rect(x, bottom - h, barWidth, h), color);
                    bottom -= h;
                }

                if (bottom < chart.Y) Ui.Rect(new Rect(x, chart.Y, barWidth, 3f), _spikeColor);
                else if (IsSpike(frame)) Ui.Rect(new Rect(x, bottom - 4f, barWidth, 2f), _spikeColor);
            }

            // The frame being looked at.
            int shownIndex = IndexOf(frames, shown);
            if (shownIndex >= 0)
            {
                float x = chart.Right - (count - shownIndex) * column;
                Ui.Rect(new Rect(x - 1f, chart.Y, MathF.Max(barWidth, 1f) + 2f, chart.Height), Theme.Selection);
                Ui.Rect(new Rect(x + barWidth * 0.5f - 0.5f, chart.Y, 1f, chart.Height), Theme.AccentText);
            }

            Ui.PopClip();
            Ui.Outline(chart, Theme.Border, Theme.ControlRadius);

            // Pointing at a frame says what it took; clicking or dragging along picks it.
            int id = Ui.Id("profiler.chart");
            Interaction interaction = Ui.Interact(id, chart);
            if (!interaction.Hovered && !interaction.Held) return;

            int under = count - 1 - (int)MathF.Floor((chart.Right - Ui.Mouse.X) / column);
            if (under < 0 || under >= count) return;
            ProfilerFrame pointed = frames[under];
            float px = chart.Right - (count - under) * column;
            Ui.Rect(new Rect(px, chart.Y, MathF.Max(barWidth, 1f), chart.Height), Theme.Hover);
            if (interaction.Held) Pick(pointed);

            if (!interaction.Held) Card(FrameLines(pointed));
        }

        private static int IndexOf(IReadOnlyList<ProfilerFrame> frames, ProfilerFrame frame)
        {
            for (int i = frames.Count - 1; i >= 0; i--)
            {
                if (ReferenceEquals(frames[i], frame)) return i;
            }

            return -1;
        }

        private static List<(string Text, string Value, Color? Dot)> FrameLines(ProfilerFrame frame)
        {
            var lines = new List<(string, string, Color?)> { ($"Frame {frame.Number}", $"{frame.Milliseconds:0.00} ms", null) };
            foreach ((ProfilerCategory category, string name, Color color) in _categories)
            {
                double time = frame.TimeIn(category);
                if (time >= 0.005) lines.Add((name, $"{time:0.00} ms", category == ProfilerCategory.Waiting ? Theme.TextFaint : color));
            }

            if (frame.GpuPasses.Count > 0) lines.Add(("GPU", $"{frame.GpuMilliseconds:0.00} ms", _gpuColor));
            return lines;
        }

        // ---------------------------------------------------------------- The legend

        private void DrawLegend(Rect row, ProfilerFrame frame)
        {
            double fps = frame.Milliseconds > 0 ? 1000.0 / frame.Milliseconds : 0;
            string title = $"Frame {frame.Number}";
            string length = $"{frame.Milliseconds:0.00} ms  ({fps:0} fps)";
            float x = row.X;
            Ui.Text(title, new Vector2(x, row.Y + 4f), Theme.Text, bold: true);
            x += Ui.TextWidth(title, bold: true) + 8f;
            Ui.Text(length, new Vector2(x, row.Y + 4f), IsSpike(frame) ? _spikeColor : Theme.TextDim);
            x += Ui.TextWidth(length) + 18f;

            foreach ((ProfilerCategory category, string name, Color color) in _categories)
            {
                double time = frame.TimeIn(category);
                if (category == ProfilerCategory.Editor && time < 0.005) continue;
                x = Chip(x, row, name, time, category == ProfilerCategory.Waiting ? Theme.TextFaint : color);
                if (x > row.Right) return;
            }

            if (frame.GpuPasses.Count > 0) Chip(x, row, "GPU", frame.GpuMilliseconds, _gpuColor);
        }

        private static float Chip(float x, Rect row, string name, double milliseconds, Color color)
        {
            string value = $"{milliseconds:0.00}";
            float width = 14f + Ui.TextWidth(name, Theme.SmallTextSize) + 5f + Ui.TextWidth(value, Theme.SmallTextSize);
            if (x + width > row.Right) return row.Right + 1f;
            Ui.Rect(new Rect(x, row.Centre.Y - 4f, 8f, 8f), color, 2f);
            Ui.Text(name, new Vector2(x + 14f, row.Y + 5f), Theme.TextDim, Theme.SmallTextSize);
            Ui.Text(value, new Vector2(x + 14f + Ui.TextWidth(name, Theme.SmallTextSize) + 5f, row.Y + 5f), Theme.Text, Theme.SmallTextSize);
            return x + width + 16f;
        }

        // ---------------------------------------------------------------- The timeline

        private double ToTime(float x, Rect lanes) => _viewStart + (x - lanes.X) / lanes.Width * _viewLength;

        private float ToX(double time, Rect lanes) => lanes.X + (float)((time - _viewStart) / _viewLength) * lanes.Width;

        private void FitView(ProfilerFrame frame)
        {
            _viewStart = 0;
            _viewLength = Math.Max(frame.Milliseconds, 0.05);
            _zoomed = false;
        }

        private void DrawTimeline(Rect area, ProfilerFrame frame)
        {
            if (_viewFor != frame.Number)
            {
                // Following the newest keeps a zoom; a frame picked starts whole.
                if (!_zoomed || _picked != null) FitView(frame);
                _viewFor = frame.Number;
            }

            if (_sampleFrame != frame.Number) _sample = -1;

            Ui.Rect(area, Theme.Field, Theme.ControlRadius);
            Rect ruler = area.TakeTop(_rulerHeight);
            Rect lanes = area.CutTop(_rulerHeight + 4f).Shrink(6f, 0f);
            IReadOnlyList<ProfilerSample> samples = frame.Samples;
            IReadOnlyList<GpuPassTime> gpu = frame.GpuPasses;
            Rect gpuLane = gpu.Count > 0 ? lanes.TakeBottom(_rowHeight + 18f) : default;
            if (gpu.Count > 0) lanes = lanes.CutBottom(_rowHeight + 22f);

            int id = Ui.Id("profiler.timeline");
            Interaction interaction = Ui.Interact(id, area);
            Ui.ScrollArea(id, area);
            Zoom(id, lanes, frame);

            Ui.PushClip(area);
            DrawRuler(ruler.Shrink(6f, 0f), frame);

            // Where the frame ends: the next one starts there.
            float end = ToX(frame.Milliseconds, lanes);
            Ui.Rect(new Rect(end, ruler.Bottom, 1f, area.Bottom - ruler.Bottom), Theme.BorderStrong);

            (int Index, bool Gpu)? hovered = null;
            for (int i = 0; i < samples.Count; i++)
            {
                ProfilerSample sample = samples[i];
                var bar = new Rect(ToX(sample.Start, lanes), lanes.Y + sample.Depth * _rowStep, 0f, _rowHeight);
                bar = bar with { Width = MathF.Max(ToX(sample.End, lanes) - bar.X, 1f) };
                if (bar.Right < lanes.X || bar.X > lanes.Right || bar.Y > lanes.Bottom) continue;
                bool picked = i == _sample;
                DrawBar(bar, sample.Name, sample.Milliseconds, ColorOf(sample.Category), picked, sample.Category == ProfilerCategory.Waiting);
                if (interaction.Hovered && bar.Contains(Ui.Mouse)) hovered = (i, false);
            }

            if (gpu.Count > 0)
            {
                Ui.Rect(new Rect(area.X, gpuLane.Y - 4f, area.Width, 1f), Theme.Border);
                Ui.Text("GPU  (a frame or two behind)", new Vector2(gpuLane.X, gpuLane.Y), Theme.TextFaint, Theme.SmallTextSize - 1f);
                double at = 0;
                for (int i = 0; i < gpu.Count; i++)
                {
                    var bar = new Rect(ToX(at, lanes), gpuLane.Bottom - _rowHeight, 0f, _rowHeight);
                    bar = bar with { Width = MathF.Max(ToX(at + gpu[i].Milliseconds, lanes) - bar.X, 1f) };
                    at += gpu[i].Milliseconds;
                    if (bar.Right < lanes.X || bar.X > lanes.Right) continue;
                    DrawBar(bar, gpu[i].Pass, gpu[i].Milliseconds, _gpuColor, false, false);
                    if (interaction.Hovered && bar.Contains(Ui.Mouse)) hovered = (i, true);
                }
            }

            Ui.PopClip();
            Ui.Outline(area, Theme.Border, Theme.ControlRadius);

            // Dragging moves along it; a click picks a piece (or nothing); a double-click fits a piece, or the whole frame.
            if (interaction.Pressed) _dragged = 0f;
            if (interaction.Held && Ui.MouseDelta.X != 0f)
            {
                _dragged += MathF.Abs(Ui.MouseDelta.X);
                if (_dragged > 3f)
                {
                    _viewStart -= Ui.MouseDelta.X / lanes.Width * _viewLength;
                    _zoomed = true;
                    Ui.Cursor = CursorShape.ResizeHorizontal;
                }
            }

            if (interaction.DoubleClicked)
            {
                if (hovered is { Gpu: false } doubleClicked)
                {
                    ProfilerSample sample = samples[doubleClicked.Index];
                    double margin = Math.Max(sample.Milliseconds * 0.08, 0.002);
                    _viewStart = sample.Start - margin;
                    _viewLength = sample.Milliseconds + margin * 2;
                    _zoomed = true;
                }
                else FitView(frame);
            }
            else if (interaction.Released && _dragged <= 3f)
            {
                _sample = hovered is { Gpu: false } clicked ? clicked.Index : -1;
                _sampleFrame = frame.Number;
            }

            if (hovered is { } over && !interaction.Held)
            {
                if (over.Gpu) Card([(gpu[over.Index].Pass, $"{gpu[over.Index].Milliseconds:0.000} ms", _gpuColor), ("On the GPU", "", null)]);
                else Card(SampleLines(samples[over.Index], frame));
            }
        }

        private void Zoom(int id, Rect lanes, ProfilerFrame frame)
        {
            if (Ui.ScrollTarget != id || InputSystem.ScrollDelta == 0f) return;
            double anchor = ToTime(Ui.Mouse.X, lanes);
            double longest = Math.Max(frame.Milliseconds, 0.05) * 1.5;
            _viewLength = Math.Clamp(_viewLength * MathF.Pow(0.8f, InputSystem.ScrollDelta), 0.002, longest);
            _viewStart = anchor - (Ui.Mouse.X - lanes.X) / lanes.Width * _viewLength;
            _zoomed = true;
        }

        private void DrawRuler(Rect ruler, ProfilerFrame frame)
        {
            // About one mark every 90 units, on a round number of milliseconds.
            double step = 0.001;
            double wanted = _viewLength * 90.0 / Math.Max(ruler.Width, 1f);
            foreach (double candidate in new[] { 0.001, 0.002, 0.005, 0.01, 0.02, 0.05, 0.1, 0.2, 0.5, 1, 2, 5, 10, 20, 50, 100, 200, 500, 1000 })
            {
                step = candidate;
                if (candidate >= wanted) break;
            }

            string format = step >= 1 ? "0" : step >= 0.1 ? "0.0" : step >= 0.01 ? "0.00" : "0.000";
            double first = Math.Ceiling(_viewStart / step) * step;
            for (double t = first; t <= _viewStart + _viewLength; t += step)
            {
                float x = ruler.X + (float)((t - _viewStart) / _viewLength) * ruler.Width;
                Ui.Rect(new Rect(x, ruler.Bottom - 5f, 1f, 5f), Theme.TextFaint);
                Ui.Text($"{t.ToString(format)} ms", new Vector2(x + 3f, ruler.Y + 2f), Theme.TextFaint, Theme.SmallTextSize - 1f);
            }

            Ui.Rect(new Rect(ruler.X - 6f, ruler.Bottom, ruler.Width + 12f, 1f), Theme.Border);
        }

        private static void DrawBar(Rect bar, string name, double milliseconds, Color color, bool picked, bool faint)
        {
            Ui.Rect(bar, faint ? new Color(1f, 1f, 1f, 0.07f) : color.WithAlpha(0.88f), bar.Width > 4f ? 2f : 0f);
            if (picked) Ui.Outline(bar.Grow(1f), Color.White, 3f, 1.5f);
            if (bar.Width < 34f) return;

            string text = Ui.Fit($"{name}  {milliseconds:0.00} ms", bar.Width - 8f, Theme.SmallTextSize);
            if (text.Length == 0) return;
            float left = MathF.Max(bar.X, 0f);
            Ui.Text(new Rect(left + 4f, bar.Y, bar.Right - left - 6f, bar.Height), text, faint ? Theme.TextDim : Color.White, size: Theme.SmallTextSize);
        }

        private static List<(string Text, string Value, Color? Dot)> SampleLines(ProfilerSample sample, ProfilerFrame frame)
        {
            var lines = new List<(string, string, Color?)>
            {
                (sample.Name, $"{sample.Milliseconds:0.000} ms", ColorOf(sample.Category)),
                (_categories[(int)sample.Category].Name, $"{sample.Milliseconds / Math.Max(frame.Milliseconds, 0.0001):0%} of the frame", null)
            };

            if (sample.Calls > 1) lines.Add(($"{sample.Calls} calls, added up", $"{sample.Milliseconds / sample.Calls * 1000:0.0} µs each", null));
            return lines;
        }

        // ---------------------------------------------------------------- Where the time went

        private void DrawBiggest(Rect area, ProfilerFrame frame)
        {
            if (_biggestFor != frame.Number) Gather(frame);

            Ui.Text(new Rect(area.X, area.Y, area.Width, 18f), "MOST WORK, OWN TIME", Theme.TextFaint, size: 10.5f, bold: true);
            Rect rows = area.CutTop(22f);
            Ui.PushClip(rows);
            float y = rows.Y;
            for (int i = 0; i < _biggest.Count && y < rows.Bottom; i++)
            {
                (string name, ProfilerCategory category, double own, double total, int calls) = _biggest[i];
                var row = new Rect(rows.X, y, rows.Width, 22f);
                int id = Ui.Id(Ui.Id("profiler.biggest"), name);
                Interaction interaction = Ui.Interact(id, row);
                bool picked = _sample >= 0 && _sample < frame.Samples.Count && frame.Samples[_sample].Name == name;
                if (picked) Ui.Rect(row, Theme.Selection, Theme.ControlRadius);
                else if (interaction.Hovered) Ui.Rect(row, Theme.Hover, Theme.ControlRadius);

                Ui.Rect(new Rect(row.X + 6f, row.Centre.Y - 4f, 8f, 8f), category == ProfilerCategory.Waiting ? Theme.TextFaint : ColorOf(category), 2f);
                string value = $"{own:0.00} ms";
                float valueWidth = Ui.TextWidth(value, Theme.SmallTextSize);
                Ui.Text(new Rect(row.X + 20f, row.Y, row.Width - valueWidth - 30f, row.Height), Ui.Fit(name, row.Width - valueWidth - 30f, Theme.SmallTextSize), Theme.Text, size: Theme.SmallTextSize);
                Ui.Text(new Rect(row.Right - valueWidth - 6f, row.Y, valueWidth, row.Height), value, Theme.TextDim, size: Theme.SmallTextSize);
                Ui.Tooltip(id, calls > 1 ? $"{own:0.000} ms of its own ({total:0.000} ms with what's inside it), from {calls} calls" : $"{own:0.000} ms of its own ({total:0.000} ms with what's inside it)");

                if (interaction.Clicked) Show(frame, name);
                y += 22f;
            }

            Ui.PopClip();
        }

        /// <summary>Picks the biggest piece named <paramref name="name"/> in the timeline and zooms to it.</summary>
        private void Show(ProfilerFrame frame, string name)
        {
            int best = -1;
            for (int i = 0; i < frame.Samples.Count; i++)
            {
                if (frame.Samples[i].Name == name && (best < 0 || frame.Samples[i].Milliseconds > frame.Samples[best].Milliseconds)) best = i;
            }

            if (best < 0) return;
            _sample = best;
            _sampleFrame = frame.Number;
            ProfilerSample sample = frame.Samples[best];
            double margin = Math.Max(sample.Milliseconds * 0.25, 0.005);
            _viewStart = sample.Start - margin;
            _viewLength = sample.Milliseconds + margin * 2;
            _zoomed = true;
        }

        /// <summary>Adds the frame's samples up by name, each counting only its own time (not what's inside it).</summary>
        private void Gather(ProfilerFrame frame)
        {
            _biggestFor = frame.Number;
            _biggest.Clear();
            IReadOnlyList<ProfilerSample> samples = frame.Samples;
            var own = new double[samples.Count];
            var open = new List<int>();
            for (int i = 0; i < samples.Count; i++)
            {
                own[i] += samples[i].Milliseconds;
                while (open.Count > 0 && samples[open[^1]].Depth >= samples[i].Depth) open.RemoveAt(open.Count - 1);
                if (open.Count > 0) own[open[^1]] -= samples[i].Milliseconds;
                open.Add(i);
            }

            var byName = new Dictionary<string, int>();
            for (int i = 0; i < samples.Count; i++)
            {
                ProfilerSample sample = samples[i];
                double mine = Math.Max(own[i], 0);
                if (byName.TryGetValue(sample.Name, out int at))
                {
                    var (name, category, ownSum, total, calls) = _biggest[at];
                    _biggest[at] = (name, category, ownSum + mine, total + sample.Milliseconds, calls + sample.Calls);
                }
                else
                {
                    byName[sample.Name] = _biggest.Count;
                    _biggest.Add((sample.Name, sample.Category, mine, sample.Milliseconds, sample.Calls));
                }
            }

            _biggest.Sort((a, b) => b.Own.CompareTo(a.Own));
            // Waiting isn't work to cut down: it's in the legend.
            _biggest.RemoveAll(entry => entry.Own < 0.001 || entry.Category == ProfilerCategory.Waiting);
        }

        // ---------------------------------------------------------------- A card by the mouse

        /// <summary>A card of lines beside the mouse, drawn over everything: a name (with a coloured dot) and a value on each.</summary>
        private static void Card(List<(string Text, string Value, Color? Dot)> lines)
        {
            Vector2 at = Ui.ToScreen(Ui.Mouse);
            Ui.Overlay(() =>
            {
                float width = 0f;
                foreach ((string text, string value, _) in lines)
                {
                    width = MathF.Max(width, Ui.TextWidth(text, Theme.SmallTextSize) + Ui.TextWidth(value, Theme.SmallTextSize) + 46f);
                }

                width = MathF.Min(width, 380f);
                var rect = new Rect(at.X + 14f, at.Y + 16f, width, lines.Count * 18f + 12f);
                if (rect.Right > UI.Canvas.Width - 4f) rect = rect with { X = at.X - 14f - rect.Width };
                if (rect.Bottom > UI.Canvas.Height - 4f) rect = rect with { Y = at.Y - 8f - rect.Height };

                Ui.Shadow(rect, 5f, 10f, 0.7f);
                Ui.Rect(rect, Theme.Popup, 5f);
                Ui.Outline(rect, Theme.BorderStrong, 5f);
                float y = rect.Y + 6f;
                for (int i = 0; i < lines.Count; i++)
                {
                    (string text, string value, Color? dot) = lines[i];
                    float left = rect.X + 8f;
                    if (dot is { } color)
                    {
                        Ui.Rect(new Rect(left, y + 5f, 8f, 8f), color, 2f);
                        left += 14f;
                    }

                    Color textColor = i == 0 ? Theme.Text : Theme.TextDim;
                    float valueWidth = Ui.TextWidth(value, Theme.SmallTextSize);
                    Ui.Text(new Rect(left, y, rect.Right - left - valueWidth - 14f, 18f), Ui.Fit(text, rect.Right - left - valueWidth - 14f, Theme.SmallTextSize, i == 0), textColor, size: Theme.SmallTextSize, bold: i == 0);
                    Ui.Text(new Rect(rect.Right - valueWidth - 8f, y, valueWidth, 18f), value, textColor, size: Theme.SmallTextSize);
                    y += 18f;
                }
            });
        }
    }
}
