using System.Numerics;
using System.Runtime.CompilerServices;

namespace Vertex.Rendering
{
    /// <summary>
    /// Which <see cref="ReflectionProbe"/>s have a picture on the GPU (a slot of six cube faces each), and which to take
    /// again this frame. A static probe's picture is only taken again when the static meshes in its box, the lights or
    /// the sky change: one probe is checked each frame, and at most one static probe is drawn a frame, so a scene full
    /// of them never stalls.
    /// </summary>
    internal sealed class ReflectionProbes
    {
        /// <summary>How many probes can have pictures at once (the nearest to the camera); shaders blend up to this many.</summary>
        public const int MaxProbes = 16;

        /// <summary>How many pixels across each face of a probe's picture is.</summary>
        public const int Resolution = 128;

        /// <summary>
        /// The way each of a picture's six faces looks, and which way is up in it, in the order cube maps keep them. The
        /// shaders look up z turned round (see probeReflection), so each is an ordinary camera's picture.
        /// </summary>
        public static readonly (Vector3 Forward, Vector3 Up)[] Faces =
        [
            (Vector3.UnitX, Vector3.UnitY),
            (-Vector3.UnitX, Vector3.UnitY),
            (Vector3.UnitY, Vector3.UnitZ),
            (-Vector3.UnitY, -Vector3.UnitZ),
            (-Vector3.UnitZ, Vector3.UnitY),
            (Vector3.UnitZ, Vector3.UnitY)
        ];

        private sealed class State
        {
            public int Slot = -1;

            // What its picture showed of the static meshes in its box, as a number (see Contents).
            public ulong Contents;

            // It has a picture (which the shaders use), and whether that's out of date.
            public bool Drawn, Stale;

            // The probe's Redraw count when its picture was taken.
            public int Requests;
        }

        private readonly ReflectionProbe?[] _slots = new ReflectionProbe?[MaxProbes];
        private readonly Dictionary<ReflectionProbe, State> _states = new();
        private readonly List<ReflectionProbe> _found = new();
        private readonly HashSet<ReflectionProbe> _kept = new();
        private ulong _surroundings;
        private int _checkNext;

        /// <summary>The probes with pictures, and their slots.</summary>
        public IEnumerable<(ReflectionProbe Probe, int Slot)> Drawn
        {
            get
            {
                foreach ((ReflectionProbe probe, State state) in _states)
                {
                    if (state.Drawn) yield return (probe, state.Slot);
                }
            }
        }

        /// <summary>
        /// Gives the nearest probes to <paramref name="eye"/> slots, and fills <paramref name="toDraw"/> with those to take
        /// pictures with this frame.
        /// </summary>
        public void Plan(Scene scene, Vector3 eye, List<(ReflectionProbe Probe, int Slot)> toDraw)
        {
            toDraw.Clear();
            _found.Clear();
            foreach (ReflectionProbe probe in scene.FindComponents<ReflectionProbe>())
            {
                if (probe.Enabled && probe.GameObject.ActiveInHierarchy) _found.Add(probe);
            }

            if (_found.Count > MaxProbes) _found.Sort((a, b) => DistanceTo(a, eye).CompareTo(DistanceTo(b, eye)));
            _kept.Clear();
            for (int i = 0; i < Math.Min(_found.Count, MaxProbes); i++) _kept.Add(_found[i]);

            // Slots of probes gone or now too far away are free for others.
            foreach (ReflectionProbe probe in _states.Keys.ToArray())
            {
                if (_kept.Contains(probe)) continue;
                _slots[_states[probe].Slot] = null;
                _states.Remove(probe);
            }

            foreach (ReflectionProbe probe in _kept)
            {
                if (_states.ContainsKey(probe)) continue;
                int slot = Array.IndexOf(_slots, null);
                _slots[slot] = probe;
                _states[probe] = new State { Slot = slot };
            }

            // The lights or sky changed: every picture is out of date (but still better than none till it's taken again).
            ulong surroundings = Surroundings(scene);
            if (surroundings != _surroundings)
            {
                _surroundings = surroundings;
                foreach (State state in _states.Values) state.Stale = true;
            }

            // One static probe looked over each frame, in turn, for changes in its box.
            _checkNext = (_checkNext + 1) % MaxProbes;
            if (_slots[_checkNext] is { Mode: ReflectionProbeMode.Static } checking)
            {
                State state = _states[checking];
                if (state.Drawn && !state.Stale && Contents(scene, checking) != state.Contents) state.Stale = true;
            }

            // Realtime ones every frame; then the nearest static one without a picture, else the nearest out of date.
            State? next = null;
            ReflectionProbe? nextProbe = null;
            float nextDistance = 0f;
            foreach ((ReflectionProbe probe, State state) in _states)
            {
                if (probe.Mode == ReflectionProbeMode.Realtime)
                {
                    toDraw.Add((probe, state.Slot));
                    state.Drawn = true;
                    state.Stale = false;
                    continue;
                }

                if (state.Drawn && !state.Stale && state.Requests == probe.Requests) continue;
                float distance = DistanceTo(probe, eye);
                bool better = next == null || (next.Drawn && !state.Drawn) || (next.Drawn == state.Drawn && distance < nextDistance);
                if (!better) continue;
                next = state;
                nextProbe = probe;
                nextDistance = distance;
            }

            if (next != null)
            {
                next.Requests = nextProbe!.Requests;
                next.Contents = Contents(scene, nextProbe);
                next.Drawn = true;
                next.Stale = false;
                toDraw.Add((nextProbe, next.Slot));
            }
        }

        /// <summary>Forgets every picture, as the GPU's copies have gone (or for a fresh start in tests).</summary>
        public void Clear()
        {
            Array.Clear(_slots);
            _states.Clear();
            _surroundings = 0;
        }

        private static float DistanceTo(ReflectionProbe probe, Vector3 eye)
        {
            (Vector3 min, Vector3 max) = probe.Box;
            return Vector3.Distance(eye, Vector3.Clamp(eye, min, max));
        }

        // What every probe's picture shows of the lights and sky, as one number.
        private static ulong Surroundings(Scene scene)
        {
            var hash = new HashCode();
            hash.Add(EnvironmentData.From(scene.Lighting));
            hash.Add(scene.Lighting.SkyTexture?.Version);
            hash.Add(scene.Lighting.Baked);
            foreach (Light light in scene.FindComponents<Light>()) AddLight(ref hash, light);
            foreach (Light light in scene.OutsideLights) AddLight(ref hash, light);
            return (ulong)(uint)hash.ToHashCode() | 1UL;
        }

        private static void AddLight(ref HashCode hash, Light light)
        {
            hash.Add(RuntimeHelpers.GetHashCode(light));
            hash.Add(light.Enabled && light.GameObject.ActiveInHierarchy);
            hash.Add(light.Type);
            hash.Add(light.Color);
            hash.Add(light.Intensity);
            hash.Add(light.Range);
            hash.Add(light.SpotAngle);
            hash.Add(light.Mode);
            hash.Add(light.CastShadows);
            hash.Add(light.Transform.Version);
        }

        // What a static probe's picture shows of the static meshes in its box, as one number.
        private static ulong Contents(Scene scene, ReflectionProbe probe)
        {
            (Vector3 min, Vector3 max) = probe.Box;
            var hash = new HashCode();
            hash.Add(min);
            hash.Add(max);
            foreach (MeshRenderer renderer in scene.FindComponents<MeshRenderer>())
            {
                if (!renderer.Static || !renderer.Enabled || !renderer.GameObject.ActiveInHierarchy || renderer.DrawnMesh is not { } mesh) continue;
                renderer.WorldBounds(mesh, out _, out Vector3 centre, out Vector3 extents);
                if (centre.X + extents.X < min.X || centre.X - extents.X > max.X ||
                    centre.Y + extents.Y < min.Y || centre.Y - extents.Y > max.Y ||
                    centre.Z + extents.Z < min.Z || centre.Z - extents.Z > max.Z) continue;

                hash.Add(RuntimeHelpers.GetHashCode(renderer));
                hash.Add(renderer.Transform.Version);
                hash.Add(RuntimeHelpers.GetHashCode(mesh));
                hash.Add(mesh.Version);
                hash.Add(renderer.Material.SettingsHash());
                hash.Add(renderer.GameObject.Layer);
            }

            return (ulong)(uint)hash.ToHashCode() | 1UL;
        }
    }
}
