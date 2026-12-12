using System.Numerics;

namespace Vertex.Rendering
{
    /// <summary>
    /// Draws a picture flat in the world at its object: a 2D game's characters, tiles and pickups, or a flat cut-out in a
    /// 3D one. Its size comes from the picture's pixels and <see cref="PixelsPerUnit"/>, times the object's scale. A
    /// picture with several frames on it in a grid (a sprite sheet) shows one, chosen by <see cref="Frame"/>; a
    /// <see cref="SpriteAnimator"/> plays through them. With no texture, it's a square of its colour a unit across.
    /// </summary>
    public sealed class SpriteRenderer : FlatRenderer
    {
        [Tooltip("The picture. Its see-through parts show what's behind")]
        public Texture? Texture { get; set; }

        [Tooltip("Multiplied with the picture: white leaves it as it is. Its alpha fades it out")]
        public Color Color { get; set; } = Color.White;

        [Tooltip("How many of the picture's pixels make one unit (a metre) across in the world")]
        public float PixelsPerUnit { get; set; } = 100f;

        [Tooltip("The point of the picture at the object's position: (0.5, 0.5) its middle, (0.5, 0) the middle of its bottom edge")]
        public Vector2 Pivot { get; set; } = new(0.5f);

        [Tooltip("Shows it mirrored left to right: a character turning round")]
        public bool FlipX { get; set; }

        [Tooltip("Shows it upside down")]
        public bool FlipY { get; set; }

        [Tooltip("Draws it with sharp, square pixels rather than smoothing between them: for pixel art")]
        public bool Pixelated { get; set; }

        [Tooltip("Lit by the scene's 2D lights (see Light2D), dark where none reach. In a scene without 2D lights it's drawn as it is")]
        public bool Lit { get; set; } = true;

        [Tooltip("Simple draws the whole picture at its own size; Sliced keeps the Border's corners and edges their size and stretches the middle to Draw Size; Tiled repeats it to fill Draw Size")]
        public SpriteDrawMode DrawMode { get; set; }

        [Tooltip("How big it's drawn when Sliced or Tiled, in units, before the object's scale")]
        [ShowWhen(nameof(DrawMode), SpriteDrawMode.Sliced, SpriteDrawMode.Tiled)]
        public Vector2 DrawSize { get; set; } = Vector2.One;

        [Tooltip("The picture's edges that keep their size when it's Sliced (and aren't repeated when it's Tiled), in pixels: left, bottom, right, top")]
        [ShowWhen(nameof(DrawMode), SpriteDrawMode.Sliced, SpriteDrawMode.Tiled)]
        public Vector4 Border { get; set; }

        [Header("Sprite Sheet")]
        [Tooltip("How many frames across the picture is cut into")]
        public int Columns { get; set; } = 1;

        [Tooltip("How many frames down the picture is cut into")]
        public int Rows { get; set; } = 1;

        [Tooltip("Which frame it shows, counting along each row from the top-left, from 0")]
        public int Frame { get; set; }

        /// <summary>How many frames the sheet has.</summary>
        public int FrameCount => Math.Max(Columns, 1) * Math.Max(Rows, 1);

        /// <summary>The size of one frame in the world, in units, before the object's scale.</summary>
        public Vector2 Size
        {
            get
            {
                if (Texture is not { Width: > 0, Height: > 0 } texture) return Vector2.One;
                Vector2 pixels = new Vector2(texture.Width, texture.Height) / new Vector2(Math.Max(Columns, 1), Math.Max(Rows, 1));
                return pixels / MathF.Max(PixelsPerUnit, 0.001f);
            }
        }

        /// <summary>How big it's drawn, in units, before the object's scale: one frame's <see cref="Size"/>, or <see cref="DrawSize"/> when sliced or tiled.</summary>
        public Vector2 ShownSize => DrawMode == SpriteDrawMode.Simple ? Size : DrawSize;

        internal override void Collect(List<WorldQuad> into, in ViewAxes view)
        {
            int columns = Math.Max(Columns, 1), rows = Math.Max(Rows, 1);
            int frame = ((Frame % FrameCount) + FrameCount) % FrameCount;
            int column = frame % columns, row = frame / columns;
            var uvMin = new Vector2(column / (float)columns, row / (float)rows);
            var uvMax = new Vector2((column + 1) / (float)columns, (row + 1) / (float)rows);

            Vector2 picture = Size;
            Vector2 size = ShownSize;
            Vector4 border = Vector4.Zero;
            if (DrawMode != SpriteDrawMode.Simple && Texture is { Width: > 0, Height: > 0 } texture)
            {
                // The border in pixels, as shares of one frame.
                var framePixels = new Vector2(texture.Width / (float)columns, texture.Height / (float)rows);
                border = Border / new Vector4(framePixels, framePixels.X, framePixels.Y);
            }

            Matrix4x4 world = DrawMatrix(view);
            SpritePieces.Add(into, Texture, uvMin, uvMax, -Pivot * size, size, picture, DrawMode, border, FlipX, FlipY, world, Color, Pixelated, Lit,
                GameObject.Layer);
        }
    }

    /// <summary>
    /// One animation a <see cref="SpriteAnimator"/> can play by name: a stretch of its sprite's sheet, or separate
    /// pictures shown in turn.
    /// </summary>
    public sealed class SpriteClip
    {
        [Tooltip("What it's called, to play it from code: Play(\"Walk\")")]
        public string Name { get; set; } = "Clip";

        [Tooltip("The sheet's frame it starts on, counting from 0")]
        public int FirstFrame { get; set; }

        [Tooltip("How many of the sheet's frames it plays. 0 plays to the end of the sheet")]
        public int FrameCount { get; set; }

        [Tooltip("Pictures shown in turn instead of the sheet's frames, each whole. Empty to use the sheet")]
        public List<Texture?> Pictures { get; set; } = new();

        [Tooltip("How many frames a second")]
        [Range(0f, 60f)]
        public float FramesPerSecond { get; set; } = 12f;

        [Tooltip("Starts again from its first frame when it reaches the last")]
        public bool Loop { get; set; } = true;
    }

    /// <summary>
    /// Plays through the frames of its object's <see cref="SpriteRenderer"/>: a character walking, a coin spinning, a
    /// fire flickering. Give it <see cref="Clips"/> (Idle, Walk, Jump...) and play them by name, or on its own it plays
    /// from <see cref="FirstFrame"/> for <see cref="FrameCount"/> frames of the sprite's sheet.
    /// </summary>
    public sealed class SpriteAnimator : Component
    {
        [Tooltip("The frame it starts on, counting from 0, when no clip is playing")]
        public int FirstFrame { get; set; }

        [Tooltip("How many frames it plays when no clip is playing. 0 plays to the end of the sheet")]
        public int FrameCount { get; set; }

        [Tooltip("How many frames a second, when no clip is playing")]
        [Range(0f, 60f)]
        public float FramesPerSecond { get; set; } = 12f;

        [Tooltip("Starts again from the first frame when it reaches the last, when no clip is playing")]
        public bool Loop { get; set; } = true;

        [Tooltip("Starts playing as soon as the game does")]
        public bool PlayOnStart { get; set; } = true;

        [Tooltip("How fast every clip plays: 2 is twice as fast, 0.5 half")]
        [Range(0f, 4f)]
        public float Speed { get; set; } = 1f;

        [Header("Clips")]
        [Tooltip("Animations to play by name: Play(\"Walk\")")]
        public List<SpriteClip> Clips { get; set; } = new();

        [Tooltip("The clip it plays when the game starts. Empty plays the frames above")]
        [Choices(nameof(ClipNames))]
        public string StartClip { get; set; } = "";

        /// <summary>The clips' names, for the inspector's choice of <see cref="StartClip"/>.</summary>
        public IEnumerable<string> ClipNames() => Clips.Select(c => c.Name).Prepend("");

        /// <summary>Whether it's playing.</summary>
        public bool IsPlaying { get; private set; }

        /// <summary>The name of the clip playing (or stopped on), or null when it's playing the frames set on it.</summary>
        public string? Clip => _clip?.Name;

        /// <summary>Raised when it plays its last frame, if it doesn't loop.</summary>
        public event Action? Finished;

        /// <summary>Raised as each frame is shown, with which one of the clip it is (from 0): a footstep on the walk's frame 2.</summary>
        public event Action<int>? FrameShown;

        private SpriteClip? _clip;
        private float _time;
        private int _shown = -1;
        private Texture? _sheet;
        private bool _showingPicture;
        private string? _missing;

        /// <summary>Plays from the first frame; or, with a first frame and count, that stretch of the sheet ("walk" might be 4 to 7).</summary>
        public void Play(int? firstFrame = null, int? frameCount = null)
        {
            if (firstFrame is int first) FirstFrame = first;
            if (frameCount is int count) FrameCount = count;
            _clip = null;
            Restart();
        }

        /// <summary>
        /// Plays the clip called <paramref name="clip"/> from its start; if it's already playing, it carries on (so it
        /// can be called every frame), unless <paramref name="restart"/>. Says so, once, if there's no such clip.
        /// </summary>
        public void Play(string clip, bool restart = false)
        {
            SpriteClip? found = Clips.Find(c => string.Equals(c.Name, clip, StringComparison.Ordinal))
                ?? Clips.Find(c => string.Equals(c.Name, clip, StringComparison.OrdinalIgnoreCase));
            if (found == null)
            {
                if (_missing != clip) Log.Warning($"{GameObject.Name}'s Sprite Animator has no clip called \"{clip}\"");
                _missing = clip;
                return;
            }

            if (found == _clip && IsPlaying && !restart) return;
            _clip = found;
            Restart();
        }

        private void Restart()
        {
            _time = 0f;
            _shown = -1;
            IsPlaying = true;
            Show();
        }

        /// <summary>Stops on the frame it's showing.</summary>
        public void Stop() => IsPlaying = false;

        protected internal override void Start()
        {
            if (!PlayOnStart) return;
            if (!string.IsNullOrEmpty(StartClip) && Clips.Exists(c => c.Name == StartClip)) Play(StartClip);
            else Play();
        }

        private float Rate => MathF.Max(_clip?.FramesPerSecond ?? FramesPerSecond, 0f) * MathF.Max(Speed, 0f);
        private bool Loops => _clip?.Loop ?? Loop;

        protected internal override void Update()
        {
            if (!IsPlaying) return;

            _time += Time.DeltaTime;
            int frames = Frames();
            if (!Loops && _time * Rate >= frames)
            {
                _time = frames / MathF.Max(Rate, 0.001f);
                IsPlaying = false;
                Show();
                Finished?.Invoke();
                return;
            }

            Show();
        }

        private int Frames()
        {
            if (_clip is { Pictures.Count: > 0 } pictures) return pictures.Pictures.Count;
            int sheet = GetComponent<SpriteRenderer>()?.FrameCount ?? 1;
            int first = _clip?.FirstFrame ?? FirstFrame, count = _clip?.FrameCount ?? FrameCount;
            return count > 0 ? count : Math.Max(sheet - first, 1);
        }

        private void Show()
        {
            if (GetComponent<SpriteRenderer>() is not { } sprite) return;

            int frames = Frames();
            int step = (int)MathF.Floor(_time * Rate);
            step = Loops ? step % frames : Math.Min(step, frames - 1);

            if (_clip is { Pictures.Count: > 0 } clip)
            {
                // Each picture whole: the sheet's own picture is put back when a clip of the sheet plays.
                if (!_showingPicture) _sheet = sprite.Texture;
                _showingPicture = true;
                sprite.Texture = clip.Pictures[step];
                sprite.Frame = 0;
            }
            else
            {
                if (_showingPicture) sprite.Texture = _sheet;
                _showingPicture = false;
                sprite.Frame = (_clip?.FirstFrame ?? FirstFrame) + step;
            }

            if (step != _shown)
            {
                _shown = step;
                FrameShown?.Invoke(step);
            }
        }
    }
}
