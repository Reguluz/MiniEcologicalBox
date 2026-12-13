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
    vec4 AlpineParams;
} params;

layout(rgba32f, set = 0, binding = 1) uniform readonly image2D in_geo;
layout(rgba32f, set = 0, binding = 2) uniform readonly image2D in_water;
layout(rgba32f, set = 0, binding = 3) uniform readonly image2D in_climate;
layout(rgba32f, set = 0, binding = 4) uniform writeonly image2D out_climate;
layout(rgba32f, set = 0, binding = 5) uniform readonly image2D in_weather;
layout(rgba32f, set = 0, binding = 6) uniform writeonly image2D out_weather;
layout(rgba32f, set = 0, binding = 7) uniform readonly image2D in_env;
layout(rgba32f, set = 0, binding = 8) uniform readonly image2D reservoir;

const ivec2 offsets[4] = ivec2[](ivec2(-1, 0), ivec2(1, 0), ivec2(0, -1), ivec2(0, 1));

// A finite-lived marine signal can travel four wet faces per tick. Check
// every intervening bed so even a one-texel levee breaks the path. An
// isolated loop cannot renew itself. Only the open boundary emits pulses.
float tidal_reach(ivec2 p, bool edge, float h, float depth) {
    float sea = params.TimeAndScale.w;
    if (params.GridAndTick.z != 0 || h >= sea || depth < 0.012) return 0.0;
    int span = max(8, params.GridAndTick.x / 3);
    if (edge) return float(span);
    float reach = 0.0;
    for (int i = 0; i < 4; ++i) {
        for (int j = 1; j <= 4; ++j) {
            ivec2 q = p + offsets[i] * j;
            if (any(lessThan(q, ivec2(0))) || any(greaterThanEqual(q, ivec2(params.GridAndTick.x)))) break;
            vec4 g = imageLoad(in_geo, q);
            if (g.r + g.g + 0.35 * g.a >= sea || imageLoad(in_water, q).r < 0.012) break;
            reach = max(reach, imageLoad(in_weather, q).r - 1.0);
        }
    }
    return reach == 0.0 && params.GridAndTick.w > span ? -1.0 : reach;
}

void main() {
    ivec2 p = ivec2(gl_GlobalInvocationID.xy);
    int last = params.GridAndTick.x - 1;
    if (any(greaterThan(p, ivec2(last)))) return;

    vec4 water = imageLoad(in_water, p);
    vec4 climate = imageLoad(in_climate, p);
    float dt = params.TimeAndScale.x;
    float seep = params.ErosionAndSoilParams.w;
    float moisture_delta = 0.0;
    float salt_delta = 0.0;
    float total_weight = 0.0;
    for (int i = 0; i < 4; ++i) {
        ivec2 q = clamp(p + offsets[i], ivec2(0), ivec2(last));
        vec4 other = imageLoad(in_climate, q);
        vec4 flow = imageLoad(in_water, q);
        moisture_delta += other.g - climate.g;

        // The same wet edge gates both diffusion and upwind freshwater flushing.
        float connected = smoothstep(0.005, 0.05, min(water.r, flow.r));
        vec2 velocity = 0.5 * (water.ba + flow.ba);
        float inflow = max(0.0, -dot(velocity, vec2(offsets[i]))) / max(params.WaterParams.z, 1e-5);
        float weight = connected * (seep + inflow) * dt;
        salt_delta += weight * (other.a - climate.a);
        total_weight += weight;
    }

    // Pass 1 already exchanged water with the soil. Lateral seepage only
    // redistributes that store across the four symmetric edges.
    float moisture = climate.g + 0.25 * min(1.0, seep * dt) * moisture_delta;

    float salt = climate.a + salt_delta / max(1.0, total_weight);
    vec4 g = imageLoad(in_geo, p);
    float h = g.r + g.g + 0.35 * g.a;
    bool edge = p.x == 0 || p.y == 0 || p.x == last || p.y == last;
    float tide = tidal_reach(p, edge, h, water.r);
    bool frozen = climate.r <= params.AlpineParams.w;
    float rain = frozen ? 0.0 : climate.b;
    float snow = frozen ? climate.b : 0.0;
    float speed = length(params.ClimateParamsB.x * params.ClimateParamsA.zw + imageLoad(in_env, p).gb);
    float humidity = max(moisture, smoothstep(0.01, 0.22, water.r));
    float cool = 1.0 - smoothstep(3.0, 20.0, climate.r);
    float coast = 1.0 - smoothstep(0.5, 4.0, abs(h - params.TimeAndScale.w));
    float fog = smoothstep(0.65, 0.98, humidity) * (1.0 - smoothstep(1.5, 5.5, speed))
              * clamp(0.78 * cool + 0.32 * coast + 0.45 * smoothstep(0.001, 0.004, rain), 0.0, 1.0);
    if (params.GridAndTick.z == 1) {
        // No external fog recharge, leaching, tidal wetting or marine salt.
        float solvent = water.r + 0.060 * moisture;
        climate.ga = clamp(vec2(moisture, imageLoad(reservoir, p).g / max(solvent, 1e-8)), 0.0, 1.0);
        imageStore(out_weather, p, vec4(0.0, fog, rain, snow));
        imageStore(out_climate, p, climate);
        return;
    }
    // Condensate recharges the unsaturated fraction without flooding the valley.
    moisture += (1.0 - moisture) * (1.0 - exp(-0.008 * fog * coast * dt));
    imageStore(out_weather, p, vec4(tide, fog, rain, snow));

    // Accelerated exchange in the biologically active mud layer. Rain and
    // freshwater inflow leach salt, an open tide replenishes it. Fast river
    // outlets stay brackish and can support mangroves.
    float mud = smoothstep(0.08, 0.4, g.g);
    float exchange = tide < 0.0 ? 230.0 : (water.r < 0.012 ? 90.0 : 0.45);
    salt *= exp(-exchange * rain * dt * mix(0.35, 1.0, mud));
    if (tide > 0.0) {
        float mouth = smoothstep(0.08, 0.85, length(water.ba));
        float marine = params.ExtraPhysicsParams.w * (1.0 - 0.57 * mouth);
        salt = edge ? params.ExtraPhysicsParams.w : mix(salt, marine, 1.0 - exp(-0.48 * dt));
    }
    if (h < params.TimeAndScale.w && water.r > 0.02)
        moisture += (1.0 - moisture) * (1.0 - exp(-0.24 * mud * dt));

    climate.ga = clamp(vec2(moisture, salt), vec2(0.0), vec2(1.0));
    imageStore(out_climate, p, climate);
}
