using System.Numerics;

using Vertex.Rendering;
using Vertex.Rendering.Shaders;
using Vertex.Serialization;

namespace Vertex.Tests
{
    /// <summary>Skies made from panorama pictures (SkyStyle.Texture): HDR files, the light they give, and what the shaders get.</summary>
    public class SkyPictureTests : EngineTest
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "VertexSkyTests", Guid.NewGuid().ToString("N"));

        public SkyPictureTests() => Directory.CreateDirectory(_folder);

        public override void Dispose()
        {
            base.Dispose();
            try { Directory.Delete(_folder, true); } catch (IOException) { }
        }

        /// <summary>A Radiance .hdr file, flat (not run-length) scanlines, from linear RGB for each pixel, top row first.</summary>
        private string WriteHdr(string name, int width, int height, Func<int, int, Vector3> light)
        {
            string path = Path.Combine(_folder, name);
            using var stream = new MemoryStream();
            byte[] header = System.Text.Encoding.ASCII.GetBytes($"#?RADIANCE\nFORMAT=32-bit_rle_rgbe\n\n-Y {height} +X {width}\n");
            stream.Write(header);
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    Vector3 c = light(x, y);
                    float biggest = MathF.Max(c.X, MathF.Max(c.Y, c.Z));
                    if (biggest < 1e-32f)
                    {
                        stream.Write([0, 0, 0, 0]);
                        continue;
                    }

                    int exponent = (int)MathF.Floor(MathF.Log2(biggest)) + 1;
                    float scale = 256f / MathF.Pow(2f, exponent);
                    stream.Write([(byte)(c.X * scale), (byte)(c.Y * scale), (byte)(c.Z * scale), (byte)(exponent + 128)]);
                }
            }

            File.WriteAllBytes(path, stream.ToArray());
            return path;
        }

        [Fact]
        public void An_hdr_file_keeps_light_brighter_than_white_and_draws_on_things_squeezed_into_range()
        {
            string path = WriteHdr("bright.hdr", 16, 8, (x, y) => x == 3 && y == 2 ? new Vector3(200f, 100f, 50f) : new Vector3(0.25f));

            Texture texture = Texture.Load(path);

            Assert.NotNull(texture.HdrPixels);
            float[] light = texture.HdrPixels!;
            int sun = (2 * 16 + 3) * 3;
            Assert.Equal(200f, light[sun], 200f * 0.01f);
            Assert.Equal(50f, light[sun + 2], 50f * 0.01f);
            Assert.Equal(0.25f, light[0], 0.01f);

            // The everyday copy: brighter than white is white, the rest out of linear into sRGB.
            Assert.Equal(255, texture.Pixels[(2 * 16 + 3) * 4]);
            Assert.InRange(texture.Pixels[0], 133, 139);
            Assert.Null(Texture.Load(WriteTga()).HdrPixels);
        }

        // A 2x2 grey picture, as an uncompressed TGA.
        private string WriteTga()
        {
            string path = Path.Combine(_folder, "plain.tga");
            byte[] file = new byte[18 + 2 * 2 * 4];
            file[2] = 2;
            file[12] = 2;
            file[14] = 2;
            file[16] = 32;
            file[17] = 0x28;
            for (int i = 18; i < file.Length; i++) file[i] = 128;
            File.WriteAllBytes(path, file);
            return path;
        }

        [Fact]
        public void The_light_from_a_sky_picture_is_its_average_above_and_below_with_the_horizon_and_overhead()
        {
            // Bright blue sky above the horizon, dark brown ground below, a white band right at the horizon.
            const int width = 64, height = 32;
            Vector3 sky = new(0.2f, 0.4f, 1.2f), ground = new(0.1f, 0.06f, 0.03f), band = new(2f);
            float[] pixels = new float[width * height * 3];
            for (int y = 0; y < height; y++)
            {
                Vector3 c = y is 15 or 16 ? band : y < height / 2 ? sky : ground;
                for (int x = 0; x < width; x++) c.CopyTo(pixels, (y * width + x) * 3);
            }

            SkyPicture.Light light = SkyPicture.Measure(width, height, pixels);

            // Straight up and down see the sky and ground, with a little of the band (which shines on them at a slant).
            AssertClose(sky, light.Above, 0.15f);
            AssertClose(ground, light.Below, 0.15f);
            AssertClose(band, light.Horizon, 0.01f);
            AssertClose(sky, light.Zenith, 0.01f);
        }

        private static void AssertClose(Vector3 expected, Vector3 actual, float tolerance) =>
            Assert.True(Vector3.Distance(expected, actual) <= tolerance, $"Expected about {expected}, was {actual}.");

        [Fact]
        public void A_picture_sky_reaches_the_shaders_with_its_light_turn_and_brightness_and_no_clouds()
        {
            string path = WriteHdr("sky.hdr", 32, 16, (_, y) => y < 8 ? new Vector3(1f, 2f, 4f) : new Vector3(0.5f));
            var lighting = new Lighting { Sky = SkyStyle.Texture, SkyTexture = Texture.Load(path), SkyRotation = 90f, SkyIntensity = 2f, CloudCover = 0.7f };
            var frame = new RenderFrame { Width = 640, Height = 360, Environment = EnvironmentData.From(lighting) };

            FrameUniforms uniforms = FrameUniforms.Create(frame, null);

            Assert.Equal(3f, uniforms.Zenith.W);
            Assert.Equal(0.25f, uniforms.SkyDetail.W, 1e-5f);
            Assert.Equal(2f, uniforms.CloudColor.W);
            Assert.Equal(0f, uniforms.GroundColor.W);
            AssertClose(new Vector3(2f, 4f, 8f), new Vector3(uniforms.SkyLight.X, uniforms.SkyLight.Y, uniforms.SkyLight.Z), 0.05f);
            AssertClose(new Vector3(1f), new Vector3(uniforms.GroundLight.X, uniforms.GroundLight.Y, uniforms.GroundLight.Z), 0.05f);

            // Without a picture it's the gradient sky.
            lighting.SkyTexture = null;
            frame.Environment = EnvironmentData.From(lighting);
            Assert.Equal(1f, FrameUniforms.Create(frame, null).Zenith.W);
        }

        [Fact]
        public void A_changed_picture_is_measured_again()
        {
            Texture texture = new(4, 2, Enumerable.Repeat((byte)255, 4 * 2 * 4).ToArray());
            Assert.Equal(1f, SkyPicture.Of(texture).Above.X, 1e-4f);

            texture.SetPixels(0, 0, 4, 2, new byte[4 * 2 * 4]);
            Assert.Equal(0f, SkyPicture.Of(texture).Above.X);
        }

        [Fact]
        public void The_sky_picture_is_saved_with_the_scene_as_its_file()
        {
            string path = WriteHdr("saved.hdr", 8, 4, (_, _) => new Vector3(1f));
            Scene.Active.Lighting.Sky = SkyStyle.Texture;
            Scene.Active.Lighting.SkyTexture = Assets.LoadTexture(path);
            Scene.Active.Lighting.SkyRotation = 45f;

            string scenePath = Path.Combine(_folder, "Sky.scene");
            SceneFile.Save(Scene.Active, scenePath, _folder);
            var loaded = new Scene();
            SceneFile.Load(scenePath, loaded, _folder);

            Assert.Equal(SkyStyle.Texture, loaded.Lighting.Sky);
            Assert.Equal(45f, loaded.Lighting.SkyRotation);
            Assert.Same(Scene.Active.Lighting.SkyTexture, loaded.Lighting.SkyTexture);
            Assert.NotNull(loaded.Lighting.SkyTexture!.HdrPixels);
        }
    }
}
