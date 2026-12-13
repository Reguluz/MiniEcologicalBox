#[compute]
#version 450

layout(local_size_x = 16, local_size_y = 16, local_size_z = 1) in;

layout(std140, set = 0, binding = 0) uniform SimParamsBlock {
    ivec4 GridAndTick;
    vec4 TimeAndScale;
    vec4 ClimateParamsA;
    vec4 ClimateParamsB;
    vec4 WaterParams;
    vec4 ErosionAndSoilParams;
    vec4 ExtraPhysicsParams;
} params;

layout(rgba32f, set = 0, binding = 1) uniform readonly image2D in_geo;
layout(rgba32f, set = 0, binding = 2) uniform readonly image2D in_water;
layout(rgba32f, set = 0, binding = 3) uniform readonly image2D in_env_mod;
layout(rgba32f, set = 0, binding = 4) uniform writeonly image2D out_geo;
layout(rgba32f, set = 0, binding = 5) uniform writeonly image2D out_water;
layout(rgba32f, set = 0, binding = 6) uniform writeonly image2D out_env_mod;
layout(rgba32f, set = 0, binding = 7) uniform readonly image2D forcing;

const ivec2 offsets[8] = ivec2[](
    ivec2(-1, 0), ivec2(1, 0), ivec2(0, -1), ivec2(0, 1),
    ivec2(-1, -1), ivec2(1, -1), ivec2(-1, 1), ivec2(1, 1));

float height(vec4 g) {
    return g.r + g.g + 0.35 * g.a;
}

// At 20 Hz and 0.5 m spacing the maximum displacement is 0.6 cells per axis. Keep the
// backtrace within the one-ring stencil even for custom clock settings.
vec2 departure(ivec2 p) {
    vec2 v = imageLoad(in_water, p).ba;
    vec2 step_cells = v * params.TimeAndScale.x / max(params.WaterParams.z, 1e-5);
    return clamp(vec2(p) - clamp(step_cells, vec2(-0.9), vec2(0.9)),
                 vec2(0.0), vec2(params.GridAndTick.x - 1));
}

// Normalize each donor's bilinear weights across all receivers. Otherwise
// converging/diverging flow can create or destroy suspended material.
float donor(ivec2 p) {
    float weights = 0.0;
    for (int y = -1; y <= 1; ++y) {
        for (int x = -1; x <= 1; ++x) {
            ivec2 q = p + ivec2(x, y);
            if (any(lessThan(q, ivec2(0))) || any(greaterThanEqual(q, ivec2(params.GridAndTick.x)))) continue;
            vec2 w = max(vec2(0.0), 1.0 - abs(departure(q) - vec2(p)));
            weights += w.x * w.y;
        }
    }
    return imageLoad(in_water, p).g / max(weights, 1e-5);
}

float advect(ivec2 p) {
    vec2 source = departure(p);
    ivec2 lo = ivec2(floor(source));
    ivec2 hi = ivec2(ceil(source));
    vec2 t = fract(source);
    return mix(mix(donor(lo), donor(ivec2(hi.x, lo.y)), t.x),
               mix(donor(ivec2(lo.x, hi.y)), donor(hi), t.x), t.y);
}

// Both ends evaluate this same directed transfer from immutable input.
// Eight edges can spend at most two thirds of either donor budget.
vec2 slide(vec4 from, vec4 to, float quake, float edge_len_cells, float wet) {
    float edge_m = edge_len_cells * params.WaterParams.z;
    float hardness = 0.5 * (from.b + to.b);
    float sediment_limit = params.ExtraPhysicsParams.x * edge_m * (1.0 + 0.85 * hardness)
                         * (1.0 - 0.55 * quake) * (1.0 - 0.12 * wet);
    float bedrock_limit = params.ExtraPhysicsParams.y * edge_m * (1.0 - 0.45 * quake);
    float drop = max(0.0, height(from) - height(to));
    float rock_excess = max(0.0, from.r - to.r - bedrock_limit);
    // Subcritical wet sand creeps downhill within the same symmetric edge budget.
    float creep = 0.010 * params.TimeAndScale.x * wet * min(drop, sediment_limit);
    float soil = min(from.g / 12.0, (0.125 * max(0.0, drop - sediment_limit) + creep) / edge_len_cells);
    float rock = min(max(0.0, from.r + 20.0) / 12.0, 0.15 * rock_excess / edge_len_cells);
    return vec2(soil, rock);
}

// Reserve room for all eight incoming edges without clipping mass at the receiver.
float snow_slide(vec4 from, vec4 to, float edge_dist_meters) {
    float snow_limit = 0.50 * edge_dist_meters;
    float drop = (from.r + from.g + from.a) - (to.r + to.g + to.a);
    float budget = min(max(0.0, from.a - 0.52) / 12.0, max(0.0, 3.5 - to.a) / 8.0);
    return min(budget, 0.10 * max(0.0, drop - snow_limit));
}

void main() {
    ivec2 p = ivec2(gl_GlobalInvocationID.xy);
    if (any(greaterThanEqual(p, ivec2(params.GridAndTick.x)))) return;
    vec4 g = imageLoad(in_geo, p);
    vec4 water = imageLoad(in_water, p);
    vec4 env = imageLoad(in_env_mod, p);
    float dt = params.TimeAndScale.x;
    vec4 coeff = params.ErosionAndSoilParams;
    float suspended = advect(p);

    vec4 elevations = vec4(height(g));
    vec2 loss = vec2(0.0);
    float gain = 0.0;
    float snow_delta = 0.0;
    for (int i = 0; i < 8; ++i) {
        ivec2 q = p + offsets[i];
        // Clamping diagonals would count some boundary edges twice.
        if (any(lessThan(q, ivec2(0))) || any(greaterThanEqual(q, ivec2(params.GridAndTick.x)))) continue;
        vec4 neighbor = imageLoad(in_geo, q);
        if (i < 4) elevations[i] = height(neighbor);
        float distance_cells = i < 4 ? 1.0 : sqrt(2.0);
        float edge_m = distance_cells * params.WaterParams.z;
        snow_delta += snow_slide(neighbor, g, edge_m) - snow_slide(g, neighbor, edge_m);
        // A transient rain film should not destabilize a whole hillside.
        float wet = smoothstep(0.02, 0.15, max(water.r, imageLoad(in_water, q).r));
        float quake = clamp(max(env.a, imageLoad(in_env_mod, q).a), 0.0, 1.0);
        loss += slide(g, neighbor, quake, distance_cells, wet);
        vec2 incoming = slide(neighbor, g, quake, distance_cells, wet);
        gain += incoming.x + incoming.y;
    }
    // Apply the edge budget before hydraulic exchange to avoid spending soil twice.
    g.r = max(-20.0, g.r - loss.y);
    g.g = max(0.0, g.g - loss.x + gain);
    g.a += snow_delta;

    vec2 gradient = (elevations.ga - elevations.rb) / max(2.0 * params.WaterParams.z, 1e-5);
    float slope = length(gradient);
    float sin_alpha = slope * inversesqrt(1.0 + slope * slope);
    float capacity = coeff.x * max(0.05, sin_alpha) * length(water.ba) * min(1.0, water.r / 0.15);
    // Concentrated flow carries loose overflow debris through the crest
    // even where the local bed is nearly level. Compacted dikes resist scour.
    float jet = smoothstep(0.25, 1.6, length(water.ba)) * smoothstep(0.005, 0.05, water.r);
    float scour = jet * (1.0 - smoothstep(0.25, 0.8, g.b));
    capacity = max(capacity, coeff.x * 0.6 * scour);
    capacity *= 1.0 - 0.85 * imageLoad(forcing, p).b;
    if (capacity > suspended) {
        float demand = coeff.y * (1.0 - 0.85 * g.b) * (capacity - suspended) * dt;
        float soil = min(g.g, demand * (1.0 + 4.0 * scour));
        float rock = min(g.r + 20.0, 0.006 * max(0.0, demand - soil));
        g.g -= soil;
        g.r -= rock;
        suspended += soil + rock;
    } else {
        float deposit = min(suspended, coeff.z * (suspended - capacity) * dt);
        g.g += deposit;
        g.b = mix(g.b, 0.15, deposit / max(g.g, 1e-5));
        suspended -= deposit;
    }

    water.g = suspended;
    env.gb *= exp(-0.028 * dt);
    env.a = max(0.0, env.a - 0.65 * dt);
    imageStore(out_geo, p, g);
    imageStore(out_water, p, water);
    imageStore(out_env_mod, p, env);
}
