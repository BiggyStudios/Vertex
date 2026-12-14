using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

using Silk.NET.Windowing;

namespace Vertex.Rendering
{
    /// <summary>
    /// The engine side of rendering. Each frame it gathers cameras, lights and mesh renderers from the
    /// scene into a <see cref="RenderFrame"/>, then hands that to the <see cref="IRenderBackend"/> to draw.
    /// API-independent work (collecting, culling what can't be seen, sorting) belongs here, not in a backend.
    /// </summary>
    /// <summary>
    /// A picture of the scene from a camera, drawn into a texture: see <see cref="Renderer.Render(Scene, Camera?, ReadOnlySpan{RenderView})"/>.
    /// With <paramref name="Grid"/>, a grid on the ground (y = 0) shows where things stand, as in an editor; with
    /// <paramref name="Grid2D"/> as well, it stands in the X-Y plane (z = 0) instead, behind a 2D game. With
    /// <paramref name="EffectsFrom"/>, it has that camera's post effects (see <see cref="PostEffect"/>), so an editor's view can
    /// look as the game will. With <paramref name="Scene"/>, it shows that scene instead of the one being rendered: a
    /// preview of a material on a sphere, in a scene of its own.
    /// <para>
    /// <paramref name="Transparent"/> leaves wherever nothing's drawn see-through (the sky, alpha 0), for a picture that goes
    /// over something else, like an editor's thumbnail of a model. It isn't anti-aliased, so draw it bigger than it's shown.
    /// <paramref name="ReadBack"/> is given the finished picture's pixels (RGBA, top row first, as <see cref="Texture.Pixels"/>)
    /// once the GPU has drawn them, a frame or two later; a backend that can't read pictures back never calls it.
    /// </para>
    /// <para>
    /// <paramref name="Overlay"/> is drawn over the scene in this view only, see-through and behind what's in front of it, like
    /// sprites: an editor's picture of where characters can walk.
    /// </para>
    /// <para><paramref name="Name"/> is what the profiler calls its drawing ("View" if not given).</para>
    /// </summary>
    public readonly record struct RenderView(Camera Camera, RenderTexture Target, bool Grid = false, bool Grid2D = false, Camera? EffectsFrom = null,
        Scene? Scene = null, bool Transparent = false, Action<byte[]>? ReadBack = null, IReadOnlyList<WorldQuad>? Overlay = null, string? Name = null);

    public sealed class Renderer : IDisposable
    {
        private readonly RenderFrame _frame = new();

        // Unlit draws, gathered apart this frame to go after the lit ones; kept to reuse.
        private readonly List<DrawCall> _unlitDraws = new();

        // See-through draws, gathered apart to go last, with their sorting order and how far into the view they are.
        private readonly List<(DrawCall Draw, int Order, float Depth)> _transparentDraws = new();

        private static readonly Comparison<(DrawCall Draw, int Order, float Depth)> _transparentOrder = (a, b) =>
            a.Order != b.Order ? a.Order.CompareTo(b.Order) : b.Depth.CompareTo(a.Depth);

        // Shadows for point and spot lights, kept from frame to frame; and everything that casts shadows, with its bounds.
        private readonly LocalShadows _localShadows = new();

        // Reflection probes: which have pictures, and those to take this frame (see DrawProbe).
        private readonly ReflectionProbes _probes = new();
        private readonly List<(ReflectionProbe Probe, int Slot)> _probesToDraw = new();
        private Scene? _probeScene, _probesFor;
        private Camera? _probeCamera;

        // While a probe's picture is being taken: only static meshes for a static probe, and no 2D layer, sprites or particles.
        private bool _drawingProbe, _probeStaticOnly;
        private readonly List<(DrawCall Draw, Vector3 Centre, Vector3 Extents)> _casters = new();

        // The renderers to draw this frame and their meshes as drawn, then what each chunk of them gave (see Collect).
        private readonly List<MeshRenderer> _renderers = new();
        private readonly List<Mesh> _drawnMeshes = new();

        // Renderers under levels of detail not shown from the view being collected (see <see cref="LodGroup"/>), and a list to
        // gather a level's renderers in.
        private readonly HashSet<MeshRenderer> _lodHidden = new();
        private readonly List<MeshRenderer> _lodLevel = new();
        private readonly List<CollectChunk> _chunks = new();

        /// <summary>What a chunk of renderers gave: kept from frame to frame to reuse the lists.</summary>
        private sealed class CollectChunk(int cascades)
        {
            public readonly List<DrawCall> Lit = new(), Unlit = new();
            public readonly List<(DrawCall Draw, int Order, float Depth)> Transparent = new();
            public readonly List<(DrawCall Draw, Vector3 Centre, Vector3 Extents)> Casters = new();
            public readonly List<DrawCall>[] Cascades = Enumerable.Range(0, cascades).Select(_ => new List<DrawCall>()).ToArray();
            public readonly List<DrawCall> Sky = new();
            public int Culled;
            public int Occluded;
        }

        /// <summary>What every chunk needs to know: the view, and the sun's cascades.</summary>
        private readonly record struct CollectJob(Frustum Frustum, bool MovingOnly, bool HasShadows, Matrix4x4 SunTurn, Vector3[] LightScales, Vector3[] LightOffsets, Vector3 Eye, Vector3 Forward,
            OcclusionBuffer? Occlusion, bool Sky, Vector2 SkyMin, Vector2 SkyMax);

        /// <summary>
        /// Renderers <paramref name="from"/> to <paramref name="to"/>: where each is, whether the camera sees it, and which of
        /// the sun's cascades it shadows. Runs on any thread, touching only <paramref name="chunk"/>.
        /// </summary>
        private void CollectRange(CollectChunk chunk, int from, int to, CollectJob job)
        {
            chunk.Lit.Clear();
            chunk.Unlit.Clear();
            chunk.Transparent.Clear();
            chunk.Casters.Clear();
            foreach (List<DrawCall> list in chunk.Cascades) list.Clear();
            chunk.Sky.Clear();
            chunk.Culled = 0;
            chunk.Occluded = 0;

            for (int i = from; i < to; i++)
            {
                MeshRenderer meshRenderer = _renderers[i];
                Mesh mesh = _drawnMeshes[i];
                Material material = meshRenderer.Material;
                bool lit = material.Shading == ShadingModel.Lit;
                meshRenderer.WorldBounds(mesh, out Matrix4x4 world, out Vector3 centre, out Vector3 extents);

                // Baked light: from the lightmap, drawn with the mesh made for it, or from the probes round it.
                BakedLight bakedLight = default;
                if (lit && _baked != null)
                {
                    if (mesh == meshRenderer.Mesh && _baked.MeshFor(meshRenderer) is { } lightmapped)
                    {
                        mesh = lightmapped;
                        bakedLight = new BakedLight { Lightmapped = true };
                    }
                    else if (_baked.Probes is { } probes && probes.Sample(centre, out ProbeLight probe))
                    {
                        bakedLight = new BakedLight { FromProbes = true, Probe = probe };
                    }
                }

                bool transparent = material.Transparency != Transparency.None;
                // Additive surfaces only add light: they cast no shadow.
                var draw = new DrawCall(mesh, material, world, meshRenderer.CastShadows && lit && material.Transparency != Transparency.Additive)
                {
                    Baked = bakedLight,
                    Stamp = ((long)RuntimeHelpers.GetHashCode(meshRenderer) << 32) | (uint)meshRenderer.Transform.Version,
                    Layer = meshRenderer.GameObject.Layer
                };

                if (!job.Frustum.Intersects(centre, extents)) chunk.Culled++;
                else if (job.Occlusion != null && job.Occlusion.Hidden(centre, extents)) chunk.Occluded++;
                else if (transparent) chunk.Transparent.Add((draw, material.SortingOrder, Vector3.Dot(centre - job.Eye, job.Forward)));
                else (lit ? chunk.Lit : chunk.Unlit).Add(draw);

                if (!draw.CastShadows) continue;
                chunk.Casters.Add((draw, centre, extents));

                // Static things over the ground near the camera keep the sky's light off what's under them (Lighting.SkyOcclusion).
                if (job.Sky && meshRenderer.Static && centre.X + extents.X > job.SkyMin.X && centre.X - extents.X < job.SkyMax.X
                    && centre.Z + extents.Z > job.SkyMin.Y && centre.Z - extents.Z < job.SkyMax.Y) chunk.Sky.Add(draw);

                if (!job.HasShadows || (job.MovingOnly && bakedLight.Lightmapped)) continue;
                Vector3 lightCentre = Vector3.Transform(centre, job.SunTurn), lightExtents = Culling.Extend(extents, job.SunTurn);
                for (int cascade = 0; cascade < chunk.Cascades.Length; cascade++)
                {
                    if (Culling.InCascade(lightCentre, lightExtents, job.LightScales[cascade], job.LightOffsets[cascade])) chunk.Cascades[cascade].Add(draw);
                }
            }
        }

        // Cameras drawing into textures this frame; kept to reuse.
        private readonly List<Camera> _targetCameras = new();

        private readonly GpuParticleManager _gpuParticles = new();

        // The GPU particles' simulation run here instead, for backends without compute shaders. Null for the frame if
        // there's nothing to simulate here.
        private CpuParticlePool? _cpuParticlePool;
        private CpuParticlePool? _cpuParticles;

        // Each draw's place in the order, worked out once: sorting by a number is much quicker than calling a comparison
        // that looks at three objects each time, with thousands of draws.
        private long[] _sortKeys = [];

        /// <summary>
        /// Puts draws with the same surface shader (or none) next to each other, as switching shaders costs the most;
        /// within that the same material, and within that the same mesh. (Any order that keeps them together will do: two
        /// whose numbers happen to match only cost a little switching.)
        /// </summary>
        private void SortByMaterial(List<DrawCall> draws)
        {
            Span<DrawCall> items = CollectionsMarshal.AsSpan(draws);
            Span<long> keys = Keys(items.Length);
            for (int i = 0; i < items.Length; i++)
            {
                DrawCall draw = items[i];
                keys[i] = ((long)(RuntimeHelpers.GetHashCode(draw.Material.Shader) & 0x1FFFFF) << 42)
                          | ((long)(RuntimeHelpers.GetHashCode(draw.Material) & 0x1FFFFF) << 21)
                          | (long)(RuntimeHelpers.GetHashCode(draw.Mesh) & 0x1FFFFF);
            }

            SortByKeys(items, keys);
        }

        /// <summary>Shadow maps only need each mesh set up once: the same mesh's draws together.</summary>
        private void SortByMesh(List<DrawCall> draws)
        {
            Span<DrawCall> items = CollectionsMarshal.AsSpan(draws);
            Span<long> keys = Keys(items.Length);
            for (int i = 0; i < items.Length; i++) keys[i] = RuntimeHelpers.GetHashCode(items[i].Mesh);
            SortByKeys(items, keys);
        }

        private int[] _sortOrder = [];
        private DrawCall[] _sortScratch = [];

        /// <summary>
        /// Puts <paramref name="items"/> in the order of <paramref name="keys"/>. A draw is big (its matrix and baked light),
        /// so the sort moves numbers saying where each goes, and then each draw is moved once.
        /// </summary>
        private void SortByKeys(Span<DrawCall> items, Span<long> keys)
        {
            int count = items.Length;
            if (count < 2) return;
            if (_sortOrder.Length < count)
            {
                _sortOrder = new int[Math.Max(count, _sortOrder.Length * 2)];
                _sortScratch = new DrawCall[_sortOrder.Length];
            }

            Span<int> order = _sortOrder.AsSpan(0, count);
            for (int i = 0; i < count; i++) order[i] = i;
            keys.Sort(order);

            Span<DrawCall> sorted = _sortScratch.AsSpan(0, count);
            for (int i = 0; i < count; i++) sorted[i] = items[order[i]];
            sorted.CopyTo(items);
        }

        private Span<long> Keys(int count)
        {
            if (_sortKeys.Length < count) _sortKeys = new long[Math.Max(count, _sortKeys.Length * 2)];
            return _sortKeys.AsSpan(0, count);
        }


        private readonly System.Diagnostics.Stopwatch _cpuTime = new();

        public IRenderBackend Backend { get; }

        /// <summary>What drawing the last frame took: draws, culling and time. See <see cref="MeasureGpuTime"/> for the GPU's side.</summary>
        public RenderStats Stats { get; } = new();

        /// <summary>
        /// Whether to time each part of the frame on the GPU, for <see cref="RenderStats.GpuPasses"/>. Costs next to
        /// nothing, but is off unless wanted; the console's <c>r_showstats</c> turns it on.
        /// </summary>
        public bool MeasureGpuTime
        {
            get => Backend.MeasureGpuTime;
            set
            {
                Backend.MeasureGpuTime = value;
                _measuringForProfiler = false;
            }
        }

        /// <summary>Whether frames wait for the screen's refresh: see <see cref="Screen.VSync"/>, which a game's window follows.</summary>
        public bool VSync
        {
            get => Backend.VSync;
            set => Backend.VSync = value;
        }

        /// <summary>
        /// How many texels across each of the sun's shadow maps is: 2048 by default. Halving it to 1024 makes shadows
        /// a little softer but takes a quarter of the drawing, which helps on integrated graphics. Kept between 256 and 4096.
        /// </summary>
        public int ShadowResolution { get; set; } = Shaders.ShadowCascades.DefaultResolution;

        /// <summary>
        /// Whether cameras that ask for it (see <see cref="Camera.OcclusionCulling"/>) leave undrawn what's wholly hidden
        /// behind big static meshes: a switch for all of them at once (r_occlusion). On to start with.
        /// </summary>
        public bool OcclusionCulling { get; set; } = true;

        /// <summary>
        /// How many triangles of static meshes are drawn each frame to work out what they hide: the nearest, biggest ones
        /// first. More hides more, for more of the CPU's time.
        /// </summary>
        public int OccluderTriangles { get; set; } = 8000;

        // Meshes with more triangles than this are too detailed to be worth drawing to hide things with.
        private const int _maxOccluderTriangles = 6000;

        // At most this many meshes are drawn to hide things with each frame: the biggest in view.
        private const int _maxOccluders = 32;

        private readonly OcclusionBuffer _occlusion = new();
        private readonly List<(float Size, int Index)> _occluders = new();

        /// <summary>Framebuffer size in pixels.</summary>
        public int Width { get; private set; }
        public int Height { get; private set; }

        public Renderer(IRenderBackend backend)
        {
            Backend = backend;
        }

        internal WindowOptions ConfigureWindow(WindowOptions options) => Backend.ConfigureWindow(options);

        internal void Initialise(IWindow window)
        {
            Backend.Initialise(window);
            Resize(window.FramebufferSize.X, window.FramebufferSize.Y);
        }

        internal void Resize(int width, int height)
        {
            Width = width;
            Height = height;
            Backend.Resize(width, height);
        }

        /// <summary>
        /// Draws the scene: first from every camera with a <see cref="Camera.Target"/> into its texture, then from
        /// <see cref="Camera.Main"/> to the screen with the <see cref="UI.Canvas"/> over it.
        /// </summary>
        internal void Render(Scene scene) => Render(scene, Camera.Main, []);

        /// <summary>
        /// Draws the scene for a host that chooses its own cameras, such as an editor: first from every camera in the scene
        /// with a <see cref="Camera.Target"/>, then each of <paramref name="views"/> into its texture, then the screen from
        /// <paramref name="screenCamera"/> (null leaves it cleared) with the <see cref="UI.Canvas"/> over it. The views' cameras
        /// needn't be in the scene: an editor keeps its own apart, so the game never sees it.
        /// </summary>
        public void Render(Scene scene, Camera? screenCamera, ReadOnlySpan<RenderView> views)
        {
            using ProfilerScope rendering = Profiler.Sample("Render", ProfilerCategory.Rendering);
            MeasureForProfiler();
            Backend.BeginFrame();
            _localShadows.NextFrame();

            // Not counting the waits for the screen (in BeginFrame and EndFrame), which aren't work.
            _cpuTime.Restart();
            Stats.Views = 0;
            Stats.DrawCalls = 0;
            Stats.CulledDrawCalls = 0;
            Stats.OccludedDrawCalls = 0;
            Stats.OcclusionMilliseconds = 0;
            Stats.ShadowDrawCalls = 0;
            Stats.LightShadowLayers = 0;

            // GPU particles move once a frame, whatever number of views draw them: on the GPU if the backend can,
            // otherwise here, and then they're handed over with the other particles.
            Profiler.BeginSample("Particles", ProfilerCategory.Rendering);
            GpuParticleUpdate particles = _gpuParticles.Gather(scene, Time.PreciseTotalTime);
            _cpuParticles = null;
            if (Backend.SupportsGpuParticles)
            {
                Backend.UpdateParticles(particles);
            }
            else if (particles.PoolSize > 0)
            {
                _cpuParticles = _cpuParticlePool ??= new CpuParticlePool();
                _cpuParticles.Apply(particles);
            }
            Profiler.EndSample();

            // Reflection probes' pictures, which every view after reflects: those new or out of date, from where they are.
            Stats.ReflectionProbesDrawn = 0;
            Camera? eye = screenCamera ?? (views.Length > 0 ? views[0].Camera : null);
            _probesFor = scene;
            _probes.Plan(scene, eye?.Transform.WorldPosition ?? Vector3.Zero, _probesToDraw);
            if (_probesToDraw.Count > 0)
            {
                using (Profiler.Sample("Reflection Probes", ProfilerCategory.Rendering))
                {
                    foreach ((ReflectionProbe probe, int slot) in _probesToDraw) DrawProbe(scene, probe, slot);
                }
            }

            // Gathered first, so the scene isn't being searched while the backend draws.
            foreach (Camera camera in scene.FindComponents<Camera>())
            {
                if (camera.Target != null) _targetCameras.Add(camera);
            }

            foreach (Camera camera in _targetCameras)
            {
                RenderTexture target = camera.Target!;
                using ProfilerScope view = Profiler.Sample(camera.GameObject.Name, ProfilerCategory.Rendering);
                Gather(scene, camera, target.Width, target.Height, target);
                Record();
            }

            _targetCameras.Clear();

            foreach (RenderView view in views)
            {
                using ProfilerScope viewSample = Profiler.Sample(view.Name ?? "View", ProfilerCategory.Rendering);
                Gather(view.Scene ?? scene, view.Camera, view.Target.Width, view.Target.Height, view.Target, view.EffectsFrom);
                _frame.Grid = view.Grid;
                _frame.Grid2D = view.Grid2D;
                if (view.Overlay != null) _frame.WorldQuadList.AddRange(view.Overlay);
                if (view.Transparent)
                {
                    // The anti-aliasing reads how bright each pixel is from alpha, which here says what's drawn instead.
                    // The sky's still drawn, for shiny things to reflect, but it's at the far plane, so it's see-through.
                    _frame.Transparent = true;
                    _frame.Environment = _frame.Environment with
                    {
                        AntiAliasing = false, Vignette = 0f, VolumetricFog = false, DepthOfField = false, MotionBlur = 0f, ScreenSpaceReflections = 0f
                    };
                    _frame.PostEffectList.Clear();
                }

                Record();
                if (view.ReadBack != null) Backend.ReadBack(view.Target, view.ReadBack);
            }

            using (Profiler.Sample("Screen", ProfilerCategory.Rendering))
            {
                Gather(scene, screenCamera, Width, Height, target: null);
                Record();
            }

            Stats.CpuMilliseconds = _cpuTime.Elapsed.TotalMilliseconds;

            Backend.EndFrame();
            if (Backend.MeasureGpuTime)
            {
                Backend.ReadGpuTimes(Stats.GpuPassList);
                Profiler.GpuTimes(Stats.GpuPassList);
            }
            else Stats.GpuPassList.Clear();
        }

        // Whether the GPU's being timed because the profiler is recording, rather than because the game asked.
        private bool _measuringForProfiler;

        /// <summary>Times the GPU while the profiler records, and stops once it doesn't, unless something else asked for it since.</summary>
        private void MeasureForProfiler()
        {
            if (Profiler.Enabled && !Backend.MeasureGpuTime)
            {
                Backend.MeasureGpuTime = true;
                _measuringForProfiler = true;
            }
            else if (!Profiler.Enabled && _measuringForProfiler)
            {
                Backend.MeasureGpuTime = false;
                _measuringForProfiler = false;
            }
        }

        /// <summary>Gathers a view's frame (see <see cref="Collect"/>), timed for the profiler.</summary>
        private void Gather(Scene scene, Camera? camera, int width, int height, RenderTexture? target, Camera? effectsFrom = null)
        {
            using (Profiler.Sample("Gather", ProfilerCategory.Rendering)) Collect(scene, camera, width, height, target, effectsFrom);
        }

        /// <summary>Hands the gathered frame to the backend to record its drawing, timed for the profiler.</summary>
        private void Record()
        {
            using (Profiler.Sample("Record", ProfilerCategory.Rendering)) Backend.Render(_frame);
        }

        // The scene's baked light, while it's being gathered.
        private BakedLighting? _baked;

        /// <summary>A light, into the frame's lists of lights (the first directional one that casts shadows gets them).</summary>
        private void AddLight(Light light)
        {
            if (!light.Enabled) return;
            Color color = light.Color * (light.Intensity * Light.FlickerAt(light.Flicker, _frame.Time, (RuntimeHelpers.GetHashCode(light) & 1023) / 1023f));

            // Once the scene's baked, a baked light's light is in the lightmap and probes: it only lights volumetric fog
            // (and for the sun, the sky), and things that move take its light back out of the lightmap where they block it,
            // if it has a channel of the shadow mask. Until then it lights as a realtime one, so it's seen while the
            // scene's made.
            bool baked = light.Mode == LightMode.Baked && _baked != null;
            int mask = baked && light.CastShadows && _baked!.ShadowMask != null ? light.ShadowMaskChannel : -1;
            if (baked && light.Type != LightType.Directional && mask < 0 && (!_frame.Environment.VolumetricFog || light.FogStrength <= 0f)) return;

            if (light.Type == LightType.Directional)
            {
                // A baked sun's shadows are only of what moves (see Collect).
                if (light.CastShadows && (!baked || mask >= 0) && _frame.ShadowLightIndex < 0) _frame.ShadowLightIndex = _frame.DirectionalLightList.Count;
                _frame.DirectionalLightList.Add(new DirectionalLightData(light.Transform.Forward, color)
                {
                    FogStrength = MathF.Max(light.FogStrength, 0f),
                    Baked = baked,
                    ShadowMask = mask
                });
            }
            else if (light.Type == LightType.Spot)
            {
                // Full inside the soft edge, fading to nothing at the cone's edge.
                float half = Math.Clamp(light.SpotAngle, 1f, 179f) * 0.5f * MathF.PI / 180f;
                float inner = half * (1f - Math.Clamp(light.SpotSoftness, 0f, 1f));
                _frame.PointLightList.Add(new PointLightData(light.Transform.WorldPosition, color, light.Range)
                {
                    Direction = light.Transform.Forward,
                    SpotOuter = MathF.Cos(half),
                    SpotInner = MathF.Max(MathF.Cos(inner), MathF.Cos(half) + 1e-4f),
                    FogStrength = MathF.Max(light.FogStrength, 0f),
                    Baked = baked,
                    ShadowMask = mask,
                    CastsShadows = light.CastShadows,
                    Owner = light
                });
            }
            else
            {
                _frame.PointLightList.Add(new PointLightData(light.Transform.WorldPosition, color, light.Range)
                {
                    FogStrength = MathF.Max(light.FogStrength, 0f),
                    Baked = baked,
                    ShadowMask = mask,
                    CastsShadows = light.CastShadows,
                    Owner = light
                });
            }
        }

        private readonly List<PointLightData> _nearLights = new();

        /// <summary>
        /// Leaves only the point and spot lights that reach into the view, and of those, if there are more than the shaders
        /// take, the ones that reach nearest the camera.
        /// </summary>
        private void KeepLightsInView(in Frustum frustum)
        {
            List<PointLightData> lights = _frame.PointLightList;
            _nearLights.Clear();
            foreach (PointLightData light in lights)
            {
                if (light.Range > 0f && frustum.Intersects(light.Position, new Vector3(light.Range))) _nearLights.Add(light);
            }

            if (_nearLights.Count > Shaders.ShaderLibrary.MaxPointLights)
            {
                Vector3 eye = _frame.CameraPosition;
                _nearLights.Sort((a, b) => (Vector3.Distance(a.Position, eye) - a.Range).CompareTo(Vector3.Distance(b.Position, eye) - b.Range));
                _nearLights.RemoveRange(Shaders.ShaderLibrary.MaxPointLights, _nearLights.Count - Shaders.ShaderLibrary.MaxPointLights);
            }

            lights.Clear();
            lights.AddRange(_nearLights);
        }

        /// <summary>The post effects on <paramref name="camera"/>'s object that can run: enabled, with a post effect shader that has no problems.</summary>
        private void CollectPostEffects(Camera camera)
        {
            if (camera.GameObject.IsDestroyed || !camera.GameObject.ActiveInHierarchy) return;

            foreach (PostEffect effect in camera.GameObject.GetComponents<PostEffect>())
            {
                if (!effect.Enabled || effect.Shader is not { } shader || !Usable(shader, ShaderPurpose.PostEffect)) continue;
                _frame.PostEffectList.Add(new PostEffectData(shader, shader.PackValues(effect.Values), shader.PackTextures(effect.Values)));
            }
        }

        /// <summary>
        /// Whether a game's shader can be drawn for <paramref name="purpose"/>: it has no problems, and it's for that. What's
        /// wrong is said once for each version of its code; what the compiler said, the backend has logged already.
        /// </summary>
        internal static bool Usable(Shader shader, ShaderPurpose purpose)
        {
            string? problem = shader.Problem;
            if (problem == null && shader.Purpose != purpose)
            {
                problem = purpose == ShaderPurpose.PostEffect
                    ? $"{shader.Name} is a surface shader, for a material: a post effect needs vec4 effect(vec2 uv)"
                    : $"{shader.Name} is a post effect, for a camera: a material needs a surface shader, with void surface(inout Surface s)";
            }

            if (problem == null) return true;
            if (shader.CompileProblem == null && shader.ReportedVersion != shader.Version) Log.Error(problem);
            shader.ReportedVersion = shader.Version;
            return false;
        }

        /// <summary>The surface shader a material is drawn with, or null for the standard one (none, or one that can't be used).</summary>
        internal static Shader? SurfaceShader(Material material) =>
            material.Shader is { } shader && Usable(shader, ShaderPurpose.Surface) ? shader : null;

        /// <summary>The boxes of fog the view reaches into, nearest first, as many as the shaders take.</summary>
        private void CollectFogVolumes(Scene scene, in Frustum frustum)
        {
            if (!_frame.Environment.VolumetricFog) return;

            Vector3 eye = _frame.CameraPosition;
            float reach = _frame.Environment.VolumetricDistance;
            foreach (FogVolume volume in scene.FindComponents<FogVolume>())
            {
                if (!volume.Enabled || volume.Density == 0f) continue;

                Matrix4x4 world = volume.Transform.WorldMatrix;
                Culling.WorldBounds(Primitives.Cube, world, out Vector3 centre, out Vector3 extents);
                if (!frustum.Intersects(centre, extents) || !Matrix4x4.Invert(world, out Matrix4x4 toBox)) continue;

                // Beyond where the fog is worked out, it wouldn't show.
                Vector3 nearest = Vector3.Clamp(eye, centre - extents, centre + extents);
                if (Vector3.Distance(nearest, eye) > reach) continue;

                _frame.FogVolumeList.Add(new FogVolumeData(toBox, volume.Density, Math.Clamp(volume.Softness, 0f, 1f)));
            }

            if (_frame.FogVolumeList.Count > Shaders.ShaderLibrary.MaxFogVolumes)
            {
                _frame.FogVolumeList.Sort((a, b) => Distance(a).CompareTo(Distance(b)));
                _frame.FogVolumeList.RemoveRange(Shaders.ShaderLibrary.MaxFogVolumes, _frame.FogVolumeList.Count - Shaders.ShaderLibrary.MaxFogVolumes);
            }

            float Distance(FogVolumeData volume)
            {
                Matrix4x4.Invert(volume.WorldToBox, out Matrix4x4 world);
                return Vector3.Distance(world.Translation, eye);
            }
        }

        /// <summary>
        /// The decals whose boxes reach into the view: the nearest <see cref="Decal.MaxInView"/> if there are more, then in
        /// the order they're painted, by sorting order and otherwise as they were found. Only those on <paramref name="layers"/> (the camera's).
        /// </summary>
        private void CollectDecals(Scene scene, in Frustum frustum, LayerMask layers)
        {
            // A probe's picture is of the scene's meshes and lights; decals come and go.
            if (_drawingProbe) return;

            Vector3 eye = _frame.CameraPosition;
            _decalOrder.Clear();
            foreach (Decal decal in scene.FindComponents<Decal>())
            {
                if (!decal.Enabled || !decal.GameObject.ActiveInHierarchy || decal.Color.A <= 0f) continue;
                if (!layers.Contains(decal.GameObject.Layer)) continue;
                (Vector3 centre, Vector3 extents) = decal.WorldBounds;
                if (!frustum.Intersects(centre, extents)) continue;

                Vector3 nearest = Vector3.Clamp(eye, centre - extents, centre + extents);
                _decalOrder.Add((decal, Vector3.DistanceSquared(nearest, eye), _decalOrder.Count));
            }

            if (_decalOrder.Count > Decal.MaxInView)
            {
                _decalOrder.Sort((a, b) => a.Distance.CompareTo(b.Distance));
                _decalOrder.RemoveRange(Decal.MaxInView, _decalOrder.Count - Decal.MaxInView);
            }

            _decalOrder.Sort((a, b) => a.Decal.SortingOrder != b.Decal.SortingOrder ? a.Decal.SortingOrder.CompareTo(b.Decal.SortingOrder) : a.Found.CompareTo(b.Found));
            foreach ((Decal decal, _, _) in _decalOrder)
            {
                (Vector3 centre, Vector3 extents) = decal.WorldBounds;
                _frame.DecalList.Add(new DecalData(decal.WorldToBox, centre, extents.Length(), decal.Transform.Forward, decal.Color, decal.Texture,
                    Math.Clamp(decal.Roughness, 0f, 1f), decal.Layers));
            }
        }

        private readonly List<(Decal Decal, float Distance, int Found)> _decalOrder = new();

        /// <summary>The reflection probes with pictures whose boxes reach into the view, smallest first, for the shaders.</summary>
        private void CollectProbes(Scene scene, in Frustum frustum)
        {
            // Not into a probe's own picture (one probe's reflections in another's would only be last time's), and only in
            // the scene they were taken in (not an editor's thumbnail of a material).
            if (_drawingProbe || scene != _probesFor) return;

            foreach ((ReflectionProbe probe, int slot) in _probes.Drawn)
            {
                (Vector3 min, Vector3 max) = probe.Box;
                if (!frustum.Intersects((min + max) * 0.5f, (max - min) * 0.5f)) continue;
                _frame.ReflectionProbeList.Add(new ReflectionProbeData(min, max, probe.Transform.WorldPosition, probe.BlendDistance, probe.Intensity, probe.BoxProjection, slot));
            }

            _frame.ReflectionProbeList.Sort((a, b) => Volume(a).CompareTo(Volume(b)));
            static float Volume(ReflectionProbeData probe)
            {
                Vector3 size = probe.Max - probe.Min;
                return size.X * size.Y * size.Z;
            }
        }

        /// <summary>
        /// Takes a reflection probe's picture: the scene from its position, six square views at right angles (see
        /// <see cref="ReflectionProbes.Faces"/>), each handed to the backend to keep as a face of the probe's cube map.
        /// </summary>
        private void DrawProbe(Scene scene, ReflectionProbe probe, int slot)
        {
            if (_probeCamera == null)
            {
                _probeScene ??= new Scene();
                _probeCamera = new GameObject("Reflection Probe Camera", _probeScene).AddComponent<Camera>();
                _probeCamera.FieldOfView = 90f;
                _probeCamera.NearPlane = 0.05f;
            }

            // As far as the view it's for sees, so distant things are in it too.
            _probeCamera.FarPlane = Camera.Main?.FarPlane ?? 1000f;
            _probeCamera.Transform.Position = probe.Transform.WorldPosition;
            _drawingProbe = true;
            _probeStaticOnly = probe.Mode == ReflectionProbeMode.Static;
            try
            {
                for (int face = 0; face < 6; face++)
                {
                    (Vector3 forward, Vector3 up) = ReflectionProbes.Faces[face];
                    _probeCamera.Transform.Rotation = MathHelper.LookRotation(forward, up);
                    Collect(scene, _probeCamera, ReflectionProbes.Resolution, ReflectionProbes.Resolution, target: null);
                    _frame.ProbeFace = slot * 6 + face;
                    // Light as it falls, without what's only for the screen: the volumetric fog's history is the view's own.
                    _frame.Environment = _frame.Environment with
                    {
                        VolumetricFog = false, AmbientOcclusion = 0f, AntiAliasing = false, Vignette = 0f, Outlines = 0f,
                        DepthOfField = false, MotionBlur = 0f, ScreenSpaceReflections = 0f
                    };
                    _frame.PostEffectList.Clear();
                    Backend.Render(_frame);
                }
            }
            finally
            {
                _drawingProbe = false;
                _probeStaticOnly = false;
            }

            Stats.ReflectionProbesDrawn++;
        }

        // How far above the camera the view from above starts, and so how high a roof can be and still count; it sees as
        // far again below.
        private const float _skyHeight = 160f;

        /// <summary>
        /// Places the view from straight above that <see cref="Lighting.SkyOcclusion"/> is worked out from: centred on the
        /// camera, moving in whole texels so the edges of the shade under roofs don't shimmer as the camera moves.
        /// </summary>
        private void PlaceSkyView()
        {
            bool flat = _frame.ProjectionMatrix.M44 > 0.5f;
            _frame.HasSkyOcclusion = _frame.Environment.SkyOcclusion > 0f && !flat;
            if (!_frame.HasSkyOcclusion) return;

            float reach = _frame.Environment.SkyOcclusionReach;
            float texel = reach * 2f / _frame.Cascades.Resolution;
            Vector3 centre = _frame.CameraPosition;
            centre.X = MathF.Round(centre.X / texel) * texel;
            centre.Y = MathF.Round(centre.Y);
            centre.Z = MathF.Round(centre.Z / texel) * texel;
            Matrix4x4 view = Matrix4x4.CreateLookAt(centre + Vector3.UnitY * _skyHeight, centre, Vector3.UnitZ);
            _frame.SkyMatrix = view * Matrix4x4.CreateOrthographic(reach * 2f, reach * 2f, 0f, _skyHeight * 2f);
        }

        /// <summary>Refills the frame from the scene as <paramref name="camera"/> sees it. The frame's lists are reused between frames.</summary>
        private void Collect(Scene scene, Camera? camera, int width, int height, RenderTexture? target, Camera? effectsFrom = null)
        {
            _frame.Clear();
            _frame.Width = width;
            _frame.Height = height;
            _frame.Target = target;

            // The 2D layer only goes on the screen.
            if (target == null && !_drawingProbe) _frame.CanvasQuadList.AddRange(UI.Canvas.ReadyQuads);

            Lighting lighting = scene.Lighting;
            _frame.Environment = EnvironmentData.From(lighting);
            _frame.ShadowDistance = lighting.ShadowDistance;
            _frame.ShadowLightIndex = -1;
            _frame.Bloom = MathF.Max(lighting.Bloom, 0f);
            _frame.Time = Time.TotalTime;
            _frame.RealTime = Time.PreciseUnscaledTotalTime;

            _frame.ClearColor = camera?.ClearColor ?? Color.Black;
            _frame.HasCamera = camera != null && width > 0 && height > 0;
            if (camera == null || !_frame.HasCamera) return;

            Stats.Views++;
            _frame.ViewMatrix = camera.ViewMatrix;
            _frame.ProjectionMatrix = camera.GetProjectionMatrix((float)width / height);
            _frame.CameraPosition = camera.Transform.WorldPosition;
            _frame.CameraForward = camera.Transform.Forward;
            if (!(effectsFrom ?? camera).DepthOfField) _frame.Environment = _frame.Environment with { DepthOfField = false };

            // Only those on the layers the camera draws.
            LayerMask layers = camera.CullingMask;

            // Levels of detail: the renderers under each group's levels not shown from here are left out.
            _lodHidden.Clear();
            foreach (LodGroup group in scene.FindComponents<LodGroup>()) HideOtherLevels(group, camera, _frame.CameraPosition);

            // Each renderer's mesh first, here on this thread: a skinned one bends itself to its bones when asked.
            _renderers.Clear();
            _drawnMeshes.Clear();
            foreach (MeshRenderer meshRenderer in scene.FindComponents<MeshRenderer>())
            {
                if (!layers.Contains(meshRenderer.GameObject.Layer)) continue;
                if (_probeStaticOnly && !meshRenderer.Static) continue;
                if (_lodHidden.Count > 0 && _lodHidden.Contains(meshRenderer)) continue;
                if (meshRenderer.DrawnMesh is not { } mesh) continue;
                _renderers.Add(meshRenderer);
                _drawnMeshes.Add(mesh);
            }

            // Terrains, a piece at a time, each piece in as much detail as its distance asks.
            foreach (Terrain terrain in scene.FindComponents<Terrain>())
            {
                if (layers.Contains(terrain.GameObject.Layer)) terrain.Collect(_frame.CameraPosition, _renderers, _drawnMeshes);
            }

            var frustum = new Frustum(_frame.ViewMatrix * _frame.ProjectionMatrix);

            _baked = scene.Lighting.Baked;
            _frame.Lightmap = _baked?.Lightmap;
            _frame.ShadowMask = _baked?.ShadowMask;
            foreach (Light light in scene.FindComponents<Light>()) AddLight(light);
            foreach (Light light in scene.OutsideLights) AddLight(light);

            int sun = _frame.ShadowLightIndex;
            _frame.HasShadows = sun >= 0 && sun < Shaders.ShaderLibrary.MaxDirectionalLights && _frame.ShadowDistance > 0f;
            _frame.Cascades.Resolution = Math.Clamp(ShadowResolution, 256, 4096);
            if (_frame.HasShadows) _frame.Cascades.Place(_frame, Vector3.Normalize(_frame.DirectionalLightList[sun].Direction));
            PlaceSkyView();

            // A baked sun's static shadows are in the lightmap: its shadow maps only need what isn't.
            bool movingOnly = _frame.HasShadows && _frame.DirectionalLightList[sun].Baked;

            // Only what the camera can see is drawn, but anything can cast a shadow into view, so shadow casters are
            // checked against each cascade instead.
            List<DrawCall>[] casters = _frame.ShadowCasterLists;
            KeepLightsInView(frustum);
            _frame.Clusters.Build(_frame.PointLightList, _frame.ViewMatrix, _frame.ProjectionMatrix);
            CollectFogVolumes(scene, frustum);
            CollectProbes(scene, frustum);
            CollectDecals(scene, frustum, layers);
            CollectPostEffects(effectsFrom ?? camera);

            Matrix4x4 sunTurn = _frame.Cascades.Rotation;
            Vector3[] lightScales = _frame.Cascades.LightScale, lightOffsets = _frame.Cascades.LightOffset;

            // Then where each is, whether it's seen, and which cascades it shadows: thousands of renderers in a big scene,
            // each on its own, so in chunks on every core. The chunks are put together in order, so the lists come out the
            // same as going through them one by one.
            int count = _renderers.Count;
            int chunks = Math.Clamp((count + 511) / 512, 1, Environment.ProcessorCount * 2);
            while (_chunks.Count < chunks) _chunks.Add(new CollectChunk(casters.Length));
            int chunkSize = (count + chunks - 1) / Math.Max(chunks, 1);
            // What the big static meshes hide (see OcclusionBuffer), for cameras that ask.
            long occlusionStart = System.Diagnostics.Stopwatch.GetTimestamp();
            OcclusionBuffer? occlusion = OcclusionCulling && camera.OcclusionCulling ? DrawOccluders(camera, frustum, (float)width / height) : null;
            Stats.OcclusionMilliseconds += System.Diagnostics.Stopwatch.GetElapsedTime(occlusionStart).TotalMilliseconds;
            var job = new CollectJob(frustum, movingOnly, _frame.HasShadows, sunTurn, lightScales, lightOffsets, _frame.CameraPosition, _frame.CameraForward, occlusion,
                _frame.HasSkyOcclusion, new Vector2(_frame.CameraPosition.X - _frame.Environment.SkyOcclusionReach, _frame.CameraPosition.Z - _frame.Environment.SkyOcclusionReach), new Vector2(_frame.CameraPosition.X + _frame.Environment.SkyOcclusionReach, _frame.CameraPosition.Z + _frame.Environment.SkyOcclusionReach));
            if (chunks == 1) CollectRange(_chunks[0], 0, count, job);
            else Parallel.For(0, chunks, c => CollectRange(_chunks[c], c * chunkSize, Math.Min(count, (c + 1) * chunkSize), job));

            // Lit draws first, then unlit: the backend sets up each shader once when it switches to it, which costs a
            // lot more than a draw, so switching back and forth between them for every glowing strip adds up.
            for (int c = 0; c < chunks; c++)
            {
                CollectChunk chunk = _chunks[c];
                _frame.DrawCallList.AddRange(chunk.Lit);
                _unlitDraws.AddRange(chunk.Unlit);
                _transparentDraws.AddRange(chunk.Transparent);
                _casters.AddRange(chunk.Casters);
                for (int cascade = 0; cascade < casters.Length; cascade++) casters[cascade].AddRange(chunk.Cascades[cascade]);
                _frame.SkyCasterList.AddRange(chunk.Sky);
                Stats.CulledDrawCalls += chunk.Culled;
                Stats.OccludedDrawCalls += chunk.Occluded;
            }

            // And within each, the same material and mesh together, so the backend sets each up once for all its draws.
            SortByMaterial(_frame.DrawCallList);
            SortByMaterial(_unlitDraws);
            _frame.DrawCallList.AddRange(_unlitDraws);
            _unlitDraws.Clear();

            // See-through ones last, furthest first, so the nearer are blended over what's behind (by their materials'
            // sorting order first).
            _frame.FirstTransparent = _frame.DrawCallList.Count;
            _transparentDraws.Sort(_transparentOrder);
            foreach ((DrawCall draw, _, _) in _transparentDraws) _frame.DrawCallList.Add(draw);
            _transparentDraws.Clear();
            Stats.DrawCalls += _frame.DrawCallList.Count;

            // Shadow maps only need each mesh set up once.
            SortByMesh(_frame.SkyCasterList);
            Stats.ShadowDrawCalls += _frame.SkyCasterList.Count;
            foreach (List<DrawCall> list in casters)
            {
                SortByMesh(list);
                Stats.ShadowDrawCalls += list.Count;
            }

            // Point and spot lights' shadows: which get them, and what's changed in them to draw again.
            _localShadows.Plan(_frame, _casters);
            Stats.LightShadowLayers += _frame.LocalShadowDrawList.Count;
            _casters.Clear();

            // A probe's picture is of what stays: sprites and particles come and go.
            if (_drawingProbe) return;

            CollectFlat(scene, camera, frustum);

            foreach (ParticleSystem particles in scene.FindComponents<ParticleSystem>())
            {
                if (layers.Contains(particles.GameObject.Layer)) particles.Collect(_frame.ParticleList);
            }

            foreach (Effects.VisualEffect effect in scene.FindComponents<Effects.VisualEffect>())
            {
                if (layers.Contains(effect.GameObject.Layer)) effect.Collect(_frame.ParticleList);
            }

            _cpuParticles?.Collect(_frame.ParticleList, layers);
            _frame.CullingMask = layers;

            // Furthest first, so nearer dust and smoke covers what's behind it. Additive ones don't mind the order.
            // Each one's depth is worked out once, their places in the list are sorted by it, and then each particle is moved
            // once: a comparison working both depths out each time, moving the big particles about as it went, was most of
            // the renderer's work in a big fight full of blood and sparks.
            Vector3 eye = _frame.CameraPosition;
            Vector3 forward = _frame.CameraForward;
            Span<ParticleData> collected = CollectionsMarshal.AsSpan(_frame.ParticleList);
            int many = collected.Length;
            if (_particleDepths.Length < many)
            {
                int size = Math.Max(many, _particleDepths.Length * 2);
                _particleDepths = new float[size];
                _particleOrder = new int[size];
                _particlesSorted = new ParticleData[size];
            }

            Span<float> depths = _particleDepths.AsSpan(0, many);
            Span<int> order = _particleOrder.AsSpan(0, many);
            for (int i = 0; i < many; i++)
            {
                depths[i] = -Vector3.Dot(collected[i].Position - eye, forward);
                order[i] = i;
            }

            depths.Sort(order);
            Span<ParticleData> sorted = _particlesSorted.AsSpan(0, many);
            for (int i = 0; i < many; i++) sorted[i] = collected[order[i]];
            sorted.CopyTo(collected);
        }

        // For sorting particles, kept between frames: each one's depth (negated, so the furthest sort first), their places
        // in that order, and the particles put in it.
        private float[] _particleDepths = [];
        private int[] _particleOrder = [];
        private ParticleData[] _particlesSorted = [];

        /// <summary>
        /// Draws the nearest, biggest static meshes in view into the occlusion picture (see <see cref="OcclusionBuffer"/>),
        /// for the renderers to be checked against; null when it's off or nothing's big enough to hide anything.
        /// </summary>
        private OcclusionBuffer? DrawOccluders(Camera camera, in Frustum frustum, float aspect)
        {
            _occluders.Clear();
            Vector3 eye = _frame.CameraPosition;
            for (int i = 0; i < _renderers.Count; i++)
            {
                MeshRenderer renderer = _renderers[i];
                if (!renderer.Static || renderer is SkinnedMeshRenderer) continue;
                Mesh mesh = _drawnMeshes[i];
                if (mesh.Indices.Length / 3 > _maxOccluderTriangles) continue;
                Material material = renderer.Material;
                if (material.Transparency != Transparency.None || material.AlphaCutoff > 0f || material.Shader is { MovesVertices: true }) continue;

                renderer.WorldBounds(mesh, out _, out Vector3 centre, out Vector3 extents);
                if (!frustum.Intersects(centre, extents)) continue;

                // Roughly how much of the view it takes up: small things hide little.
                float size = extents.Length() / MathF.Max(Vector3.Distance(eye, centre), 0.01f);
                if (size >= 0.05f) _occluders.Add((size, i));
            }

            if (_occluders.Count == 0) return null;
            // The biggest in view, as many as fit the budget...
            _occluders.Sort((a, b) => b.Size.CompareTo(a.Size));
            int budget = OccluderTriangles, kept = 0;
            for (int i = 0; i < _occluders.Count && kept < _maxOccluders; i++)
            {
                int triangles = _drawnMeshes[_occluders[i].Index].Indices.Length / 3;
                if (triangles > budget) continue;
                budget -= triangles;
                _occluders[kept++] = _occluders[i];
            }

            _occluders.RemoveRange(kept, _occluders.Count - kept);

            // ...drawn nearest first, so the furthest find much of their picture already covered and are quicker to draw.
            Vector3 from = _frame.CameraPosition;
            _occluders.Sort((a, b) => DistanceTo(a.Index).CompareTo(DistanceTo(b.Index)));
            float DistanceTo(int index) => Vector3.DistanceSquared(from, _renderers[index].Transform.WorldPosition);

            _occlusion.Begin(_frame.ViewMatrix, _frame.ProjectionMatrix, aspect, camera.NearPlane);
            foreach ((_, int index) in _occluders)
            {
                _occlusion.Draw(_drawnMeshes[index], _renderers[index].Transform.WorldMatrix, _renderers[index].Material.DoubleSided);
            }

            _occlusion.Finish();
            return _occlusion.HasOccluders ? _occlusion : null;
        }

        /// <summary>
        /// Picks which of <paramref name="group"/>'s levels <paramref name="camera"/> shows, by how much of its picture the
        /// first level takes up, and leaves the renderers under the others out of this view.
        /// </summary>
        private void HideOtherLevels(LodGroup group, Camera camera, Vector3 eye)
        {
            IReadOnlyList<Transform> children = group.Transform.Children;
            int levels = Math.Min(children.Count, LodGroup.MaxLevels);
            if (levels == 0) return;

            // How big it is: the box round its most detailed level.
            _lodLevel.Clear();
            GatherRenderers(children[0], _lodLevel);
            Vector3 min = new(float.MaxValue), max = new(float.MinValue);
            foreach (MeshRenderer renderer in _lodLevel)
            {
                if (renderer.Mesh is not { } mesh) continue;
                renderer.WorldBounds(mesh, out _, out Vector3 centre, out Vector3 extents);
                min = Vector3.Min(min, centre - extents);
                max = Vector3.Max(max, centre + extents);
            }

            if (min.X > max.X) return;
            Vector3 size = max - min;
            float height = LodGroup.ScreenHeight(camera, eye, (min + max) * 0.5f, MathF.Max(size.X, MathF.Max(size.Y, size.Z)));
            int level = group.LevelFor(height, levels);
            group.CurrentLevel = level;

            for (int i = 0; i < children.Count; i++)
            {
                if (i != level) GatherRenderers(children[i], _lodHidden);
            }
        }

        private static void GatherRenderers<T>(Transform transform, T into) where T : ICollection<MeshRenderer>
        {
            foreach (Component component in transform.GameObject.ComponentList)
            {
                if (component is MeshRenderer renderer) into.Add(renderer);
            }

            foreach (Transform child in transform.Children) GatherRenderers(child, into);
        }

        // Sprites' and world text's quads as they're gathered, and which renderer each run of them came from, to sort.
        private readonly List<WorldQuad> _flatQuads = new();
        private readonly List<(int Order, float Depth, int Start, int Count)> _flatRuns = new();

        private static readonly Comparison<(int Order, float Depth, int Start, int Count)> _flatOrder = (a, b) =>
            a.Order != b.Order ? a.Order.CompareTo(b.Order)
            : a.Depth != b.Depth ? b.Depth.CompareTo(a.Depth)
            : a.Start.CompareTo(b.Start);

        /// <summary>
        /// Sprites and world text the camera can see, into the frame: by sorting order, then furthest first, so the nearer
        /// cover what's behind. Each renderer's quads (a text's letters) stay together, in their own order.
        /// </summary>
        private void CollectFlat(Scene scene, Camera camera, in Frustum frustum)
        {
            _flatQuads.Clear();
            _flatRuns.Clear();
            Transform eye = camera.Transform;
            var view = new ViewAxes(eye.WorldPosition, eye.Right, eye.Up, eye.Forward);
            SpriteAtlas.RefreshAll();
            CollectLights2D(scene, eye.WorldPosition, frustum);

            foreach (FlatRenderer flat in scene.FindComponents<FlatRenderer>())
            {
                if (!camera.CullingMask.Contains(flat.GameObject.Layer)) continue;
                int start = _flatQuads.Count;
                flat.Collect(_flatQuads, view, frustum);
                int count = _flatQuads.Count - start;
                if (count == 0) continue;

                Vector3 min = new(float.MaxValue), max = new(float.MinValue);
                for (int i = start; i < _flatQuads.Count; i++)
                {
                    WorldQuad quad = _flatQuads[i];
                    min = Vector3.Min(min, Vector3.Min(Vector3.Min(quad.TopLeft, quad.TopRight), Vector3.Min(quad.BottomRight, quad.BottomLeft)));
                    max = Vector3.Max(max, Vector3.Max(Vector3.Max(quad.TopLeft, quad.TopRight), Vector3.Max(quad.BottomRight, quad.BottomLeft)));
                }

                if (!frustum.Intersects((min + max) * 0.5f, (max - min) * 0.5f))
                {
                    _flatQuads.RemoveRange(start, count);
                    Stats.CulledDrawCalls++;
                    continue;
                }

                _flatRuns.Add((flat.SortingOrder, Vector3.Dot(flat.Transform.WorldPosition - view.Position, view.Forward), start, count));
            }

            _flatRuns.Sort(_flatOrder);
            foreach ((_, _, int start, int count) in _flatRuns)
            {
                for (int i = start; i < start + count; i++) _frame.WorldQuadList.Add(_flatQuads[i]);
            }

            Stats.DrawCalls += _flatRuns.Count;
        }

        private readonly List<(Light2DData Light, float Distance)> _lights2D = new();

        /// <summary>
        /// The 2D lights reaching into view, into the frame: global ones, then the nearest of the rest (across the picture)
        /// up to <see cref="Light2D.MaxInView"/>.
        /// </summary>
        private void CollectLights2D(Scene scene, Vector3 eye, in Frustum frustum)
        {
            _lights2D.Clear();
            foreach (Light2D light in scene.FindComponents<Light2D>())
            {
                _frame.Lighting2D = true;
                Light2DData data = light.Data;
                if (data.Radius == 0f || data.Color == Vector3.Zero) continue;
                if (data.Radius > 0f)
                {
                    // It lights whatever's in its circle however near or far, so its reach along Z is as deep as can be seen.
                    if (!frustum.Intersects(data.Position, new Vector3(data.Radius, data.Radius, 1e5f))) continue;
                    var offset = new Vector2(data.Position.X - eye.X, data.Position.Y - eye.Y);
                    _lights2D.Add((data, MathF.Max(offset.Length() - data.Radius, 0f)));
                }
                else
                {
                    _lights2D.Add((data, -1f));
                }
            }

            if (_lights2D.Count > Light2D.MaxInView)
            {
                _lights2D.Sort((a, b) => a.Distance.CompareTo(b.Distance));
                _lights2D.RemoveRange(Light2D.MaxInView, _lights2D.Count - Light2D.MaxInView);
            }

            foreach ((Light2DData light, _) in _lights2D) _frame.Light2DList.Add(light);
        }

        public void Dispose() => Backend.Dispose();
    }
}
