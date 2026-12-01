namespace Vertex.Rendering
{
    /// <summary>
    /// The surface shader terrains are drawn with: their layers' pictures blended by how much of each is painted at each
    /// point (see <see cref="TerrainData"/>), repeated across the ground every so many metres, with their bumps, roughness
    /// and metalness blended the same way. The layers' pictures come as two arrays of pictures (set 1, bindings 7 and 8),
    /// one layer each (see <see cref="TextureArray"/>).
    /// </summary>
    internal static class TerrainShader
    {
        private const string Code = """
            property texture Paint0 = black;     // how much of layers 0 to 3 is painted at each point
            property texture Paint1 = black;     // and of layers 4 to 7
            property vec4 Layer0 = vec4(4, 0.85, 0, 1);   // tile size, roughness, metallic, normal strength
            property vec4 Layer1 = vec4(4, 0.85, 0, 1);
            property vec4 Layer2 = vec4(4, 0.85, 0, 1);
            property vec4 Layer3 = vec4(4, 0.85, 0, 1);
            property vec4 Layer4 = vec4(4, 0.85, 0, 1);
            property vec4 Layer5 = vec4(4, 0.85, 0, 1);
            property vec4 Layer6 = vec4(4, 0.85, 0, 1);
            property vec4 Layer7 = vec4(4, 0.85, 0, 1);
            property vec2 TerrainSize = vec2(256, 256);  // in metres
            property float LayerCount = 0;

            TEXTURE(1, 7) sampler2DArray terrainColors;
            TEXTURE(1, 8) sampler2DArray terrainNormals;

            void surface(inout Surface s)
            {
                int count = int(LayerCount + 0.5);
                if (count == 0) return;

                vec4 first = texture(Paint0, uv);
                vec4 second = texture(Paint1, uv);
                float weights[8] = float[8](first.r, first.g, first.b, first.a, second.r, second.g, second.b, second.a);
                vec4 layers[8] = vec4[8](Layer0, Layer1, Layer2, Layer3, Layer4, Layer5, Layer6, Layer7);

                // Where the pixel is on the ground in metres, and how fast that changes across it: worked out before the
                // loop, as which layers are looked at differs from pixel to pixel.
                vec2 metres = uv * TerrainSize;
                vec2 acrossX = dFdx(metres), acrossY = dFdy(metres);

                vec3 color = vec3(0.0);
                vec2 bent = vec2(0.0);
                float roughness = 0.0, metallic = 0.0, total = 0.0;
                for (int i = 0; i < 8; i++)
                {
                    if (i >= count) break;
                    float weight = weights[i];
                    if (weight < 0.004) continue;

                    float tile = max(layers[i].x, 0.01);
                    vec3 at = vec3(metres / tile, float(i));
                    vec4 texel = textureGrad(terrainColors, at, acrossX / tile, acrossY / tile);
                    color += toLinear(texel.rgb) * weight;
                    vec2 across = textureGrad(terrainNormals, at, acrossX / tile, acrossY / tile).xy * 2.0 - 1.0;
                    bent += across * layers[i].w * weight;
                    roughness += layers[i].y * weight;
                    metallic += layers[i].z * weight;
                    total += weight;
                }

                // Worked out for every pixel, painted or not: the bend reads how things change across neighbouring pixels,
                // so none may skip it.
                bent /= max(total, 1e-4);
                vec3 normal = surfaceToWorld(vec3(bent, sqrt(max(1.0 - dot(bent, bent), 0.0))), metres);
                if (total < 1e-4) return;
                s.color = color / total;
                s.roughness = roughness / total;
                s.metallic = metallic / total;
                s.normal = normal;
            }
            """;

        /// <summary>The shader, made the first time a terrain's drawn.</summary>
        public static Shader Shader => _shader ??= Shader.FromCode(Code, "Terrain");

        private static Shader? _shader;
    }
}
