using System.Numerics;
using System.Runtime.InteropServices;

namespace Vertex.Rendering
{
    /// <summary>
    /// Occlusion culling: a small picture of how far away the big solid things in view are (walls, buildings, hills),
    /// drawn on the CPU each frame from the nearest, biggest static meshes, so whatever's wholly behind them isn't drawn.
    /// Nothing needs baking, and it works for whatever the camera looks at, but only static meshes hide things (see
    /// <see cref="MeshRenderer.Static"/>).
    /// <para>
    /// It never hides what can be seen: a box is only hidden if every pixel it covers has something nearer, and the
    /// picture is shrunk by a pixel all round its edges, so a gap or edge that's partly open still shows what's behind.
    /// </para>
    /// </summary>
    internal sealed class OcclusionBuffer
    {
        /// <summary>The picture's width in pixels; its height follows the view's shape.</summary>
        public const int Width = 128;

        private const int _tile = 8;

        private int _width, _height, _tilesAcross, _tilesDown;
        private float[] _depth = [], _across = [], _eroded = [], _tiles = [];
        private Matrix4x4 _view, _projection;

        // Whether the view mirrors (a camera's does: see MathHelper.ViewMatrix), which turns round which way faces wind.
        private bool _mirrored;
        private float _near;

        /// <summary>Triangles drawn into it this frame.</summary>
        public int Triangles { get; private set; }

        /// <summary>Whether anything has been drawn into it since <see cref="Begin"/>.</summary>
        public bool HasOccluders => Triangles > 0;

        /// <summary>Starts a new picture for a view.</summary>
        public void Begin(Matrix4x4 view, Matrix4x4 projection, float aspect, float near)
        {
            _mirrored = view.GetDeterminant() < 0f;
            _width = Width;
            _height = Math.Clamp((int)MathF.Round(Width / MathF.Max(aspect, 0.1f)), 16, 512);
            _tilesAcross = (_width + _tile - 1) / _tile;
            _tilesDown = (_height + _tile - 1) / _tile;
            int size = _width * _height;
            if (_depth.Length < size)
            {
                _depth = new float[size];
                _across = new float[size];
                _eroded = new float[size];
            }

            if (_tiles.Length < _tilesAcross * _tilesDown) 
            {
                _tiles = new float[_tilesAcross * _tilesDown];
                _covered = new float[_tilesAcross * _tilesDown];
            }

            Array.Fill(_depth, float.PositiveInfinity, 0, size);
            _view = view;
            _projection = projection;
            _near = MathF.Max(near, 1e-4f);
            Triangles = 0;
            _queued.Clear();
        }

        // A corner as it's drawn: where it is on the picture, and 1/w and depth/w to share out across a triangle.
        private struct Corner
        {
            public float X, Y, InverseW, DepthOverW;
        }

        private readonly Vector3[] _clipped = new Vector3[8], _clipScratch = new Vector3[8];
        private readonly Corner[] _corners = new Corner[8];

        // Each of the mesh's corners in view space, and on the picture (if it's in front of the near plane).
        private Vector3[] _inView = [];
        private Corner[] _onPicture = [];

        /// <summary>
        /// Draws a mesh's triangles into the picture, at <paramref name="world"/>: those facing the camera, or all of them
        /// for a <paramref name="doubleSided"/> one (as only they're drawn on the screen).
        /// </summary>
        public void Draw(Mesh mesh, Matrix4x4 world, bool doubleSided = false)
        {
            Matrix4x4 toView = world * _view;
            MeshVertex[] vertices = mesh.Vertices;
            if (_inView.Length < vertices.Length)
            {
                _inView = new Vector3[vertices.Length];
                _onPicture = new Corner[vertices.Length];
            }

            // Each corner once, however many triangles share it.
            for (int i = 0; i < vertices.Length; i++)
            {
                Vector3 p = Vector3.Transform(vertices[i].Position, toView);
                _inView[i] = p;
                if (-p.Z >= _near) _onPicture[i] = Project(p);
            }

            uint[] indices = mesh.Indices;
            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                uint ia = indices[i], ib = indices[i + 1], ic = indices[i + 2];
                Vector3 a = _inView[ia], b = _inView[ib], c = _inView[ic];

                // Facing away: not drawn on the screen, so it hides nothing.
                float away = Vector3.Dot(Vector3.Cross(b - a, c - a), a);
                if (!doubleSided && (_mirrored ? -away : away) >= 0f) continue;

                bool aIn = -a.Z >= _near, bIn = -b.Z >= _near, cIn = -c.Z >= _near;
                if (!aIn && !bIn && !cIn) continue;
                Triangles++;
                if (aIn && bIn && cIn) Fill(_onPicture[ia], _onPicture[ib], _onPicture[ic]);
                else DrawClipped(a, b, c);
            }
        }

        private Corner Project(Vector3 p)
        {
            Vector4 clip = Vector4.Transform(new Vector4(p, 1f), _projection);
            float inverseW = 1f / clip.W;
            return new Corner
            {
                X = (clip.X * inverseW * 0.5f + 0.5f) * _width,
                Y = (0.5f - clip.Y * inverseW * 0.5f) * _height,
                InverseW = inverseW,
                DepthOverW = -p.Z * inverseW
            };
        }

        /// <summary>One triangle in view space (looking down -Z) reaching behind the near plane: cut there, then drawn.</summary>
        private void DrawClipped(Vector3 a, Vector3 b, Vector3 c)
        {
            _clipped[0] = a;
            _clipped[1] = b;
            _clipped[2] = c;
            int count = ClipToNear(3);
            for (int i = 0; i < count; i++) _corners[i] = Project(_clipped[i]);
            for (int i = 1; i + 1 < count; i++) Fill(_corners[0], _corners[i], _corners[i + 1]);
        }

        /// <summary>Cuts the polygon in <see cref="_clipped"/> to what's in front of the near plane, and returns how many corners it has.</summary>
        private int ClipToNear(int count)
        {
            int kept = 0;
            for (int i = 0; i < count; i++)
            {
                Vector3 from = _clipped[i], to = _clipped[(i + 1) % count];
                float fromIn = -from.Z - _near, toIn = -to.Z - _near;
                if (fromIn >= 0f) _clipScratch[kept++] = from;
                if (fromIn >= 0f != toIn >= 0f) _clipScratch[kept++] = Vector3.Lerp(from, to, fromIn / (fromIn - toIn));
            }

            Array.Copy(_clipScratch, _clipped, kept);
            return kept;
        }

        // A triangle on the picture waiting to be filled, its corners turned so its area is positive, the pixels round it,
        // and its nearest and furthest depth.
        private readonly struct Queued(Corner a, Corner b, Corner c, float area, int minX, int maxX, int minY, int maxY, float nearest, float furthest)
        {
            public readonly Corner A = a, B = b, C = c;
            public readonly float Area = area;
            public readonly int MinX = minX, MaxX = maxX, MinY = minY, MaxY = maxY;
            public readonly float Nearest = nearest, Furthest = furthest;
        }

        private readonly List<Queued> _queued = new();

        // For each tile while filling: a depth that everything in it is nearer than, once something has covered all of it
        // (infinity until then). A triangle wholly further away than that in a tile has nothing to add there.
        private float[] _covered = [];

        /// <summary>Keeps a triangle on the picture to fill when it's finished (see <see cref="Finish"/>), unless it covers no pixels.</summary>
        private void Fill(Corner a, Corner b, Corner c)
        {
            float area = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
            if (MathF.Abs(area) < 1e-8f) return;
            if (area < 0f)
            {
                (b, c) = (c, b);
                area = -area;
            }

            int minX = Math.Max((int)MathF.Floor(MathF.Min(a.X, MathF.Min(b.X, c.X))), 0);
            int maxX = Math.Min((int)MathF.Ceiling(MathF.Max(a.X, MathF.Max(b.X, c.X))), _width - 1);
            int minY = Math.Max((int)MathF.Floor(MathF.Min(a.Y, MathF.Min(b.Y, c.Y))), 0);
            int maxY = Math.Min((int)MathF.Ceiling(MathF.Max(a.Y, MathF.Max(b.Y, c.Y))), _height - 1);
            if (minX > maxX || minY > maxY) return;

            float depthA = a.DepthOverW / a.InverseW, depthB = b.DepthOverW / b.InverseW, depthC = c.DepthOverW / c.InverseW;
            _queued.Add(new Queued(a, b, c, area, minX, maxX, minY, maxY,
                MathF.Min(depthA, MathF.Min(depthB, depthC)), MathF.Max(depthA, MathF.Max(depthB, depthC))));
        }

        /// <summary>How far inside a triangle's edges a point is: all three positive inside it.</summary>
        private static bool Inside(in Queued t, float px, float py) =>
            (t.C.X - t.B.X) * (py - t.B.Y) - (t.C.Y - t.B.Y) * (px - t.B.X) >= 0f &&
            (t.A.X - t.C.X) * (py - t.C.Y) - (t.A.Y - t.C.Y) * (px - t.C.X) >= 0f &&
            (t.B.X - t.A.X) * (py - t.A.Y) - (t.B.Y - t.A.Y) * (px - t.A.X) >= 0f;

        /// <summary>
        /// Fills the rows of one band of tiles (<paramref name="fromY"/> to <paramref name="toY"/>) of a triangle: the pixels
        /// whose middles are inside it get its depth there, where it's nearer than what's there. Tiles already covered by
        /// something nearer are skipped, and tiles it covers wholly are marked so.
        /// </summary>
        private void FillRows(in Queued t, int fromY, int toY)
        {
            int minY = Math.Max(t.MinY, fromY), maxY = Math.Min(t.MaxY, toY);
            if (minY > maxY) return;

            // Only the tiles where it may be nearer than what's there.
            int tileRow = fromY / _tile * _tilesAcross;
            int firstTile = t.MinX / _tile, lastTile = t.MaxX / _tile;
            while (firstTile <= lastTile && _covered[tileRow + firstTile] <= t.Nearest) firstTile++;
            while (lastTile >= firstTile && _covered[tileRow + lastTile] <= t.Nearest) lastTile--;
            if (firstTile > lastTile) return;
            int minX = Math.Max(t.MinX, firstTile * _tile), maxX = Math.Min(t.MaxX, lastTile * _tile + _tile - 1);

            Corner a = t.A, b = t.B, c = t.C;
            float aStepX = -(c.Y - b.Y), bStepX = -(a.Y - c.Y), cStepX = -(b.Y - a.Y);
            float inverseArea = 1f / t.Area;

            Span<float> depths = _depth.AsSpan(0, _width * _height);
            for (int y = minY; y <= maxY; y++)
            {
                float py = y + 0.5f;

                // Where the row crosses into and out of the triangle, worked out from each edge, and a pixel wider each
                // side to be safe: each pixel in between is still checked exactly, so neighbouring triangles leave no gap.
                float from = minX, to = maxX + 1f;
                if (!Narrow(aStepX, (c.X - b.X) * (py - b.Y) + (c.Y - b.Y) * b.X, ref from, ref to)) continue;
                if (!Narrow(bStepX, (a.X - c.X) * (py - c.Y) + (a.Y - c.Y) * c.X, ref from, ref to)) continue;
                if (!Narrow(cStepX, (b.X - a.X) * (py - a.Y) + (b.Y - a.Y) * a.X, ref from, ref to)) continue;
                int left = Math.Max((int)MathF.Floor(from - 0.5f) - 1, minX), right = Math.Min((int)MathF.Ceiling(to - 0.5f) + 1, maxX);

                int row = y * _width;
                for (int x = left; x <= right; x++)
                {
                    float px = x + 0.5f;
                    float ea = (c.X - b.X) * (py - b.Y) - (c.Y - b.Y) * (px - b.X);
                    float eb = (a.X - c.X) * (py - c.Y) - (a.Y - c.Y) * (px - c.X);
                    float ec = (b.X - a.X) * (py - a.Y) - (b.Y - a.Y) * (px - a.X);
                    if (ea < 0f || eb < 0f || ec < 0f) continue;

                    float inverseW = (ea * a.InverseW + eb * b.InverseW + ec * c.InverseW) * inverseArea;
                    float depth = (ea * a.DepthOverW + eb * b.DepthOverW + ec * c.DepthOverW) * inverseArea / inverseW;
                    ref float stored = ref depths[row + x];
                    if (depth < stored) stored = depth;
                }
            }

            // Tiles it covers wholly (all four corners inside it) are now nearer than its furthest point everywhere.
            if (fromY < t.MinY || toY > t.MaxY) return;
            float top = fromY, bottom = toY + 1;
            for (int tile = firstTile; tile <= lastTile; tile++)
            {
                float left = tile * _tile, right = Math.Min(tile * _tile + _tile, _width);
                if (Inside(t, left, top) && Inside(t, right, top) && Inside(t, left, bottom) && Inside(t, right, bottom))
                {
                    ref float covered = ref _covered[tileRow + tile];
                    covered = MathF.Min(covered, t.Furthest);
                }
            }

            // An edge's value along the row is stepX * x + rest: positive (inside) on one side of where it's 0.
            static bool Narrow(float stepX, float rest, ref float from, ref float to)
            {
                if (stepX == 0f) return rest >= 0f;
                float crossing = -rest / stepX;
                if (stepX > 0f) from = MathF.Max(from, crossing);
                else to = MathF.Min(to, crossing);
                return from <= to + 1f;
            }
        }

        /// <summary>
        /// Finishes the picture once everything's drawn: each pixel takes the furthest of itself and the pixels round it,
        /// so only pixels well inside what was drawn hide anything, and the tiles keep their furthest pixel for quick tests.
        /// </summary>
        public void Finish()
        {
            // The triangles, a band of rows (a row of tiles) at a time: each band only looks at those reaching into it, in
            // the order they came (nearest meshes first). On this thread: handing the bands to other cores made frames
            // miss the screen's refresh.
            int bands = (_height + _tile - 1) / _tile;
            if (_queued.Count > 0)
            {
                Array.Fill(_covered, float.PositiveInfinity, 0, _tilesAcross * _tilesDown);
                for (int band = 0; band < bands; band++)
                {
                    int top = band * _tile, bottom = Math.Min(top + _tile, _height) - 1;
                    foreach (Queued triangle in CollectionsMarshal.AsSpan(_queued))
                    {
                        if (triangle.MaxY >= top && triangle.MinY <= bottom) FillRows(triangle, top, bottom);
                    }
                }
            }

            // The furthest of each three across, then of each three of those down. Past the edge counts as nothing there.
            for (int y = 0; y < _height; y++)
            {
                int row = y * _width;
                for (int x = 0; x < _width; x++)
                {
                    float left = x > 0 ? _depth[row + x - 1] : float.PositiveInfinity;
                    float right = x < _width - 1 ? _depth[row + x + 1] : float.PositiveInfinity;
                    _across[row + x] = MathF.Max(_depth[row + x], MathF.Max(left, right));
                }
            }

            for (int y = 0; y < _height; y++)
            {
                int row = y * _width;
                for (int x = 0; x < _width; x++)
                {
                    float up = y > 0 ? _across[row - _width + x] : float.PositiveInfinity;
                    float down = y < _height - 1 ? _across[row + _width + x] : float.PositiveInfinity;
                    _eroded[row + x] = MathF.Max(_across[row + x], MathF.Max(up, down));
                }
            }

            for (int ty = 0; ty < _tilesDown; ty++)
            {
                for (int tx = 0; tx < _tilesAcross; tx++)
                {
                    float furthest = 0f;
                    for (int y = ty * _tile; y < Math.Min((ty + 1) * _tile, _height); y++)
                    {
                        for (int x = tx * _tile; x < Math.Min((tx + 1) * _tile, _width); x++) furthest = MathF.Max(furthest, _eroded[y * _width + x]);
                    }

                    _tiles[ty * _tilesAcross + tx] = furthest;
                }
            }
        }

        /// <summary>
        /// Whether a box (in the world) is wholly hidden behind what's been drawn: every pixel it covers has something
        /// nearer than its nearest corner. Safe to ask from any thread once <see cref="Finish"/>ed.
        /// </summary>
        public bool Hidden(Vector3 centre, Vector3 extents)
        {
            if (Triangles == 0) return false;

            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue, nearest = float.MaxValue;
            for (int i = 0; i < 8; i++)
            {
                var corner = new Vector3(
                    centre.X + ((i & 1) != 0 ? extents.X : -extents.X),
                    centre.Y + ((i & 2) != 0 ? extents.Y : -extents.Y),
                    centre.Z + ((i & 4) != 0 ? extents.Z : -extents.Z));
                Vector3 inView = Vector3.Transform(corner, _view);
                float depth = -inView.Z;

                // Reaching past the camera: it may well be seen.
                if (depth < _near) return false;
                Vector4 clip = Vector4.Transform(new Vector4(inView, 1f), _projection);
                float x = (clip.X / clip.W * 0.5f + 0.5f) * _width, y = (0.5f - clip.Y / clip.W * 0.5f) * _height;
                minX = MathF.Min(minX, x);
                maxX = MathF.Max(maxX, x);
                minY = MathF.Min(minY, y);
                maxY = MathF.Max(maxY, y);
                nearest = MathF.Min(nearest, depth);
            }

            // Every pixel it touches, and one more round it.
            int left = Math.Max((int)MathF.Floor(minX) - 1, 0), right = Math.Min((int)MathF.Ceiling(maxX) + 1, _width - 1);
            int top = Math.Max((int)MathF.Floor(minY) - 1, 0), bottom = Math.Min((int)MathF.Ceiling(maxY) + 1, _height - 1);
            if (left > right || top > bottom) return false;

            for (int ty = top / _tile; ty <= bottom / _tile; ty++)
            {
                for (int tx = left / _tile; tx <= right / _tile; tx++)
                {
                    // All of this tile is nearer: nothing to look at in it.
                    if (_tiles[ty * _tilesAcross + tx] < nearest) continue;

                    for (int y = Math.Max(top, ty * _tile); y <= Math.Min(bottom, (ty + 1) * _tile - 1); y++)
                    {
                        int row = y * _width;
                        for (int x = Math.Max(left, tx * _tile); x <= Math.Min(right, (tx + 1) * _tile - 1); x++)
                        {
                            if (_eroded[row + x] >= nearest) return false;
                        }
                    }
                }
            }

            return true;
        }
    }
}
