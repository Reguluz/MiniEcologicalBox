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
        float weight = pow(1.0 - r * r, brush.w);
        float amount = strength * weight;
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
            env.a = 1.0;
        } else if (op == 2) {
            env.gb = clamp(env.gb + amount * dir, vec2(-2.5), vec2(2.5));
        } else if (op == 3) {
            env.r = clamp(env.r + (reverse ? amount : -amount), -22.0, 18.0);
        } else if (op == 4) {
            if (reverse) {
                geo.g = max(0.0, geo.g - amount);
                geo.b = mix(geo.b, 0.15, 1.0 - exp(-amount));
            } else {
                float h = geo.r + geo.g + 0.35 * geo.a;
                float depth = imageLoad(in_water, p).r;
                // Bound freeboard even if water has not yet drained during paused edits.
                // A gently crowned top sheds rain instead of retaining a saline film.
                float crest = limits.x + 1.6 + clamp(h + depth - limits.x, 0.0, 2.6) - 0.6 * r * r;
                if (h < crest && depth < 8.0) {
                    float fill = min(crest - h, strength * smoothstep(0.0, 0.55, weight));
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
