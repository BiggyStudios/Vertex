using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Vertex.Rendering.Shaders
{
    /// <summary>
    /// Everything the scene shaders need about the view being drawn, laid out as <see cref="ShaderLibrary.Frame"/>'s
    /// FrameData (std140: only matrices and four-component vectors, so it matches field for field). Both backends upload
    /// it as it is.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct FrameUniforms
    {
        public Matrix4x4 View;
        public Matrix4x4 Projection;
        public Matrix4x4 InverseViewProjection;
        public Matrices4 ShadowMatrices;
        public Vector4 CascadeSplits;
        public Vector4 CascadeTexels;
        public Vector4 Shadow;
        public Vector4 CameraPosition;
        public Vector4 CameraForward;
        public Vector4 SkyLight;
        public Vector4 GroundLight;
        public Vector4 Horizon;
        public Vector4 Zenith;
        public Vector4 GroundColor;
        public Vector4 SunDirection;
        public Vector4 SunColor;
        public Vector4 ClearColor;
        public int DirectionalCount, PointCount, FogVolumeCount, ReflectionProbeCount;
        public Vectors4 DirectionalDirection;
        public Vectors4 DirectionalColor;
        public Matrix4x4 PreviousViewProjection;
        public Vector4 FogShape;
        public Vector4 FogColor;
        public Vector4 FogReach;
        public Vector4 FogWind;
        public Vector4 FogGrid;
        public FogMatrices FogBoxes;
        public FogVectors FogBoxParams;
        public Vector4 Retro;
        public Vector4 Clusters;
        public LocalShadowMatrices LocalShadowMatrix;
        public LocalShadowVectors LocalShadowParams;
        public LightShadowBytes LightShadows;
        public Vector4 SkyDetail;
        public Vector4 CloudColor;
        public ProbeVectors ProbeMin;
        public ProbeVectors ProbeMax;
        public ProbeVectors ProbeCentre;
        public Matrix4x4 SkyMatrix;
        public Vector4 SkyOcclusion;
        public Vector4 ScreenReflections;

        /// <summary>
        /// The uniforms for <paramref name="frame"/>. <paramref name="cascades"/> are where the shadow maps were drawn, or
        /// null if nothing casts shadows this view.
        /// </summary>
        public static FrameUniforms Create(RenderFrame frame, ShadowCascades? cascades)
        {
            EnvironmentData environment = frame.Environment;
            Matrix4x4.Invert(frame.ViewMatrix * frame.ProjectionMatrix, out Matrix4x4 inverseViewProjection);

            var data = new FrameUniforms
            {
                View = frame.ViewMatrix,
                Projection = frame.ProjectionMatrix,
                InverseViewProjection = inverseViewProjection,
                CameraPosition = new Vector4(frame.CameraPosition, frame.Time),
                CameraForward = new Vector4(Vector3.Normalize(frame.CameraForward), 0f),
                ClearColor = Linear(frame.ClearColor, 0f),
                Shadow = new Vector4(1f / ShadowCascades.DefaultResolution, -1f, 0f, frame.Grid2D ? 1f : 0f)
            };

            if (cascades != null)
            {
                for (int i = 0; i < ShadowCascades.Count; i++) data.ShadowMatrices[i] = cascades.Matrices[i];
                data.CascadeSplits = new Vector4(cascades.Splits[0], cascades.Splits[1], cascades.Splits[2], cascades.Splits[3]);
                data.CascadeTexels = new Vector4(cascades.TexelSizes[0], cascades.TexelSizes[1], cascades.TexelSizes[2], cascades.TexelSizes[3]);
                data.Shadow = new Vector4(1f / cascades.Resolution, frame.ShadowLightIndex, ShadowCascades.Count, frame.Grid2D ? 1f : 0f);
            }

            // The sun is where the shadow-casting light (or else the first directional light) comes from.
            int sunIndex = frame.ShadowLightIndex >= 0 ? frame.ShadowLightIndex : 0;
            bool hasSun = frame.DirectionalLights.Count > sunIndex;
            Vector3 sun = Vector3.UnitY;
            Vector3 sunColor = Vector3.Zero;
            if (hasSun)
            {
                DirectionalLightData light = frame.DirectionalLights[sunIndex];
                sun = -Vector3.Normalize(light.Direction);
                sunColor = new Vector3(light.Color.R, light.Color.G, light.Color.B);
            }

            data.SunDirection = new Vector4(sun, hasSun ? 1f : 0f);
            data.SunColor = new Vector4(sunColor, Atmosphere.Brightness);

            // The light from the sky and ground. The atmosphere's needs a sun to work from; without one, the gradient's.
            Vector3 groundColor = ToLinear(environment.GroundColor);
            bool atmosphere = environment.Sky == SkyStyle.Atmosphere && hasSun;
            (Vector3 skyLight, Vector3 groundLight, Vector3 horizon, Vector3 zenith) = Sky(environment, hasSun, sun, sunColor);

            bool picture = environment.Sky == SkyStyle.Texture && environment.SkyTexture != null;
            float kind = !environment.DrawSky ? 0f : picture ? 3f : atmosphere ? 2f : 1f;
            data.SkyLight = new Vector4(skyLight, environment.AmbientIntensity);
            // Fog is how far things are from the camera; an orthographic camera can stand anywhere back from what it shows,
            // so how far is meaningless, and it has none.
            bool orthographic = frame.ProjectionMatrix.M44 > 0.5f;
            data.GroundLight = new Vector4(groundLight, orthographic ? 0f : environment.FogDensity);
            data.Horizon = new Vector4(horizon, environment.CelShading);
            data.Zenith = new Vector4(zenith, kind);
            // A picture's sky has its own clouds.
            data.GroundColor = new Vector4(groundColor, picture ? 0f : environment.CloudCover);
            // Stars, the sun's size, the haze and how far round a sky picture is turned (in turns); the clouds' tint
            // (white where nothing set it) and how bright a sky picture is.
            data.SkyDetail = new Vector4(environment.Stars, environment.SunSize > 0f ? environment.SunSize : 1f, orthographic ? 0f : environment.FogHaze, environment.SkyRotation / 360f);
            data.CloudColor = Linear(environment.CloudColor.A > 0f ? environment.CloudColor : Color.White, environment.SkyIntensity);
            data.Retro = new Vector4(orthographic ? 0f : environment.VertexSnapping, environment.AffineTextures, environment.PixelatedTextures ? 1f : 0f, 0f);

            data.DirectionalCount = Math.Min(frame.DirectionalLights.Count, ShaderLibrary.MaxDirectionalLights);
            for (int i = 0; i < data.DirectionalCount; i++)
            {
                DirectionalLightData light = frame.DirectionalLights[i];
                var color = new Vector3(light.Color.R, light.Color.G, light.Color.B);

                // The sun turns golden as it gets low, and goes out once it's set, through the same air the sky is made of.
                if (atmosphere && i == sunIndex) color *= Atmosphere.SunlightTint(sun.Y);

                // w: 0 realtime, 1 baked, 2 to 5 baked with that channel of the shadow mask plus two.
                data.DirectionalDirection[i] = new Vector4(light.Direction, !light.Baked ? 0f : light.ShadowMask >= 0 ? 2f + light.ShadowMask : 1f);
                data.DirectionalColor[i] = new Vector4(color, light.FogStrength);
            }

            data.PointCount = Math.Min(frame.PointLights.Count, ShaderLibrary.MaxPointLights);
            data.Clusters = frame.Clusters.Slicing;

            // Point and spot lights' shadows: where each is in the shadow map (see LocalShadows).
            for (int i = 0; i < frame.LocalShadows.Count && i < LocalShadows.MaxPerView; i++)
            {
                LocalShadowData shadow = frame.LocalShadows[i];
                data.LocalShadowMatrix[i] = shadow.SpotMatrix;
                data.LocalShadowParams[i] = new Vector4(shadow.FirstLayer, shadow.TexelSize, shadow.Near, shadow.Point ? -shadow.Far : shadow.Far);
            }

            // Which of them each light has, plus one (the low five bits), and for a baked light, its channel of the shadow
            // mask plus one (the top three): a byte each, four to a word.
            for (int i = 0; i < data.PointCount; i++)
            {
                int shadow = frame.Clusters.ShadowOf(i);
                if (shadow < 0) continue;
                PointLightData light = frame.PointLights[i];
                int mask = light.Baked ? light.ShadowMask + 1 : 0;
                data.LightShadows[i / 4] |= (uint)((shadow + 1) | (mask << 5)) << (i % 4 * 8);
            }

            // Volumetric fog. Not for orthographic cameras, for the same reason as the fog above. Where it was last
            // frame, and how much of that to keep, are the backend's to fill in (see VolumetricFog).
            if (environment.VolumetricFog && !orthographic)
            {
                data.FogShape = new Vector4(environment.VolumetricDensity, environment.VolumetricHeight, environment.VolumetricFalloff, environment.VolumetricNoise);
                data.FogColor = Linear(environment.VolumetricColor, environment.VolumetricForwardScattering);
                data.FogReach = new Vector4(environment.VolumetricDistance, environment.VolumetricAmbient, 1f, 0f);

                // How far the wind has carried the fog, wrapped where the noise repeats so it stays precise.
                Vector3 carried = environment.VolumetricWind * frame.Time;
                const float repeat = CloudNoise.Period / 0.09f * 10f;
                data.FogWind = new Vector4(Wrap(carried.X, repeat), Wrap(carried.Y, repeat), Wrap(carried.Z, repeat), 0f);

                data.FogVolumeCount = Math.Min(frame.FogVolumes.Count, ShaderLibrary.MaxFogVolumes);
                for (int i = 0; i < data.FogVolumeCount; i++)
                {
                    FogVolumeData volume = frame.FogVolumes[i];
                    data.FogBoxes[i] = volume.WorldToBox;
                    data.FogBoxParams[i] = new Vector4(volume.Density, volume.Softness, 0f, 0f);
                }
            }

            // Reflection probes: their boxes (with the slot and how far in they fade), and where each picture was taken
            // (with its brightness, negative where it isn't box projected).
            data.ReflectionProbeCount = Math.Min(frame.ReflectionProbes.Count, ReflectionProbes.MaxProbes);
            for (int i = 0; i < data.ReflectionProbeCount; i++)
            {
                ReflectionProbeData probe = frame.ReflectionProbes[i];
                data.ProbeMin[i] = new Vector4(probe.Min, probe.Slot);
                data.ProbeMax[i] = new Vector4(probe.Max, MathF.Max(probe.BlendDistance, 0f));
                float intensity = MathF.Max(probe.Intensity, 0f);
                data.ProbeCentre[i] = new Vector4(probe.Centre, probe.BoxProjection ? intensity : -intensity);
            }

            // Sky occlusion: the view from above, how strongly it shades, how far apart its lookups are (as a share of that
            // view's width) and which layer of the sun's shadow maps it's in.
            if (frame.HasSkyOcclusion)
            {
                data.SkyMatrix = frame.SkyMatrix;
                data.SkyOcclusion = new Vector4(environment.SkyOcclusion, environment.SkyOcclusionSoftness / (environment.SkyOcclusionReach * 2f), ShadowCascades.Count, 0f);
            }

            return data;
        }

        /// <summary>
        /// The light from the sky above and the ground below (linear), as ambientLight blends between them, and the sky at
        /// the horizon and overhead. <paramref name="sun"/> points towards the sun.
        /// </summary>
        internal static (Vector3 SkyLight, Vector3 GroundLight, Vector3 Horizon, Vector3 Zenith) Sky(EnvironmentData environment, bool hasSun, Vector3 sun, Vector3 sunColor)
        {
            Vector3 groundColor = ToLinear(environment.GroundColor);
            if (environment.Sky == SkyStyle.Texture && environment.SkyTexture is { } picture)
            {
                SkyPicture.Light light = SkyPicture.Of(picture);
                float brightness = environment.SkyIntensity;
                return (light.Above * brightness, light.Below * brightness, light.Horizon * brightness, light.Zenith * brightness);
            }

            if (environment.Sky == SkyStyle.Atmosphere && hasSun)
            {
                (Vector3 skyLight, Vector3 horizon) = Atmosphere.Ambient(sun, sunColor);
                Vector3 zenith = Atmosphere.Radiance(Vector3.UnitY, sun, sunColor);
                return (skyLight, groundColor * (sunColor * Atmosphere.SunlightTint(sun.Y) * MathF.Max(sun.Y, 0f) + skyLight), horizon, zenith);
            }

            Vector3 top = ToLinear(environment.SkyColor);
            Vector3 edge = ToLinear(environment.HorizonColor);
            return ((top + edge) * 0.5f, groundColor, edge, top);
        }

        private static float Wrap(float value, float period) => value - MathF.Floor(value / period) * period;

        public static Vector3 ToLinear(Color color) =>
            new(MathF.Pow(MathF.Max(color.R, 0f), 2.2f), MathF.Pow(MathF.Max(color.G, 0f), 2.2f), MathF.Pow(MathF.Max(color.B, 0f), 2.2f));

        public static Vector4 Linear(Color color, float w) => new(ToLinear(color), w);
    }



    /// <summary>
    /// The point and spot lights reaching into a view, as the shaders read them (PointLightData in ShaderLibrary): a
    /// storage buffer of their own, as the frame's block (<see cref="FrameUniforms"/>) has to stay within the 16 KB some
    /// GPUs allow it, and these alone would be 12 KB of it.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct PointLightConstants
    {
        public LightVectors PositionRange;
        public LightVectors Color;
        public LightVectors Spot;

        public static PointLightConstants Create(RenderFrame frame)
        {
            var data = new PointLightConstants();
            int count = Math.Min(frame.PointLights.Count, ShaderLibrary.MaxPointLights);
            for (int i = 0; i < count; i++)
            {
                PointLightData light = frame.PointLights[i];
                // A baked light's range is negative: it only lights volumetric fog.
                data.PositionRange[i] = new Vector4(light.Position, light.Baked ? -light.Range : light.Range);
                data.Color[i] = new Vector4(light.Color.R, light.Color.G, light.Color.B, light.FogStrength);

                // The cone packed so the shader needs one dot product: see ShaderLibrary's pointLight.
                if (light.IsSpot)
                {
                    float scale = 1f / MathF.Max(light.SpotInner - light.SpotOuter, 1e-4f);
                    data.Spot[i] = new Vector4(Vector3.Normalize(light.Direction) * scale, -light.SpotOuter * scale);
                }
                else
                {
                    data.Spot[i] = new Vector4(0f, 0f, 0f, 1f);
                }
            }

            return data;
        }
    }
    /// <summary>A decal as the scene shaders read it (DecalData in ShaderLibrary, 128 bytes): see <see cref="Rendering.DecalData"/>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct DecalConstants
    {
        public Matrix4x4 ToBox;
        public Vector4 Sphere;
        public Vector4 Color;
        public Vector4 Facing;
        public int Picture, Layers, Unused1, Unused2;

        /// <param name="picture">Its picture's layer of the decal atlas, -1 for none.</param>
        public static DecalConstants From(in DecalData decal, int picture) => new()
        {
            ToBox = decal.WorldToBox,
            Sphere = new Vector4(decal.Centre, decal.Radius * decal.Radius),
            Color = FrameUniforms.Linear(decal.Color, Math.Clamp(decal.Color.A, 0f, 1f)),
            Facing = new Vector4(decal.Forward, decal.Roughness),
            Picture = picture,
            Layers = unchecked((int)decal.Layers.Value)
        };
    }
    [InlineArray(ShaderLibrary.MaxCascades)]
    internal struct Matrices4 { private Matrix4x4 _first; }

    [InlineArray(ShaderLibrary.MaxDirectionalLights)]
    internal struct Vectors4 { private Vector4 _first; }

    [InlineArray(ShaderLibrary.MaxPointLights)]
    internal struct LightVectors { private Vector4 _first; }

    [InlineArray(ShaderLibrary.MaxPointLights / 4)]
    internal struct LightShadowBytes { private uint _first; }

    [InlineArray(ReflectionProbes.MaxProbes)]
    internal struct ProbeVectors { private Vector4 _first; }

    [InlineArray(LocalShadows.MaxPerView)]
    internal struct LocalShadowMatrices { private Matrix4x4 _first; }

    [InlineArray(LocalShadows.MaxPerView)]
    internal struct LocalShadowVectors { private Vector4 _first; }

    [InlineArray(ShaderLibrary.MaxFogVolumes)]
    internal struct FogMatrices { private Matrix4x4 _first; }

    [InlineArray(ShaderLibrary.MaxFogVolumes)]
    internal struct FogVectors { private Vector4 _first; }

    /// <summary>A material as <see cref="ShaderLibrary.Material"/>'s MaterialData has it.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct MaterialUniforms
    {
        public Vector4 Color;
        public Vector4 Emission;
        public Vector4 Surface;
        public Vector4 UVTransform;
        public Vector4 NormalParams;

        /// <summary>x: <see cref="Transparency"/> (0 none, 1 fade, 2 glass, 3 additive), y: <see cref="Material.AlphaCutoff"/>, z: 1 if double-sided.</summary>
        public Vector4 Look;

        /// <summary>Its surface shader's settings, if it has one (see <see cref="Shader.PackValues"/>).</summary>
        public ShaderValues Values;

        public static MaterialUniforms Create(Material material, Shader? surface = null)
        {
            var data = new MaterialUniforms
            {
                Color = FrameUniforms.Linear(material.Color, material.Color.A),
                Emission = new Vector4(FrameUniforms.ToLinear(material.Emission) * MathF.Max(material.EmissionStrength, 0f), 0f),
                Surface = new Vector4(Math.Clamp(material.Roughness, 0f, 1f), Math.Clamp(material.Metallic, 0f, 1f),
                    Math.Clamp(material.Specular, 0f, 1f), material.Texture != null ? 1f : 0f),
                UVTransform = new Vector4(material.TextureScale, material.TextureOffset.X, material.TextureOffset.Y),
                NormalParams = new Vector4(material.NormalMap != null ? 1f : 0f, material.NormalStrength, 0f, 0f),
                Look = new Vector4((float)material.Transparency, Math.Clamp(material.AlphaCutoff, 0f, 1f), material.DoubleSided ? 1f : 0f, 0f)
            };

            if (surface != null)
            {
                Vector4[] values = surface.PackValues(material.Values);
                for (int i = 0; i < values.Length; i++) data.Values[i] = values[i];
            }

            return data;
        }
    }

    [InlineArray(Shader.MaxProperties)]
    internal struct ShaderValues { private Vector4 _first; }

    /// <summary>
    /// The post-processing passes' settings, as <see cref="ShaderLibrary.Post"/>'s PostBlock has them: its push constants.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct PostUniforms
    {
        public Vector2 TexelSize;
        public float BloomStrength;
        public float Outlines;
        public Vector4 Projection;
        public Vector2 OutlineStep;
        public float Exposure;
        public float Vignette;
        public float Occlusion;
        public float OcclusionRadius;
        public float Threshold;
        public float Time;
        public Vector2 Direction;
        public float Orthographic;   // 1 for an orthographic camera: depth is then linear
        public float Transparent;    // 1 to leave where nothing's drawn see-through (see RenderView.Transparent)
        public Vector2 Fog;          // the fog's density and haze, so outlines fade into it as what they edge does
        public Vector2 SunPosition;  // where the sun is on the screen (0 to 1 from the top left), for its shafts
        public float Shafts;         // how strongly its shafts go over the picture, 0 for none
        public float Aspect;         // the picture's width over its height

        /// <summary>
        /// How bright (after exposure) something must be before it blooms: brighter than a white surface in full sun, so
        /// only the sun and glints off shiny things do, not everything sunlit. Glowing things bloom through the glow they
        /// draw as well (see ShaderLibrary's GlowColor), so they keep their colour.
        /// </summary>
        public const float BloomThreshold = 2.2f;

        /// <summary>How strongly the blurred bright parts go back over the picture, for <see cref="Lighting.Bloom"/>, shared across the bloom levels (each adds once).</summary>
        public static float BloomScale(float bloom, int levels) => bloom * 0.5f / levels;

        /// <summary>
        /// How far apart the outline's depth samples are, as a fraction of the picture: <paramref name="width"/> pixels at 720
        /// lines, scaled up on bigger screens, and never under a pixel. A line comes out about that wide either side of an edge.
        /// </summary>
        public static Vector2 OutlineStepFor(int pictureWidth, int pictureHeight, float width) =>
            new Vector2(1f / pictureWidth, 1f / pictureHeight) * MathF.Max(1f, MathF.Round(MathF.Max(width, 1f) * pictureHeight / 720f));

        /// <summary>Everything about <paramref name="frame"/> that stays the same through its post passes.</summary>
        public static PostUniforms ForView(RenderFrame frame)
        {
            Matrix4x4 projection = frame.ProjectionMatrix;
            EnvironmentData environment = frame.Environment;
            var post = new PostUniforms
            {
                Projection = new Vector4(projection.M11, projection.M22, projection.M33, projection.M43),
                Orthographic = projection.M44 > 0.5f ? 1f : 0f,
                Transparent = frame.Transparent ? 1f : 0f,
                Fog = projection.M44 > 0.5f ? Vector2.Zero : new Vector2(environment.FogDensity, environment.FogHaze),
                Aspect = (float)frame.Width / Math.Max(frame.Height, 1),
                Exposure = environment.Exposure,
                Outlines = environment.Outlines,
                Vignette = environment.Vignette,
                OcclusionRadius = environment.AmbientOcclusionRadius,
                Time = frame.Time,
                OutlineStep = OutlineStepFor(frame.Width, frame.Height, environment.OutlineWidth)
            };

            SunShafts(frame, ref post);
            return post;
        }

        /// <summary>
        /// Where the sun is on the screen, and how strongly its shafts show (see <see cref="Lighting.SunShafts"/>): fully looking
        /// towards it, fading as it goes off to the side, none once it's behind the camera or below the horizon.
        /// </summary>
        private static void SunShafts(RenderFrame frame, ref PostUniforms post)
        {
            float strength = frame.Environment.SunShafts;
            if (strength <= 0f || post.Orthographic > 0.5f || frame.DirectionalLights.Count == 0) return;

            int sunIndex = frame.ShadowLightIndex >= 0 ? frame.ShadowLightIndex : 0;
            DirectionalLightData sun = frame.DirectionalLights[Math.Min(sunIndex, frame.DirectionalLights.Count - 1)];
            Vector3 toSun = -Vector3.Normalize(sun.Direction);
            float facing = Vector3.Dot(Vector3.Normalize(frame.CameraForward), toSun);
            if (facing <= 0f || toSun.Y < -0.05f) return;

            Vector4 clip = Vector4.Transform(new Vector4(frame.CameraPosition + toSun * 1000f, 1f), frame.ViewMatrix * frame.ProjectionMatrix);
            if (clip.W <= 0f) return;
            post.SunPosition = new Vector2(clip.X / clip.W * 0.5f + 0.5f, 0.5f - clip.Y / clip.W * 0.5f);
            float t = Math.Clamp((facing - 0.1f) / 0.5f, 0f, 1f);
            post.Shafts = strength * t * t * (3f - 2f * t) * Math.Clamp((toSun.Y + 0.05f) / 0.15f, 0f, 1f);
        }
    }

    /// <summary>
    /// The settings of the passes after the composite that look at depth or back at earlier frames (temporal
    /// anti-aliasing, motion blur, depth of field), as <see cref="ShaderLibrary.TemporalPost"/>'s TemporalBlock has them:
    /// their push constants, 128 bytes, the most every GPU takes.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct TemporalUniforms
    {
        public Matrix4x4 Reproject;
        public Vector4 Projection;
        public Vector2 TexelSize;
        public float Orthographic;
        public float HasHistory;
        public Vector4 Settings;     // each pass's own: see the methods below
        public Vector4 More;

        /// <summary>
        /// How much of each new frame temporal anti-aliasing takes, the rest being the frames before: a tenth with the
        /// view still, so eight or so add up smoothly; more as it moves, so it doesn't smear.
        /// </summary>
        public const float StillBlend = 0.1f, MovingBlend = 0.25f;

        /// <summary>How much temporal anti-aliasing's picture is sharpened as it's shown, to make up for its softness.</summary>
        public const float Sharpening = 0.2f;

        /// <summary>The longest motion blur goes, as a share of the view's height.</summary>
        public const float LongestBlur = 0.05f;

        /// <summary>Everything about the view's frame the passes share. <paramref name="hasHistory"/>: last frame's picture is there to read.</summary>
        public static TemporalUniforms ForView(RenderFrame frame, ViewHistory history, bool hasHistory)
        {
            Matrix4x4 projection = frame.ProjectionMatrix;
            return new TemporalUniforms
            {
                Reproject = history.Reproject,
                Projection = new Vector4(projection.M11, projection.M22, projection.M33, projection.M43),
                TexelSize = new Vector2(1f / Math.Max(frame.Width, 1), 1f / Math.Max(frame.Height, 1)),
                Orthographic = projection.M44 > 0.5f ? 1f : 0f,
                HasHistory = hasHistory && history.HasHistory ? 1f : 0f
            };
        }

        /// <summary>Temporal anti-aliasing's: x and y are <see cref="StillBlend"/> and <see cref="MovingBlend"/>.</summary>
        public static Vector4 TemporalSettings() => new(StillBlend, MovingBlend, 0f, 0f);

        /// <summary>
        /// Motion blur's: x is how many frames' worth of movement the shutter sees (<see cref="Lighting.MotionBlur"/>
        /// times a thirtieth of a second, over how long the frame took), y how near the camera things are left alone,
        /// z the longest blur in pixels, w which frame (for noise). x is 0 when the frame's length isn't known.
        /// </summary>
        public static Vector4 MotionBlurSettings(EnvironmentData environment, float frameSeconds, int height, int frame)
        {
            float shutter = environment.MotionBlur / 30f;
            float frames = frameSeconds > 1e-5f ? shutter / frameSeconds : 0f;
            return new Vector4(frames, environment.MotionBlurIgnoreNear, LongestBlur * height, frame);
        }

        /// <summary>
        /// Depth of field's: x is how far away the focus is, y how many pixels across things far behind it blur (as
        /// <see cref="Lighting.DepthOfFieldBlur"/> says for a 1080-line screen, scaled to this one), z which frame (for noise).
        /// </summary>
        public static Vector4 DepthOfFieldSettings(EnvironmentData environment, int height, int frame) =>
            new(environment.FocusDistance, environment.DepthOfFieldBlur * height / 1080f, frame, 0f);

        /// <summary>
        /// How blurred something <paramref name="distance"/> away is, in pixels across, as the shader works it out: as a lens
        /// does, more the further it is from the focus relative to how far away it is, up to twice the far blur up close.
        /// </summary>
        public static float BlurAt(float distance, float focus, float farBlur) =>
            MathF.Min(farBlur * MathF.Abs(distance - focus) / MathF.Max(distance, 1e-3f), farBlur * 2f);
    }
}
