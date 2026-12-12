using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

using Silk.NET.Shaderc;
using Silk.NET.Vulkan;
using Silk.NET.Windowing;

using Vertex.Rendering.Shaders;

using VkBuffer = Silk.NET.Vulkan.Buffer;

namespace Vertex.Rendering.Vulkan
{
    /// <summary>
    /// The Vulkan 1.3 implementation of <see cref="IRenderBackend"/>: Vertex's renderer, on every system (through MoltenVK
    /// on macOS; see <see cref="MacVulkan"/>). It draws with the shaders in <see cref="ShaderLibrary"/>, into the screen or render textures:
    /// the sun's shadow cascades, the sky, physically based lighting with fog, particles, ambient occlusion, bloom, tone
    /// mapping and anti-aliasing, then the 2D canvas. It also simulates <see cref="GpuParticleSystem"/>s with compute
    /// shaders. Two frames are in flight: the CPU records one while the GPU draws the other.
    /// </summary>
    public sealed unsafe class VulkanRenderBackend : IRenderBackend
    {
        private const int _framesInFlight = 2;
        private const int _particleFloats = 12; // position xyz, corner xy, colour rgba, glow, additive, look

        [StructLayout(LayoutKind.Sequential)]
        private struct DrawConstants
        {
            public Matrix4x4 Model;
            public Vector4 Lightmap;
            public Vector4 ProbeRed;
            public Vector4 ProbeGreen;
            public Vector4 ProbeBlue;
        }

        /// <summary>
        /// The GPU copy of a <see cref="Mesh"/>: vertices then indices, in one buffer. A mesh whose vertices change (one bent
        /// by bones) has them written into the frame's upload space each frame instead, and drawn from there.
        /// </summary>
        private sealed class VkMesh(VkBufferResource buffer, ulong indexOffset, uint indexCount)
        {
            public readonly VkBufferResource Buffer = buffer;
            public readonly ulong IndexOffset = indexOffset;
            public readonly uint IndexCount = indexCount;
            public VkBuffer VertexBuffer = buffer.Buffer;
            public ulong VertexOffset;
            public long WrittenFrame = -1;
        }

        /// <summary>
        /// The GPU copy of a <see cref="Texture"/>: its pixels with mipmaps (if it has them), or its compressed copy once
        /// that's made. Made again when either changes shape.
        /// </summary>
        private sealed class VkTexture(VkImageResource image, int version, CompressedTexture? compressed, bool mipmaps)
        {
            public VkImageResource Image = image;
            public int Version = version;
            public readonly CompressedTexture? Compressed = compressed;
            public readonly bool Mipmaps = mipmaps;
        }

        // Samplers for textures' own settings (see Texture.Wrap), made as they're first needed.
        private readonly Dictionary<(TextureWrap Wrap, TextureFilter Filter, int Anisotropy, bool Mipmaps), Sampler> _samplers = new();

        /// <summary>The sampler for a material's texture, as its settings say (the usual one for none).</summary>
        private Sampler SamplerFor(Texture? texture)
        {
            if (texture == null || texture is RenderTexture) return _repeatSampler;

            var key = (texture.Wrap, texture.Filter, texture.Filter == TextureFilter.Point ? 1 : texture.Anisotropy, texture.Mipmaps);
            if (_samplers.TryGetValue(key, out Sampler sampler)) return sampler;

            SamplerAddressMode address = texture.Wrap switch
            {
                TextureWrap.Clamp => SamplerAddressMode.ClampToEdge,
                TextureWrap.Mirror => SamplerAddressMode.MirroredRepeat,
                _ => SamplerAddressMode.Repeat
            };
            sampler = _context.CreateSampler(texture.Filter == TextureFilter.Point ? Filter.Nearest : Filter.Linear,
                texture.Filter == TextureFilter.Trilinear ? SamplerMipmapMode.Linear : SamplerMipmapMode.Nearest, address, texture.Mipmaps, key.Item3);
            _samplers.Add(key, sampler);
            return sampler;
        }

        /// <summary>The GPU side of a <see cref="RenderTexture"/>: the finished picture, and the images it's drawn through.</summary>
        private sealed class VkRenderTarget(VkImageResource color, VkViewTargets views, int version)
        {
            public VkImageResource Color = color;
            public readonly VkViewTargets Views = views;
            public int Version = version;
        }

        private VkContext _context = null!;
        private VkShaderCompiler _compiler = null!;
        private VkSwapchain _swapchain = null!;
        private readonly VkFrame[] _frames = new VkFrame[_framesInFlight];
        private VkFrame _frame = null!;
        private long _frameNumber;
        private uint _imageIndex;
        private bool _frameStarted;

        // The next frame's slot is free and its swapchain image acquired, ahead of BeginFrame.
        private bool _acquired;

        // The id given to the last present, and the first given to the current swapchain (see WaitUntilShown).
        private ulong _lastPresentId;
        private ulong _firstPresentIdOnSwapchain = 1;

        private bool _screenDrawn;
        private bool _swapchainOutOfDate;
        private int _width;
        private int _height;

        private DescriptorSetLayout _frameSetLayout;
        private DescriptorSetLayout _materialSetLayout;
        private DescriptorSetLayout _textureSetLayout;
        private DescriptorSetLayout _postSetLayout;
        private DescriptorSetLayout _effectSetLayout;
        private PipelineLayout _sceneLayout;
        private PipelineLayout _shadowLayout;

        // Shadows with holes (see ShaderLibrary.ShadowCutoutFragment): the material's set as set 1, as in the scene's.
        private PipelineLayout _shadowCutoutLayout;
        private PipelineLayout _gpuParticleLayout;
        private PipelineLayout _canvasLayout;
        private PipelineLayout _spriteLayout;
        private PipelineLayout _postLayout;
        private PipelineLayout _fogLayout;
        private PipelineLayout _effectLayout;

        private Pipeline _lit, _unlit, _sky, _grid, _shadow, _shadowTwoSided, _shadowCutout, _shadowCutoutTwoSided, _particles, _gpuParticles, _canvas, _sprites, _fogLight, _fogTotal;
        private Pipeline _bloomDown, _bloomUp, _occlusion, _occlusionBlur, _sunShafts;

        // The sun's shafts this view, for the composite to add (see SunShafts); null before they're drawn and when there are none.
        private VkImageResource? _shaftsImage;
        private Pipeline _compositeToScreen, _compositeToTexture, _antiAliasToScreen, _antiAliasToTexture;

        // The passes after the composite that look at depth or back at earlier frames (see TemporalUniforms): each that can
        // be the last in two kinds, as the composite is, drawing into the screen's format and a render texture's.
        private PipelineLayout _temporalLayout;
        private Pipeline _temporalResolve, _keepFrame, _halveFrame;
        private Pipeline _sharpenToScreen, _sharpenToTexture, _motionBlurToScreen, _motionBlurToTexture, _depthOfFieldToScreen, _depthOfFieldToTexture;

        // Last frame's picture of the view being drawn, for screen-space reflections (see KeepFrame); null for none.
        private VkImageResource? _lastFrameImage;
        private readonly List<ShaderModule> _shaders = new();

        // Games' post effects (see PostEffect), built the first time they're used for each kind of image they draw into,
        // and again when their code changes. A shader that won't compile is kept as failed until it changes.
        private sealed class EffectShader
        {
            public int Version;
            public ShaderModule? Module;
            public readonly Dictionary<Format, Pipeline> Pipelines = new();
        }

        private readonly Dictionary<Shader, EffectShader> _effectShaders = new();

        // Materials' surface shaders, lit and unlit, built the first time they're drawn and again when their code changes.
        // One that won't compile is kept as failed (and drawn the standard way) until it changes.
        private sealed class SurfaceShader
        {
            public int Version;
            public ShaderModule? Module;
            public ShaderModule? VertexModule;
            public Pipeline? Pipeline;

            /// <summary>Its pipelines for materials drawn other than solid, one-sided and whole (see <see cref="SceneLook"/>).</summary>
            public readonly Dictionary<SceneLook, Pipeline> Looks = new();
        }

        private readonly Dictionary<(Shader Shader, bool Lit), SurfaceShader> _surfaceShaders = new();

        /// <summary>
        /// What about a material changes how its surfaces are drawn, beyond its shader: holes cut where it's clear, blended
        /// over what's behind, or both sides drawn. Each mix is a pipeline of its own.
        /// </summary>
        private readonly record struct SceneLook(bool Cutout, bool Transparent, bool DoubleSided)
        {
            public static SceneLook Of(Material material) =>
                new(material.AlphaCutoff > 0f, material.Transparency != Transparency.None, material.DoubleSided);
        }

        // The standard lit and unlit shaders, and the same with holes cut (made the first time one's needed), and their
        // pipelines for each look but the plain one (_lit and _unlit).
        private ShaderModule _litFragment, _unlitFragment;
        private ShaderModule? _litCutout, _unlitCutout;
        private readonly Dictionary<(bool Lit, SceneLook Look), Pipeline> _standardLooks = new();
        private Func<ShaderModule, VkPipelineDescription> _sceneDescription = null!;
        private readonly List<(PostEffectData Effect, Pipeline Pipeline)> _effects = new();
        private ShaderModule _fullscreenVertex;

        private Sampler _repeatSampler;
        private Sampler _clampSampler;
        private Sampler _shadowSampler;

        // Sprites stop at their pictures' edges rather than repeating them, so one frame of a sheet doesn't bleed into the
        // next; and pixel art is sampled in sharp, square pixels.
        private Sampler _spriteSampler;
        private Sampler _pixelSampler;

        // A sky picture wraps round side to side but not over the top.
        private Sampler _skySampler;

        private VkShadowMaps _shadowMaps = null!;
        private VkShadowMaps _localShadowMaps = null!;
        private VkViewTargets _screenViews = null!;
        private VkGpuParticles _gpuParticlePool = null!;
        private VkTexture _white = null!;

        // Stands in for the volumetric fog where a view has none, or while it's being worked out (the shaders don't look
        // at it then, but every image they could read has to be there).
        private VkImageResource _noFog = null!;

        // Reflection probes' pictures (see ReflectionProbes): a cube map array made when the first is taken, with a black
        // stand-in until then, and the views each face is drawn in before it's copied in.
        private VkImageResource? _probeMaps;
        private VkImageResource _noProbes = null!;
        private VkImageResource _probeImage = null!;
        private VkViewTargets _probeViews = null!;
        private Sampler _probeSampler;

        // Decals' pictures (see VkDecalAtlas), a stand-in array until the first, and the view's list of decals (see WriteDecals).
        private VkDecalAtlas _decalAtlas = null!;
        // Terrains' layers' pictures (see VkTextureArrays).
        private VkTextureArrays _textureArrays = null!;
        private VkImageResource _noDecals = null!;
        private Sampler _decalSampler;
        private (VkBuffer Buffer, ulong Offset, ulong Size) _decals;

        // The view's point and spot lights (see PointLightConstants).
        private (VkBuffer Buffer, ulong Offset) _pointLights;

        private readonly ConditionalWeakTable<Mesh, VkMesh> _meshes = new();
        private readonly ConditionalWeakTable<Texture, VkTexture> _textures = new();

        // Sky pictures (see Lighting.SkyTexture) as the sky draws them: linear light in half floats, each mip a blur of the last.
        private readonly ConditionalWeakTable<Texture, VkTexture> _skies = new();
        private readonly ConditionalWeakTable<RenderTexture, VkRenderTarget> _renderTargets = new();

        // Descriptor sets made this frame, to use again for every draw (and view) that wants the same one.
        private readonly Dictionary<Material, DescriptorSet> _materialSets = new();
        private readonly Dictionary<Texture, DescriptorSet> _textureSets = new();
        private readonly Dictionary<(Texture, bool), DescriptorSet> _spriteSets = new();
        private float[] _spriteVertices = new float[6 * 10 * 256];
        private readonly List<(Texture? Texture, bool Pixelated, int First, int Count)> _spriteBatches = new();

        private float[] _particleVertices = new float[6 * _particleFloats * 256];
        private float[] _canvasVertices = new float[6 * CanvasQuad.FloatsPerVertex * 256];
        private readonly List<(Texture Texture, int First, int Count)> _canvasBatches = new();
        private bool _uploadedThisView;

        public string Name => "Vulkan";

        public bool SupportsGpuParticles => true;

        /// <inheritdoc/>
        public bool MeasureGpuTime { get; set; }

        public bool VSync
        {
            get => _vsync;
            set
            {
                if (_vsync == value) return;
                _vsync = value;
                if (_swapchain == null) return;
                _swapchain.VSync = value;
                _swapchainOutOfDate = true;
            }
        }

        private bool _vsync = true;

        // The GPU's times for the latest frame it finished, and whether they're newer than what was last read.
        private readonly List<GpuPassTime> _gpuTimes = new();
        private bool _gpuTimesNew;

        // Whether this frame is being timed.
        private bool _timing;

        /// <summary>
        /// How many finished frames may wait to be shown before the next is held back, which is what input lag is made
        /// of. 0, the default, is the least lag: each frame starts once the last is on screen, about one refresh from
        /// input to screen. 1 adds a refresh of lag but keeps the frame rate steadier in scenes that take nearly a whole
        /// refresh to draw. -1 leaves pacing to the driver (the most lag). Only has an effect where the driver supports
        /// VK_KHR_present_wait, as NVIDIA's do.
        /// </summary>
        public int MaxQueuedFrames { get; set; }

        /// <summary>The GPU it's drawing with.</summary>
        public string DeviceName => _context?.DeviceName ?? "";

        /// <summary>Whether this computer can run it (a Vulkan 1.3 GPU and driver), and if not, why.</summary>
        public static bool IsSupported(out string reason) => VkContext.IsSupported(out reason);

        public WindowOptions ConfigureWindow(WindowOptions options)
        {
            MacVulkan.PrepareWindows();
            return options with { API = GraphicsAPI.DefaultVulkan };
        }

        public void Initialise(IWindow window)
        {
            _context = new VkContext(window);
            _compiler = new VkShaderCompiler(_context);
            _width = window.FramebufferSize.X;
            _height = window.FramebufferSize.Y;
            _swapchain = new VkSwapchain(_context, _width, _height) { VSync = _vsync };
            if (!_vsync) _swapchainOutOfDate = true;
            for (int i = 0; i < _framesInFlight; i++) _frames[i] = new VkFrame(_context);
            _frame = _frames[0];

            _repeatSampler = _context.CreateSampler(Filter.Linear, SamplerAddressMode.Repeat, mipmaps: true, anisotropic: true);
            _clampSampler = _context.CreateSampler(Filter.Linear, SamplerAddressMode.ClampToEdge, mipmaps: false);
            _shadowSampler = _context.CreateSampler(Filter.Linear, SamplerAddressMode.ClampToBorder, mipmaps: false, compare: true);
            _spriteSampler = _context.CreateSampler(Filter.Linear, SamplerAddressMode.ClampToEdge, mipmaps: true);
            _pixelSampler = _context.CreateSampler(Filter.Nearest, SamplerAddressMode.ClampToEdge, mipmaps: true);
            _skySampler = _context.CreateSampler(Filter.Linear, SamplerAddressMode.Repeat, mipmaps: true, addressV: SamplerAddressMode.ClampToEdge);
            _probeSampler = _context.CreateSampler(Filter.Linear, SamplerAddressMode.ClampToEdge, mipmaps: true);
            _decalSampler = _context.CreateSampler(Filter.Linear, SamplerAddressMode.ClampToEdge, mipmaps: true, anisotropic: true);

            CreateLayouts();
            _gpuParticlePool = new VkGpuParticles(_context, _compiler);
            CreatePipelines();

            _shadowMaps = new VkShadowMaps(_context, ShadowCascades.DefaultResolution);
            _localShadowMaps = new VkShadowMaps(_context, LocalShadows.Resolution, LocalShadows.Layers);
            _screenViews = new VkViewTargets(_context);
            _probeViews = new VkViewTargets(_context);
            _decalAtlas = new VkDecalAtlas(_context);
            _textureArrays = new VkTextureArrays(_context);

            // White, already premultiplied, for untextured canvas shapes and images a pass doesn't use; and the shadow
            // maps start fully lit, so they're ready to be read before anything's drawn into them.
            _white = new VkTexture(_context.CreateImage(1, 1, Format.R8G8B8A8Unorm,
                ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.TransferSrcBit), 0, null, false);
            // Two layers, so it's viewed as an array, as the shaders read the fog.
            _noFog = _context.CreateImage(1, 1, Format.R8G8B8A8Unorm, ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit, layers: 2);
            _noProbes = _context.CreateCubeArray(1, VkViewTargets.HdrFormat, ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit, 1, 1);
            _probeImage = _noProbes;
            // Two layers, so it's viewed as an array, as the shaders read decals' pictures.
            _noDecals = _context.CreateImage(1, 1, Format.R8G8B8A8Unorm, ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit, layers: 2);
            _context.RunNow(commands =>
            {
                Upload(commands, _white.Image, [255, 255, 255, 255], deleteLater: null);

                VkImageResource shadows = _shadowMaps.Array;
                _context.Transition(commands, shadows, ImageLayout.TransferDstOptimal, Stage.None, Stage.TransferWrite, discard: true);
                ClearDepthStencilValue clear = new(1f, 0);
                ImageSubresourceRange range = new(ImageAspectFlags.DepthBit, 0, 1, 0, shadows.Layers);
                _context.Vk.CmdClearDepthStencilImage(commands, shadows.Image, ImageLayout.TransferDstOptimal, &clear, 1, &range);
                _context.Transition(commands, shadows, ImageLayout.ShaderReadOnlyOptimal, Stage.TransferWrite, Stage.FragmentRead);

                VkImageResource localShadows = _localShadowMaps.Array;
                _context.Transition(commands, localShadows, ImageLayout.TransferDstOptimal, Stage.None, Stage.TransferWrite, discard: true);
                ImageSubresourceRange localRange = new(ImageAspectFlags.DepthBit, 0, 1, 0, localShadows.Layers);
                _context.Vk.CmdClearDepthStencilImage(commands, localShadows.Image, ImageLayout.TransferDstOptimal, &clear, 1, &localRange);
                _context.Transition(commands, localShadows, ImageLayout.ShaderReadOnlyOptimal, Stage.TransferWrite, Stage.FragmentRead);

                // No fog: nothing added, everything shows through.
                _context.Transition(commands, _noFog, ImageLayout.TransferDstOptimal, Stage.None, Stage.TransferWrite, discard: true);
                ClearColorValue clearFog = new(0f, 0f, 0f, 1f);
                ImageSubresourceRange fogRange = new(ImageAspectFlags.ColorBit, 0, 1, 0, _noFog.Layers);
                _context.Vk.CmdClearColorImage(commands, _noFog.Image, ImageLayout.TransferDstOptimal, &clearFog, 1, &fogRange);
                _context.Transition(commands, _noFog, ImageLayout.ShaderReadOnlyOptimal, Stage.TransferWrite, Stage.FragmentRead);

                _context.Transition(commands, _noProbes, ImageLayout.TransferDstOptimal, Stage.None, Stage.TransferWrite, discard: true);
                ClearColorValue black = new(0f, 0f, 0f, 1f);
                ImageSubresourceRange probeRange = new(ImageAspectFlags.ColorBit, 0, 1, 0, _noProbes.Layers);
                _context.Vk.CmdClearColorImage(commands, _noProbes.Image, ImageLayout.TransferDstOptimal, &black, 1, &probeRange);
                _context.Transition(commands, _noProbes, ImageLayout.ShaderReadOnlyOptimal, Stage.TransferWrite, Stage.FragmentRead);

                _context.Transition(commands, _noDecals, ImageLayout.TransferDstOptimal, Stage.None, Stage.TransferWrite, discard: true);
                ClearColorValue clearDecals = new(0f, 0f, 0f, 0f);
                ImageSubresourceRange decalRange = new(ImageAspectFlags.ColorBit, 0, 1, 0, _noDecals.Layers);
                _context.Vk.CmdClearColorImage(commands, _noDecals.Image, ImageLayout.TransferDstOptimal, &clearDecals, 1, &decalRange);
                _context.Transition(commands, _noDecals, ImageLayout.ShaderReadOnlyOptimal, Stage.TransferWrite, Stage.FragmentRead);
            });

            Log.Info($"Rendering with Vulkan on {_context.DeviceName}.");
        }

        private void CreateLayouts()
        {
            const ShaderStageFlags vertexAndFragment = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit;
            const ShaderStageFlags fragment = ShaderStageFlags.FragmentBit;

            _frameSetLayout = VkDescriptors.CreateLayout(_context,
                (DescriptorType.UniformBuffer, vertexAndFragment),
                (DescriptorType.CombinedImageSampler, fragment),
                (DescriptorType.CombinedImageSampler, fragment),
                (DescriptorType.CombinedImageSampler, fragment),
                (DescriptorType.StorageBuffer, vertexAndFragment),
                (DescriptorType.CombinedImageSampler, fragment),
                (DescriptorType.CombinedImageSampler, fragment),
                (DescriptorType.CombinedImageSampler, fragment),
                (DescriptorType.CombinedImageSampler, fragment),
                (DescriptorType.CombinedImageSampler, fragment),
                (DescriptorType.StorageBuffer, fragment),
                (DescriptorType.CombinedImageSampler, fragment),
                (DescriptorType.StorageBuffer, fragment),
                // Last frame's picture, for screen-space reflections.
                (DescriptorType.CombinedImageSampler, fragment));
            _materialSetLayout = VkDescriptors.CreateLayout(_context,
                // Read by surface shaders' vertex functions too (see Shader.MovesVertices).
                (DescriptorType.UniformBuffer, vertexAndFragment),
                (DescriptorType.CombinedImageSampler, fragment),
                (DescriptorType.CombinedImageSampler, fragment),
                // A surface shader's textures.
                (DescriptorType.CombinedImageSampler, fragment),
                (DescriptorType.CombinedImageSampler, fragment),
                (DescriptorType.CombinedImageSampler, fragment),
                (DescriptorType.CombinedImageSampler, fragment),
                // A terrain's layers' pictures and bumps (see TerrainShader).
                (DescriptorType.CombinedImageSampler, fragment),
                (DescriptorType.CombinedImageSampler, fragment));
            _textureSetLayout = VkDescriptors.CreateLayout(_context, (DescriptorType.CombinedImageSampler, fragment));
            _postSetLayout = VkDescriptors.CreateLayout(_context,
                (DescriptorType.CombinedImageSampler, fragment),
                (DescriptorType.CombinedImageSampler, fragment),
                (DescriptorType.CombinedImageSampler, fragment),
                (DescriptorType.CombinedImageSampler, fragment),
                (DescriptorType.CombinedImageSampler, fragment),
                (DescriptorType.CombinedImageSampler, fragment));
            _effectSetLayout = VkDescriptors.CreateLayout(_context, (DescriptorType.UniformBuffer, fragment),
                (DescriptorType.CombinedImageSampler, fragment), (DescriptorType.CombinedImageSampler, fragment),
                (DescriptorType.CombinedImageSampler, fragment), (DescriptorType.CombinedImageSampler, fragment));

            _sceneLayout = VkDescriptors.CreatePipelineLayout(_context, [_frameSetLayout, _materialSetLayout], (uint)sizeof(DrawConstants), vertexAndFragment);
            _shadowLayout = VkDescriptors.CreatePipelineLayout(_context, [], (uint)sizeof(Matrix4x4), ShaderStageFlags.VertexBit);
            _shadowCutoutLayout = VkDescriptors.CreatePipelineLayout(_context, [_frameSetLayout, _materialSetLayout], (uint)sizeof(Matrix4x4), ShaderStageFlags.VertexBit);
            _canvasLayout = VkDescriptors.CreatePipelineLayout(_context, [_textureSetLayout], (uint)sizeof(Vector2), ShaderStageFlags.VertexBit);
            _spriteLayout = VkDescriptors.CreatePipelineLayout(_context, [_frameSetLayout, _textureSetLayout], 0, 0);
            _postLayout = VkDescriptors.CreatePipelineLayout(_context, [_postSetLayout], (uint)sizeof(PostUniforms), fragment);
            _fogLayout = VkDescriptors.CreatePipelineLayout(_context, [_frameSetLayout, _textureSetLayout], (uint)sizeof(Vector4), fragment);
            _effectLayout = VkDescriptors.CreatePipelineLayout(_context, [_postSetLayout, _effectSetLayout], (uint)sizeof(PostUniforms), fragment);
            _temporalLayout = VkDescriptors.CreatePipelineLayout(_context, [_postSetLayout], (uint)sizeof(TemporalUniforms), fragment);
        }

        /// <summary>One of the shared shaders, built for Vulkan.</summary>
        private ShaderModule Shader(string name, ShaderKind kind, string source) => Module(name, kind, ShaderLibrary.Build(source));

        private ShaderModule Module(string name, ShaderKind kind, string fullSource)
        {
            ShaderModule module = _compiler.Create(name, kind, fullSource);
            _shaders.Add(module);
            return module;
        }

        private void CreatePipelines()
        {
            _gpuParticleLayout = VkDescriptors.CreatePipelineLayout(_context, [_frameSetLayout, _gpuParticlePool.DrawSetLayout], sizeof(uint), ShaderStageFlags.VertexBit);

            const ShaderKind vertex = ShaderKind.VertexShader;
            const ShaderKind fragment = ShaderKind.FragmentShader;
            ShaderModule meshVertex = Shader("mesh.vert", vertex, ShaderLibrary.MeshVertex);
            ShaderModule litFragment = _litFragment = Shader("lit.frag", fragment, ShaderLibrary.LitFragment);
            ShaderModule unlitFragment = _unlitFragment = Shader("unlit.frag", fragment, ShaderLibrary.UnlitFragment);
            ShaderModule shadowVertex = Shader("shadow.vert", vertex, ShaderLibrary.ShadowVertex);
            ShaderModule shadowCutoutVertex = Shader("shadowcutout.vert", vertex, ShaderLibrary.ShadowCutoutVertex);
            ShaderModule shadowCutoutFragment = Shader("shadowcutout.frag", fragment, ShaderLibrary.ShadowCutoutFragment);
            ShaderModule skyVertex = Shader("sky.vert", vertex, ShaderLibrary.SkyVertex);
            ShaderModule skyFragment = Shader("sky.frag", fragment, ShaderLibrary.SkyFragment);
            ShaderModule gridVertex = Shader("grid.vert", vertex, ShaderLibrary.GridVertex);
            ShaderModule gridFragment = Shader("grid.frag", fragment, ShaderLibrary.GridFragment);
            ShaderModule particleVertex = Shader("particle.vert", vertex, ShaderLibrary.ParticleVertex);
            ShaderModule gpuParticleVertex = Shader("gpuparticle.vert", vertex, ShaderLibrary.GpuParticleVertex);
            ShaderModule particleFragment = Shader("particle.frag", fragment, ShaderLibrary.ParticleFragment);
            ShaderModule spriteVertex = Shader("sprite.vert", vertex, ShaderLibrary.SpriteVertex);
            ShaderModule spriteFragment = Shader("sprite.frag", fragment, ShaderLibrary.SpriteFragment);
            ShaderModule canvasVertex = Module("canvas.vert", vertex, VkShaderSources.CanvasVertex);
            ShaderModule canvasFragment = Module("canvas.frag", fragment, VkShaderSources.CanvasFragment);
            ShaderModule fullscreen = Shader("fullscreen.vert", vertex, ShaderLibrary.FullscreenVertex);
            _fullscreenVertex = fullscreen;
            ShaderModule bloomDown = Shader("bloomdown.frag", fragment, ShaderLibrary.BloomDownsampleFragment);
            ShaderModule bloomUp = Shader("bloomup.frag", fragment, ShaderLibrary.BloomUpsampleFragment);
            ShaderModule occlusion = Shader("occlusion.frag", fragment, ShaderLibrary.OcclusionFragment);
            ShaderModule occlusionBlur = Shader("occlusionblur.frag", fragment, ShaderLibrary.OcclusionBlurFragment);
            ShaderModule composite = Shader("composite.frag", fragment, ShaderLibrary.CompositeFragment);
            ShaderModule sunShafts = Shader("sunshafts.frag", fragment, ShaderLibrary.SunShaftsFragment);
            ShaderModule antiAlias = Shader("antialias.frag", fragment, ShaderLibrary.AntiAliasFragment);
            ShaderModule keepFrame = Shader("keepframe.frag", fragment, ShaderLibrary.KeepFrameFragment);
            ShaderModule halveFrame = Shader("halve.frag", fragment, ShaderLibrary.HalveFragment);
            ShaderModule temporalResolve = Shader("temporalresolve.frag", fragment, ShaderLibrary.TemporalResolveFragment);
            ShaderModule temporalSharpen = Shader("temporalsharpen.frag", fragment, ShaderLibrary.TemporalSharpenFragment);
            ShaderModule motionBlur = Shader("motionblur.frag", fragment, ShaderLibrary.MotionBlurFragment);
            ShaderModule depthOfField = Shader("depthoffield.frag", fragment, ShaderLibrary.DepthOfFieldFragment);

            Format[] sceneFormats = [VkViewTargets.HdrFormat, _context.LightFormat, _context.LightFormat];
            (uint, Format, uint)[] meshAttributes =
            [
                (0, Format.R32G32B32Sfloat, 0),
                (1, Format.R32G32B32Sfloat, 12),
                (2, Format.R32G32Sfloat, 24),
                (3, Format.R32G32Sfloat, 32)
            ];

            VkPipelineDescription Scene(ShaderModule fragmentShader) => new()
            {
                Layout = _sceneLayout,
                Vertex = meshVertex,
                Fragment = fragmentShader,
                VertexStride = (uint)sizeof(MeshVertex),
                Attributes = meshAttributes,
                InstanceStride = (uint)sizeof(DrawConstants),
                InstanceAttributes =
                [
                    (8, Format.R32G32B32A32Sfloat, 0), (9, Format.R32G32B32A32Sfloat, 16), (10, Format.R32G32B32A32Sfloat, 32), (11, Format.R32G32B32A32Sfloat, 48),
                    (12, Format.R32G32B32A32Sfloat, 64), (13, Format.R32G32B32A32Sfloat, 80), (14, Format.R32G32B32A32Sfloat, 96), (15, Format.R32G32B32A32Sfloat, 112)
                ],
                Cull = CullModeFlags.BackBit,
                DepthTest = true,
                DepthWrite = true,
                ColorFormats = sceneFormats,
                DepthFormat = _context.DepthFormat
            };

            _sceneDescription = Scene;
            _lit = VkPipelines.CreateGraphics(_context, Scene(litFragment));
            _unlit = VkPipelines.CreateGraphics(_context, Scene(unlitFragment));

            // Behind everything: drawn after the meshes, at the far plane, only where none of them are, so the sky's
            // clouds aren't worked out for pixels that are then covered.
            _sky = VkPipelines.CreateGraphics(_context, new VkPipelineDescription
            {
                Layout = _sceneLayout,
                Vertex = skyVertex,
                Fragment = skyFragment,
                ColorFormats = sceneFormats,
                DepthTest = true,
                DepthFormat = _context.DepthFormat
            });

            // The editor's ground grid: blended over the scene and tested against it, but hiding nothing.
            _grid = VkPipelines.CreateGraphics(_context, new VkPipelineDescription
            {
                Layout = _sceneLayout,
                Vertex = gridVertex,
                Fragment = gridFragment,
                DepthTest = true,
                Blend = VkBlend.Premultiplied,
                ColorFormats = sceneFormats,
                DepthFormat = _context.DepthFormat
            });

            // Depth only. Drawing back faces only keeps lit surfaces from shadowing themselves.
            _shadow = VkPipelines.CreateGraphics(_context, new VkPipelineDescription
            {
                Layout = _shadowLayout,
                Vertex = shadowVertex,
                VertexStride = (uint)sizeof(MeshVertex),
                Attributes = [(0, Format.R32G32B32Sfloat, 0)],
                InstanceStride = (uint)sizeof(Matrix4x4),
                InstanceAttributes = [(12, Format.R32G32B32A32Sfloat, 0), (13, Format.R32G32B32A32Sfloat, 16), (14, Format.R32G32B32A32Sfloat, 32), (15, Format.R32G32B32A32Sfloat, 48)],
                Cull = CullModeFlags.FrontBit,
                DepthTest = true,
                DepthWrite = true,
                DepthFormat = _context.ShadowDepthFormat
            });

            // Double-sided surfaces shadow from either face (a sheet, a leaf), and surfaces with holes or see-through ones
            // leave light through where their alpha says (see ShaderLibrary.ShadowCutoutFragment).
            _shadowTwoSided = VkPipelines.CreateGraphics(_context, new VkPipelineDescription
            {
                Layout = _shadowLayout,
                Vertex = shadowVertex,
                VertexStride = (uint)sizeof(MeshVertex),
                Attributes = [(0, Format.R32G32B32Sfloat, 0)],
                InstanceStride = (uint)sizeof(Matrix4x4),
                InstanceAttributes = [(12, Format.R32G32B32A32Sfloat, 0), (13, Format.R32G32B32A32Sfloat, 16), (14, Format.R32G32B32A32Sfloat, 32), (15, Format.R32G32B32A32Sfloat, 48)],
                Cull = CullModeFlags.None,
                DepthTest = true,
                DepthWrite = true,
                DepthFormat = _context.ShadowDepthFormat
            });

            foreach (bool twoSided in new[] { false, true })
            {
                Pipeline cutout = VkPipelines.CreateGraphics(_context, new VkPipelineDescription
                {
                    Layout = _shadowCutoutLayout,
                    Vertex = shadowCutoutVertex,
                    Fragment = shadowCutoutFragment,
                    VertexStride = (uint)sizeof(MeshVertex),
                    Attributes = [(0, Format.R32G32B32Sfloat, 0), (2, Format.R32G32Sfloat, 24)],
                    InstanceStride = (uint)sizeof(Matrix4x4),
                    InstanceAttributes = [(12, Format.R32G32B32A32Sfloat, 0), (13, Format.R32G32B32A32Sfloat, 16), (14, Format.R32G32B32A32Sfloat, 32), (15, Format.R32G32B32A32Sfloat, 48)],
                    Cull = twoSided ? CullModeFlags.None : CullModeFlags.FrontBit,
                    DepthTest = true,
                    DepthWrite = true,
                    DepthFormat = _context.ShadowDepthFormat
                });
                if (twoSided) _shadowCutoutTwoSided = cutout;
                else _shadowCutout = cutout;
            }

            // Depth tested against the scene but not written, so particles never hide each other.
            _particles = VkPipelines.CreateGraphics(_context, new VkPipelineDescription
            {
                Layout = _sceneLayout,
                Vertex = particleVertex,
                Fragment = particleFragment,
                VertexStride = _particleFloats * sizeof(float),
                Attributes =
                [
                    (0, Format.R32G32B32Sfloat, 0),
                    (1, Format.R32G32Sfloat, 12),
                    (2, Format.R32G32B32A32Sfloat, 20),
                    (3, Format.R32Sfloat, 36),
                    (4, Format.R32Sfloat, 40),
                    (5, Format.R32Sfloat, 44)
                ],
                DepthTest = true,
                Blend = VkBlend.Premultiplied,
                ColorFormats = sceneFormats,
                DepthFormat = _context.DepthFormat
            });

            _gpuParticles = VkPipelines.CreateGraphics(_context, new VkPipelineDescription
            {
                Layout = _gpuParticleLayout,
                Vertex = gpuParticleVertex,
                Fragment = particleFragment,
                DepthTest = true,
                Blend = VkBlend.Premultiplied,
                ColorFormats = sceneFormats,
                DepthFormat = _context.DepthFormat
            });

            // Sprites and world text: tested against the scene's depth but not writing it, like particles.
            _sprites = VkPipelines.CreateGraphics(_context, new VkPipelineDescription
            {
                Layout = _spriteLayout,
                Vertex = spriteVertex,
                Fragment = spriteFragment,
                VertexStride = 10 * sizeof(float),
                Attributes =
                [
                    (0, Format.R32G32B32Sfloat, 0),
                    (1, Format.R32G32Sfloat, 12),
                    (2, Format.R32G32B32A32Sfloat, 20),
                    (3, Format.R32Sfloat, 36)
                ],
                DepthTest = true,
                Blend = VkBlend.Premultiplied,
                ColorFormats = sceneFormats,
                DepthFormat = _context.DepthFormat
            });

            _canvas = VkPipelines.CreateGraphics(_context, new VkPipelineDescription
            {
                Layout = _canvasLayout,
                Vertex = canvasVertex,
                Fragment = canvasFragment,
                VertexStride = CanvasQuad.FloatsPerVertex * sizeof(float),
                Attributes =
                [
                    (0, Format.R32G32Sfloat, 0), (1, Format.R32G32Sfloat, 8), (2, Format.R32G32B32A32Sfloat, 16),
                    (3, Format.R32G32B32A32Sfloat, 32), (4, Format.R32G32B32A32Sfloat, 48), (5, Format.R32G32B32A32Sfloat, 64)
                ],
                Blend = VkBlend.Premultiplied,
                ColorFormats = [_swapchain.Format]
            });

            Pipeline Post(ShaderModule fragmentShader, Format format, VkBlend blend = VkBlend.None) =>
                VkPipelines.CreateGraphics(_context, new VkPipelineDescription
                {
                    Layout = _postLayout,
                    Vertex = fullscreen,
                    Fragment = fragmentShader,
                    Blend = blend,
                    ColorFormats = [format]
                });

            // The volumetric fog's passes, each drawing several slices at once (see ShaderLibrary.FogLightFragment).
            ShaderModule fogLight = Shader("foglight.frag", fragment, ShaderLibrary.FogLightFragment);
            ShaderModule fogTotal = Shader("fogtotal.frag", fragment, ShaderLibrary.FogTotalFragment);
            Format[] fogFormats = Enumerable.Repeat(VkViewTargets.FogFormat, ShaderLibrary.FogSlicesPerPass).ToArray();
            _fogLight = VkPipelines.CreateGraphics(_context, new VkPipelineDescription
            {
                Layout = _fogLayout,
                Vertex = fullscreen,
                Fragment = fogLight,
                ColorFormats = fogFormats
            });
            _fogTotal = VkPipelines.CreateGraphics(_context, new VkPipelineDescription
            {
                Layout = _fogLayout,
                Vertex = fullscreen,
                Fragment = fogTotal,
                ColorFormats = fogFormats
            });

            _bloomDown = Post(bloomDown, _context.LightFormat);
            _bloomUp = Post(bloomUp, _context.LightFormat, VkBlend.Additive);
            _occlusion = Post(occlusion, VkViewTargets.OcclusionFormat);
            _occlusionBlur = Post(occlusionBlur, VkViewTargets.OcclusionFormat);
            _sunShafts = Post(sunShafts, _context.LightFormat);
            _compositeToScreen = Post(composite, _swapchain.Format);
            _compositeToTexture = Post(composite, VkViewTargets.OutputFormat);
            _antiAliasToScreen = Post(antiAlias, _swapchain.Format);
            _antiAliasToTexture = Post(antiAlias, VkViewTargets.OutputFormat);
            _keepFrame = Post(keepFrame, VkViewTargets.HdrFormat);
            _halveFrame = Post(halveFrame, VkViewTargets.HdrFormat);

            Pipeline Temporal(ShaderModule fragmentShader, Format format) =>
                VkPipelines.CreateGraphics(_context, new VkPipelineDescription
                {
                    Layout = _temporalLayout,
                    Vertex = fullscreen,
                    Fragment = fragmentShader,
                    ColorFormats = [format]
                });

            _temporalResolve = Temporal(temporalResolve, VkViewTargets.HdrFormat);
            _sharpenToScreen = Temporal(temporalSharpen, _swapchain.Format);
            _sharpenToTexture = Temporal(temporalSharpen, VkViewTargets.OutputFormat);
            _motionBlurToScreen = Temporal(motionBlur, _swapchain.Format);
            _motionBlurToTexture = Temporal(motionBlur, VkViewTargets.OutputFormat);
            _depthOfFieldToScreen = Temporal(depthOfField, _swapchain.Format);
            _depthOfFieldToTexture = Temporal(depthOfField, VkViewTargets.OutputFormat);
        }

        public void Resize(int width, int height)
        {
            _width = width;
            _height = height;
        }

        public void BeginFrame()
        {
            _frameStarted = false;
            _screenDrawn = false;

            // Normally the last frame's EndFrame already waited for this one's turn (see there); only after a
            // minimise, a resize or at the very start is it still to do.
            if (!_acquired && !WaitForNextFrame()) return;
            _acquired = false;

            CommandBufferBeginInfo begin = new() { SType = StructureType.CommandBufferBeginInfo, Flags = CommandBufferUsageFlags.OneTimeSubmitBit };
            _context.Vk.ResetCommandBuffer(_frame.Commands, 0);
            _context.Vk.BeginCommandBuffer(_frame.Commands, &begin);

            _timing = MeasureGpuTime && _context.TimestampPeriod > 0f;
            if (_timing) _context.Vk.CmdResetQueryPool(_frame.Commands, _frame.Timestamps, 0, VkFrame.MaxTimestamps);
            _frameStarted = true;
        }

        /// <summary>
        /// Waits until the next frame can be drawn: its frame-in-flight slot is free and the swapchain has an image for
        /// it. This is where the CPU is held back to the screen's refresh. False if there's nothing to draw into
        /// (minimised, or the swapchain needs making again).
        /// </summary>
        private bool WaitForNextFrame()
        {
            if (_width <= 0 || _height <= 0) return false;

            // The profiler shows this as waiting: with vsync, a frame done early spends the rest of its time here.
            using ProfilerScope waiting = Profiler.Sample("Waiting for the GPU", ProfilerCategory.Waiting);

            if (_swapchainOutOfDate || _swapchain.RequestedWidth != _width || _swapchain.RequestedHeight != _height)
            {
                _swapchain.Recreate(_width, _height);
                _swapchainOutOfDate = false;

                // Ids presented to the old swapchain can't be waited on with the new one.
                _firstPresentIdOnSwapchain = _lastPresentId + 1;
            }
            else
            {
                WaitUntilShown();
            }

            _frame = _frames[_frameNumber % _framesInFlight];
            _frame.WaitAndReset();
            ReadTimestamps();
            _materialSets.Clear();
            _textureSets.Clear();
            _spriteSets.Clear();

            uint? image = _swapchain.Acquire(_frame.ImageAvailable);
            if (image == null)
            {
                _swapchainOutOfDate = true;
                return false;
            }

            _imageIndex = image.Value;
            _acquired = true;
            return true;
        }

        /// <summary>
        /// Holds the next frame back until the last one (or <see cref="MaxQueuedFrames"/> before it) has actually reached
        /// the screen. Without this, the driver lets finished frames pile up in front of the screen (on laptops with two
        /// GPUs especially, where each is copied across to the one the screen is on) and each is a refresh of input lag:
        /// measured at 34.7 ms from input to screen on a 144 Hz laptop, against 7.5 ms with it. Needs VK_KHR_present_wait;
        /// without it, frames are paced by the driver.
        /// </summary>
        private void WaitUntilShown()
        {
            // Without vsync nothing waits for the screen: frames go as fast as they're drawn.
            if (!_vsync) return;
            if (_context.PresentWait is not { } presentWait || MaxQueuedFrames < 0 ||
                _lastPresentId < _firstPresentIdOnSwapchain + (ulong)MaxQueuedFrames) return;

            Result result = presentWait.WaitForPresent(_context.Device, _swapchain.Handle, _lastPresentId - (ulong)MaxQueuedFrames, 50_000_000);
            if (result is Result.ErrorOutOfDateKhr or Result.ErrorSurfaceLostKhr) _swapchainOutOfDate = true;
        }

        /// <summary>Notes the time on the GPU as <paramref name="pass"/> begins, if timing. An empty name marks the frame's end.</summary>
        private void Mark(CommandBuffer commands, string pass)
        {
            if (!_timing || _frame.TimestampNames.Count >= VkFrame.MaxTimestamps) return;

            _context.Vk.CmdWriteTimestamp2(commands, PipelineStageFlags2.AllCommandsBit, _frame.Timestamps, (uint)_frame.TimestampNames.Count);
            _frame.TimestampNames.Add(pass);
        }

        /// <summary>Turns the timestamps this frame slot took last time round, now finished, into each pass's time.</summary>
        private void ReadTimestamps()
        {
            List<string> names = _frame.TimestampNames;
            if (names.Count >= 2)
            {
                ulong* ticks = stackalloc ulong[VkFrame.MaxTimestamps];
                Result result = _context.Vk.GetQueryPoolResults(_context.Device, _frame.Timestamps, 0, (uint)names.Count,
                    (nuint)(names.Count * sizeof(ulong)), ticks, sizeof(ulong), QueryResultFlags.Result64Bit);

                if (result == Result.Success)
                {
                    GpuTimestamps.Measure(_gpuTimes, names, new ReadOnlySpan<ulong>(ticks, names.Count), _context.TimestampPeriod / 1e6);
                    _gpuTimesNew = true;
                }
            }

            names.Clear();
        }

        public void ReadGpuTimes(List<GpuPassTime> into)
        {
            if (!_gpuTimesNew) return;

            into.Clear();
            into.AddRange(_gpuTimes);
            _gpuTimesNew = false;
        }

        public void UpdateParticles(GpuParticleUpdate update)
        {
            if (!_frameStarted) return;
            Mark(_frame.Commands, "Particles");
            _gpuParticlePool.Update(_frame.Commands, _frame, update);
        }

        public void Render(RenderFrame frame)
        {
            if (!_frameStarted || frame.Width <= 0 || frame.Height <= 0) return;

            CommandBuffer commands = _frame.Commands;
            Mark(commands, "Uploads");
            Prepare(commands, frame);

            if (frame.ProbeFace >= 0)
            {
                RenderProbeFace(commands, frame);
                return;
            }

            VkImageResource output;
            VkViewTargets views;
            bool toScreen = frame.Target == null;
            if (!toScreen)
            {
                VkRenderTarget target = GetRenderTarget(frame.Target!);
                output = target.Color;
                views = target.Views;
            }
            else
            {
                output = _swapchain.Images[_imageIndex];
                views = _screenViews;
                _screenDrawn = true;
            }

            // The screen's image waits for the swapchain to hand it over (the submit waits at colour output for that);
            // a render texture waits for anything still reading what it showed before.
            Stage outputAfter = toScreen ? new Stage(PipelineStageFlags2.ColorAttachmentOutputBit, AccessFlags2.None) : Stage.FragmentRead;

            // The view is drawn at the frame's size, but the swapchain's images can come out a slightly different size
            // than the window asked for; the finished picture is stretched to whatever the output really is.
            int outputWidth = output.Width, outputHeight = output.Height;

            if (frame.HasCamera)
            {
                bool shadows = frame.HasShadows || frame.HasSkyOcclusion;
                if (shadows)
                {
                    Mark(commands, "Shadows");
                    DrawShadows(commands, frame);
                }

                if (frame.LocalShadowDraws.Count > 0)
                {
                    Mark(commands, "Light shadows");
                    DrawLocalShadows(commands, frame);
                }

                FrameUniforms uniforms = FrameUniforms.Create(frame, frame.HasShadows ? frame.Cascades : null);
                views.Ensure(frame.Width, frame.Height, _frame.DeleteLater);

                // Temporal anti-aliasing moves the whole view a fraction of a pixel each frame; it, motion blur and
                // screen-space reflections look back at where the camera was last frame.
                EnvironmentData environment = frame.Environment;
                bool temporal = environment.AntiAliasing && environment.AntiAliasingMethod == AntiAliasingMethod.Temporal && !frame.Transparent;
                bool reflections = environment.ScreenSpaceReflections > 0f && frame.ProjectionMatrix.M44 < 0.5f && !frame.Transparent;
                views.History.Prepare(frame, _frameNumber, jitter: temporal);
                views.History.Apply(ref uniforms, frame);
                _lastFrameImage = null;

                _clusters = _frame.Uploads.Write(frame.Clusters.Words);
                _clustersSize = (ulong)(frame.Clusters.Words.Length * sizeof(uint));
                _decals = WriteDecals(frame);
                _pointLights = _frame.Uploads.Write(PointLightConstants.Create(frame));
                _lightmap = frame.Lightmap != null ? TextureImage(frame.Lightmap) : _white.Image;
                _shadowMask = frame.ShadowMask != null ? TextureImage(frame.ShadowMask) : _white.Image;
                _skyImage = frame.Environment.Sky == SkyStyle.Texture && frame.Environment.SkyTexture is { } skyPicture && _skies.TryGetValue(skyPicture, out VkTexture? sky) ? sky.Image : _white.Image;

                VkImageResource fogImage = _noFog;
                if (uniforms.FogReach.Z > 0.5f)
                {
                    (int fogWidth, int fogHeight) = VolumetricFog.GridSize(frame.Width, frame.Height);
                    bool fresh = views.EnsureFog(_context, fogWidth, fogHeight, _frame.DeleteLater);
                    if (fresh)
                    {
                        // Last frame's fog is read before anything's written to it (though not used): it has to be readable.
                        foreach (VkImageResource image in new[] { views.FogLight[0]!, views.FogLight[1]!, views.FogTotal! })
                            _context.Transition(commands, image, ImageLayout.ShaderReadOnlyOptimal, Stage.None, Stage.FragmentRead, discard: true);
                    }

                    views.Fog.Prepare(ref uniforms, frame, fogWidth, fogHeight, fresh);
                    Mark(commands, "Volumetric fog");
                    DrawFog(commands, views, WriteFrameData(in uniforms, _noFog));
                    fogImage = views.FogTotal!;
                }
                else
                {
                    views.Fog.Forget();
                }

                if (reflections) PrepareReflections(commands, views, ref uniforms, environment);
                DescriptorSet frameSet = WriteFrameData(in uniforms, fogImage);
                Mark(commands, "Scene");
                DrawScene(commands, frame, views, frameSet, in uniforms);

                PostUniforms post = PostUniforms.ForView(frame);
                if (reflections)
                {
                    Mark(commands, "Screen-space reflections");
                    KeepFrame(commands, views, post);
                }

                bool occlusion = environment.AmbientOcclusion > 0f;
                if (occlusion)
                {
                    Mark(commands, "Ambient occlusion");
                    Occlusion(commands, views, post);
                }

                Mark(commands, "Bloom");
                bool bloom = Bloom(commands, frame, views, post);

                _shaftsImage = null;
                if (post.Shafts > 0f)
                {
                    Mark(commands, "Sun shafts");
                    SunShafts(commands, views, post);
                }

                post.Occlusion = occlusion ? environment.AmbientOcclusion : 0f;
                post.BloomStrength = bloom ? PostUniforms.BloomScale(frame.Bloom, views.BloomLevels.Count) : 0f;
                VkImageResource bloomImage = bloom ? views.BloomLevels[0] : _white.Image;
                VkImageResource occlusionImage = occlusion ? views.Occlusion! : _white.Image;

                // After the composite, each reading what the one before drew: anti-aliasing, motion blur, depth of field,
                // then a game's own post effects (see PostEffect), those that build. The last draws into the output.
                _effects.Clear();
                foreach (PostEffectData effect in frame.PostEffects)
                {
                    if (EffectPipeline(effect.Shader, VkViewTargets.OutputFormat) is { } pipeline) _effects.Add((effect, pipeline));
                }

                bool fast = environment.AntiAliasing && !temporal;
                bool motionBlur = environment.MotionBlur > 0f && views.History.HasHistory;
                bool depthOfField = environment.DepthOfField;
                int after = (fast || temporal ? 1 : 0) + (motionBlur ? 1 : 0) + (depthOfField ? 1 : 0) + _effects.Count;

                Mark(commands, "Composite");
                if (after == 0)
                {
                    BeginOutput(commands, output, outputAfter, null);
                    PostDraw(commands, toScreen ? _compositeToScreen : _compositeToTexture, outputWidth, outputHeight, post,
                        views.Color!, bloomImage, views.Depth, occlusionImage, views.Ambient);
                }
                else
                {
                    // Finished into an image of its own first, for the next to read.
                    RunPost(commands, _compositeToTexture, views.Finished!, post, views.Color!, bloomImage, views.Depth, occlusionImage, views.Ambient);
                    if (after > 1) views.EnsureEffects();

                    var chain = new PostChain
                    {
                        Views = views,
                        Source = views.Finished!,
                        Left = after,
                        Output = output,
                        OutputAfter = outputAfter,
                        ToScreen = toScreen,
                        OutputWidth = outputWidth,
                        OutputHeight = outputHeight
                    };

                    TemporalUniforms looking = TemporalUniforms.ForView(frame, views.History, hasHistory: true);
                    if (fast)
                    {
                        Mark(commands, "Anti-aliasing");
                        post.TexelSize = new Vector2(1f / views.Finished!.Width, 1f / views.Finished.Height);
                        ChainPass(commands, ref chain, _antiAliasToTexture, _antiAliasToScreen, in post);
                    }

                    if (temporal)
                    {
                        Mark(commands, "Temporal anti-aliasing");
                        chain.Source = TemporalResolve(commands, views, looking);
                        TemporalUniforms sharpen = looking;
                        sharpen.Settings = new Vector4(TemporalUniforms.Sharpening, 0f, 0f, 0f);
                        ChainPass(commands, ref chain, _sharpenToTexture, _sharpenToScreen, in sharpen);
                    }

                    if (motionBlur)
                    {
                        Mark(commands, "Motion blur");
                        TemporalUniforms blur = looking;
                        blur.Settings = TemporalUniforms.MotionBlurSettings(environment, views.History.FrameSeconds, frame.Height, views.History.Frame);
                        ChainPass(commands, ref chain, _motionBlurToTexture, _motionBlurToScreen, in blur);
                    }

                    if (depthOfField)
                    {
                        Mark(commands, "Depth of field");
                        TemporalUniforms focus = looking;
                        focus.Settings = TemporalUniforms.DepthOfFieldSettings(environment, frame.Height, views.History.Frame);
                        ChainPass(commands, ref chain, _depthOfFieldToTexture, _depthOfFieldToScreen, in focus);
                    }

                    if (_effects.Count > 0)
                    {
                        Format outputFormat = toScreen ? _swapchain.Format : VkViewTargets.OutputFormat;
                        RunEffects(commands, ref chain, post, outputFormat);
                    }
                }
            }
            else
            {
                Color clear = frame.ClearColor;
                BeginOutput(commands, output, outputAfter, new ClearColorValue(clear.R, clear.G, clear.B, clear.A));
            }

            // The 2D layer goes on top of the screen, camera or not.
            if (toScreen)
            {
                Mark(commands, "Canvas");
                DrawCanvas(commands, frame, outputWidth, outputHeight);
            }
            _context.Vk.CmdEndRendering(commands);

            if (!toScreen)
                _context.Transition(commands, output, ImageLayout.ShaderReadOnlyOptimal, Stage.ColorOutput, Stage.FragmentRead);
        }

        /// <summary>
        /// One face of a reflection probe's picture (see <see cref="RenderFrame.ProbeFace"/>): the scene drawn as any view
        /// is, then its light, before the finishing that's only for the screen, copied into the probe's cube map. After
        /// the last face, the smaller copies that rough surfaces reflect are made from it.
        /// </summary>
        private void RenderProbeFace(CommandBuffer commands, RenderFrame frame)
        {
            int size = ReflectionProbes.Resolution;
            if (!frame.HasCamera || frame.Width != size || frame.Height != size) return;

            if (_probeMaps == null)
            {
                uint levels = (uint)Math.Log2(size) + 1;
                _probeMaps = _context.CreateCubeArray(size, VkViewTargets.HdrFormat,
                    ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.TransferSrcBit, levels, ReflectionProbes.MaxProbes);
                // Black until each slot's picture is taken (the shaders only look at those that have been).
                _context.Transition(commands, _probeMaps, ImageLayout.TransferDstOptimal, Stage.None, Stage.TransferWrite, discard: true);
                ClearColorValue black = new(0f, 0f, 0f, 1f);
                ImageSubresourceRange all = new(ImageAspectFlags.ColorBit, 0, levels, 0, _probeMaps.Layers);
                _context.Vk.CmdClearColorImage(commands, _probeMaps.Image, ImageLayout.TransferDstOptimal, &black, 1, &all);
                _context.Transition(commands, _probeMaps, ImageLayout.ShaderReadOnlyOptimal, Stage.TransferWrite, Stage.FragmentRead);
                _probeImage = _probeMaps;
            }

            bool shadows = frame.HasShadows || frame.HasSkyOcclusion;
            if (shadows)
            {
                Mark(commands, "Probe shadows");
                DrawShadows(commands, frame);
            }

            if (frame.LocalShadowDraws.Count > 0)
            {
                Mark(commands, "Probe light shadows");
                DrawLocalShadows(commands, frame);
            }

            FrameUniforms uniforms = FrameUniforms.Create(frame, frame.HasShadows ? frame.Cascades : null);
            _probeViews.Ensure(size, size, _frame.DeleteLater);
            _clusters = _frame.Uploads.Write(frame.Clusters.Words);
            _clustersSize = (ulong)(frame.Clusters.Words.Length * sizeof(uint));
            _decals = WriteDecals(frame);
            _pointLights = _frame.Uploads.Write(PointLightConstants.Create(frame));
            _lightmap = frame.Lightmap != null ? TextureImage(frame.Lightmap) : _white.Image;
            _shadowMask = frame.ShadowMask != null ? TextureImage(frame.ShadowMask) : _white.Image;
            _skyImage = frame.Environment.Sky == SkyStyle.Texture && frame.Environment.SkyTexture is { } skyPicture && _skies.TryGetValue(skyPicture, out VkTexture? sky) ? sky.Image : _white.Image;

            _lastFrameImage = null;
            Mark(commands, "Reflection probe");
            DrawScene(commands, frame, _probeViews, WriteFrameData(in uniforms, _noFog), in uniforms);

            VkImageResource color = _probeViews.Color!;
            _context.Transition(commands, color, ImageLayout.TransferSrcOptimal, Stage.ColorOutput, Stage.TransferRead);
            _context.Transition(commands, _probeMaps, ImageLayout.TransferDstOptimal, Stage.FragmentRead, Stage.TransferWrite);
            ImageCopy copy = new()
            {
                SrcSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
                DstSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, (uint)frame.ProbeFace, 1),
                Extent = new Extent3D((uint)size, (uint)size, 1)
            };
            _context.Vk.CmdCopyImage(commands, color.Image, ImageLayout.TransferSrcOptimal, _probeMaps.Image, ImageLayout.TransferDstOptimal, 1, &copy);

            // After the last face, the smaller copies that rough surfaces reflect.
            if (frame.ProbeFace % 6 == 5) _context.MakeLayerMips(commands, _probeMaps, (uint)(frame.ProbeFace / 6 * 6), 6);
            else _context.Transition(commands, _probeMaps, ImageLayout.ShaderReadOnlyOptimal, Stage.TransferWrite, Stage.FragmentRead);
        }

        public void ReadBack(RenderTexture texture, Action<byte[]> done)
        {
            if (!_frameStarted || !_renderTargets.TryGetValue(texture, out VkRenderTarget? target)) return;

            // Copied into memory the CPU can read, after the picture's drawn; read out once this frame's slot comes round
            // again, when the GPU's certainly finished with it.
            CommandBuffer commands = _frame.Commands;
            VkImageResource color = target.Color;
            int size = color.Width * color.Height * 4;
            VkBufferResource buffer = _context.CreateBuffer((ulong)size, BufferUsageFlags.TransferDstBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

            _context.Transition(commands, color, ImageLayout.TransferSrcOptimal, Stage.ColorOutput, Stage.TransferRead);
            BufferImageCopy copy = new()
            {
                ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
                ImageExtent = new Extent3D((uint)color.Width, (uint)color.Height, 1)
            };
            _context.Vk.CmdCopyImageToBuffer(commands, color.Image, ImageLayout.TransferSrcOptimal, buffer.Buffer, 1, &copy);
            _context.Transition(commands, color, ImageLayout.ShaderReadOnlyOptimal, Stage.TransferRead, Stage.FragmentRead);
            _context.MemoryBarrier(commands, Stage.TransferWrite, new Stage(PipelineStageFlags2.HostBit, AccessFlags2.HostReadBit));

            _frame.DeleteLater(() => FinishReadBack(buffer, size, done));
        }

        private void FinishReadBack(VkBufferResource buffer, int size, Action<byte[]> done)
        {
            byte[] pixels = new byte[size];
            new ReadOnlySpan<byte>(buffer.Mapped, size).CopyTo(pixels);
            buffer.Destroy(_context);
            done(pixels);
        }

        private void BeginOutput(CommandBuffer commands, VkImageResource output, Stage after, ClearColorValue? clear)
        {
            _context.Transition(commands, output, ImageLayout.ColorAttachmentOptimal, after, Stage.ColorOutput, discard: true);
            VkPipelines.BeginRendering(_context, commands, output.Width, output.Height, [(output, clear)]);
        }

        public void EndFrame()
        {
            if (!_frameStarted) return;

            CommandBuffer commands = _frame.Commands;
            VkImageResource screen = _swapchain.Images[_imageIndex];

            // Never drawn this frame (can't happen through Renderer, but the image must still be handed back).
            if (!_screenDrawn)
            {
                _context.Transition(commands, screen, ImageLayout.ColorAttachmentOptimal, new Stage(PipelineStageFlags2.ColorAttachmentOutputBit, AccessFlags2.None),
                    Stage.ColorOutput, discard: true);
                VkPipelines.BeginRendering(_context, commands, _swapchain.Width, _swapchain.Height, [(screen, new ClearColorValue(0f, 0f, 0f, 1f))]);
                _context.Vk.CmdEndRendering(commands);
            }

            Mark(commands, "");
            _context.Transition(commands, screen, ImageLayout.PresentSrcKhr, Stage.ColorOutput, Stage.Present);
            _context.Vk.EndCommandBuffer(commands);

            SemaphoreSubmitInfo wait = new()
            {
                SType = StructureType.SemaphoreSubmitInfo,
                Semaphore = _frame.ImageAvailable,
                StageMask = PipelineStageFlags2.ColorAttachmentOutputBit
            };
            SemaphoreSubmitInfo signal = new()
            {
                SType = StructureType.SemaphoreSubmitInfo,
                Semaphore = _swapchain.RenderFinished[_imageIndex],
                StageMask = PipelineStageFlags2.AllCommandsBit
            };
            CommandBufferSubmitInfo commandInfo = new() { SType = StructureType.CommandBufferSubmitInfo, CommandBuffer = commands };
            SubmitInfo2 submit = new()
            {
                SType = StructureType.SubmitInfo2,
                WaitSemaphoreInfoCount = 1,
                PWaitSemaphoreInfos = &wait,
                CommandBufferInfoCount = 1,
                PCommandBufferInfos = &commandInfo,
                SignalSemaphoreInfoCount = 1,
                PSignalSemaphoreInfos = &signal
            };

            using (Profiler.Sample("Submit and Present", ProfilerCategory.Rendering))
            {
                Fence done = _frame.Done;
                _context.Vk.ResetFences(_context.Device, 1, &done);
                VkContext.Check(_context.Vk.QueueSubmit2(_context.Queue, 1, &submit, done), "submit the frame");

                ulong presentId = _context.PresentWait != null ? ++_lastPresentId : 0;
                if (!_swapchain.Present(_imageIndex, presentId)) _swapchainOutOfDate = true;
            }

            _frameStarted = false;
            _frameNumber++;

            // Wait for the next frame's turn now, before handing back to the game loop, rather than at the start of the
            // next render. The loop reads input as soon as this returns, so the next frame is drawn from input read
            // just before it, instead of input that sat waiting through this wait: that waiting was felt as input lag.
            WaitForNextFrame();
        }

        /// <summary>
        /// Makes sure every mesh and texture this view uses is on the GPU and up to date. Copies can't happen while
        /// drawing, so they're all recorded here, before the view's first pass.
        /// </summary>
        private void Prepare(CommandBuffer commands, RenderFrame frame)
        {
            _uploadedThisView = false;

            GetTexture(commands, CloudNoise.Texture);
            if (frame.Lightmap != null) GetTexture(commands, frame.Lightmap);
            if (frame.ShadowMask != null) GetTexture(commands, frame.ShadowMask);
            if (frame.Environment.Sky == SkyStyle.Texture && frame.Environment.SkyTexture is { } skyPicture) GetSky(commands, skyPicture);
            if (frame.Decals.Count > 0) _decalAtlas.Prepare(commands, frame.Decals, _frameNumber, _frame.DeleteLater);
            _textureArrays.Sweep(_frameNumber, _frame.DeleteLater);

            IReadOnlyList<DrawCall> draws = frame.DrawCalls;
            Material? previous = null;
            for (int i = 0; i < draws.Count; i++)
            {
                GetMesh(commands, draws[i].Mesh);
                Material material = draws[i].Material;
                if (material == previous) continue;
                previous = material;
                if (material.Texture is { } texture) GetTexture(commands, texture);
                if (material.NormalMap is { } normalMap) GetTexture(commands, normalMap);
                if (material.LayerColors is { } layerColors) _textureArrays.Prepare(commands, layerColors, _frameNumber, _frame.DeleteLater);
                if (material.LayerNormals is { } layerNormals) _textureArrays.Prepare(commands, layerNormals, _frameNumber, _frame.DeleteLater);
                if (Renderer.SurfaceShader(material) is { } surface)
                {
                    foreach (Texture shaderTexture in surface.PackTextures(material.Values)) GetTexture(commands, shaderTexture);
                }
            }

            foreach (PostEffectData effect in frame.PostEffects)
            {
                foreach (Texture effectTexture in effect.Textures) GetTexture(commands, effectTexture);
            }

            foreach (DrawCall caster in frame.LocalShadowCasters) GetMesh(commands, caster.Mesh);

            // Things out of view can still cast shadows into it.
            for (int cascade = 0; cascade < ShadowCascades.Count; cascade++)
            {
                IReadOnlyList<DrawCall> casters = frame.ShadowCasters(cascade);
                for (int i = 0; i < casters.Count; i++) GetMesh(commands, casters[i].Mesh);
            }

            foreach (DrawCall caster in frame.SkyCasters) GetMesh(commands, caster.Mesh);

            foreach (CanvasQuad quad in frame.CanvasQuads)
            {
                if (quad.Texture != null) GetTexture(commands, quad.Texture);
            }

            foreach (WorldQuad quad in frame.WorldQuads)
            {
                if (quad.Texture != null) GetTexture(commands, quad.Texture);
            }

            if (frame.Target != null) GetRenderTarget(frame.Target, commands);

            // New meshes' data must land before anything reads it as vertices.
            if (_uploadedThisView) _context.MemoryBarrier(commands, Stage.TransferWrite, Stage.VertexInput);
        }

        private VkMesh GetMesh(CommandBuffer commands, Mesh mesh)
        {
            if (_meshes.TryGetValue(mesh, out VkMesh? existing))
            {
                WriteChangingVertices(mesh, existing);
                return existing;
            }

            ulong vertexBytes = (ulong)(mesh.Vertices.Length * sizeof(MeshVertex));
            ulong indexOffset = (vertexBytes + 3) / 4 * 4;
            ulong size = indexOffset + (ulong)(mesh.Indices.Length * sizeof(uint));

            VkBufferResource staging = _context.CreateBuffer(size, BufferUsageFlags.TransferSrcBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            mesh.Vertices.AsSpan().CopyTo(new Span<MeshVertex>(staging.Mapped, mesh.Vertices.Length));
            mesh.Indices.AsSpan().CopyTo(new Span<uint>((byte*)staging.Mapped + indexOffset, mesh.Indices.Length));

            VkBufferResource buffer = _context.CreateBuffer(size,
                BufferUsageFlags.VertexBufferBit | BufferUsageFlags.IndexBufferBit | BufferUsageFlags.TransferDstBit,
                MemoryPropertyFlags.DeviceLocalBit);
            BufferCopy copy = new(0, 0, size);
            _context.Vk.CmdCopyBuffer(commands, staging.Buffer, buffer.Buffer, 1, &copy);
            _frame.DeleteLater(() => staging.Destroy(_context));
            _uploadedThisView = true;

            var created = new VkMesh(buffer, indexOffset, (uint)mesh.Indices.Length);
            _meshes.Add(mesh, created);
            mesh.Disposed += OnMeshDisposed;
            WriteChangingVertices(mesh, created);
            return created;
        }

        /// <summary>
        /// For a mesh whose vertices change: writes them into this frame's upload space (once a frame, whichever view's
        /// first), to be drawn from there. The space is the CPU's to write and the GPU's to read, so nothing waits.
        /// </summary>
        private void WriteChangingVertices(Mesh mesh, VkMesh gpu)
        {
            if (mesh.Version == 0 || gpu.WrittenFrame == _frameNumber) return;
            (VkBuffer vertexBuffer, ulong offset) = _frame.Uploads.Write<MeshVertex>(mesh.Vertices);
            gpu.VertexBuffer = vertexBuffer;
            gpu.VertexOffset = offset;
            gpu.WrittenFrame = _frameNumber;
        }

        /// <summary>The image to sample for <paramref name="texture"/>, uploading it (again, if it changed) when there are <paramref name="commands"/> to do it with.</summary>
        private VkImageResource GetTexture(CommandBuffer commands, Texture texture)
        {
            if (texture is RenderTexture renderTexture) return GetRenderTarget(renderTexture, commands).Color;

            // Its compressed copy once it's ready (and the GPU can use it), otherwise its pixels.
            CompressedTexture? compressed = _context.SupportsBlockCompression ? texture.Compressed : null;
            bool fresh = !_textures.TryGetValue(texture, out VkTexture? existing);
            if (fresh || existing!.Compressed != compressed || existing.Mipmaps != texture.Mipmaps ||
                (compressed == null && (existing.Image.Width != texture.Width || existing.Image.Height != texture.Height)))
            {
                if (existing != null)
                {
                    VkImageResource old = existing.Image;
                    _frame.DeleteLater(() => old.Destroy(_context));
                }

                VkImageResource image;
                if (compressed != null)
                {
                    image = UploadCompressed(commands, compressed);
                }
                else
                {
                    uint mips = texture.Mipmaps ? (uint)Math.Floor(Math.Log2(Math.Max(texture.Width, texture.Height))) + 1 : 1;
                    image = _context.CreateImage(texture.Width, texture.Height, Format.R8G8B8A8Unorm,
                        ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.TransferSrcBit, mips);
                    Upload(commands, image, texture.Pixels, _frame.DeleteLater);
                }

                existing = new VkTexture(image, texture.Version, compressed, texture.Mipmaps);
                _textures.AddOrUpdate(texture, existing);
                if (fresh) texture.Disposed += OnTextureDisposed;
            }
            else if (existing.Version != texture.Version && compressed == null)
            {
                // Changed since it was uploaded (a font atlas that gained new letters, say).
                Upload(commands, existing.Image, texture.Pixels, _frame.DeleteLater);
                existing.Version = texture.Version;
            }

            return existing.Image;
        }

        /// <summary>The image already uploaded for <paramref name="texture"/>, for use while drawing (see <see cref="Prepare"/>).</summary>
        private VkImageResource TextureImage(Texture? texture)
        {
            if (texture == null) return _white.Image;
            if (texture is RenderTexture renderTexture) return _renderTargets.TryGetValue(renderTexture, out VkRenderTarget? target) ? target.Color : _white.Image;
            return _textures.TryGetValue(texture, out VkTexture? existing) ? existing.Image : _white.Image;
        }

        /// <summary>
        /// The view's decals as the scene shaders read them (see <see cref="DecalConstants"/>): how many, then each, with
        /// its picture's layer of the atlas. One whose picture didn't fit in the atlas is left out rather than drawn as a
        /// plain square.
        /// </summary>
        private (VkBuffer Buffer, ulong Offset, ulong Size) WriteDecals(RenderFrame frame)
        {
            int most = Math.Min(frame.Decals.Count, Decal.MaxInView);
            ulong size = 16 + (ulong)(most * sizeof(DecalConstants));
            (VkBuffer buffer, ulong offset, nint pointer) = _frame.Uploads.Allocate(size);
            var decals = (DecalConstants*)(pointer + 16);
            int count = 0;
            for (int i = 0; i < most; i++)
            {
                DecalData decal = frame.Decals[i];
                int picture = _decalAtlas.LayerOf(decal.Texture);
                if (decal.Texture != null && picture < 0) continue;
                decals[count++] = DecalConstants.From(in decal, picture);
            }

            new Span<uint>((void*)pointer, 4).Clear();
            *(uint*)pointer = (uint)count;
            return (buffer, offset, size);
        }

        /// <summary>
        /// The sky's picture as the sky shaders read it (see ShaderLibrary's skyPicture): its linear light in half floats,
        /// with every smaller copy, which rough surfaces reflect. Made again when the picture changes.
        /// </summary>
        private void GetSky(CommandBuffer commands, Texture texture)
        {
            if (texture is RenderTexture || texture.Width <= 0 || texture.Height <= 0) return;
            bool fresh = !_skies.TryGetValue(texture, out VkTexture? existing);
            if (!fresh && existing!.Version == texture.Version) return;

            if (existing != null)
            {
                VkImageResource old = existing.Image;
                _frame.DeleteLater(() => old.Destroy(_context));
            }

            float[] light = SkyPicture.LinearPixels(texture);
            int count = texture.Width * texture.Height;
            byte[] halves = new byte[count * 8];
            Span<Half> pixels = MemoryMarshal.Cast<byte, Half>(halves.AsSpan());
            // Half floats stop at 65504: a sun brighter than that is kept at it rather than turning to infinity. Broken
            // files' NaNs are black, or they'd spread through everything that reflects them.
            static Half Fit(float value) => float.IsNaN(value) ? Half.Zero : (Half)Math.Clamp(value, 0f, 65504f);
            for (int i = 0; i < count; i++)
            {
                pixels[i * 4] = Fit(light[i * 3]);
                pixels[i * 4 + 1] = Fit(light[i * 3 + 1]);
                pixels[i * 4 + 2] = Fit(light[i * 3 + 2]);
                pixels[i * 4 + 3] = Half.One;
            }

            uint mips = (uint)Math.Floor(Math.Log2(Math.Max(texture.Width, texture.Height))) + 1;
            VkImageResource image = _context.CreateImage(texture.Width, texture.Height, Format.R16G16B16A16Sfloat,
                ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.TransferSrcBit, mips);
            Upload(commands, image, halves, _frame.DeleteLater);

            _skies.AddOrUpdate(texture, new VkTexture(image, texture.Version, null, true));
            if (fresh) texture.Disposed += OnTextureDisposed;
        }

        private VkRenderTarget GetRenderTarget(RenderTexture texture, CommandBuffer commands = default)
        {
            if (_renderTargets.TryGetValue(texture, out VkRenderTarget? target) && target.Version == texture.Version) return target;
            if (commands.Handle == 0) throw new InvalidOperationException("Render targets are made in Prepare.");

            VkImageResource color = CreateRenderTargetImage(commands, texture);
            if (target == null)
            {
                target = new VkRenderTarget(color, new VkViewTargets(_context), texture.Version);
                _renderTargets.Add(texture, target);
                texture.Disposed += OnTextureDisposed;
            }
            else
            {
                // Resized: the old picture goes once the GPU is done with it.
                VkImageResource old = target.Color;
                _frame.DeleteLater(() => old.Destroy(_context));
                target.Color = color;
                target.Version = texture.Version;
            }

            return target;
        }

        // Black until a camera first draws into it, rather than whatever the GPU's memory held.
        private VkImageResource CreateRenderTargetImage(CommandBuffer commands, RenderTexture texture)
        {
            VkImageResource color = _context.CreateImage(texture.Width, texture.Height, VkViewTargets.OutputFormat,
                ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.TransferSrcBit);

            _context.Transition(commands, color, ImageLayout.TransferDstOptimal, Stage.None, Stage.TransferWrite, discard: true);
            ClearColorValue black = new(0f, 0f, 0f, 1f);
            ImageSubresourceRange range = new(ImageAspectFlags.ColorBit, 0, 1, 0, 1);
            _context.Vk.CmdClearColorImage(commands, color.Image, ImageLayout.TransferDstOptimal, &black, 1, &range);
            _context.Transition(commands, color, ImageLayout.ShaderReadOnlyOptimal, Stage.TransferWrite, Stage.FragmentRead);
            return color;
        }

        /// <summary>An image holding a compressed texture: every level copied in as it was made (blocks can't be shrunk on the GPU).</summary>
        private VkImageResource UploadCompressed(CommandBuffer commands, CompressedTexture texture)
        {
            Format format = texture.Format switch
            {
                CompressedFormat.Bc1 => Format.BC1RgbaUnormBlock,
                CompressedFormat.Bc3 => Format.BC3UnormBlock,
                CompressedFormat.Bc5 => Format.BC5UnormBlock,
                _ => Format.BC7UnormBlock
            };
            uint levels = (uint)texture.Levels.Length;
            VkImageResource image = _context.CreateImage(texture.Width, texture.Height, format, ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit, levels);

            long total = texture.Levels.Sum(level => (long)level.Length);
            VkBufferResource staging = _context.CreateBuffer((ulong)total, BufferUsageFlags.TransferSrcBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            BufferImageCopy* copies = stackalloc BufferImageCopy[(int)levels];
            ulong offset = 0;
            for (int level = 0; level < levels; level++)
            {
                byte[] blocks = texture.Levels[level];
                blocks.AsSpan().CopyTo(new Span<byte>((byte*)staging.Mapped + offset, blocks.Length));
                copies[level] = new BufferImageCopy
                {
                    BufferOffset = offset,
                    ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, (uint)level, 0, 1),
                    ImageExtent = new Extent3D((uint)Math.Max(texture.Width >> level, 1), (uint)Math.Max(texture.Height >> level, 1), 1)
                };
                offset += (ulong)blocks.Length;
            }

            _context.TransitionMips(commands, image, 0, levels, ImageLayout.Undefined, ImageLayout.TransferDstOptimal, Stage.None, Stage.TransferWrite);
            _context.Vk.CmdCopyBufferToImage(commands, staging.Buffer, image.Image, ImageLayout.TransferDstOptimal, levels, copies);
            _context.TransitionMips(commands, image, 0, levels, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal, Stage.TransferWrite, Stage.FragmentRead);
            image.Layout = ImageLayout.ShaderReadOnlyOptimal;

            _frame.DeleteLater(() => staging.Destroy(_context));
            return image;
        }

        /// <summary>Copies <paramref name="pixels"/> into mip level 0, then makes the smaller levels from it.</summary>
        private void Upload(CommandBuffer commands, VkImageResource image, byte[] pixels, Action<Action>? deleteLater)
        {
            VkBufferResource staging = _context.CreateBuffer((ulong)pixels.Length, BufferUsageFlags.TransferSrcBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            pixels.AsSpan().CopyTo(new Span<byte>(staging.Mapped, pixels.Length));

            // Anything still reading the old pixels finishes first; they're replaced entirely, so they needn't be kept.
            _context.Transition(commands, image, ImageLayout.TransferDstOptimal, Stage.FragmentRead, Stage.TransferWrite, discard: true);

            BufferImageCopy copy = new()
            {
                ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
                ImageExtent = new Extent3D((uint)image.Width, (uint)image.Height, 1)
            };
            _context.Vk.CmdCopyBufferToImage(commands, staging.Buffer, image.Image, ImageLayout.TransferDstOptimal, 1, &copy);

            int width = image.Width, height = image.Height;
            for (uint level = 1; level < image.MipLevels; level++)
            {
                _context.TransitionMips(commands, image, level - 1, 1, ImageLayout.TransferDstOptimal, ImageLayout.TransferSrcOptimal,
                    Stage.TransferWrite, Stage.TransferRead);

                int nextWidth = Math.Max(width / 2, 1), nextHeight = Math.Max(height / 2, 1);
                ImageBlit blit = new()
                {
                    SrcSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, level - 1, 0, 1),
                    DstSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, level, 0, 1)
                };
                blit.SrcOffsets[1] = new Offset3D(width, height, 1);
                blit.DstOffsets[1] = new Offset3D(nextWidth, nextHeight, 1);
                _context.Vk.CmdBlitImage(commands, image.Image, ImageLayout.TransferSrcOptimal, image.Image, ImageLayout.TransferDstOptimal, 1, &blit, Filter.Linear);

                width = nextWidth;
                height = nextHeight;
            }

            // Every level but the last was read from; the last was only written.
            if (image.MipLevels > 1)
            {
                _context.TransitionMips(commands, image, 0, image.MipLevels - 1, ImageLayout.TransferSrcOptimal, ImageLayout.ShaderReadOnlyOptimal,
                    Stage.TransferRead, Stage.FragmentRead);
            }

            _context.TransitionMips(commands, image, image.MipLevels - 1, 1, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal,
                Stage.TransferWrite, Stage.FragmentRead);
            image.Layout = ImageLayout.ShaderReadOnlyOptimal;

            if (deleteLater != null) deleteLater(() => staging.Destroy(_context));
            else _frame.DeleteLater(() => staging.Destroy(_context));
        }

        /// <summary>
        /// The sun's view of everything that casts shadows, into each cascade in turn (see <see cref="ShadowCascades"/>), and the
        /// view from above for sky occlusion: whichever of them this view has.
        /// </summary>
        private void DrawShadows(CommandBuffer commands, RenderFrame frame)
        {
            // Made again at a new size if the resolution's been changed; the old ones go once the GPU's done with them.
            int size = frame.Cascades.Resolution;
            if (_shadowMaps.Size != size)
            {
                VkShadowMaps old = _shadowMaps;
                _frame.DeleteLater(() => old.Destroy(_context));
                _shadowMaps = new VkShadowMaps(_context, size);
            }

            // Whatever read the shadow maps last (an earlier view, or last frame) finishes before they're drawn again.
            _context.Transition(commands, _shadowMaps.Array, ImageLayout.DepthAttachmentOptimal, Stage.FragmentRead, Stage.DepthOutput, discard: true);

            for (int cascade = 0; cascade < ShadowCascades.Count && frame.HasShadows; cascade++)
            {
                IReadOnlyList<DrawCall> draws = frame.ShadowCasters(cascade);
                VkPipelines.BeginRendering(_context, commands, size, size, [], _shadowMaps.Layers[cascade]);
                VkPipelines.SetViewport(_context, commands, size, size, flipped: true);
                DrawShadowCasters(commands, draws, 0, draws.Count, frame.Cascades.Matrices[cascade]);

                _context.Vk.CmdEndRendering(commands);
            }

            // What's overhead, seen from above, for sky occlusion: into the layer after the cascades.
            if (frame.HasSkyOcclusion)
            {
                VkPipelines.BeginRendering(_context, commands, size, size, [], _shadowMaps.Layers[ShadowCascades.Count]);
                VkPipelines.SetViewport(_context, commands, size, size, flipped: true);
                DrawShadowCasters(commands, frame.SkyCasters, 0, frame.SkyCasters.Count, frame.SkyMatrix);
                _context.Vk.CmdEndRendering(commands);
            }

            _context.Transition(commands, _shadowMaps.Array, ImageLayout.ShaderReadOnlyOptimal, Stage.DepthOutput, Stage.FragmentRead);
        }

        /// <summary>The layers of the point and spot lights' shadow map that have changed (see <see cref="LocalShadows"/>); the rest are kept.</summary>
        private void DrawLocalShadows(CommandBuffer commands, RenderFrame frame)
        {
            int size = LocalShadows.Resolution;
            _context.Transition(commands, _localShadowMaps.Array, ImageLayout.DepthAttachmentOptimal, Stage.FragmentRead, Stage.DepthOutput);
            foreach (LocalShadowDraw layer in frame.LocalShadowDraws)
            {
                VkPipelines.BeginRendering(_context, commands, size, size, [], _localShadowMaps.Layers[layer.Layer]);
                VkPipelines.SetViewport(_context, commands, size, size, flipped: true);
                DrawShadowCasters(commands, frame.LocalShadowCasters, layer.FirstCaster, layer.CasterCount, layer.ViewProjection);

                _context.Vk.CmdEndRendering(commands);
            }

            _context.Transition(commands, _localShadowMaps.Array, ImageLayout.ShaderReadOnlyOptimal, Stage.DepthOutput, Stage.FragmentRead);
        }

        /// <summary>
        /// Draws <paramref name="count"/> of <paramref name="draws"/> from <paramref name="first"/> into a shadow map seen through
        /// <paramref name="viewProjection"/>: each one's matrix goes into this frame's uploads, and every run of the same mesh
        /// (they come sorted by mesh) is one instanced draw. A horde's hundreds of arms and legs are a few dozen draws.
        /// </summary>
        private void DrawShadowCasters(CommandBuffer commands, IReadOnlyList<DrawCall> draws, int first, int count, Matrix4x4 viewProjection)
        {
            if (count == 0) return;
            (VkBuffer instances, ulong offset, nint pointer) = _frame.Uploads.Allocate((ulong)(count * sizeof(Matrix4x4)));
            var models = (Matrix4x4*)pointer;
            for (int i = 0; i < count; i++) models[i] = draws[first + i].WorldMatrix * viewProjection;
            _context.Vk.CmdBindVertexBuffers(commands, 1, 1, &instances, &offset);

            int start = 0;
            Pipeline bound = default;
            Material? boundMaterial = null;
            while (start < count)
            {
                Mesh mesh = draws[first + start].Mesh;
                Material material = draws[first + start].Material;
                Pipeline pipeline = ShadowPipeline(material);
                bool cutout = pipeline.Handle == _shadowCutout.Handle || pipeline.Handle == _shadowCutoutTwoSided.Handle;
                if (pipeline.Handle != bound.Handle)
                {
                    _context.Vk.CmdBindPipeline(commands, PipelineBindPoint.Graphics, pipeline);
                    bound = pipeline;
                }

                // Holes come from the material: its texture and alpha.
                if (cutout && material != boundMaterial)
                {
                    DescriptorSet materialSet = MaterialSet(material);
                    _context.Vk.CmdBindDescriptorSets(commands, PipelineBindPoint.Graphics, _shadowCutoutLayout, 1, 1, &materialSet, 0, null);
                    boundMaterial = material;
                }

                int end = start + 1;
                while (end < count && draws[first + end].Mesh == mesh && (cutout ? draws[first + end].Material == material : ShadowPipeline(draws[first + end].Material).Handle == pipeline.Handle)) end++;

                VkMesh prepared = _meshes.TryGetValue(mesh, out VkMesh? found) ? found : throw new InvalidOperationException("Mesh wasn't prepared.");
                BindMesh(commands, prepared);
                _context.Vk.CmdDrawIndexed(commands, prepared.IndexCount, (uint)(end - start), 0, 0, (uint)start);
                start = end;
            }
        }

        /// <summary>
        /// How a material's surfaces go into shadow maps: solid, from back faces (the usual), or from both faces if it's
        /// double-sided, and with holes where its alpha leaves them (Alpha Cutoff, or see-through).
        /// </summary>
        private Pipeline ShadowPipeline(Material material)
        {
            bool holes = material.AlphaCutoff > 0f || material.Transparency is Transparency.Fade or Transparency.Glass;
            return holes ? (material.DoubleSided ? _shadowCutoutTwoSided : _shadowCutout) : material.DoubleSided ? _shadowTwoSided : _shadow;
        }

        private void BindMesh(CommandBuffer commands, VkMesh mesh)
        {
            VkBuffer vertices = mesh.VertexBuffer;
            ulong offset = mesh.VertexOffset;
            _context.Vk.CmdBindVertexBuffers(commands, 0, 1, &vertices, &offset);
            _context.Vk.CmdBindIndexBuffer(commands, mesh.Buffer.Buffer, mesh.IndexOffset, IndexType.Uint32);
        }

        // Where this view's light clusters went (see LightClusters), for its frame data to point to.
        private (VkBuffer Buffer, ulong Offset) _clusters;
        private ulong _clustersSize;
        private VkImageResource _lightmap = null!;
        private VkImageResource _shadowMask = null!;
        private VkImageResource _skyImage = null!;

        private DescriptorSet WriteFrameData(in FrameUniforms data, VkImageResource fog)
        {
            (VkBuffer buffer, ulong offset) = _frame.Uploads.Write(in data);
            DescriptorSet set = _frame.Descriptors.Allocate(_frameSetLayout);
            VkDescriptors.WriteBuffer(_context, set, 0, DescriptorType.UniformBuffer, buffer, offset, (ulong)sizeof(FrameUniforms));
            VkDescriptors.WriteImage(_context, set, 1, _shadowMaps.Array.View, _shadowSampler);
            VkDescriptors.WriteImage(_context, set, 2, TextureImage(CloudNoise.Texture).View, _repeatSampler);
            VkDescriptors.WriteImage(_context, set, 3, fog.View, _clampSampler);
            VkDescriptors.WriteBuffer(_context, set, 4, DescriptorType.StorageBuffer, _clusters.Buffer, _clusters.Offset, _clustersSize);
            VkDescriptors.WriteImage(_context, set, 5, _lightmap.View, _clampSampler);
            VkDescriptors.WriteImage(_context, set, 6, _localShadowMaps.Array.View, _shadowSampler);
            VkDescriptors.WriteImage(_context, set, 7, _shadowMask.View, _clampSampler);
            VkDescriptors.WriteImage(_context, set, 8, _skyImage.View, _skySampler);
            VkDescriptors.WriteImage(_context, set, 9, _probeImage.View, _probeSampler);
            VkDescriptors.WriteBuffer(_context, set, 10, DescriptorType.StorageBuffer, _decals.Buffer, _decals.Offset, _decals.Size);
            VkDescriptors.WriteImage(_context, set, 11, (_decalAtlas.Image ?? _noDecals).View, _decalSampler);
            VkDescriptors.WriteBuffer(_context, set, 12, DescriptorType.StorageBuffer, _pointLights.Buffer, _pointLights.Offset, (ulong)sizeof(PointLightConstants));
            VkDescriptors.WriteImage(_context, set, 13, (_lastFrameImage ?? _white.Image).View, _probeSampler);
            return set;
        }

        /// <summary>
        /// The volumetric fog over the view (see <see cref="ShaderLibrary.FogLightFragment"/>): the lit fog in each cell,
        /// carried on from last frame's, then added up from the camera out, a few slices a pass.
        /// </summary>
        private void DrawFog(CommandBuffer commands, VkViewTargets views, DescriptorSet frameSet)
        {
            int current = views.Fog.Current;
            RunFogPasses(commands, _fogLight, views.FogLight[current]!, views.FogLightLayers[current], views.FogLight[1 - current]!, frameSet);
            RunFogPasses(commands, _fogTotal, views.FogTotal!, views.FogTotalLayers, views.FogLight[current]!, frameSet);
        }

        private void RunFogPasses(CommandBuffer commands, Pipeline pipeline, VkImageResource target, List<VkImageResource> layers,
            VkImageResource source, DescriptorSet frameSet)
        {
            _context.Transition(commands, target, ImageLayout.ColorAttachmentOptimal, Stage.FragmentRead, Stage.ColorOutput, discard: true);

            DescriptorSet sourceSet = _frame.Descriptors.Allocate(_textureSetLayout);
            VkDescriptors.WriteImage(_context, sourceSet, 0, source.View, _clampSampler);

            const int perPass = ShaderLibrary.FogSlicesPerPass;
            var outputs = new (VkImageResource, ClearColorValue?)[perPass];
            for (int pass = 0; pass < layers.Count / perPass; pass++)
            {
                for (int i = 0; i < perPass; i++) outputs[i] = (layers[pass * perPass + i], null);
                VkPipelines.BeginRendering(_context, commands, target.Width, target.Height, outputs);
                VkPipelines.SetViewport(_context, commands, target.Width, target.Height, flipped: false);
                _context.Vk.CmdBindPipeline(commands, PipelineBindPoint.Graphics, pipeline);
                _context.Vk.CmdBindDescriptorSets(commands, PipelineBindPoint.Graphics, _fogLayout, 0, 1, &frameSet, 0, null);
                _context.Vk.CmdBindDescriptorSets(commands, PipelineBindPoint.Graphics, _fogLayout, 1, 1, &sourceSet, 0, null);
                var settings = new Vector4(pass * perPass, 0f, 0f, 0f);
                _context.Vk.CmdPushConstants(commands, _fogLayout, ShaderStageFlags.FragmentBit, 0, (uint)sizeof(Vector4), &settings);
                _context.Vk.CmdDraw(commands, 3, 1, 0, 0);
                _context.Vk.CmdEndRendering(commands);
            }

            _context.Transition(commands, target, ImageLayout.ShaderReadOnlyOptimal, Stage.ColorOutput, Stage.FragmentRead);
        }

        private DescriptorSet MaterialSet(Material material)
        {
            if (_materialSets.TryGetValue(material, out DescriptorSet set)) return set;

            Shader? surface = Renderer.SurfaceShader(material);
            MaterialUniforms data = MaterialUniforms.Create(material, surface);
            (VkBuffer buffer, ulong offset) = _frame.Uploads.Write(in data);
            set = _frame.Descriptors.Allocate(_materialSetLayout);
            VkDescriptors.WriteBuffer(_context, set, 0, DescriptorType.UniformBuffer, buffer, offset, (ulong)sizeof(MaterialUniforms));
            VkDescriptors.WriteImage(_context, set, 1, TextureImage(material.Texture).View, SamplerFor(material.Texture));
            VkDescriptors.WriteImage(_context, set, 2, TextureImage(material.NormalMap).View, SamplerFor(material.NormalMap));
            Texture[]? textures = surface?.PackTextures(material.Values);
            for (int i = 0; i < Rendering.Shader.MaxTextures; i++) VkDescriptors.WriteImage(_context, set, (uint)(3 + i), TextureImage(textures?[i]).View, SamplerFor(textures?[i]));
            VkImageResource layerColors = (material.LayerColors != null ? _textureArrays.ImageOf(material.LayerColors) : null) ?? _noDecals;
            VkImageResource layerNormals = (material.LayerNormals != null ? _textureArrays.ImageOf(material.LayerNormals) : null) ?? _noDecals;
            VkDescriptors.WriteImage(_context, set, 7, layerColors.View, _repeatSampler);
            VkDescriptors.WriteImage(_context, set, 8, layerNormals.View, _repeatSampler);
            _materialSets.Add(material, set);
            return set;
        }

        private void DrawScene(CommandBuffer commands, RenderFrame frame, VkViewTargets views, DescriptorSet frameSet, in FrameUniforms uniforms)
        {
            // Whatever read these last (the previous view's post passes) finishes first; what was in them doesn't matter.
            _context.Transition(commands, views.Color!, ImageLayout.ColorAttachmentOptimal, Stage.FragmentRead, Stage.ColorOutput, discard: true);
            _context.Transition(commands, views.Ambient!, ImageLayout.ColorAttachmentOptimal, Stage.FragmentRead, Stage.ColorOutput, discard: true);
            _context.Transition(commands, views.Glow!, ImageLayout.ColorAttachmentOptimal, Stage.FragmentRead, Stage.ColorOutput, discard: true);
            _context.Transition(commands, views.Depth!, ImageLayout.DepthAttachmentOptimal, Stage.FragmentRead, Stage.DepthOutput, discard: true);

            Vector4 clear = uniforms.ClearColor;
            VkPipelines.BeginRendering(_context, commands, frame.Width, frame.Height,
                [(views.Color!, new ClearColorValue(clear.X, clear.Y, clear.Z, 1f)), (views.Ambient!, new ClearColorValue(0f, 0f, 0f, 0f)), (views.Glow!, new ClearColorValue(0f, 0f, 0f, 0f))],
                views.Depth);
            VkPipelines.SetViewport(_context, commands, frame.Width, frame.Height, flipped: true, mirrored: frame.ViewMatrix.GetDeterminant() < 0f);
            _context.Vk.CmdBindDescriptorSets(commands, PipelineBindPoint.Graphics, _sceneLayout, 0, 1, &frameSet, 0, null);

            // Every draw's own constants (where it is, its baked light) go into this frame's uploads at once, as instance data:
            // then every run of draws with the same material and mesh is one instanced draw.
            IReadOnlyList<DrawCall> draws = frame.DrawCalls;
            if (draws.Count > 0)
            {
                (VkBuffer instances, ulong instanceOffset, nint pointer) = _frame.Uploads.Allocate((ulong)(draws.Count * sizeof(DrawConstants)));
                var constants = (DrawConstants*)pointer;
                for (int i = 0; i < draws.Count; i++)
                {
                    DrawCall draw = draws[i];
                    BakedLight baked = draw.Baked;
                    constants[i] = new DrawConstants
                    {
                        Model = draw.WorldMatrix,
                        Lightmap = new Vector4(baked.Lightmapped ? 1f : 0f, baked.FromProbes ? 1f : 0f, draw.Layer, 0f),
                        ProbeRed = baked.Probe.Red,
                        ProbeGreen = baked.Probe.Green,
                        ProbeBlue = baked.Probe.Blue
                    };
                }

                _context.Vk.CmdBindVertexBuffers(commands, 1, 1, &instances, &instanceOffset);
            }

            // Solid surfaces first. After them, so it only fills what they left (see the sky pipeline), the sky; then the
            // see-through surfaces, blended over both, furthest first.
            DrawMeshes(commands, draws, 0, frame.FirstTransparent);

            if (frame.Environment.DrawSky)
            {
                _context.Vk.CmdBindPipeline(commands, PipelineBindPoint.Graphics, _sky);
                _context.Vk.CmdDraw(commands, 3, 1, 0, 0);
            }

            if (frame.Grid)
            {
                _context.Vk.CmdBindPipeline(commands, PipelineBindPoint.Graphics, _grid);
                _context.Vk.CmdDraw(commands, 6, 1, 0, 0);
            }

            DrawMeshes(commands, draws, frame.FirstTransparent, draws.Count);

            DrawSprites(commands, frame, frameSet);
            DrawCpuParticles(commands, frame);

            if (_gpuParticlePool.DrawCount > 0 && frame.ProbeFace < 0)
            {
                DescriptorSet particleSet = _gpuParticlePool.DrawSet;
                _context.Vk.CmdBindPipeline(commands, PipelineBindPoint.Graphics, _gpuParticles);
                _context.Vk.CmdBindDescriptorSets(commands, PipelineBindPoint.Graphics, _gpuParticleLayout, 0, 1, &frameSet, 0, null);
                _context.Vk.CmdBindDescriptorSets(commands, PipelineBindPoint.Graphics, _gpuParticleLayout, 1, 1, &particleSet, 0, null);
                uint layers = frame.CullingMask.Value;
                _context.Vk.CmdPushConstants(commands, _gpuParticleLayout, ShaderStageFlags.VertexBit, 0, sizeof(uint), &layers);
                _context.Vk.CmdDraw(commands, (uint)_gpuParticlePool.DrawCount * 6, 1, 0, 0);
            }

            _context.Vk.CmdEndRendering(commands);

            _context.Transition(commands, views.Color!, ImageLayout.ShaderReadOnlyOptimal, Stage.ColorOutput, Stage.FragmentRead);
            _context.Transition(commands, views.Ambient!, ImageLayout.ShaderReadOnlyOptimal, Stage.ColorOutput, Stage.FragmentRead);
            _context.Transition(commands, views.Glow!, ImageLayout.ShaderReadOnlyOptimal, Stage.ColorOutput, Stage.FragmentRead);
            _context.Transition(commands, views.Depth!, ImageLayout.ShaderReadOnlyOptimal, Stage.DepthOutput, Stage.FragmentRead);
        }

        /// <summary>
        /// Draws <paramref name="from"/> to <paramref name="to"/> of the frame's mesh draws, whose instance data is already
        /// bound. Each run of draws with the same material and mesh is one instanced draw.
        /// </summary>
        private void DrawMeshes(CommandBuffer commands, IReadOnlyList<DrawCall> draws, int from, int to)
        {
            // The solid draws come grouped by shader, then material, then mesh (see Renderer), so each is only set up when
            // it changes. The see-through ones come furthest first, so runs are shorter.
            Pipeline currentPipeline = default;
            Material? currentMaterial = null;
            Mesh? currentMesh = null;
            VkMesh? mesh = null;
            for (int i = from; i < to;)
            {
                DrawCall draw = draws[i];
                Material material = draw.Material;

                if (material != currentMaterial)
                {
                    Pipeline pipeline = ScenePipeline(material, Renderer.SurfaceShader(material));
                    if (pipeline.Handle != currentPipeline.Handle)
                    {
                        _context.Vk.CmdBindPipeline(commands, PipelineBindPoint.Graphics, pipeline);
                        currentPipeline = pipeline;
                    }

                    DescriptorSet materialSet = MaterialSet(material);
                    _context.Vk.CmdBindDescriptorSets(commands, PipelineBindPoint.Graphics, _sceneLayout, 1, 1, &materialSet, 0, null);
                    currentMaterial = material;
                }

                if (draw.Mesh != currentMesh)
                {
                    mesh = _meshes.TryGetValue(draw.Mesh, out VkMesh? found) ? found : throw new InvalidOperationException("Mesh wasn't prepared.");
                    BindMesh(commands, mesh);
                    currentMesh = draw.Mesh;
                }

                // This one and every one after it with the same material and mesh, in one go.
                int end = i + 1;
                while (end < to && draws[end].Material == material && draws[end].Mesh == draw.Mesh) end++;
                _context.Vk.CmdDrawIndexed(commands, mesh!.IndexCount, (uint)(end - i), 0, 0, (uint)i);
                i = end;
            }
        }

        /// <summary>Sprites and world text, in the frame's order, batched while quads share a texture and sampling.</summary>
        private void DrawSprites(CommandBuffer commands, RenderFrame frame, DescriptorSet frameSet)
        {
            IReadOnlyList<WorldQuad> quads = frame.WorldQuads;
            if (quads.Count == 0) return;

            int floats = WorldQuad.FloatsPerVertex;
            int needed = quads.Count * 6 * floats;
            if (needed > _spriteVertices.Length) Array.Resize(ref _spriteVertices, Math.Max(needed, _spriteVertices.Length * 2));

            _spriteBatches.Clear();
            int vertex = 0;
            foreach (WorldQuad quad in quads)
            {
                if (_spriteBatches.Count == 0 || _spriteBatches[^1].Texture != quad.Texture || _spriteBatches[^1].Pixelated != quad.Pixelated)
                {
                    _spriteBatches.Add((quad.Texture, quad.Pixelated, vertex, 0));
                }

                vertex = quad.Write(_spriteVertices, vertex);
                var batch = _spriteBatches[^1];
                _spriteBatches[^1] = batch with { Count = batch.Count + 6 };
            }

            (VkBuffer buffer, ulong offset) = _frame.Uploads.Write<float>(_spriteVertices.AsSpan(0, vertex * floats));
            _context.Vk.CmdBindPipeline(commands, PipelineBindPoint.Graphics, _sprites);
            _context.Vk.CmdBindVertexBuffers(commands, 0, 1, &buffer, &offset);
            _context.Vk.CmdBindDescriptorSets(commands, PipelineBindPoint.Graphics, _spriteLayout, 0, 1, &frameSet, 0, null);

            foreach ((Texture? texture, bool pixelated, int first, int count) in _spriteBatches)
            {
                DescriptorSet set = SpriteSet(texture ?? _whiteKey, pixelated);
                _context.Vk.CmdBindDescriptorSets(commands, PipelineBindPoint.Graphics, _spriteLayout, 1, 1, &set, 0, null);
                _context.Vk.CmdDraw(commands, (uint)count, 1, (uint)first, 0);
            }

            // What's drawn after (particles) uses the scene's layout, whose sets this replaced.
            _context.Vk.CmdBindDescriptorSets(commands, PipelineBindPoint.Graphics, _sceneLayout, 0, 1, &frameSet, 0, null);
        }

        private DescriptorSet SpriteSet(Texture texture, bool pixelated)
        {
            if (_spriteSets.TryGetValue((texture, pixelated), out DescriptorSet set)) return set;

            set = _frame.Descriptors.Allocate(_textureSetLayout);
            VkImageResource image = texture == _whiteKey ? _white.Image : TextureImage(texture);
            VkDescriptors.WriteImage(_context, set, 0, image.View, pixelated ? _pixelSampler : _spriteSampler);
            _spriteSets.Add((texture, pixelated), set);
            return set;
        }

        /// <summary>CPU-simulated particles: camera-facing quads built here, sent in one batch.</summary>
        private void DrawCpuParticles(CommandBuffer commands, RenderFrame frame)
        {
            IReadOnlyList<ParticleData> particles = frame.Particles;
            if (particles.Count == 0) return;

            int needed = particles.Count * 6 * _particleFloats;
            if (needed > _particleVertices.Length) Array.Resize(ref _particleVertices, Math.Max(needed, _particleVertices.Length * 2));

            // The camera's right and up, from the view matrix's columns.
            Matrix4x4 view = frame.ViewMatrix;
            var cameraRight = new Vector3(view.M11, view.M21, view.M31);
            var cameraUp = new Vector3(view.M12, view.M22, view.M32);

            int offset = 0;
            foreach (ParticleData particle in particles)
            {
                Vector3 right = cameraRight;
                Vector3 up = cameraUp;
                float halfWidth = particle.Size * 0.5f;
                float halfLength = halfWidth;

                float stretch = particle.Velocity.Length();
                if (stretch > 1e-4f)
                {
                    Vector3 along = particle.Velocity / stretch;
                    Vector3 side = Vector3.Cross(along, frame.CameraPosition - particle.Position);
                    if (side.LengthSquared() > 1e-8f)
                    {
                        up = along;
                        right = Vector3.Normalize(side);
                        halfLength += stretch * 0.5f;
                    }
                }

                // Turned in the plane facing the camera (one stretched along its movement already lies along it).
                if (particle.Rotation != 0f && stretch <= 1e-4f)
                {
                    float cos = MathF.Cos(particle.Rotation), sin = MathF.Sin(particle.Rotation);
                    (right, up) = (right * cos + up * sin, up * cos - right * sin);
                }

                Vector3 x = right * halfWidth;
                Vector3 y = up * halfLength;
                Vector3 p = particle.Position;

                AddParticleVertex(ref offset, p - x - y, -1f, -1f, particle);
                AddParticleVertex(ref offset, p + x - y, 1f, -1f, particle);
                AddParticleVertex(ref offset, p + x + y, 1f, 1f, particle);
                AddParticleVertex(ref offset, p - x - y, -1f, -1f, particle);
                AddParticleVertex(ref offset, p + x + y, 1f, 1f, particle);
                AddParticleVertex(ref offset, p - x + y, -1f, 1f, particle);
            }

            (VkBuffer buffer, ulong bufferOffset) = _frame.Uploads.Write<float>(_particleVertices.AsSpan(0, offset));
            _context.Vk.CmdBindPipeline(commands, PipelineBindPoint.Graphics, _particles);
            _context.Vk.CmdBindVertexBuffers(commands, 0, 1, &buffer, &bufferOffset);
            _context.Vk.CmdDraw(commands, (uint)(offset / _particleFloats), 1, 0, 0);
        }

        private void AddParticleVertex(ref int offset, Vector3 position, float cornerX, float cornerY, in ParticleData particle)
        {
            Span<float> v = _particleVertices.AsSpan(offset, _particleFloats);
            v[0] = position.X;
            v[1] = position.Y;
            v[2] = position.Z;
            v[3] = cornerX;
            v[4] = cornerY;
            v[5] = particle.Color.R;
            v[6] = particle.Color.G;
            v[7] = particle.Color.B;
            v[8] = particle.Color.A;
            v[9] = particle.Glow;
            v[10] = particle.Additive ? 1f : 0f;
            v[11] = (float)particle.Look;
            offset += _particleFloats;
        }

        /// <summary>Ambient occlusion from the depth, then blurred across and down (see <see cref="ShaderLibrary.OcclusionFragment"/>).</summary>
        private void Occlusion(CommandBuffer commands, VkViewTargets views, PostUniforms post)
        {
            RunPost(commands, _occlusion, views.Occlusion!, post, _white.Image, depth: views.Depth);
            post.TexelSize = new Vector2(1f / views.Occlusion!.Width, 1f / views.Occlusion.Height);
            post.Direction = Vector2.UnitX;
            RunPost(commands, _occlusionBlur, views.OcclusionBlur!, post, views.Occlusion!);
            post.Direction = Vector2.UnitY;
            RunPost(commands, _occlusionBlur, views.Occlusion!, post, views.OcclusionBlur!);
        }

        /// <summary>The sun's shafts, at half size, for the composite to add (see <see cref="ShaderLibrary.SunShaftsFragment"/>).</summary>
        private void SunShafts(CommandBuffer commands, VkViewTargets views, PostUniforms post)
        {
            post.TexelSize = new Vector2(1f / views.Shafts!.Width, 1f / views.Shafts.Height);
            RunPost(commands, _sunShafts, views.Shafts, post, views.Color!, depth: views.Depth);
            _shaftsImage = views.Shafts;
        }

        /// <summary>
        /// Blurs what's brighter than white: halved again and again (the first step keeps only the bright parts), then
        /// built back up, each size adding onto the next. False if there's no bloom this view.
        /// </summary>
        private bool Bloom(CommandBuffer commands, RenderFrame frame, VkViewTargets views, PostUniforms post)
        {
            if (frame.Bloom <= 0f || views.BloomLevels.Count == 0) return false;

            VkImageResource source = views.Color!;
            post.Threshold = PostUniforms.BloomThreshold;
            foreach (VkImageResource level in views.BloomLevels)
            {
                post.TexelSize = new Vector2(1f / source.Width, 1f / source.Height);
                RunPost(commands, _bloomDown, level, post, source, bloom: views.Glow);
                source = level;
                post.Threshold = 0f;
            }

            for (int i = views.BloomLevels.Count - 1; i > 0; i--)
            {
                VkImageResource smaller = views.BloomLevels[i];
                post.TexelSize = new Vector2(1f / smaller.Width, 1f / smaller.Height);

                // Added onto what the way down left there, so it's kept.
                RunPost(commands, _bloomUp, views.BloomLevels[i - 1], post, smaller, keep: true);
            }

            return true;
        }

        /// <summary>One post pass into <paramref name="target"/>, which is then ready to be read by the next.</summary>
        private void RunPost(CommandBuffer commands, Pipeline pipeline, VkImageResource target, in PostUniforms post, VkImageResource source,
            VkImageResource? bloom = null, VkImageResource? depth = null, VkImageResource? occlusion = null, VkImageResource? ambient = null,
            bool keep = false)
        {
            _context.Transition(commands, target, ImageLayout.ColorAttachmentOptimal, Stage.FragmentRead, Stage.ColorOutput, discard: !keep);
            VkPipelines.BeginRendering(_context, commands, target.Width, target.Height, [(target, (ClearColorValue?)null)]);
            PostDraw(commands, pipeline, target.Width, target.Height, post, source, bloom, depth, occlusion, ambient);
            _context.Vk.CmdEndRendering(commands);
            _context.Transition(commands, target, ImageLayout.ShaderReadOnlyOptimal, Stage.ColorOutput, Stage.FragmentRead);
        }

        /// <summary>The images a post pass reads. Those it doesn't need are left as white.</summary>
        private DescriptorSet PostImages(VkImageResource source, VkImageResource? bloom = null, VkImageResource? depth = null,
            VkImageResource? occlusion = null, VkImageResource? ambient = null)
        {
            DescriptorSet set = _frame.Descriptors.Allocate(_postSetLayout);
            VkDescriptors.WriteImage(_context, set, 0, source.View, _clampSampler);
            VkDescriptors.WriteImage(_context, set, 1, (bloom ?? _white.Image).View, _clampSampler);
            VkDescriptors.WriteImage(_context, set, 2, (depth ?? _white.Image).View, _clampSampler);
            VkDescriptors.WriteImage(_context, set, 3, (occlusion ?? _white.Image).View, _clampSampler);
            VkDescriptors.WriteImage(_context, set, 4, (ambient ?? _white.Image).View, _clampSampler);
            VkDescriptors.WriteImage(_context, set, 5, (_shaftsImage ?? _white.Image).View, _clampSampler);
            return set;
        }

        /// <summary>
        /// The pipeline for a game's post effect drawing into images of <paramref name="format"/>: built the first time,
        /// and again when the shader's code changes. Null if it won't compile; what the compiler said goes in the shader's
        /// <see cref="Rendering.Shader.Problem"/> and the log.
        /// </summary>
        private Pipeline? EffectPipeline(Shader shader, Format format)
        {
            if (!_effectShaders.TryGetValue(shader, out EffectShader? built) || built.Version != shader.Version)
            {
                if (built != null) ForgetEffect(built);
                built = new EffectShader { Version = shader.Version };
                _effectShaders[shader] = built;

                try
                {
                    built.Module = _compiler.Create(shader.Name, ShaderKind.FragmentShader, ShaderLibrary.Build(ShaderLibrary.EffectFragment(shader)));
                }
                catch (InvalidOperationException exception)
                {
                    shader.CompileProblem = exception.Message;
                    Log.Error(exception.Message);
                }
            }

            if (built.Module is not { } module) return null;
            if (!built.Pipelines.TryGetValue(format, out Pipeline pipeline))
            {
                pipeline = VkPipelines.CreateGraphics(_context, new VkPipelineDescription
                {
                    Layout = _effectLayout,
                    Vertex = _fullscreenVertex,
                    Fragment = module,
                    ColorFormats = [format]
                });
                built.Pipelines[format] = pipeline;
            }

            return pipeline;
        }

        /// <summary>
        /// The scene pipeline for a material: its surface shader's own (lit or unlit as the material is), built the first
        /// time and again when its code changes, or the standard one. A surface shader that won't compile is drawn the
        /// standard way; what the compiler said goes in its <see cref="Rendering.Shader.Problem"/> and the log.
        /// </summary>
        private Pipeline ScenePipeline(Material material, Shader? surface)
        {
            bool lit = material.Shading != ShadingModel.Unlit;
            SceneLook look = SceneLook.Of(material);
            if (surface == null) return look == default ? (lit ? _lit : _unlit) : StandardLook(lit, look);

            if (!_surfaceShaders.TryGetValue((surface, lit), out SurfaceShader? built) || built.Version != surface.Version)
            {
                if (built != null)
                {
                    Pipeline? oldPipeline = built.Pipeline;
                    Pipeline[] oldLooks = built.Looks.Values.ToArray();
                    ShaderModule? oldModule = built.Module, oldVertex = built.VertexModule;
                    _frame.DeleteLater(() =>
                    {
                        if (oldPipeline is { } p) _context.Vk.DestroyPipeline(_context.Device, p, null);
                        foreach (Pipeline other in oldLooks) _context.Vk.DestroyPipeline(_context.Device, other, null);
                        if (oldModule is { } m) _context.Vk.DestroyShaderModule(_context.Device, m, null);
                        if (oldVertex is { } v) _context.Vk.DestroyShaderModule(_context.Device, v, null);
                    });
                }

                built = new SurfaceShader { Version = surface.Version };
                _surfaceShaders[(surface, lit)] = built;
                try
                {
                    string source = lit ? ShaderLibrary.LitFragmentWith(surface) : ShaderLibrary.UnlitFragmentWith(surface);
                    ShaderModule module = _compiler.Create(surface.Name, ShaderKind.FragmentShader, ShaderLibrary.Build(source));
                    built.Module = module;
                    VkPipelineDescription description = _sceneDescription(module);
                    if (surface.MovesVertices)
                    {
                        built.VertexModule = _compiler.Create(surface.Name, ShaderKind.VertexShader, ShaderLibrary.Build(ShaderLibrary.MeshVertexWith(surface)));
                        description.Vertex = built.VertexModule.Value;
                    }

                    built.Pipeline = VkPipelines.CreateGraphics(_context, description);
                }
                catch (InvalidOperationException exception)
                {
                    surface.CompileProblem = exception.Message;
                    Log.Error(exception.Message);
                }
            }

            // One that won't compile is drawn the standard way, looking as the material says.
            if (built.Pipeline == null || built.Module is not { } builtModule) return look == default ? (lit ? _lit : _unlit) : StandardLook(lit, look);
            if (look == default) return built.Pipeline.Value;

            // Its own code already cuts holes where it says (alphaClip), so the same module does for every look.
            if (!built.Looks.TryGetValue(look, out Pipeline pipeline))
            {
                pipeline = VkPipelines.CreateGraphics(_context, Describe(builtModule, look, built.VertexModule));
                built.Looks[look] = pipeline;
            }

            return pipeline;
        }

        /// <summary>The standard lit or unlit pipeline for a material drawn other than solid, one-sided and whole.</summary>
        private Pipeline StandardLook(bool lit, SceneLook look)
        {
            if (_standardLooks.TryGetValue((lit, look), out Pipeline pipeline)) return pipeline;

            ShaderModule fragment;
            if (!look.Cutout) fragment = lit ? _litFragment : _unlitFragment;
            else if (lit) fragment = _litCutout ??= Module("lit cutout.frag", ShaderKind.FragmentShader, ShaderLibrary.Build("#define ALPHA_CUTOUT 1\n", ShaderLibrary.LitFragment));
            else fragment = _unlitCutout ??= Module("unlit cutout.frag", ShaderKind.FragmentShader, ShaderLibrary.Build("#define ALPHA_CUTOUT 1\n", ShaderLibrary.UnlitFragment));

            pipeline = VkPipelines.CreateGraphics(_context, Describe(fragment, look, null));
            _standardLooks[(lit, look)] = pipeline;
            return pipeline;
        }

        /// <summary>
        /// A scene pipeline for <paramref name="look"/>: see-through surfaces are blended (premultiplied, as the shader writes
        /// them) and don't hide each other, as they don't write depth; double-sided ones aren't culled.
        /// </summary>
        private VkPipelineDescription Describe(ShaderModule fragment, SceneLook look, ShaderModule? vertex)
        {
            VkPipelineDescription description = _sceneDescription(fragment);
            if (vertex is { } moved) description.Vertex = moved;
            if (look.Transparent)
            {
                description.Blend = VkBlend.Premultiplied;
                description.DepthWrite = false;
            }

            if (look.DoubleSided) description.Cull = CullModeFlags.None;
            return description;
        }

        /// <summary>Lets go of an effect's old build once the frames using it are done.</summary>
        private void ForgetEffect(EffectShader built)
        {
            Pipeline[] pipelines = built.Pipelines.Values.ToArray();
            ShaderModule? module = built.Module;
            _frame.DeleteLater(() =>
            {
                foreach (Pipeline pipeline in pipelines) _context.Vk.DestroyPipeline(_context.Device, pipeline, null);
                if (module is { } m) _context.Vk.DestroyShaderModule(_context.Device, m, null);
            });
        }

        /// <summary>
        /// The game's post effects, each reading what the one before made (the first, the finished picture in the view's
        /// first effect image) and drawing into the other effect image, the last into the output.
        /// </summary>
        /// <summary>
        /// Where the passes after the composite are up to (see Render): what the last one drew, how many are still to come,
        /// and the output the last of them draws into.
        /// </summary>
        private struct PostChain
        {
            public VkViewTargets Views;
            public VkImageResource Source;
            public int Left;
            public VkImageResource Output;
            public Stage OutputAfter;
            public bool ToScreen;
            public int OutputWidth, OutputHeight;

            /// <summary>What the next pass draws into if it isn't the last: whichever of the view's two images isn't being read.</summary>
            public readonly VkImageResource Next => Source == Views.Effects[0] ? Views.Effects[1]! : Views.Effects[0]!;
        }

        /// <summary>A post pass after the composite, reading what the one before drew, into the next image or, last, the output.</summary>
        private void ChainPass(CommandBuffer commands, ref PostChain chain, Pipeline toTexture, Pipeline toScreen, in PostUniforms post)
        {
            if (--chain.Left == 0)
            {
                BeginOutput(commands, chain.Output, chain.OutputAfter, null);
                PostDraw(commands, chain.ToScreen ? toScreen : toTexture, chain.OutputWidth, chain.OutputHeight, post, chain.Source);
                chain.Source = chain.Output;
                return;
            }

            VkImageResource target = chain.Next;
            RunPost(commands, toTexture, target, post, chain.Source);
            chain.Source = target;
        }

        /// <summary>The same for the passes that look at depth or back at last frame (see <see cref="TemporalUniforms"/>).</summary>
        private void ChainPass(CommandBuffer commands, ref PostChain chain, Pipeline toTexture, Pipeline toScreen, in TemporalUniforms settings)
        {
            if (--chain.Left == 0)
            {
                BeginOutput(commands, chain.Output, chain.OutputAfter, null);
                TemporalDraw(commands, chain.ToScreen ? toScreen : toTexture, chain.OutputWidth, chain.OutputHeight, settings, chain.Source, null, chain.Views.Depth);
                chain.Source = chain.Output;
                return;
            }

            VkImageResource target = chain.Next;
            RunTemporal(commands, toTexture, target, settings, chain.Source, null, chain.Views.Depth);
            chain.Source = target;
        }

        /// <summary>
        /// Temporal anti-aliasing's blend of the composite's picture with the frames before (see
        /// <see cref="ShaderLibrary.TemporalResolveFragment"/>), into this frame's half of <see cref="VkViewTargets.Temporal"/>,
        /// which it returns. Without last frame's, it's this frame's picture as it is.
        /// </summary>
        private VkImageResource TemporalResolve(CommandBuffer commands, VkViewTargets views, TemporalUniforms settings)
        {
            if (views.EnsureTemporal())
            {
                // Last frame's is read before anything's written to it (though not used): it has to be readable.
                foreach (VkImageResource? image in views.Temporal)
                    _context.Transition(commands, image!, ImageLayout.ShaderReadOnlyOptimal, Stage.None, Stage.FragmentRead, discard: true);
            }

            if (views.TemporalDrawn != _frameNumber - 1) settings.HasHistory = 0f;
            views.TemporalCurrent = 1 - views.TemporalCurrent;
            VkImageResource target = views.Temporal[views.TemporalCurrent]!, last = views.Temporal[1 - views.TemporalCurrent]!;
            settings.Settings = TemporalUniforms.TemporalSettings();
            RunTemporal(commands, _temporalResolve, target, settings, views.Finished!, last, views.Depth);
            views.TemporalDrawn = _frameNumber;
            return target;
        }

        /// <summary>
        /// Readies last frame's picture for screen-space reflections to look in, and tells the shaders where it was taken
        /// from; they're left off where there's none from the frame before (the first frame, or after a gap), as this one
        /// is kept for the next (see <see cref="KeepFrame"/>).
        /// </summary>
        private void PrepareReflections(CommandBuffer commands, VkViewTargets views, ref FrameUniforms uniforms, EnvironmentData environment)
        {
            if (views.EnsureLastFrame())
                _context.Transition(commands, views.LastFrame!, ImageLayout.ShaderReadOnlyOptimal, Stage.None, Stage.FragmentRead, discard: true);

            _lastFrameImage = views.LastFrame;
            if (!views.History.HasHistory || views.KeptDrawn != _frameNumber - 1) return;

            uniforms.PreviousViewProjection = views.History.PreviousViewProjection;
            uniforms.ScreenReflections = new Vector4(environment.ScreenSpaceReflections, environment.ReflectionDistance, views.History.Frame % 64,
                views.LastFrame!.MipLevels - 1);
        }

        /// <summary>
        /// Keeps the scene's light and depth for next frame's screen-space reflections (see
        /// <see cref="ShaderLibrary.KeepFrameFragment"/>), then makes its smaller copies, which rough surfaces reflect.
        /// </summary>
        private void KeepFrame(CommandBuffer commands, VkViewTargets views, PostUniforms post)
        {
            VkImageResource image = views.LastFrame!;
            for (int i = 0; i < views.LastFrameLevels.Count; i++)
            {
                VkImageResource level = views.LastFrameLevels[i];
                _context.TransitionMips(commands, image, (uint)i, 1, ImageLayout.ShaderReadOnlyOptimal, ImageLayout.ColorAttachmentOptimal,
                    Stage.FragmentRead, Stage.ColorOutput);
                VkPipelines.BeginRendering(_context, commands, level.Width, level.Height, [(level, (ClearColorValue?)null)]);
                if (i == 0)
                {
                    PostDraw(commands, _keepFrame, level.Width, level.Height, post, views.Color!, depth: views.Depth);
                }
                else
                {
                    VkImageResource bigger = views.LastFrameLevels[i - 1];
                    post.TexelSize = new Vector2(1f / bigger.Width, 1f / bigger.Height);
                    PostDraw(commands, _halveFrame, level.Width, level.Height, post, bigger);
                }

                _context.Vk.CmdEndRendering(commands);
                _context.TransitionMips(commands, image, (uint)i, 1, ImageLayout.ColorAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal,
                    Stage.ColorOutput, Stage.FragmentRead);
            }

            image.Layout = ImageLayout.ShaderReadOnlyOptimal;
            views.KeptDrawn = _frameNumber;
        }

        /// <summary>One pass that looks at depth or back at last frame into <paramref name="target"/>, which is then ready to be read.</summary>
        private void RunTemporal(CommandBuffer commands, Pipeline pipeline, VkImageResource target, in TemporalUniforms settings, VkImageResource source,
            VkImageResource? history, VkImageResource? depth)
        {
            _context.Transition(commands, target, ImageLayout.ColorAttachmentOptimal, Stage.FragmentRead, Stage.ColorOutput, discard: true);
            VkPipelines.BeginRendering(_context, commands, target.Width, target.Height, [(target, (ClearColorValue?)null)]);
            TemporalDraw(commands, pipeline, target.Width, target.Height, settings, source, history, depth);
            _context.Vk.CmdEndRendering(commands);
            _context.Transition(commands, target, ImageLayout.ShaderReadOnlyOptimal, Stage.ColorOutput, Stage.FragmentRead);
        }

        /// <summary>Draws such a pass into whatever rendering has begun: the source, last frame's picture (if it reads one) and depth.</summary>
        private void TemporalDraw(CommandBuffer commands, Pipeline pipeline, int width, int height, TemporalUniforms settings, VkImageResource source,
            VkImageResource? history, VkImageResource? depth)
        {
            DescriptorSet set = PostImages(source, history, depth);

            _context.Vk.CmdBindPipeline(commands, PipelineBindPoint.Graphics, pipeline);
            VkPipelines.SetViewport(_context, commands, width, height, flipped: false);
            _context.Vk.CmdBindDescriptorSets(commands, PipelineBindPoint.Graphics, _temporalLayout, 0, 1, &set, 0, null);
            _context.Vk.CmdPushConstants(commands, _temporalLayout, ShaderStageFlags.FragmentBit, 0, (uint)sizeof(TemporalUniforms), &settings);
            _context.Vk.CmdDraw(commands, 3, 1, 0, 0);
        }

        /// <summary>A game's post effects, in order, after the built-in passes; the last draws into the output.</summary>
        private void RunEffects(CommandBuffer commands, ref PostChain chain, PostUniforms post, Format outputFormat)
        {
            VkImageResource depth = chain.Views.Depth!;
            post.TexelSize = new Vector2(1f / chain.Source.Width, 1f / chain.Source.Height);

            for (int i = 0; i < _effects.Count; i++)
            {
                (PostEffectData effect, Pipeline pipeline) = _effects[i];
                Mark(commands, effect.Shader.Name);

                if (i < _effects.Count - 1)
                {
                    VkImageResource target = chain.Next;
                    _context.Transition(commands, target, ImageLayout.ColorAttachmentOptimal, Stage.FragmentRead, Stage.ColorOutput, discard: true);
                    VkPipelines.BeginRendering(_context, commands, target.Width, target.Height, [(target, (ClearColorValue?)null)]);
                    EffectDraw(commands, pipeline, target.Width, target.Height, post, chain.Source, depth, effect.Values, effect.Textures);
                    _context.Vk.CmdEndRendering(commands);
                    _context.Transition(commands, target, ImageLayout.ShaderReadOnlyOptimal, Stage.ColorOutput, Stage.FragmentRead);
                    chain.Source = target;
                }
                else
                {
                    // Its module is built already, so this can't fail. The output can be a little different in size from
                    // the view (see Render), and an effect's pixels are the output's.
                    Pipeline last = EffectPipeline(effect.Shader, outputFormat)!.Value;
                    post.TexelSize = new Vector2(1f / chain.OutputWidth, 1f / chain.OutputHeight);
                    BeginOutput(commands, chain.Output, chain.OutputAfter, null);
                    EffectDraw(commands, last, chain.OutputWidth, chain.OutputHeight, post, chain.Source, depth, effect.Values, effect.Textures);
                    chain.Source = chain.Output;
                }
            }
        }

        private void EffectDraw(CommandBuffer commands, Pipeline pipeline, int width, int height, PostUniforms post, VkImageResource source,
            VkImageResource? depth, Vector4[] values, Texture[] textures)
        {
            DescriptorSet* sets = stackalloc DescriptorSet[2];
            sets[0] = PostImages(source, depth: depth);
            (VkBuffer buffer, ulong offset) = _frame.Uploads.Write<Vector4>(values);
            sets[1] = _frame.Descriptors.Allocate(_effectSetLayout);
            VkDescriptors.WriteBuffer(_context, sets[1], 0, DescriptorType.UniformBuffer, buffer, offset, (ulong)(values.Length * sizeof(Vector4)));
            for (int i = 0; i < textures.Length; i++) VkDescriptors.WriteImage(_context, sets[1], (uint)(1 + i), TextureImage(textures[i]).View, SamplerFor(textures[i]));

            _context.Vk.CmdBindPipeline(commands, PipelineBindPoint.Graphics, pipeline);
            VkPipelines.SetViewport(_context, commands, width, height, flipped: false);
            _context.Vk.CmdBindDescriptorSets(commands, PipelineBindPoint.Graphics, _effectLayout, 0, 2, sets, 0, null);
            _context.Vk.CmdPushConstants(commands, _effectLayout, ShaderStageFlags.FragmentBit, 0, (uint)sizeof(PostUniforms), &post);
            _context.Vk.CmdDraw(commands, 3, 1, 0, 0);
        }

        /// <summary>Draws a post pass into whatever rendering has begun. Images it doesn't need are left as white.</summary>
        private void PostDraw(CommandBuffer commands, Pipeline pipeline, int width, int height, PostUniforms post, VkImageResource source,
            VkImageResource? bloom = null, VkImageResource? depth = null, VkImageResource? occlusion = null, VkImageResource? ambient = null)
        {
            DescriptorSet set = PostImages(source, bloom, depth, occlusion, ambient);

            _context.Vk.CmdBindPipeline(commands, PipelineBindPoint.Graphics, pipeline);
            VkPipelines.SetViewport(_context, commands, width, height, flipped: false);
            _context.Vk.CmdBindDescriptorSets(commands, PipelineBindPoint.Graphics, _postLayout, 0, 1, &set, 0, null);
            _context.Vk.CmdPushConstants(commands, _postLayout, ShaderStageFlags.FragmentBit, 0, (uint)sizeof(PostUniforms), &post);
            _context.Vk.CmdDraw(commands, 3, 1, 0, 0);
        }

        /// <summary>The 2D layer, in order, batched while quads share a texture.</summary>
        private void DrawCanvas(CommandBuffer commands, RenderFrame frame, int outputWidth, int outputHeight)
        {
            IReadOnlyList<CanvasQuad> quads = frame.CanvasQuads;
            if (quads.Count == 0) return;

            int needed = quads.Count * 6 * CanvasQuad.FloatsPerVertex;
            if (needed > _canvasVertices.Length) Array.Resize(ref _canvasVertices, Math.Max(needed, _canvasVertices.Length * 2));

            _canvasBatches.Clear();
            int vertex = 0;
            foreach (CanvasQuad quad in quads)
            {
                Texture texture = quad.Texture ?? _whiteKey;
                if (_canvasBatches.Count == 0 || _canvasBatches[^1].Texture != texture) _canvasBatches.Add((texture, vertex, 0));

                // Two triangles per quad.
                AddCanvasVertex(ref vertex, quad, quad.TopLeft);
                AddCanvasVertex(ref vertex, quad, quad.TopRight);
                AddCanvasVertex(ref vertex, quad, quad.BottomRight);
                AddCanvasVertex(ref vertex, quad, quad.TopLeft);
                AddCanvasVertex(ref vertex, quad, quad.BottomRight);
                AddCanvasVertex(ref vertex, quad, quad.BottomLeft);

                (Texture batchTexture, int first, int count) = _canvasBatches[^1];
                _canvasBatches[^1] = (batchTexture, first, count + 6);
            }

            (VkBuffer buffer, ulong offset) = _frame.Uploads.Write<float>(_canvasVertices.AsSpan(0, vertex * CanvasQuad.FloatsPerVertex));
            _context.Vk.CmdBindPipeline(commands, PipelineBindPoint.Graphics, _canvas);
            _context.Vk.CmdBindVertexBuffers(commands, 0, 1, &buffer, &offset);
            VkPipelines.SetViewport(_context, commands, outputWidth, outputHeight, flipped: true);

            var screen = new Vector2(frame.Width, frame.Height);
            _context.Vk.CmdPushConstants(commands, _canvasLayout, ShaderStageFlags.VertexBit, 0, (uint)sizeof(Vector2), &screen);

            foreach ((Texture texture, int first, int count) in _canvasBatches)
            {
                DescriptorSet set = TextureSet(texture);
                _context.Vk.CmdBindDescriptorSets(commands, PipelineBindPoint.Graphics, _canvasLayout, 0, 1, &set, 0, null);
                _context.Vk.CmdDraw(commands, (uint)count, 1, (uint)first, 0);
            }
        }

        // Stands for "no texture" in the canvas's batches; drawn with the white image.
        private static readonly Texture _whiteKey = new(1, 1, [255, 255, 255, 255]);

        private DescriptorSet TextureSet(Texture texture)
        {
            if (_textureSets.TryGetValue(texture, out DescriptorSet set)) return set;

            set = _frame.Descriptors.Allocate(_textureSetLayout);
            VkImageResource image = texture == _whiteKey ? _white.Image : TextureImage(texture);
            // A texture set to Point keeps its square pixels in the UI too (pixel art, and its preview in the editor).
            VkDescriptors.WriteImage(_context, set, 0, image.View, texture.Filter == TextureFilter.Point ? _pixelSampler : _repeatSampler);
            _textureSets.Add(texture, set);
            return set;
        }

        private void AddCanvasVertex(ref int vertex, in CanvasQuad quad, in CanvasVertex corner)
        {
            quad.WriteVertex(_canvasVertices.AsSpan(vertex * CanvasQuad.FloatsPerVertex, CanvasQuad.FloatsPerVertex), corner);
            vertex++;
        }

        private void OnMeshDisposed(Mesh mesh)
        {
            if (!_meshes.TryGetValue(mesh, out VkMesh? gpu)) return;

            _meshes.Remove(mesh);
            _frame.DeleteLater(() => gpu.Buffer.Destroy(_context));
        }

        private void OnTextureDisposed(Texture texture)
        {
            if (_textures.TryGetValue(texture, out VkTexture? gpu))
            {
                _textures.Remove(texture);
                _frame.DeleteLater(() => gpu.Image.Destroy(_context));
            }

            _decalAtlas.Forget(texture);

            if (_skies.TryGetValue(texture, out VkTexture? sky))
            {
                _skies.Remove(texture);
                _frame.DeleteLater(() => sky.Image.Destroy(_context));
            }

            if (texture is RenderTexture renderTexture && _renderTargets.TryGetValue(renderTexture, out VkRenderTarget? target))
            {
                _renderTargets.Remove(renderTexture);
                target.Views.Release(_frame.DeleteLater);
                _frame.DeleteLater(() => target.Color.Destroy(_context));
            }
        }

        public void Dispose()
        {
            if (_context == null) return;

            _context.Vk.DeviceWaitIdle(_context.Device);

            foreach (VkFrame frame in _frames) frame?.Dispose();

            foreach (KeyValuePair<Mesh, VkMesh> entry in _meshes) entry.Value.Buffer.Destroy(_context);
            foreach (KeyValuePair<Texture, VkTexture> entry in _textures) entry.Value.Image.Destroy(_context);
            foreach (KeyValuePair<Texture, VkTexture> entry in _skies) entry.Value.Image.Destroy(_context);
            foreach (KeyValuePair<RenderTexture, VkRenderTarget> entry in _renderTargets)
            {
                entry.Value.Views.Release(delete => delete());
                entry.Value.Color.Destroy(_context);
            }
            _meshes.Clear();
            _textures.Clear();
            _skies.Clear();
            _renderTargets.Clear();

            _screenViews.Release(delete => delete());
            _shadowMaps.Destroy(_context);
            _localShadowMaps.Destroy(_context);
            _white.Image.Destroy(_context);
            _noFog.Destroy(_context);
            _noProbes.Destroy(_context);
            _noDecals.Destroy(_context);
            _decalAtlas.Destroy();
            _textureArrays.Destroy();
            _probeMaps?.Destroy(_context);
            _probeViews.Release(delete => delete());
            _gpuParticlePool.Dispose();

            Pipeline[] pipelines =
            [
                _lit, _unlit, _sky, _grid, _shadow, _shadowTwoSided, _shadowCutout, _shadowCutoutTwoSided, _particles, _gpuParticles, _canvas, _sprites, _fogLight, _fogTotal, _bloomDown, _bloomUp, _occlusion, _occlusionBlur, _sunShafts,
                _compositeToScreen, _compositeToTexture, _antiAliasToScreen, _antiAliasToTexture, _keepFrame, _halveFrame, _temporalResolve,
                _sharpenToScreen, _sharpenToTexture, _motionBlurToScreen, _motionBlurToTexture, _depthOfFieldToScreen, _depthOfFieldToTexture
            ];
            foreach (Pipeline pipeline in pipelines) _context.Vk.DestroyPipeline(_context.Device, pipeline, null);
            foreach (EffectShader built in _effectShaders.Values)
            {
                foreach (Pipeline pipeline in built.Pipelines.Values) _context.Vk.DestroyPipeline(_context.Device, pipeline, null);
                if (built.Module is { } module) _context.Vk.DestroyShaderModule(_context.Device, module, null);
            }
            foreach (SurfaceShader built in _surfaceShaders.Values)
            {
                if (built.Pipeline is { } pipeline) _context.Vk.DestroyPipeline(_context.Device, pipeline, null);
                foreach (Pipeline look in built.Looks.Values) _context.Vk.DestroyPipeline(_context.Device, look, null);
                if (built.Module is { } module) _context.Vk.DestroyShaderModule(_context.Device, module, null);
                if (built.VertexModule is { } vertexModule) _context.Vk.DestroyShaderModule(_context.Device, vertexModule, null);
            }

            foreach (Pipeline look in _standardLooks.Values) _context.Vk.DestroyPipeline(_context.Device, look, null);
            foreach (Sampler sampler in _samplers.Values) _context.Vk.DestroySampler(_context.Device, sampler, null);

            foreach (ShaderModule shader in _shaders) _context.Vk.DestroyShaderModule(_context.Device, shader, null);
            foreach (PipelineLayout layout in new[] { _sceneLayout, _shadowLayout, _shadowCutoutLayout, _gpuParticleLayout, _canvasLayout, _spriteLayout, _postLayout, _fogLayout, _effectLayout, _temporalLayout })
                _context.Vk.DestroyPipelineLayout(_context.Device, layout, null);
            foreach (DescriptorSetLayout layout in new[] { _frameSetLayout, _materialSetLayout, _textureSetLayout, _postSetLayout, _effectSetLayout })
                _context.Vk.DestroyDescriptorSetLayout(_context.Device, layout, null);
            foreach (Sampler sampler in new[] { _repeatSampler, _clampSampler, _shadowSampler, _spriteSampler, _pixelSampler, _skySampler, _probeSampler, _decalSampler })
                _context.Vk.DestroySampler(_context.Device, sampler, null);

            _swapchain.Dispose();
            _compiler.Dispose();
            _context.Dispose();
        }
    }
}
