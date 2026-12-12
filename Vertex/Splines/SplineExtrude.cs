using System.Numerics;

using Vertex.Physics;
using Vertex.Rendering;

namespace Vertex.Splines
{
    /// <summary>The shape a <see cref="SplineExtrude"/> sweeps along its spline.</summary>
    public enum SplineProfile
    {
        /// <summary>A flat strip facing up: a road, a path, a river.</summary>
        Flat,

        /// <summary>A box standing on the spline: a wall, a kerb, a fence, a rail's beam.</summary>
        Box,

        /// <summary>A round tube round the spline: a pipe, a cable, a coaster's rail.</summary>
        Tube
    }

    /// <summary>
    /// Makes a mesh along a <see cref="Spline"/> (its own, or another's), for the Mesh Renderer on its object to draw (and
    /// a Mesh Collider there to make solid): roads, paths and rivers (Flat), walls and kerbs (Box), pipes and rails
    /// (Tube). It's made again whenever the spline or its settings change, in the editor and the game, so it isn't kept in
    /// scene files.
    /// </summary>
    public sealed class SplineExtrude : Component
    {
        [Tooltip("The spline it's made along. With none, the one on its own object")]
        public Spline? Spline { get; set; }

        [Tooltip("Flat for a road or path, Box for a wall or kerb standing on the spline, Tube for a pipe or rail round it")]
        public SplineProfile Profile { get; set; }

        [Tooltip("How wide it is, in units")]
        [ShowWhen(nameof(Profile), SplineProfile.Flat, SplineProfile.Box)]
        public float Width { get; set; } = 3f;

        [Tooltip("How tall the box is, in units")]
        [ShowWhen(nameof(Profile), SplineProfile.Box)]
        public float Height { get; set; } = 0.5f;

        [Tooltip("How thick the tube is, from its middle, in units")]
        [ShowWhen(nameof(Profile), SplineProfile.Tube)]
        public float Radius { get; set; } = 0.25f;

        [Tooltip("How many flat sides make the tube round")]
        [Range(3f, 32f), ShowWhen(nameof(Profile), SplineProfile.Tube)]
        public int Sides { get; set; } = 10;

        [Tooltip("Where it is from the spline: x to the spline's right, y up, in units (two rails each side of a track)")]
        public Vector2 Offset { get; set; }

        [Tooltip("How many cuts it has along each unit of the spline: more follows tight bends more closely")]
        [Range(0.25f, 8f)]
        public float Detail { get; set; } = 2f;

        [Tooltip("How far along it one repeat of its material's picture reaches, in units. 0 for as far as it's wide (round)")]
        public float TextureLength { get; set; }

        [Tooltip("Closes a box's or tube's ends, where the spline doesn't loop round")]
        [ShowWhen(nameof(Profile), SplineProfile.Box, SplineProfile.Tube)]
        public bool CapEnds { get; set; } = true;

        /// <summary>The mesh it made, also given to the Mesh Renderer (and Mesh Collider) on its object; null until it's made.</summary>
        [Serialization.DontSave, HideInInspector]
        public Mesh? Mesh { get; private set; }

        private int _madeFor;

        /// <summary>The spline it's made along: <see cref="Spline"/>, or the one on its own object.</summary>
        public Spline? SplineToFollow => Spline ?? GetComponent<Spline>();

        protected internal override void Awake() => UpdateMesh();

        protected internal override void Update() => UpdateMesh();

        /// <summary>Makes the mesh again if the spline, its settings, or where the spline is from it have changed.</summary>
        public void UpdateMesh()
        {
            Spline? spline = SplineToFollow;
            var key = new HashCode();
            key.Add(spline);
            key.Add(spline?.ShapeVersion);
            key.Add(Profile);
            key.Add(Width);
            key.Add(Height);
            key.Add(Radius);
            key.Add(Sides);
            key.Add(Offset);
            key.Add(Detail);
            key.Add(TextureLength);
            key.Add(CapEnds);
            if (spline != null && spline.GameObject != GameObject) key.Add(Relative(spline));
            key.Add(GetComponent<MeshRenderer>());
            key.Add(GetComponent<MeshCollider>());
            int made = key.ToHashCode();
            if (made == _madeFor && Mesh != null) return;
            _madeFor = made;
            Rebuild();
        }

        /// <summary>The spline's own space into this object's, where it's on another object.</summary>
        private Matrix4x4 Relative(Spline spline)
        {
            Matrix4x4.Invert(Transform.WorldMatrix, out Matrix4x4 toLocal);
            return spline.Transform.WorldMatrix * toLocal;
        }

        /// <summary>Makes the mesh now, and gives it to the Mesh Renderer and Mesh Collider on its object.</summary>
        public void Rebuild()
        {
            Mesh? old = Mesh;
            Mesh = Make();
            if (GetComponent<MeshRenderer>() is { } renderer && (renderer.Mesh == old || renderer.Mesh == null)) renderer.Mesh = Mesh;
            if (GetComponent<MeshCollider>() is { } collider && (collider.Mesh == old || collider.Mesh == null)) collider.Mesh = Mesh;
            old?.Dispose();
        }

        /// <summary>One edge of the cross-section, from a to b (x right, y up), facing <c>Normal</c>, its picture from U0 to U1 across.</summary>
        private readonly record struct Edge(Vector2 A, Vector2 B, Vector2 NormalA, Vector2 NormalB, float U0, float U1);

        private List<Edge> CrossSection()
        {
            var edges = new List<Edge>();
            float halfWidth = MathF.Max(Width, 0.001f) * 0.5f;
            switch (Profile)
            {
                case SplineProfile.Flat:
                    edges.Add(new Edge(new Vector2(-halfWidth, 0f), new Vector2(halfWidth, 0f), Vector2.UnitY, Vector2.UnitY, 0f, 1f));
                    break;

                case SplineProfile.Box:
                {
                    float height = MathF.Max(Height, 0.001f);
                    Vector2 topLeft = new(-halfWidth, height), topRight = new(halfWidth, height), bottomRight = new(halfWidth, 0f), bottomLeft = new(-halfWidth, 0f);
                    edges.Add(new Edge(topLeft, topRight, Vector2.UnitY, Vector2.UnitY, 0f, 1f));
                    edges.Add(new Edge(topRight, bottomRight, Vector2.UnitX, Vector2.UnitX, 0f, 1f));
                    edges.Add(new Edge(bottomRight, bottomLeft, -Vector2.UnitY, -Vector2.UnitY, 0f, 1f));
                    edges.Add(new Edge(bottomLeft, topLeft, -Vector2.UnitX, -Vector2.UnitX, 0f, 1f));
                    break;
                }

                default:
                {
                    int sides = Math.Clamp(Sides, 3, 64);
                    float radius = MathF.Max(Radius, 0.001f);
                    for (int i = 0; i < sides; i++)
                    {
                        float a0 = i * MathF.Tau / sides, a1 = (i + 1) * MathF.Tau / sides;
                        var n0 = new Vector2(MathF.Cos(a0), MathF.Sin(a0));
                        var n1 = new Vector2(MathF.Cos(a1), MathF.Sin(a1));
                        edges.Add(new Edge(n0 * radius, n1 * radius, n0, n1, i / (float)sides, (i + 1) / (float)sides));
                    }

                    break;
                }
            }

            for (int i = 0; i < edges.Count; i++) edges[i] = edges[i] with { A = edges[i].A + Offset, B = edges[i].B + Offset };
            return edges;
        }

        /// <summary>The mesh along the spline as it is now, in this object's space; null if the spline has no length.</summary>
        private Mesh? Make()
        {
            if (SplineToFollow is not { SegmentCount: > 0 } spline) return null;
            float length = spline.Length;
            if (length < 1e-4f) return null;

            Matrix4x4 relative = spline.GameObject == GameObject ? Matrix4x4.Identity : Relative(spline);
            // Lengths along it are measured in the world: how far a picture repeats is too.
            float worldPerLocal = spline.LocalLength > 1e-6f ? length / spline.LocalLength : 1f;
            int rings = Math.Clamp((int)MathF.Ceiling(length * MathF.Max(Detail, 0.05f)), spline.SegmentCount * 4, 20000) + 1;
            List<Edge> edges = CrossSection();
            float across = Profile == SplineProfile.Tube ? MathF.Tau * MathF.Max(Radius, 0.001f) : MathF.Max(Width, 0.001f);
            float repeat = TextureLength > 1e-4f ? TextureLength : across;

            // Where each ring is, and which ways are right, up and ahead there, in this object's space.
            var frames = new (Vector3 Position, Vector3 Right, Vector3 Up, Vector3 Ahead, float Along)[rings];
            for (int i = 0; i < rings; i++)
            {
                float t = i / (float)(rings - 1);
                (Vector3 position, Vector3 direction, Vector3 up) = spline.EvaluateLocal(t);
                position = Vector3.Transform(position, relative);
                direction = Vector3.Normalize(Vector3.TransformNormal(direction, relative));
                up = Vector3.TransformNormal(up, relative);
                up = Vector3.Normalize(up - direction * Vector3.Dot(up, direction));
                Vector3 right = Vector3.Normalize(Vector3.Cross(up, direction));
                frames[i] = (position, right, up, direction, t * spline.LocalLength * worldPerLocal / repeat);
            }

            var vertices = new List<MeshVertex>();
            var indices = new List<uint>();
            foreach (Edge edge in edges)
            {
                uint start = (uint)vertices.Count;
                foreach (var frame in frames)
                {
                    vertices.Add(new MeshVertex(Place(frame, edge.A), Turn(frame, edge.NormalA), new Vector2(edge.U0, frame.Along)));
                    vertices.Add(new MeshVertex(Place(frame, edge.B), Turn(frame, edge.NormalB), new Vector2(edge.U1, frame.Along)));
                }

                for (int i = 0; i + 1 < rings; i++)
                {
                    uint a = start + (uint)(i * 2), b = a + 1, c = a + 2, d = a + 3;
                    Triangle(vertices, indices, a, c, b);
                    Triangle(vertices, indices, b, c, d);
                }
            }

            if (CapEnds && Profile != SplineProfile.Flat && !spline.Closed)
            {
                Cap(vertices, indices, frames[0], edges, -frames[0].Ahead);
                Cap(vertices, indices, frames[^1], edges, frames[^1].Ahead);
            }

            return new Mesh(vertices.ToArray(), indices.ToArray()) { Generated = true };

            static Vector3 Place(in (Vector3 Position, Vector3 Right, Vector3 Up, Vector3 Ahead, float Along) frame, Vector2 at) =>
                frame.Position + frame.Right * at.X + frame.Up * at.Y;

            static Vector3 Turn(in (Vector3 Position, Vector3 Right, Vector3 Up, Vector3 Ahead, float Along) frame, Vector2 normal) =>
                Vector3.Normalize(frame.Right * normal.X + frame.Up * normal.Y);
        }

        /// <summary>A flat lid over an end, its outline the cross-section's corners round the middle.</summary>
        private static void Cap(List<MeshVertex> vertices, List<uint> indices, (Vector3 Position, Vector3 Right, Vector3 Up, Vector3 Ahead, float Along) frame,
            List<Edge> edges, Vector3 facing)
        {
            Vector2 middle = Vector2.Zero;
            foreach (Edge edge in edges) middle += edge.A;
            middle /= edges.Count;

            uint centre = (uint)vertices.Count;
            vertices.Add(new MeshVertex(frame.Position + frame.Right * middle.X + frame.Up * middle.Y, facing, new Vector2(0.5f)));
            foreach (Edge edge in edges)
            {
                uint a = (uint)vertices.Count;
                Vector2 uvA = new Vector2(0.5f) + (edge.A - middle) * 0.5f, uvB = new Vector2(0.5f) + (edge.B - middle) * 0.5f;
                vertices.Add(new MeshVertex(frame.Position + frame.Right * edge.A.X + frame.Up * edge.A.Y, facing, uvA));
                vertices.Add(new MeshVertex(frame.Position + frame.Right * edge.B.X + frame.Up * edge.B.Y, facing, uvB));
                Triangle(vertices, indices, centre, a, a + 1);
            }
        }

        /// <summary>A triangle wound to face the way its first corner's normal does (the engine's meshes: Cross(b - a, c - a) along it).</summary>
        private static void Triangle(List<MeshVertex> vertices, List<uint> indices, uint a, uint b, uint c)
        {
            Vector3 facing = Vector3.Cross(vertices[(int)b].Position - vertices[(int)a].Position, vertices[(int)c].Position - vertices[(int)a].Position);
            Vector3 normal = vertices[(int)a].Normal + vertices[(int)b].Normal + vertices[(int)c].Normal;
            if (Vector3.Dot(facing, normal) < 0f) (b, c) = (c, b);
            indices.Add(a);
            indices.Add(b);
            indices.Add(c);
        }
    }
}
