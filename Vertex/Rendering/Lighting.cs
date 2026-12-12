namespace Vertex.Rendering
{
    /// <summary>How a scene's sky looks.</summary>
    public enum SkyStyle
    {
        /// <summary>
        /// Worked out from where the sun is (the first directional light that casts shadows), like a real sky: deep blue
        /// overhead and paler at the horizon by day, orange round a low sun, dark once it's down. With clouds (see
        /// <see cref="Lighting.CloudCover"/>). The sun's light itself turns golden as it gets low and goes out once it's
        /// set, so moving the sun is all a day and night takes; overhead, it's exactly the light's own colour.
        /// </summary>
        Atmosphere,

        /// <summary>A plain gradient from <see cref="Lighting.HorizonColor"/> up to <see cref="Lighting.SkyColor"/>, for a stylised look.</summary>
        Gradient,

        /// <summary>
        /// A panorama picture of a real or painted sky (<see cref="Lighting.SkyTexture"/>: an HDR file, wrapped all the way
        /// round, the horizon across its middle). It's what's seen behind everything and reflected in shiny things, and the
        /// light from it lights the scene, so a sunset picture gives a sunset's light. Add a sun (a directional light) where
        /// the picture's sun is for shadows; the picture has no clouds or sun disc drawn over it.
        /// </summary>
        Texture
    }

    /// <summary>How jagged edges are smoothed (see <see cref="Lighting.AntiAliasing"/>).</summary>
    public enum AntiAliasingMethod
    {
        /// <summary>
        /// Blurs along the edges it finds in each frame (FXAA): quick and steady, but thin lines and small bright
        /// highlights can still crawl as things move.
        /// </summary>
        Fast,

        /// <summary>
        /// Moves the view a fraction of a pixel each frame and blends each with the frames before (TAA), so edges, thin
        /// lines and highlights come out smooth and still. A little softer than Fast, and something moving fast across
        /// the view can leave a faint trail.
        /// </summary>
        Temporal
    }

    /// <summary>How carefully baked light is worked out: better takes longer, and is smoother.</summary>
    public enum BakeQuality
    {
        /// <summary>Quick, for trying things out: grainy in places.</summary>
        Preview,

        /// <summary>Smooth enough for most scenes.</summary>
        Good,

        /// <summary>The smoothest: for the finished game.</summary>
        High
    }

    /// <summary>
    /// A scene's sky, the light that comes from it, and how the picture is finished. The sky is drawn behind everything,
    /// lights every surface softly from all around (from above, and bounced up off the ground), and is reflected in
    /// smooth surfaces. Distant things fade into it, which gives a sense of depth.
    /// </summary>
    public class Lighting
    {
        /// <summary>How the sky looks: a real-looking one that follows the sun (the default), a simple gradient, or a picture.</summary>
        public SkyStyle Sky { get; set; } = SkyStyle.Atmosphere;

        /// <summary>
        /// The sky's picture, for <see cref="SkyStyle.Texture"/>: a panorama twice as wide as it's high (equirectangular),
        /// best an HDR file (.hdr), which keeps how bright the sun and sky really are, so they light the scene as they
        /// should. An ordinary picture works too, but lights it flatly.
        /// </summary>
        [ShowWhen(nameof(Sky), SkyStyle.Texture)]
        public Texture? SkyTexture { get; set; }

        /// <summary>How far round the sky's picture is turned, in degrees: to put its sun where the scene's sun is.</summary>
        [Range(0f, 360f), ShowWhen(nameof(Sky), SkyStyle.Texture)]
        public float SkyRotation { get; set; }

        /// <summary>How bright the sky's picture is, seen and in the light it gives: 1 as it is.</summary>
        [ShowWhen(nameof(Sky), SkyStyle.Texture)]
        public float SkyIntensity { get; set; } = 1f;

        /// <summary>The sky overhead, for <see cref="SkyStyle.Gradient"/>.</summary>
        public Color SkyColor { get; set; } = new(0.32f, 0.53f, 0.86f);

        /// <summary>The sky at the horizon, for <see cref="SkyStyle.Gradient"/>.</summary>
        public Color HorizonColor { get; set; } = new(0.74f, 0.83f, 0.93f);

        /// <summary>The ground's colour: seen below the horizon, and lighting surfaces from below as light bounces off it.</summary>
        public Color GroundColor { get; set; } = new(0.42f, 0.38f, 0.33f);

        /// <summary>How much of the sky is cloud, from 0 (clear) to 1 (overcast). They drift slowly with the wind.</summary>
        [Range(0f, 1f)]
        public float CloudCover { get; set; } = 0.4f;

        /// <summary>The clouds' colour: white for ordinary ones, darker for smoke, tinted for a strange sky.</summary>
        public Color CloudColor { get; set; } = Color.White;

        /// <summary>
        /// Stars in the sky, from 0 (none) to 1 (bright), twinkling, fading towards the horizon and hidden by cloud: for a
        /// night or an otherworldly sky. Only in the <see cref="SkyStyle.Gradient"/> sky (the atmosphere's own night is dark).
        /// </summary>
        [Range(0f, 1f)]
        public float Stars { get; set; }

        /// <summary>How big the sun's disc looks, and the glow round it: 1 as it is, bigger for a huge sun or a moon.</summary>
        [Range(0.25f, 12f)]
        public float SunSize { get; set; } = 1f;

        /// <summary>How strongly the sky and ground light surfaces (and are reflected in them), on top of the scene's Lights.</summary>
        public float AmbientIntensity { get; set; } = 1f;

        /// <summary>How quickly distant things fade into the sky. 0 is no fog; at 0.004, things 300 units away are mostly gone.</summary>
        public float FogDensity { get; set; } = 0.002f;

        /// <summary>
        /// A thin haze that starts right at the camera, on top of <see cref="FogDensity"/>'s fog (which keeps near things
        /// clear): it softens everything a little and the distance a lot, and hides the sky low down too. 0 is none; at
        /// 0.01, half of something 70 units away is hidden.
        /// </summary>
        public float FogHaze { get; set; }

        /// <summary>Overall brightness, like a camera's exposure. Bright areas roll off smoothly rather than clipping to white.</summary>
        public float Exposure { get; set; } = 1f;

        /// <summary>
        /// How far from the camera the sun's shadows reach. They're sharpest close by and softer further out, fading away
        /// at this distance. Only directional lights with <see cref="Light.CastShadows"/> cast them (the first such light).
        /// </summary>
        public float ShadowDistance { get; set; } = 120f;

        /// <summary>
        /// How strongly bright things (the sun, glowing materials and particles, bright highlights) spill light onto the
        /// space around them, like a bright light seen through a lens. 0 turns it off.
        /// </summary>
        public float Bloom { get; set; } = 1f;

        /// <summary>
        /// How much corners, creases and the ground under things are darkened, where the soft light from all around
        /// can't reach so easily: from 0 (off) to 1. It's what makes things look like they sit on the ground.
        /// </summary>
        [Range(0f, 1f)]
        public float AmbientOcclusion { get; set; } = 1f;

        /// <summary>How far, in units, nearby things darken each other for <see cref="AmbientOcclusion"/>.</summary>
        public float AmbientOcclusionRadius { get; set; } = 0.8f;

        /// <summary>
        /// How much roofs, bridges, canopies and anything else overhead keep the sky's soft light off what's under them,
        /// from 0 (off) to 1. Inside a building it's then dark but for its lamps, the sunlight through its doors and
        /// windows and a little light bounced in, instead of lit as evenly as out in the open. Worked out from above, round
        /// the camera, from static things that cast shadows, so it needs no baking and suits levels made as the game runs.
        /// </summary>
        [Range(0f, 1f)]
        public float SkyOcclusion { get; set; }

        /// <summary>How softly, in units, the sky's light fades in under the edge of a roof or through a doorway, for <see cref="SkyOcclusion"/>.</summary>
        [Range(0f, 8f)]
        public float SkyOcclusionSoftness { get; set; } = 2f;

        /// <summary>
        /// How far round the camera, each way, in units, <see cref="SkyOcclusion"/> is worked out; past about four fifths of it
        /// things are lit as if in the open. Further keeps the far end of a big hall dark too, but the shade's edges are a
        /// little coarser and more is drawn from above.
        /// </summary>
        [Range(20f, 400f)]
        public float SkyOcclusionReach { get; set; } = 80f;

        /// <summary>
        /// Shafts of sunlight (god rays) streaming out from the sun past whatever stands in front of it, as it shines through
        /// gaps in clouds, leaves and buildings: from 0 (off) up. Strongest looking towards the sun, gone looking away.
        /// </summary>
        [Range(0f, 2f)]
        public float SunShafts { get; set; }

        /// <summary>Smooths jagged edges, as <see cref="AntiAliasingMethod"/> has it.</summary>
        public bool AntiAliasing { get; set; } = true;

        /// <summary>
        /// How <see cref="AntiAliasing"/> smooths edges: <see cref="Rendering.AntiAliasingMethod.Fast"/> by blurring along them
        /// in one frame (FXAA), or <see cref="Rendering.AntiAliasingMethod.Temporal"/> over several frames (TAA), which is
        /// smoother and steadier, thin lines and shimmering highlights especially.
        /// </summary>
        [ShowWhen(nameof(AntiAliasing), true)]
        public AntiAliasingMethod AntiAliasingMethod { get; set; } = AntiAliasingMethod.Fast;

        /// <summary>How much the corners of the picture darken, like a camera lens, from 0 (none) to 1.</summary>
        [Range(0f, 1f)]
        public float Vignette { get; set; } = 0.25f;

        /// <summary>
        /// A toon look, from 0 (off, smooth lighting) to 1: light from the scene's Lights falls off in a few soft-edged
        /// bands instead of smoothly, and highlights get a crisp edge. In between, it's a mix of the two, for a light touch.
        /// </summary>
        [Range(0f, 1f)]
        public float CelShading { get; set; }

        /// <summary>
        /// How dark the outlines round things are, from 0 (none) to 1: silhouettes and outer edges, found from the depth of
        /// what's drawn, fading out with distance so far-off things stay clean. Pairs with <see cref="CelShading"/>.
        /// </summary>
        [Range(0f, 1f)]
        public float Outlines { get; set; }

        /// <summary>
        /// How thick the outlines are, in pixels on a 720-line screen (thicker on bigger ones): 1 is a fine line, 3 or 4 a
        /// chunky cartoon one.
        /// </summary>
        [Range(1f, 6f)]
        public float OutlineWidth { get; set; } = 1f;

        /// <summary>Draw the sky. Off, the screen is cleared to the camera's ClearColor, and fog fades into that instead.</summary>
        public bool DrawSky { get; set; } = true;

        /// <summary>
        /// Fog that light shines through: lights glow in it, spot lights show their cones, and the sun casts shafts of
        /// light through gaps, with shadows falling through it. Worked out near the camera (see
        /// <see cref="VolumetricDistance"/>); further off, things fade into the sky as <see cref="FogDensity"/> has them.
        /// It covers particles, sprites and the sky as well as surfaces. Leave it off for scenes that don't need it: it
        /// takes a little time each frame.
        /// </summary>
        [Header("Volumetric Fog")]
        public bool VolumetricFog { get; set; }

        /// <summary>
        /// How thick the fog is. At 0.02, half the light from something 35 units away is lost on the way; at 0.1, half
        /// is gone in 7. See <see cref="FogVolume"/> for thicker or clearer places.
        /// </summary>
        public float VolumetricDensity { get; set; } = 0.02f;

        /// <summary>The fog's own colour: white takes on the colours of the lights in it, a tint colours all of them.</summary>
        public Color VolumetricColor { get; set; } = new(0.92f, 0.94f, 1f);

        /// <summary>The height up to which the fog is at its full thickness. Above it, it thins (see <see cref="VolumetricFalloff"/>).</summary>
        public float VolumetricHeight { get; set; }

        /// <summary>How quickly the fog thins above <see cref="VolumetricHeight"/>: at 0.1, a tenth as thick 23 units up. 0 is just as thick all the way up.</summary>
        public float VolumetricFalloff { get; set; } = 0.08f;

        /// <summary>How patchy the fog is, from 0 (even all through) to 1 (wisps and clear gaps).</summary>
        [Range(0f, 1f)]
        public float VolumetricNoise { get; set; } = 0.5f;

        /// <summary>Which way, and how fast in units a second, the patches drift.</summary>
        public System.Numerics.Vector3 VolumetricWind { get; set; } = new(0.6f, 0f, 0.25f);

        /// <summary>
        /// How much more light the fog sends on in the direction it was going than back the way it came, from 0 (the
        /// same every way) to just under 1. Higher makes bright halos round lights seen through the fog, and the sun's
        /// shafts strongest looking towards it.
        /// </summary>
        [Range(0f, 0.95f)]
        public float VolumetricForwardScattering { get; set; } = 0.6f;

        /// <summary>
        /// How strongly the light from the sky (see <see cref="AmbientIntensity"/>) lights the fog, as well as the scene's
        /// Lights. 0 leaves it dark but for them, for night scenes lit by lamps.
        /// </summary>
        public float VolumetricAmbient { get; set; } = 1f;

        /// <summary>How far from the camera the fog is worked out. Nearer is sharper, as it's worked out in the same number of steps.</summary>
        public float VolumetricDistance { get; set; } = 80f;

        /// <summary>
        /// Blurs what's nearer or further than <see cref="FocusDistance"/>, as a camera lens does, so what's in focus
        /// stands out. Things far behind it blur by <see cref="DepthOfFieldBlur"/>; things in front of it blur more the
        /// nearer they are.
        /// </summary>
        [Header("Depth of Field")]
        public bool DepthOfField { get; set; }

        /// <summary>How far from the camera, in units, things are sharpest. Near 0, everything is blurred.</summary>
        [ShowWhen(nameof(DepthOfField), true)]
        public float FocusDistance { get; set; } = 10f;

        /// <summary>How blurred things far behind the focus are: about this many pixels across on a screen 1080 pixels high.</summary>
        [Range(0f, 24f), ShowWhen(nameof(DepthOfField), true)]
        public float DepthOfFieldBlur { get; set; } = 6f;

        /// <summary>
        /// How much the picture smears as the camera turns and moves, from 0 (none) to 1, as a camera's would with its
        /// shutter open for a thirtieth of a second, whatever the frame rate. Only the camera's movement blurs things, not
        /// their own.
        /// </summary>
        [Header("Motion Blur")]
        [Range(0f, 1f)]
        public float MotionBlur { get; set; }

        /// <summary>
        /// Things nearer the camera than this, in units, are taken to move with it and aren't blurred or smeared over
        /// what's behind them: a first-person game's weapon in hand. 0 for none.
        /// </summary>
        public float MotionBlurIgnoreNear { get; set; }

        /// <summary>
        /// How strongly smooth surfaces reflect what's on screen (screen-space reflections), from 0 (off) to 1: a wet
        /// street the signs above it, a polished floor the pillars standing on it. Rougher surfaces reflect more blurrily,
        /// and from about 0.7 roughness not at all. Where what's reflected isn't on screen, they reflect the sky or the
        /// reflection probes as they would without it.
        /// </summary>
        [Header("Screen-Space Reflections")]
        [Range(0f, 1f)]
        public float ScreenSpaceReflections { get; set; }

        /// <summary>How far, in units, reflections are looked for along each surface's reflection. Further finds more and is coarser.</summary>
        [Range(1f, 200f)]
        public float ReflectionDistance { get; set; } = 30f;

        /// <summary>How the scene's light is baked (see <see cref="BakeSettings"/>): in the editor, under Baked Lighting.</summary>
        [HideInInspector]
        public BakeSettings Baking { get; set; } = new();

        /// <summary>The scene's baked light (a .bake file, from the Assets folder), made by baking; empty if it hasn't been.</summary>
        [HideInInspector]
        public string BakedLightingFile { get; set; } = "";

        /// <summary>The baked light in <see cref="BakedLightingFile"/>, read the first time it's asked for; null if there's none.</summary>
        [HideInInspector]
        [Serialization.DontSave]
        public BakedLighting? Baked
        {
            get
            {
                if (BakedLightingFile.Length == 0) return null;
                if (Assets.FindFile(BakedLightingFile) is not { } file) return null;
                return Assets.LoadBakedLighting(file);
            }
        }

        /// <summary>
        /// For the look of early 3D consoles (the first PlayStation): corners of meshes snap to a coarse grid on the
        /// screen, this many rows of it top to bottom, so things wobble and jitter as they or the camera move. 0 for none;
        /// around 240 is the PlayStation's. Pairs with a post effect that draws the picture at that size.
        /// </summary>
        [Header("Retro")]
        [Tooltip("Corners of meshes snap to a grid this many rows high on the screen, so they wobble as on a PlayStation. 0 for none; 240 is the PlayStation's")]
        public float VertexSnapping { get; set; }

        /// <summary>
        /// How much textures slide and bend across surfaces seen at an angle, from 0 (none: they stay put) to 1, as on
        /// early consoles that couldn't correct for perspective. Big flat surfaces bend most, so split them into smaller
        /// pieces to keep it a wobble.
        /// </summary>
        [Range(0f, 1f)]
        public float AffineTextures { get; set; }

        /// <summary>Textures are drawn in crisp square texels, not smoothed between them, however close they're seen.</summary>
        public bool PixelatedTextures { get; set; }
    }

    /// <summary>
    /// How a scene's light is baked (see <see cref="Lighting.Baking"/>, <see cref="MeshRenderer.Static"/> and
    /// <see cref="LightMode.Baked"/>).
    /// </summary>
    public class BakeSettings
    {
        /// <summary>
        /// How much detail baked light has: how many of the lightmap's pixels there are along a unit of surface. More gives
        /// sharper shadows and takes longer to bake; if the lightmap can't hold it all at <see cref="MaxLightmapSize"/>,
        /// it's made less.
        /// </summary>
        [Tooltip("Lightmap pixels to a unit of surface: more is sharper and slower to bake")]
        public float Detail { get; set; } = 4f;

        /// <summary>How many times light bounces off things on its way round the scene, 0 for none. Each is a little dimmer.</summary>
        [Range(0f, 4f)]
        public int Bounces { get; set; } = 2;

        /// <summary>How carefully baked light is worked out: see <see cref="BakeQuality"/>.</summary>
        public BakeQuality Quality { get; set; } = BakeQuality.Good;

        /// <summary>How far apart the light probes are, which light things that move from the baked light. Closer follows the light better.</summary>
        public float ProbeSpacing { get; set; } = 2f;

        /// <summary>The biggest the lightmap can be, in pixels across.</summary>
        [Range(256f, 4096f)]
        public int MaxLightmapSize { get; set; } = 2048;
    }
}
