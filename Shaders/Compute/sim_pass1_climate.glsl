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
layout(rgba32f, set = 0, binding = 4) uniform readonly image2D in_env_mod;
layout(rgba32f, set = 0, binding = 5) uniform writeonly image2D out_geo;
layout(rgba32f, set = 0, binding = 6) uniform writeonly image2D out_water;
layout(rgba32f, set = 0, binding = 7) uniform writeonly image2D out_climate;

ivec2 inside(ivec2 p) {
    return clamp(p, ivec2(0), ivec2(params.GridAndTick.x - 1));
}

float height_at(ivec2 p) {
    vec4 g = imageLoad(in_geo, inside(p));
    return g.r + g.g + 0.35 * g.a;
}

void main() {
    ivec2 p = ivec2(gl_GlobalInvocationID.xy);
    if (any(greaterThanEqual(p, ivec2(params.GridAndTick.x)))) return;

    vec4 geo = imageLoad(in_geo, p);
    vec4 water = imageLoad(in_water, p);
    vec4 climate = imageLoad(in_climate, p);
    vec4 env = imageLoad(in_env_mod, p);
    vec4 a = params.ClimateParamsA;
    vec4 b = params.ClimateParamsB;
    float dt = params.TimeAndScale.x;
    float sea = params.TimeAndScale.w;
    vec2 wind = b.x * a.zw + env.gb;
    float speed = length(wind);
    vec2 dir = wind / max(speed, 1e-5);
    float temp = clamp(a.x + env.r - a.y * max(0.0, height_at(p) - sea), -25.0, 45.0);

    float vapor = 0.72;
    float previous = sea;
    float step_cells = 8.0 / max(params.WaterParams.z, 0.1);
    for (int k = 8; k > 0 && speed > 1e-5; --k) {
        ivec2 q = inside(p - ivec2(round(dir * (step_cells * float(k)))));
        float h = height_at(q);
        if (imageLoad(in_water, q).r > 0.05) vapor = min(1.0, vapor + 0.14);
        vapor = max(0.08, vapor - 0.018 * max(0.0, h - max(previous, sea)));
        previous = h;
    }

    vec2 grad = vec2(height_at(p + ivec2(1, 0)) - height_at(p - ivec2(1, 0)),
                     height_at(p + ivec2(0, 1)) - height_at(p - ivec2(0, 1)))
              / max(2.0 * params.WaterParams.z, 1e-5);
    float rain = b.z * (0.35 + 0.65 * vapor) + b.y * speed * vapor * max(0.0, dot(dir, grad));
    if (temp <= 1.5) {
        geo.a = min(3.5, geo.a + rain * dt);
    } else {
        float melt = min(geo.a, b.w * max(0.0, temp - 2.0) * dt);
        geo.a -= melt;
        water.r += rain * dt + melt;
    }

    // Only unsaturated, permeable soil can accept runoff. Keep the exchange
    // here while both output fields are writable, before the two pipe steps.
    const float soil_capacity = 0.060; // metres of water at saturation
    float pore_space = (1.0 - climate.g) * soil_capacity;
    float permeability = 1.0 - geo.b;
    float infiltration = min(water.r, pore_space * min(1.0, params.ErosionAndSoilParams.w * permeability * dt));
    water.r -= infiltration;
    climate.g = min(1.0, climate.g + infiltration / soil_capacity);

    // Convert the fractional drying rate to metres using a 15 mm active layer.
    // Spend the potential loss once, on standing water then on moist soil.
    float evaporation = 0.015 * params.ExtraPhysicsParams.z * max(0.0, temp)
                      * (1.0 + 0.35 * speed) * dt;
    float evaporated = min(water.r, evaporation);
    water.r -= evaporated;
    climate.g *= max(0.0, 1.0 - (evaporation - evaporated) / soil_capacity);

    float sublimation = 0.012 * speed * max(0.0, geo.a - 2.2) * dt;
    geo.a = max(0.0, geo.a - sublimation);
    climate.rb = vec2(temp, rain);
    imageStore(out_geo, p, geo);
    imageStore(out_water, p, water);
    imageStore(out_climate, p, climate);
}
