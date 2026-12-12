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
layout(rgba32f, set = 0, binding = 3) uniform readonly image2D in_climate;
layout(rgba32f, set = 0, binding = 4) uniform writeonly image2D out_climate;

const ivec2 offsets[4] = ivec2[](ivec2(-1, 0), ivec2(1, 0), ivec2(0, -1), ivec2(0, 1));

void main() {
    ivec2 p = ivec2(gl_GlobalInvocationID.xy);
    int last = params.GridAndTick.x - 1;
    if (any(greaterThan(p, ivec2(last)))) return;

    vec4 water = imageLoad(in_water, p);
    vec4 climate = imageLoad(in_climate, p);
    float dt = params.TimeAndScale.x;
    float seep = params.ErosionAndSoilParams.w;
    float wettest = 0.0;
    float moisture_delta = 0.0;
    float salt_delta = 0.0;
    float total_weight = 0.0;
    for (int i = 0; i < 4; ++i) {
        ivec2 q = clamp(p + offsets[i], ivec2(0), ivec2(last));
        vec4 other = imageLoad(in_climate, q);
        vec4 flow = imageLoad(in_water, q);
        wettest = max(wettest, flow.r);
        moisture_delta += other.g - climate.g;

        // The same wet edge gates both diffusion and upwind freshwater flushing.
        float connected = smoothstep(0.005, 0.05, min(water.r, flow.r));
        vec2 velocity = 0.5 * (water.ba + flow.ba);
        float inflow = max(0.0, -dot(velocity, vec2(offsets[i]))) / max(params.WaterParams.z, 1e-5);
        float weight = connected * (seep + inflow) * dt;
        salt_delta += weight * (other.a - climate.a);
        total_weight += weight;
    }

    float moisture = climate.g;
    if (water.r > 0.02) moisture = mix(moisture, 1.0, min(1.0, 5.0 * dt));
    moisture += 1.8 * climate.b * dt;
    if (wettest > 0.02) moisture += max(0.0, 0.85 - moisture) * seep * dt;
    moisture += 0.25 * seep * dt * moisture_delta;
    moisture -= params.ExtraPhysicsParams.z * max(0.0, climate.r) * (1.0 + 0.35 * params.ClimateParamsB.x) * dt;

    float salt = climate.a + salt_delta / max(1.0, total_weight);
    salt *= exp(-0.45 * climate.b * dt);
    vec4 g = imageLoad(in_geo, p);
    float h = g.r + g.g + 0.35 * g.a;
    bool edge = p.x == 0 || p.y == 0 || p.x == last || p.y == last;
    if (params.GridAndTick.z == 0 && edge && h < params.TimeAndScale.w && water.r > 0.02)
        salt = params.ExtraPhysicsParams.w;

    climate.ga = clamp(vec2(moisture, salt), vec2(0.0), vec2(1.0));
    imageStore(out_climate, p, climate);
}
