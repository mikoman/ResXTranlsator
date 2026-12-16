namespace ResXTranslator.Workbench;

/// <summary>
/// The light scene in Metal Shading Language. The app compiles it when it starts,
/// so a build does not need the separate Metal toolchain of Xcode.
/// </summary>
static class LightStageShader
{
    public const string Source = """
        #include <metal_stdlib>
        using namespace metal;

        struct Scene {
            float2 size; float2 lens; float2 ripple;
            float scale, time, dark, source, lamp, target, flow, flash, fail, hero, ambient, limit,
                rippleAge, spin, radius, drag;
            // x is the energy of an active request, y is its pulse, z is a retry.
            float4 strands[10];
        };

        constant float3 coral = float3(1.0, 0.31, 0.47);
        constant float3 amber = float3(1.0, 0.70, 0.10);
        constant float3 mint = float3(0.21, 0.90, 0.69);
        constant float3 blue = float3(0.165, 0.655, 1.0);
        constant float3 violet = float3(0.49, 0.42, 1.0);

        static float3 coolColor(float k) {
            return k < 0.62 ? mix(mint, blue, k / 0.62) : mix(blue, violet, (k - 0.62) / 0.38);
        }

        static float hash(float2 p) {
            p = fract(p * float2(123.34, 456.21));
            p += dot(p, p + 45.32);
            return fract(p.x * p.y);
        }

        static float noise(float2 p) {
            float2 i = floor(p), f = fract(p);
            f = f * f * (3.0 - 2.0 * f);
            return mix(
                mix(hash(i), hash(i + float2(1, 0)), f.x),
                mix(hash(i + float2(0, 1)), hash(i + float2(1, 1)), f.x),
                f.y);
        }

        // The height of a strand at distance u from the lens. side is -1 for the
        // source and 1 for the translation.
        static float strandHeight(constant Scene& s, float k, float u, float side) {
            float spread = mix(58.0, 132.0, s.hero);
            float ease = pow(u, 0.82);
            float wave = sin(u * 2.6 + k * 1.7 + s.time * 0.35 * side) * 0.34 +
                sin(u * 5.1 - k * 2.3 - s.time * 0.22) * 0.14;
            return (k * ease + wave * ease * (0.55 + 0.45 * s.flow)) * spread + ease * mix(10.0, 0.0, s.hero);
        }

        // rgb is color times energy, a is the energy.
        static float4 light(constant Scene& s, float2 p, float side) {
            float4 sum = float4(0);
            float reach = side < 0.0 ? s.lens.x : s.size.x - s.lens.x;
            float u = clamp(abs(p.x - s.lens.x) / reach, 0.0, 1.2);
            float y = p.y - s.lens.y;
            float drawn = side < 0.0
                ? smoothstep(1.02 - s.source * 1.1, 1.12 - s.source * 1.1, u + 0.05) * step(0.001, s.source)
                : smoothstep(s.target * 1.12, s.target * 1.12 - 0.10, u) * step(0.001, s.target);
            float gate = max(drawn, s.ambient);
            float warp = noise(float2(p.x * 0.006 - s.time * 0.05 * side, p.y * 0.011 + s.time * 0.03)) * 0.5 +
                noise(float2(p.x * 0.014 + s.time * 0.04, p.y * 0.022)) * 0.25;
            float spread = mix(34.0, 60.0, s.hero) + mix(72.0, 176.0, s.hero) * u;
            float haze = exp(-pow((y + (warp - 0.4) * 58.0 * u) / spread, 2.0)) * (0.35 + 0.65 * smoothstep(0.0, 0.5, u));
            float vertical = clamp(y / spread * 0.5 + 0.5, 0.0, 1.0);
            float3 hazeColor = side < 0.0 ? mix(coral, amber, vertical) : coolColor(vertical);
            float hazeEnergy = side < 0.0 ? 0.42 + 0.35 * s.drag : 0.30 + 0.30 * s.flow + 0.5 * s.flash;
            sum += float4(hazeColor, 1) * haze * gate * hazeEnergy;

            if (side < 0.0) {
                for (int i = 0; i < 12; i++) {
                    float dy = abs(y - strandHeight(s, (float(i) - 5.5) / 5.5, u, side));
                    float travel = 0.62 + 0.38 * sin(u * 16.0 + s.time * 1.2 + s.strands[0].w + float(i) * 1.9);
                    float energy = (exp(-dy * dy / 1.3) * 0.85 + exp(-dy / 5.5) * 0.20) *
                        (0.42 + 0.58 * travel) * (0.55 + 0.55 * s.flow + 0.6 * s.drag) * gate;
                    sum += float4(mix(coral, amber, float(i) / 11.0), 1) * energy;
                }
            } else {
                for (int i = 0; i < 10; i++) {
                    float4 request = s.strands[i];
                    float dy = abs(y - strandHeight(s, (float(i) - 4.5) / 4.5, u, side));
                    float allowed = smoothstep(float(i), float(i) + 1.0, s.limit);
                    float idle = mix(0.07, 0.42, allowed) * (1.0 - 0.55 * s.flow);
                    float head = abs(u - fract(request.y) * 1.15);
                    float pulse = exp(-head * head * 260.0) * request.x;
                    float energy = (exp(-dy * dy / (1.3 + pulse * 5.0)) * 0.9 + exp(-dy / (5.0 + pulse * 9.0)) * 0.22) *
                        (idle + request.x * 0.75 + pulse * 1.6 + s.flash * 1.2) * gate;
                    float3 color = mix(coolColor(float(i) / 9.0), amber, request.z * 0.9);
                    sum += float4(mix(color, float3(1), pulse * 0.35), 1) * energy;
                }
            }

            float ring = (length(p - s.ripple) - s.rippleAge * 720.0) / 26.0;
            sum += float4(mix(amber, coral, 0.4), 1) *
                exp(-ring * ring) * exp(-s.rippleAge * 2.6) * step(s.rippleAge, 3.0) * 0.8;
            return sum;
        }

        static float3 ground(constant Scene& s, float2 p) {
            float v = clamp(p.y / s.size.y, 0.0, 1.0);
            float3 day = mix(float3(0.972, 0.970, 0.990), float3(1), v);
            float3 night = mix(float3(0.062, 0.056, 0.118), float3(0.106, 0.106, 0.129), smoothstep(0.0, 1.0, v));
            return mix(day, night, s.dark);
        }

        static float3 shade(constant Scene& s, float2 p) {
            float3 base = ground(s, p);
            float4 sum = light(s, p, p.x < s.lens.x ? -1.0 : 1.0);
            float3 hue = sum.rgb / max(sum.a, 1e-4);
            hue = mix(hue, mix(float3(dot(hue, float3(0.33))), float3(0.9, 0.25, 0.3), 0.5), s.fail * 0.85);
            float3 day = mix(base, hue, 1.0 - exp(-sum.a * 0.95));
            float3 night = base + hue * (1.0 - exp(-sum.a * 0.92));
            return mix(day, night, s.dark);
        }

        // The light that the glass bends inward. Both sides blend, so the lens has no seam.
        static float3 bend(constant Scene& s, float2 p) {
            float k = smoothstep(-s.radius * 0.55, s.radius * 0.55, p.x - s.lens.x);
            float4 a = light(s, p, -1.0) * (1.0 - k);
            float4 b = light(s, p, 1.0) * k;
            float3 c = a.rgb * (1.0 - exp(-a.a * 1.5)) / max(a.a, 1e-4) +
                b.rgb * (1.0 - exp(-b.a * 1.5)) / max(b.a, 1e-4);
            return mix(c, float3(dot(c, float3(0.33))), s.fail * 0.8);
        }

        static float roundedBox(float2 p, float extent, float radius) {
            float2 q = abs(p) - extent + radius;
            return min(max(q.x, q.y), 0.0) + length(max(q, 0.0)) - radius;
        }

        struct Vertex { float4 position [[position]]; };

        vertex Vertex stageVertex(uint id [[vertex_id]]) {
            float2 corner = float2((id << 1) & 2, id & 2);
            return { float4(corner * 2.0 - 1.0, 0, 1) };
        }

        fragment float4 stageFragment(Vertex in [[stage_in]], constant Scene& s [[buffer(0)]]) {
            float2 p = in.position.xy / s.scale;
            float3 c = shade(s, p);
            float r = s.radius;
            float2 q = p - s.lens;
            float d = roundedBox(q, r, r * 0.46);

            float shadow = exp(-max(roundedBox(q - float2(0, r * 0.22), r * 0.92, r * 0.46), 0.0) / (r * 0.34));
            c *= mix(float3(1), mix(float3(0.64, 0.60, 0.86), float3(0.45), s.dark), shadow * 0.62 * step(0.0, d));
            float halo = exp(-max(d, 0.0) / (r * 0.75)) * s.lamp * (0.20 + 0.35 * s.flow + 0.8 * s.flash);
            c = mix(mix(c, float3(0.60, 0.52, 1.0), halo * 0.55), c + float3(0.34, 0.27, 0.80) * halo, s.dark);

            if (d < 1.0) {
                float edge = smoothstep(-r * 0.52, 0.0, d);
                float2 n = normalize(q + 1e-4);
                float2 b = p - n * edge * edge * r * 0.75;
                float3 bent = float3(bend(s, b - n * 3.0 * edge).r, bend(s, b).g, bend(s, b + n * 3.0 * edge).b);
                float3 body = mix(
                    float3(0.36, 0.27, 0.86),
                    float3(0.115, 0.085, 0.40),
                    clamp((q.x + q.y) / (2.8 * r) + 0.5, 0.0, 1.0));
                float3 glass = body * (1.0 - 0.35 * edge) + bent * mix(0.22, 1.05, edge);
                float facing = dot(n, normalize(float2(-0.6, -1.0)));
                float rim = smoothstep(-2.6, -0.4, d);
                glass += rim * (0.16 + 0.60 * max(facing, 0.0) + 0.30 * max(-facing, 0.0));
                glass += float3(0.42, 0.36, 1.0) * exp(-dot(q, q) / (r * r * 0.30)) * s.lamp * (0.45 + 0.35 * s.flow);

                float2x2 turn = float2x2(cos(s.spin), sin(s.spin), -sin(s.spin), cos(s.spin));
                float2 t = turn * q;
                float sparkSize = r * (0.56 + 0.05 * sin(s.time * 2.4) * s.flow + 0.16 * s.flash);
                float spark = pow(sqrt(abs(t.x)) + sqrt(abs(t.y)), 2.0) - sparkSize;
                float soft = 1.6 / s.scale + 0.4;
                float3 sparkColor = mix(float3(0.50, 0.47, 0.72), float3(1), s.lamp);
                glass = mix(glass, sparkColor, smoothstep(soft, -soft, spark));
                glass += sparkColor * exp(-max(spark, 0.0) / (r * 0.12)) * 0.30 * s.lamp;
                glass = mix(glass, float3(0.85, 0.22, 0.28), s.fail * rim * 0.8);
                c = mix(c, glass, smoothstep(0.6, -0.6, d));
            }

            // Noise below one color step prevents bands in the slow gradients.
            c += (hash(in.position.xy + fract(s.time)) - 0.5) / 255.0 * 1.6;
            return float4(c, 1);
        }
        """;
}
