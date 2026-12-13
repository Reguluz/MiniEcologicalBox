#[compute]
#version 450

layout(local_size_x = 16, local_size_y = 16, local_size_z = 1) in;

layout(std140, set = 0, binding = 0) uniform ToolParamsBlock {
    ivec4 OpAndGrid;
    vec4 BrushPosAndRadius;
    vec4 DragAndStrength;
    vec4 ExtraToolParams;
} params;

layout(rgba32f, set = 0, binding = 1) uniform readonly image2D in_geo;
layout(rgba32f, set = 0, binding = 2) uniform readonly image2D in_env_mod;
layout(rgba32f, set = 0, binding = 3) uniform readonly image2D in_water;
layout(rgba32f, set = 0, binding = 4) uniform writeonly image2D out_geo;
layout(rgba32f, set = 0, binding = 5) uniform writeonly image2D out_env_mod;
// Persistent regional drivers. Each invocation owns one texel exclusively.
layout(rgba32f, set = 0, binding = 6) uniform image2D forcing;

// Evaluate from the outside in to avoid cancellation at the footprint edge.
float feather(float t) {
    t = clamp(t, 0.0, 1.0);
    return t * t * t * (10.0 + t * (-15.0 + 6.0 * t));
}

void main() {
    ivec2 p = ivec2(gl_GlobalInvocationID.xy);
    int grid = params.OpAndGrid.y;
    if (any(greaterThanEqual(p, ivec2(grid)))) return;

    vec4 geo = imageLoad(in_geo, p);
    vec4 env = imageLoad(in_env_mod, p);
    vec4 brush = params.BrushPosAndRadius;
    vec2 offset = ((vec2(p) + 0.5) / float(grid) - brush.xy) / brush.z;
    float r = length(offset);
    if (r < 1.0) {
        int op = params.OpAndGrid.x;
        bool reverse = params.OpAndGrid.z != 0;
        vec2 dir = params.DragAndStrength.xy;
        float strength = params.DragAndStrength.z;
        vec3 limits = params.ExtraToolParams.xyz;
        float skirt = feather((1.0 - r) / 0.55);
        float weight = pow(1.0 - r * r, brush.w) * skirt;
        float amount = strength * weight;
        // Reworking the ground also removes engineered retention.
        if (op == 0 || op == 1 || op == 4 || op == 5) {
            vec4 local = imageLoad(forcing, p);
            local.b *= exp(-amount);
            imageStore(forcing, p, local);
        }
        if (op == 0) {
            // Fold across the stroke, keeping the ridge long along its axis.
            float across = dot(offset, vec2(-dir.y, dir.x));
            float lift = amount * exp(-5.0 * across * across);
            geo.r = clamp(geo.r + (reverse ? -lift : lift), limits.y, limits.z);
            geo.b = mix(geo.b, reverse ? 0.35 : 0.78, 1.0 - exp(-0.035 * lift));
        } else if (op == 1) {
            float debris = min(max(0.0, geo.r - limits.y), amount);
            geo.r -= debris;
            geo.g += debris;
            geo.b = mix(geo.b, 0.18, 1.0 - exp(-amount));
            env.a = max(env.a, skirt);
        } else if (op == 2) {
            env.gb = mix(env.gb, reverse ? vec2(0.0) : 4.0 * dir, 1.0 - exp(-2.2 * amount));
        } else if (op == 3) {
            env.r = reverse ? max(0.0, env.r - amount) : clamp(env.r + amount, 0.0, 20.0);
        } else if (op >= 6) {
            vec4 local = imageLoad(forcing, p);
            float blend = 1.0 - exp(-amount);
            if (op == 6 || op == 7) {
                // A passing front displaces subsiding air and vice versa.
                vec2 target = op == 6 ? vec2(1, 0) : vec2(0, 1);
                local.rg = mix(local.rg, reverse ? vec2(0) : target, blend);
            } else if (op == 8) {
                // Cut/fill the topsoil to half-metre benches; leave bedrock intact.
                float surface = geo.r + geo.g;
                float bench = round(surface * 2.0) * 0.5;
                geo.g = mix(geo.g, max(0.0, bench - geo.r), blend);
                local.b = mix(local.b, 1.0, blend);
            }
            imageStore(forcing, p, local);
        } else if (op == 4 || op == 5) {
            if (op == 5 || reverse) {
                // Spend the stroke on soil first. Never lift an already deeper seabed.
                float strip = min(geo.g, amount);
                geo.g -= strip;
                float floor_h = max(limits.y, limits.x - 2.5);
                geo.r -= min(max(0.0, geo.r - floor_h), 0.12 * (amount - strip));
                geo.b = mix(geo.b, 0.15, 1.0 - exp(-strip));
            } else {
                float h = geo.r + geo.g + 0.35 * geo.a;
                float depth = imageLoad(in_water, p).r;
                // Bound freeboard even if water has not yet drained during paused edits.
                // A gently crowned top sheds rain instead of retaining a saline film.
                // Inland dikes need a local datum above sea level. Anchor it to
                // rock so repeated stamps cannot ratchet their own height cap.
                float datum = max(limits.x, geo.r - 1.5);
                float crest = datum + 1.6 + clamp(h + depth - datum, 0.0, 2.6) - 0.6 * r * r;
                // Overlapping stamps must also lower the target on the flanks. A rate
                // falloff alone eventually brings every point up to the full crest.
                crest = mix(datum - depth, crest, feather((1.0 - r) / 0.85));
                if (h < crest && depth < 8.0) {
                    // Feather the height cap too, so a strong stamp cannot flatten the bank.
                    float fill = min(crest - h, strength) * skirt * feather((8.0 - depth) / 2.0);
                    geo.g += fill;
                    geo.b = mix(geo.b, params.DragAndStrength.w, min(1.0, 4.0 * fill));
                }
            }
        }
    }
    // Every invocation copies untouched channels into the opposite pair too.
    imageStore(out_geo, p, geo);
    imageStore(out_env_mod, p, env);
}
