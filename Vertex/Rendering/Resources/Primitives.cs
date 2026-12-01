using System.Numerics;

namespace Vertex.Rendering
{
    /// <summary>
    /// Built-in shapes. The properties return a shared, cached mesh; the Create methods build a new one.
    /// All shapes are 1 unit across and centred on the origin.
    /// </summary>
    public static class Primitives
    {
        private static Mesh? _cube;
        private static Mesh? _sphere;
        private static Mesh? _plane;

        public static Mesh Cube => _cube ??= Named(CreateCube(), "Cube");
        public static Mesh Sphere => _sphere ??= Named(CreateSphere(), "Sphere");
        public static Mesh Plane => _plane ??= Named(CreatePlane(), "Plane");

        /// <summary>The shared built-in shape called <paramref name="name"/> (Cube, Sphere or Plane), or null: how saved scenes refer to them.</summary>
        public static Mesh? Builtin(string name) => name switch
        {
            "Cube" => Cube,
            "Sphere" => Sphere,
            "Plane" => Plane,
            _ => null
        };

        private static Mesh Named(Mesh mesh, string name)
        {
            mesh.Source = "builtin:" + name;
            return mesh;
        }

        public static Mesh CreateCube()
        {
            var vertices = new List<MeshVertex>();
            var indices = new List<uint>();

            AddQuad(vertices, indices, Vector3.UnitX, -Vector3.UnitZ, 0.5f, Vector2.One, Vector2.One);
            AddQuad(vertices, indices, -Vector3.UnitX, Vector3.UnitZ, 0.5f, Vector2.One, Vector2.One);
            AddQuad(vertices, indices, Vector3.UnitY, Vector3.UnitX, 0.5f, Vector2.One, Vector2.One);
            AddQuad(vertices, indices, -Vector3.UnitY, Vector3.UnitX, 0.5f, Vector2.One, Vector2.One);
            AddQuad(vertices, indices, Vector3.UnitZ, Vector3.UnitX, 0.5f, Vector2.One, Vector2.One);
            AddQuad(vertices, indices, -Vector3.UnitZ, -Vector3.UnitX, 0.5f, Vector2.One, Vector2.One);

            return Mirrored(vertices, indices);
        }

        /// <summary>
        /// A box of the given size, centred on the origin. Unlike scaling <see cref="Cube"/>, a texture keeps the same size
        /// on every face however big the box is, repeating <paramref name="texturesPerUnit"/> times per unit.
        /// </summary>
        public static Mesh CreateBox(Vector3 size, float texturesPerUnit = 1f)
        {
            var vertices = new List<MeshVertex>();
            var indices = new List<uint>();

            // Each face: its normal, its right direction, and its width and height.
            AddBoxFace(Vector3.UnitX, -Vector3.UnitZ, size.X, new Vector2(size.Z, size.Y));
            AddBoxFace(-Vector3.UnitX, Vector3.UnitZ, size.X, new Vector2(size.Z, size.Y));
            AddBoxFace(Vector3.UnitY, Vector3.UnitX, size.Y, new Vector2(size.X, size.Z));
            AddBoxFace(-Vector3.UnitY, Vector3.UnitX, size.Y, new Vector2(size.X, size.Z));
            AddBoxFace(Vector3.UnitZ, Vector3.UnitX, size.Z, new Vector2(size.X, size.Y));
            AddBoxFace(-Vector3.UnitZ, -Vector3.UnitX, size.Z, new Vector2(size.X, size.Y));

            return Mirrored(vertices, indices);

            void AddBoxFace(Vector3 normal, Vector3 right, float depth, Vector2 faceSize)
            {
                AddQuad(vertices, indices, normal, right, depth * 0.5f, faceSize, faceSize * texturesPerUnit);
            }
        }

        /// <summary>
        /// A convex shape drawn in the XY plane (<paramref name="crossSection"/>, corners in counter-clockwise order)
        /// stretched along Z for <paramref name="length"/>, centred on Z = 0. A triangle makes a wedge or surf ramp.
        /// Textures repeat <paramref name="texturesPerUnit"/> times per unit, like <see cref="CreateBox"/>.
        /// </summary>
        public static Mesh CreatePrism(ReadOnlySpan<Vector2> crossSection, float length, float texturesPerUnit = 1f)
        {
            if (crossSection.Length < 3) throw new ArgumentException("A prism needs at least 3 corners.", nameof(crossSection));

            var vertices = new List<MeshVertex>();
            var indices = new List<uint>();
            float front = length * 0.5f;

            // Sides: one rectangle per edge, with the texture running along the edge and along the length.
            for (int i = 0; i < crossSection.Length; i++)
            {
                Vector2 a = crossSection[i];
                Vector2 b = crossSection[(i + 1) % crossSection.Length];
                Vector2 edge = b - a;
                var normal = Vector3.Normalize(new Vector3(edge.Y, -edge.X, 0f));
                float u = edge.Length() * texturesPerUnit;
                float v = length * texturesPerUnit;
                uint start = (uint)vertices.Count;

                vertices.Add(new MeshVertex(new Vector3(a, -front), normal, new Vector2(0f, 0f)));
                vertices.Add(new MeshVertex(new Vector3(b, -front), normal, new Vector2(u, 0f)));
                vertices.Add(new MeshVertex(new Vector3(b, front), normal, new Vector2(u, v)));
                vertices.Add(new MeshVertex(new Vector3(a, front), normal, new Vector2(0f, v)));

                indices.AddRange([start, start + 1, start + 2, start, start + 2, start + 3]);
            }

            // Ends: the cross-section itself, as a fan of triangles from the first corner.
            AddCap(front, Vector3.UnitZ, reverse: false, crossSection);
            AddCap(-front, -Vector3.UnitZ, reverse: true, crossSection);

            return new Mesh(vertices.ToArray(), indices.ToArray());

            void AddCap(float z, Vector3 normal, bool reverse, ReadOnlySpan<Vector2> corners)
            {
                uint start = (uint)vertices.Count;
                foreach (Vector2 corner in corners)
                {
                    vertices.Add(new MeshVertex(new Vector3(corner, z), normal, corner * texturesPerUnit));
                }

                for (uint i = 1; i < corners.Length - 1; i++)
                {
                    if (reverse) indices.AddRange([start, start + i + 1, start + i]);
                    else indices.AddRange([start, start + i, start + i + 1]);
                }
            }
        }

        /// <summary>
        /// A shape drawn in 2D (<paramref name="crossSection"/>, corners in counter-clockwise order) swept along a path,
        /// like <see cref="CreatePrism"/> but following any line, curves included: each of <paramref name="path"/>'s frames
        /// places the cross-section there, its X along the frame's Right and its Y along its Up. Shading is smooth along
        /// the path, so a curve made of many frames looks curved. Textures repeat <paramref name="texturesPerUnit"/> times
        /// per unit, along the path and across each side.
        /// </summary>
        public static Mesh CreateSweep(ReadOnlySpan<Vector2> crossSection, ReadOnlySpan<SweepFrame> path, float texturesPerUnit = 1f)
        {
            if (crossSection.Length < 3) throw new ArgumentException("A sweep needs at least 3 corners.", nameof(crossSection));
            if (path.Length < 2) throw new ArgumentException("A sweep needs at least 2 frames.", nameof(path));

            var vertices = new List<MeshVertex>();
            var indices = new List<uint>();

            // How far along the path each frame is, for the texture.
            var distances = new float[path.Length];
            for (int i = 1; i < path.Length; i++) distances[i] = distances[i - 1] + Vector3.Distance(path[i - 1].Position, path[i].Position);

            // Sides: a strip along the whole path for each edge of the cross-section, sharing corners along its length.
            for (int edge = 0; edge < crossSection.Length; edge++)
            {
                Vector2 a = crossSection[edge];
                Vector2 b = crossSection[(edge + 1) % crossSection.Length];
                Vector2 normal2D = Vector2.Normalize(new Vector2(b.Y - a.Y, a.X - b.X));
                float u = Vector2.Distance(a, b) * texturesPerUnit;
                uint start = (uint)vertices.Count;

                for (int i = 0; i < path.Length; i++)
                {
                    SweepFrame frame = path[i];
                    Vector3 normal = Vector3.Normalize(frame.Right * normal2D.X + frame.Up * normal2D.Y);
                    float v = distances[i] * texturesPerUnit;
                    vertices.Add(new MeshVertex(frame.Place(a), normal, new Vector2(0f, v)));
                    vertices.Add(new MeshVertex(frame.Place(b), normal, new Vector2(u, v)));
                }

                for (uint i = 0; i + 1 < (uint)path.Length; i++)
                {
                    uint a0 = start + i * 2, b0 = a0 + 1, a1 = a0 + 2, b1 = a0 + 3;
                    AddFacing(a0, b0, b1);
                    AddFacing(a0, b1, a1);
                }
            }

            // Ends: the cross-section itself at the first and last frames, facing out of the shape.
            AddCap(path[0], -path[0].Forward, crossSection);
            AddCap(path[^1], path[^1].Forward, crossSection);

            return new Mesh(vertices.ToArray(), indices.ToArray());

            void AddCap(SweepFrame frame, Vector3 normal, ReadOnlySpan<Vector2> corners)
            {
                uint start = (uint)vertices.Count;
                foreach (Vector2 corner in corners)
                {
                    vertices.Add(new MeshVertex(frame.Place(corner), normal, corner * texturesPerUnit));
                }

                for (uint i = 1; i + 1 < (uint)corners.Length; i++) AddFacing(start, start + i, start + i + 1);
            }

            // Adds a triangle wound so its front faces the way its corners' normals point, whichever way the path turns.
            void AddFacing(uint i0, uint i1, uint i2)
            {
                Vector3 p0 = vertices[(int)i0].Position;
                Vector3 facing = Vector3.Cross(vertices[(int)i1].Position - p0, vertices[(int)i2].Position - p0);
                if (Vector3.Dot(facing, vertices[(int)i0].Normal) >= 0f) indices.AddRange([i0, i1, i2]);
                else indices.AddRange([i0, i2, i1]);
            }
        }

        /// <summary>A flat square on the XZ plane, facing up.</summary>
        /// <param name="uvScale">How many times a texture repeats across the plane.</param>
        public static Mesh CreatePlane(float uvScale = 1f)
        {
            var vertices = new List<MeshVertex>();
            var indices = new List<uint>();

            AddQuad(vertices, indices, Vector3.UnitY, Vector3.UnitX, 0f, Vector2.One, new Vector2(uvScale));

            return Mirrored(vertices, indices);
        }

        public static Mesh CreateSphere(int segments = 32, int rings = 16)
        {
            var vertices = new List<MeshVertex>();
            var indices = new List<uint>();

            for (int r = 0; r <= rings; r++)
            {
                float phi = MathF.PI * r / rings;

                for (int s = 0; s <= segments; s++)
                {
                    float theta = 2f * MathF.PI * s / segments;
                    var normal = new Vector3(MathF.Sin(phi) * MathF.Cos(theta), MathF.Cos(phi), -MathF.Sin(phi) * MathF.Sin(theta));
                    vertices.Add(new MeshVertex(normal * 0.5f, normal, new Vector2((float)s / segments, (float)r / rings)));
                }
            }

            uint rowLength = (uint)segments + 1;
            for (uint r = 0; r < rings; r++)
            {
                for (uint s = 0; s < segments; s++)
                {
                    uint a = r * rowLength + s;
                    uint b = a + rowLength;

                    indices.AddRange([a, b, a + 1]);
                    indices.AddRange([a + 1, b, b + 1]);
                }
            }

            return Mirrored(vertices, indices);
        }

        /// <summary>
        /// The mesh turned front to back (Z the other way, triangles wound the other way round), so pictures on these
        /// shapes read the right way round from outside, with +Z forward.
        /// </summary>
        private static Mesh Mirrored(List<MeshVertex> vertices, List<uint> indices)
        {
            MeshVertex[] mirrored = vertices.ToArray();
            for (int i = 0; i < mirrored.Length; i++)
            {
                mirrored[i].Position.Z = -mirrored[i].Position.Z;
                mirrored[i].Normal.Z = -mirrored[i].Normal.Z;
            }

            uint[] wound = indices.ToArray();
            for (int i = 0; i + 2 < wound.Length; i += 3) (wound[i + 1], wound[i + 2]) = (wound[i + 2], wound[i + 1]);
            return new Mesh(mirrored, wound);
        }

        /// <summary>
        /// Adds a rectangle facing <paramref name="normal"/>, pushed out from the origin by <paramref name="offset"/>.
        /// <paramref name="size"/> is its width along <paramref name="right"/> and its height; <paramref name="uvScale"/> is how
        /// many times a texture repeats across each.
        /// </summary>
        private static void AddQuad(List<MeshVertex> vertices, List<uint> indices, Vector3 normal, Vector3 right, float offset, Vector2 size, Vector2 uvScale)
        {
            Vector3 up = Vector3.Cross(normal, right);
            Vector3 centre = normal * offset;
            Vector3 halfRight = right * size.X * 0.5f;
            Vector3 halfUp = up * size.Y * 0.5f;
            uint start = (uint)vertices.Count;

            vertices.Add(new MeshVertex(centre - halfRight - halfUp, normal, new Vector2(0f, uvScale.Y)));
            vertices.Add(new MeshVertex(centre + halfRight - halfUp, normal, new Vector2(uvScale.X, uvScale.Y)));
            vertices.Add(new MeshVertex(centre + halfRight + halfUp, normal, new Vector2(uvScale.X, 0f)));
            vertices.Add(new MeshVertex(centre - halfRight + halfUp, normal, new Vector2(0f, 0f)));

            indices.AddRange([start, start + 1, start + 2, start, start + 2, start + 3]);
        }
    }
}
