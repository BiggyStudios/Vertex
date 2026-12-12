using System.Numerics;

namespace Vertex.Rendering
{
    /// <summary>
    /// Packs many pictures into one texture, so sprites and tiles using any of them draw together in one go rather than
    /// one picture at a time. Make one in the editor (Create › Data Asset › Sprite Atlas) and list its pictures, or name
    /// a folder of them. Nothing else changes: every sprite, tilemap and sprite animation using a packed picture draws it
    /// from the atlas by itself, in the editor and the game. A picture that doesn't fit in <see cref="MaxSize"/> is drawn
    /// on its own, as before.
    /// </summary>
    public sealed class SpriteAtlas : DataAsset
    {
        [Tooltip("The pictures it packs together")]
        public List<Texture?> Pictures { get; set; } = new();

        [Tooltip("Packs every picture in this folder of the Assets folder too, and the folders in it: Sprites/Enemies, say. Empty for none")]
        public string Folder { get; set; } = "";

        [Tooltip("Pixels round each picture filled with its own edge, so smoothing never takes in a neighbour's")]
        [Range(0f, 8f)]
        public int Padding { get; set; } = 2;

        [Tooltip("The most the packed texture may be across and down, in pixels")]
        public int MaxSize { get; set; } = 4096;

        /// <summary>The packed texture, made when it's first wanted and again when the pictures change; null with none.</summary>
        public Texture? Texture
        {
            get
            {
                Refresh();
                return _packed;
            }
        }

        /// <summary>Where each picture went in <see cref="Texture"/>: its top-left and size, as shares of the texture.</summary>
        private readonly Dictionary<Texture, (Vector2 Min, Vector2 Size)> _places = new();

        private Texture? _packed;
        private string? _packedFor;

        /// <summary>Whether <paramref name="picture"/> is packed in it, and where.</summary>
        public bool Contains(Texture picture) => Texture != null && _places.ContainsKey(picture);

        /// <summary>Its pictures: those listed, then those in the folder, each once.</summary>
        private List<Texture> PicturesNow()
        {
            var found = new List<Texture>();
            var seen = new HashSet<Texture>();
            foreach (Texture? picture in Pictures)
            {
                if (picture != null && seen.Add(picture)) found.Add(picture);
            }

            if (!string.IsNullOrWhiteSpace(Folder))
            {
                foreach (string root in Application.AssetFolders)
                {
                    string folder = Path.Combine(root, Folder.Trim().Replace('\\', '/').Trim('/'));
                    IEnumerable<string> files;
                    try
                    {
                        files = AssetFiles.Files(folder).Where(IsPicture).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                        continue;
                    }

                    foreach (string file in files)
                    {
                        try
                        {
                            Texture picture = Assets.LoadTexture(file);
                            if (seen.Add(picture)) found.Add(picture);
                        }
                        catch (Exception exception)
                        {
                            Log.Warning($"Sprite atlas {Name}: couldn't read {Path.GetFileName(file)}: {exception.Message}");
                        }
                    }
                }
            }

            return found;
        }

        private static bool IsPicture(string file) =>
            Path.GetExtension(file).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".tga" or ".bmp" or ".gif";

        /// <summary>What the packing depends on, so it's only done again when that changes.</summary>
        private string KeyOf(List<Texture> pictures)
        {
            var key = new System.Text.StringBuilder();
            key.Append(Padding).Append('|').Append(MaxSize).Append('|').Append(Folder);
            foreach (Texture picture in pictures)
            {
                key.Append('|').Append(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(picture)).Append(':').Append(picture.Version)
                    .Append(':').Append(picture.Width).Append('x').Append(picture.Height);
            }

            return key.ToString();
        }

        // The folder's files are listed when it's packed, not every frame: Refresh only notices the listed pictures change.
        private List<Texture>? _pictures;
        private int _listedCount = -1;

        /// <summary>Packs it again if its pictures (or settings) have changed since it was last packed. Returns whether it did.</summary>
        internal bool Refresh()
        {
            if (_pictures == null || _listedCount != Pictures.Count || _folderPacked != Folder) _pictures = PicturesNow();
            _listedCount = Pictures.Count;
            _folderPacked = Folder;

            // A listed picture swapped for another: list them again.
            foreach (Texture? listed in Pictures)
            {
                if (listed != null && !_pictures.Contains(listed))
                {
                    _pictures = PicturesNow();
                    break;
                }
            }

            string key = KeyOf(_pictures);
            if (key == _packedFor) return false;
            Pack(_pictures);
            _packedFor = key;
            return true;
        }

        private string? _folderPacked;

        /// <summary>Lists the folder's pictures again (new ones added to it), and packs again if they've changed.</summary>
        public void Repack()
        {
            _pictures = null;
            _packedFor = null;
            Refresh();
            _lookupStale = true;
        }

        private void Pack(List<Texture> pictures)
        {
            _places.Clear();
            Texture? old = _packed;
            _packed = null;
            if (pictures.Count > 0)
            {
                int padding = Math.Clamp(Padding, 0, 64);
                int most = Math.Clamp(MaxSize, 16, 16384);
                (int width, int height, List<(Texture Picture, int X, int Y)> placed) = Place(pictures, padding, most);
                if (placed.Count > 0)
                {
                    var pixels = new byte[width * height * 4];
                    foreach ((Texture picture, int x, int y) in placed)
                    {
                        Copy(picture, pixels, width, height, x, y, padding);
                        _places[picture] = (new Vector2(x / (float)width, y / (float)height), new Vector2(picture.Width / (float)width, picture.Height / (float)height));
                    }

                    // Smoothed like the first picture; clamped, as a sprite never repeats; no smaller copies, which would
                    // blur neighbours into each other.
                    Texture first = placed[0].Picture;
                    _packed = new Texture(width, height, pixels)
                    {
                        Wrap = TextureWrap.Clamp,
                        Filter = first.Filter,
                        Mipmaps = false,
                        Source = Source != null ? Source + "#packed" : null
                    };
                }
            }

            old?.Dispose();
            _lookupStale = true;
        }

        /// <summary>
        /// Where each picture goes, tallest first along shelves: the smallest power-of-two texture they fit in, wider
        /// before taller, up to <paramref name="most"/>. Those that don't fit even then are left out.
        /// </summary>
        private static (int Width, int Height, List<(Texture, int, int)> Placed) Place(List<Texture> pictures, int padding, int most)
        {
            List<Texture> tallestFirst = pictures.Where(p => p.Width > 0 && p.Height > 0)
                .OrderByDescending(p => p.Height).ThenByDescending(p => p.Width).ToList();
            long area = tallestFirst.Sum(p => (long)(p.Width + padding * 2) * (p.Height + padding * 2));
            int width = 16, height = 16;
            while ((long)width * height < area && (width < most || height < most))
            {
                if (width <= height && width < most) width *= 2;
                else height *= 2;
            }

            while (true)
            {
                List<(Texture, int, int)>? placed = TryPlace(tallestFirst, padding, width, height, out bool all);
                if (all || (width >= most && height >= most)) return (width, height, placed!);
                if (width <= height && width < most) width *= 2;
                else height = Math.Min(height * 2, most);
            }
        }

        private static List<(Texture, int, int)> TryPlace(List<Texture> pictures, int padding, int width, int height, out bool all)
        {
            var placed = new List<(Texture, int, int)>();
            all = true;
            int x = 0, y = 0, shelf = 0;
            foreach (Texture picture in pictures)
            {
                int w = picture.Width + padding * 2, h = picture.Height + padding * 2;
                if (w > width || h > height)
                {
                    all = false;
                    continue;
                }

                if (x + w > width)
                {
                    x = 0;
                    y += shelf;
                    shelf = 0;
                }

                if (y + h > height)
                {
                    all = false;
                    continue;
                }

                placed.Add((picture, x + padding, y + padding));
                x += w;
                shelf = Math.Max(shelf, h);
            }

            return placed;
        }

        /// <summary>Copies the picture in at (x, y), its edge pixels carried on <paramref name="padding"/> pixels each way.</summary>
        private static void Copy(Texture picture, byte[] into, int width, int height, int x, int y, int padding)
        {
            byte[] from = picture.Pixels;
            int w = picture.Width, h = picture.Height;
            for (int row = -padding; row < h + padding; row++)
            {
                int toY = y + row;
                if (toY < 0 || toY >= height) continue;
                int fromRow = Math.Clamp(row, 0, h - 1);
                for (int column = -padding; column < w + padding; column++)
                {
                    int toX = x + column;
                    if (toX < 0 || toX >= width) continue;
                    int fromColumn = Math.Clamp(column, 0, w - 1);
                    Buffer.BlockCopy(from, (fromRow * w + fromColumn) * 4, into, (toY * width + toX) * 4, 4);
                }
            }
        }

        protected internal override void OnLoaded()
        {
            _pictures = null;
            _packedFor = null;
            Register(this);
        }

        // ---- Every atlas in the game, so sprites find theirs --------------------------------------------------------

        private static readonly List<SpriteAtlas> _atlases = new();
        private static readonly Dictionary<Texture, (Texture Atlas, Vector2 Min, Vector2 Size)> _lookup = new();
        private static bool _scanned, _lookupStale;

        /// <summary>Starts using <paramref name="atlas"/> (one made in code, say): pictures in it draw from it from now on.</summary>
        public static void Register(SpriteAtlas atlas)
        {
            if (!_atlases.Contains(atlas)) _atlases.Add(atlas);
            _lookupStale = true;
        }

        /// <summary>Stops using every atlas, and looks for them again in the Assets folder when next wanted (a new project).</summary>
        public static void Forget()
        {
            _atlases.Clear();
            _lookup.Clear();
            _scanned = false;
            _lookupStale = false;
        }

        /// <summary>
        /// Looks through the Assets folder for atlases, the first time it's wanted, and packs any whose pictures have
        /// changed. Called once a frame, before sprites are gathered.
        /// </summary>
        internal static void RefreshAll()
        {
            if (!_scanned)
            {
                _scanned = true;
                FindInAssets();
            }

            foreach (SpriteAtlas atlas in _atlases)
            {
                if (atlas.Refresh()) _lookupStale = true;
            }

            if (!_lookupStale) return;
            _lookupStale = false;
            _lookup.Clear();
            foreach (SpriteAtlas atlas in _atlases)
            {
                if (atlas._packed is not { } packed) continue;
                foreach ((Texture picture, (Vector2 min, Vector2 size)) in atlas._places) _lookup.TryAdd(picture, (packed, min, size));
            }
        }

        /// <summary>The atlas <paramref name="picture"/> is packed in, and where, or null.</summary>
        internal static (Texture Atlas, Vector2 Min, Vector2 Size)? Find(Texture picture) =>
            _lookup.Count > 0 && _lookup.TryGetValue(picture, out var found) ? found : null;

        private static void FindInAssets()
        {
            string typeName = typeof(SpriteAtlas).FullName!;
            foreach (string root in Application.AssetFolders)
            {
                List<string> files;
                try
                {
                    files = AssetFiles.Files(root).Where(f => f.EndsWith(Extension, StringComparison.OrdinalIgnoreCase)).ToList();
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    continue;
                }

                foreach (string file in files)
                {
                    try
                    {
                        if (!AssetFiles.ReadAllText(file).Contains(typeName, StringComparison.Ordinal)) continue;
                        if (Assets.LoadData(file) is SpriteAtlas atlas) Register(atlas);
                    }
                    catch (Exception exception)
                    {
                        Log.Warning($"Couldn't read the sprite atlas {Path.GetFileName(file)}: {exception.Message}");
                    }
                }
            }
        }
    }
}
