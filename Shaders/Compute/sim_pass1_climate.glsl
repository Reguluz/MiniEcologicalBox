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
    vec4 AlpineParams; // frost, drainage, foehn, freezing point
} params;

layout(rgba32f, set = 0, binding = 1) uniform readonly image2D in_geo;
layout(rgba32f, set = 0, binding = 2) uniform readonly image2D in_water;
layout(rgba32f, set = 0, binding = 3) uniform readonly image2D in_climate;
layout(rgba32f, set = 0, binding = 4) uniform readonly image2D in_env_mod;
layout(rgba32f, set = 0, binding = 5) uniform writeonly image2D out_geo;
layout(rgba32f, set = 0, binding = 6) uniform writeonly image2D out_water;
layout(rgba32f, set = 0, binding = 7) uniform writeonly image2D out_climate;
layout(rgba32f, set = 0, binding = 8) uniform readonly image2D in_weather;
layout(rgba32f, set = 0, binding = 9) uniform image2D reservoir;
layout(rgba32f, set = 0, binding = 10) uniform readonly image2D forcing;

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
    bool closed = params.GridAndTick.z == 1;
    // The blue flag distinguishes the first sealed tick from a dry cell.
    // This pass accesses only its own store, so no neighbours race this write.
    vec4 store = imageLoad(reservoir, p);
    if (!closed || store.b == 0.0)
        store = vec4(0.0, climate.a * (water.r + 0.060 * climate.g), closed ? 1.0 : 0.0, 0.0);
    vec4 a = params.ClimateParamsA;
    vec4 b = params.ClimateParamsB;
    float dt = params.TimeAndScale.x;
    float sea = params.TimeAndScale.w;
    vec2 wind = b.x * a.zw + env.gb;
    float speed = length(wind);
    vec2 dir = wind / max(speed, 1e-5);
    float heat = clamp(env.r, 0.0, 20.0);
    float temp = clamp(a.x + heat - a.y * max(0.0, height_at(p) - sea), -25.0, 45.0);

    vec4 alpine = params.AlpineParams;
    float gale = smoothstep(1.25, 4.0, speed);
    float vapor = 0.72;
    float crest = sea;
    float previous = sea;
    float step_cells = 8.0 / max(params.WaterParams.z, 0.1);
    for (int k = 8; k > 0 && speed > 1e-5; --k) {
        ivec2 q = inside(p - ivec2(round(dir * (step_cells * float(k)))));
        float h = height_at(q);
        if (imageLoad(in_water, q).r > 0.05) vapor = min(1.0, vapor + 0.14);
        crest = max(crest, h);
        vapor = max(0.06, vapor - (0.018 + 0.024 * gale) * max(0.0, h - max(previous, sea)));
        previous = h;
    }

    vec2 grad = vec2(height_at(p + ivec2(1, 0)) - height_at(p - ivec2(1, 0)),
                     height_at(p + ivec2(0, 1)) - height_at(p - ivec2(0, 1)))
              / max(2.0 * params.WaterParams.z, 1e-5);
    float lift = dot(dir, grad);
    float descent = smoothstep(0.0, 9.0, crest - height_at(p));
    float lee = gale * descent * (1.0 - smoothstep(-0.26, 0.05, lift));
    float rising = gale * smoothstep(0.0, 0.32, lift);
    temp = clamp(temp + alpine.z * lee - 1.8 * rising, -25.0, 45.0);
    vapor *= 1.0 - 0.85 * lee;
    float rain = b.z * (0.35 + 0.65 * vapor) * (1.0 - 0.85 * lee)
               + b.y * min(speed, 5.0) * vapor * clamp(lift, 0.0, 1.6) * (1.0 + 0.55 * rising);
    // Frontal ascent supplies condensate even on a flat plain. High pressure
    // suppresses cloud and increases evaporative demand on exposed ground.
    vec3 local = imageLoad(forcing, p).rgb;
    rain = (rain + 0.0055 * local.r * (0.7 + 0.3 * vapor)) * (1.0 - 0.995 * local.g);
    // Basal drainage bypasses surface soil. Pay it from the snow budget,
    // including fresh snowfall that no longer fits on the stable cap.
    if (closed) {
        rain = min(rain, store.r / dt);
        store.r = max(0.0, store.r - rain * dt);
    }
    float runoff = 0.0;
    float precipitation = 0.0;
    if (temp <= alpine.w) {
        // Bonded rime collects rapidly. Sustained supply drains through the
        // mature pack, strongest along steep headwalls.
        float ridge = smoothstep(4.0, 12.0, height_at(p) - sea);
        float frost = min(max(0.0, 0.52 - geo.a), alpine.x * dt) * ridge;
        float feed = alpine.y * ridge * (1.0 + 12.0 * smoothstep(0.85, 1.55, length(grad)));
        if (closed) {
            frost = min(frost, store.r);
            store.r -= frost;
            feed = min(feed, store.r / dt);
            store.r = max(0.0, store.r - feed * dt);
        }
        float pack = geo.a + frost + (rain + feed) * dt;
        float basal = (smoothstep(0.02, 0.15, geo.a) * feed
                     + smoothstep(0.45, 0.55, geo.a) * (0.00035 + 0.65 * rain)) * dt;
        geo.a = clamp(pack - basal, 0.0, 3.5);
        runoff = pack - geo.a;
    } else {
        float melt = min(geo.a, b.w * max(0.0, temp - 2.0) * dt);
        geo.a -= melt;
        precipitation = rain * dt + melt;
    }

    // Protect concentrated runoff and its advancing shoreline. Otherwise
    // every newly wetted rim cell can drain the lake before it overtops.
    float pool = water.r;
    pool = max(pool, imageLoad(in_water, inside(p + ivec2(1, 0))).r);
    pool = max(pool, imageLoad(in_water, inside(p - ivec2(1, 0))).r);
    pool = max(pool, imageLoad(in_water, inside(p + ivec2(0, 1))).r);
    pool = max(pool, imageLoad(in_water, inside(p - ivec2(0, 1))).r);
    float exposed = 1.0 - smoothstep(0.004, 0.02, pool);
    // Fresh rain and thin films still recharge unsaturated soil.
    float available = precipitation + water.r * exposed;
    const float soil_capacity = 0.060; // metres of water at saturation
    float pore_space = (1.0 - climate.g) * soil_capacity;
    float permeability = mix(1.0 - geo.b, 1.6, local.b);
    float infiltration = min(available, pore_space * min(1.0, params.ErosionAndSoilParams.w * permeability * dt));
    available -= infiltration;
    climate.g = min(1.0, climate.g + infiltration / soil_capacity);

    // Convert the fractional drying rate to metres using a 15 mm active layer.
    // Spend the potential loss once, on standing water then on moist soil.
    float evaporation = 0.015 * params.ExtraPhysicsParams.z * max(0.0, temp)
                      * (1.0 + 0.35 * speed) * (1.0 + 2.8 * lee - 0.58 * rising) * dt * exposed;
    evaporation *= (1.0 + 1.8 * local.g) * (1.0 - 0.68 * local.b);
    float evaporated = min(available, evaporation);
    float old_moisture = climate.g;
    climate.g *= max(0.0, 1.0 - (evaporation - evaporated) / soil_capacity);
    float spring = 0.004 * smoothstep(1.0, 12.0, heat);
    if (closed) {
        store.r += evaporated + soil_capacity * (old_moisture - climate.g);
        spring = min(spring, store.r / dt);
        store.r = max(0.0, store.r - spring * dt);
    }
    water.r = water.r * (1.0 - exposed) + (available - evaporated) + runoff + spring * dt;

    // A cut-off tidal flat drains through its alluvium, leaving a shallow
    // marsh. Never apply this sink to a valley reservoir or the closed board.
    if (imageLoad(in_weather, p).r < 0.0 && params.GridAndTick.z == 0) {
        float bed = geo.r + geo.g + 0.35 * geo.a;
        float mud = smoothstep(0.08, 0.45, geo.g) * (1.0 - smoothstep(2.0, 3.5, sea - bed));
        float residual = max(0.16, sea - 0.85 - bed);
        float drain = min(max(0.0, water.r - residual), 0.105 * mud * dt);
        water.r -= drain;
        climate.g = min(1.0, climate.g + drain / soil_capacity);
    }

    float sublimation = 0.012 * speed * max(0.0, geo.a - 2.2) * dt;
    if (closed) store.r += min(geo.a, sublimation);
    imageStore(reservoir, p, store);
    geo.a = max(0.0, geo.a - sublimation);
    climate.rb = vec2(temp, rain);
    imageStore(out_geo, p, geo);
    imageStore(out_water, p, water);
    imageStore(out_climate, p, climate);
}
