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
    ivec4 ScenarioParams;
    vec4 LatitudeAndFlow; // degrees, sea-level anomaly limit, current direction XZ
    vec4 CurrentSource;   // centre XZ in metres, radius (0 = boundary), signed strength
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

layout(rgba32f, set = 0, binding = 11) uniform readonly image2D in_current;
layout(rgba32f, set = 0, binding = 12) uniform writeonly image2D out_offsets;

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
    float elevation = max(0.0, height_at(p) - sea);
    float local_flow = imageLoad(in_current, p).b;
    float ocean = local_flow;
    float marine = smoothstep(0.04, 0.35, water.r);
    // Short-range exchange across the shore even in still air. Wind
    // extends the fetch inland. No wet sample means exactly zero current.
    const ivec2 shore[4] = ivec2[](ivec2(-1,0), ivec2(1,0), ivec2(0,-1), ivec2(0,1));
    int coast_step = max(1, int(round(5.0 / max(params.WaterParams.z, 0.1))));
    float fetch = 0.0;
    if (water.r < 0.08) {
        for (int i = 0; i < 4; ++i) {
            ivec2 q = inside(p + shore[i] * coast_step);
            float wet = smoothstep(0.04, 0.35, imageLoad(in_water, q).r);
            fetch = max(fetch, 0.45 * wet);
            float coastal = 0.45 * wet * imageLoad(in_current, q).b;
            if (abs(coastal) > abs(ocean)) ocean = coastal;
        }
    }
    float transport = smoothstep(0.0, 4.0, speed);

    vec4 alpine = params.AlpineParams;
    float gale = smoothstep(1.25, 4.0, speed);
    float vapor = 0.60;
    float crest = sea;
    float previous = sea;
    float step_cells = 12.0 / max(params.WaterParams.z, 0.1);
    for (int k = 8; k > 0 && speed > 1e-5; --k) {
        ivec2 q = inside(p - ivec2(round(dir * (step_cells * float(k)))));
        float h = max(sea, height_at(q));
        float wet = smoothstep(0.04, 0.35, imageLoad(in_water, q).r);
        float stream = imageLoad(in_current, q).b;
        float breeze = wet * transport * (1.0 - 0.08 * float(k));
        fetch = max(fetch, breeze);
        if (abs(stream * breeze) > abs(ocean)) ocean = stream * breeze;
        vapor = min(1.0, vapor + wet * (0.20 + 0.80 * transport) * (0.12 + 0.08 * stream));
        crest = max(crest, h);
        vapor = max(0.06, vapor - (0.018 + 0.024 * gale) * max(0.0, h - max(previous, sea)));
        previous = h;
    }

    vec2 grad = vec2(height_at(p + ivec2(1, 0)) - height_at(p - ivec2(1, 0)),
                     height_at(p + ivec2(0, 1)) - height_at(p - ivec2(0, 1)))
              / max(2.0 * params.WaterParams.z, 1e-5);
    // A single terrace bench can be flat while the air column is still
    // climbing the whole hillside. Resolve ascent over both scales.
    float upstream = height_at(p - ivec2(round(dir * step_cells)));
    float upslope = (elevation - max(0.0, upstream - sea)) / 12.0;
    float lift = mix(dot(dir, grad), upslope, 0.68) * smoothstep(0.0, 0.2, elevation);
    float descent = smoothstep(0.0, 9.0, crest - sea - elevation);
    float lee = gale * descent * (1.0 - smoothstep(-0.26, 0.05, lift));
    float rising = gale * smoothstep(0.0, 0.32, lift);
    // A ridge shields the basin from imported maritime air. Local water
    // still exchanges heat even with calm air or an offshore wind.
    float shelter = 1.0 - 0.85 * descent;
    marine = max(marine, fetch * shelter);
    if (local_flow == 0.0) ocean *= shelter;
    vapor = clamp((vapor + 0.18 * ocean) * (1.0 - 0.85 * lee), 0.03, 1.1);
    float rain = b.z * (0.35 + 0.65 * vapor) * (1.0 - 0.85 * lee)
               + 1.5 * b.y * min(speed, 5.0) * vapor * clamp(lift, 0.0, 1.6) * (1.0 + 0.55 * rising);
    // Frontal ascent supplies condensate even on a flat plain. High pressure
    // suppresses cloud and increases evaporative demand on exposed ground.
    vec3 local = imageLoad(forcing, p).rgb;
    rain = (rain + 0.0055 * local.r * (0.7 + 0.3 * vapor)) * (1.0 - 0.995 * local.g);
    rain *= 1.0 + 0.38 * ocean;
    // Basal drainage bypasses surface soil. Pay it from the snow budget,
    // including fresh snowfall that no longer fits on the stable cap.
    if (closed) {
        rain = min(rain, store.r / dt);
        store.r = max(0.0, store.r - rain * dt);
    }
    // +Z is south. A northbound wind comes from warmer latitudes
    // in the northern hemisphere. Fade the contrast across the equator.
    float hemisphere = clamp(params.LatitudeAndFlow.x / 12.0, -1.0, 1.0);
    float inertia = 1.0 - 0.48 * marine;
    float advection = -5.5 * dir.y * hemisphere * transport * inertia * shelter;
    float current = 4.6 * ocean;
    float sunshine = 4.2 * local.g * inertia;
    // Front shading and latent cooling from rain evaporating into dry air.
    float latent = smoothstep(0.0002, 0.004, rain) * (1.4 - 0.4 * climate.g);
    float cooling = 2.4 * local.r + latent;
    vec3 drivers = vec3(advection, current, sunshine - cooling);
    float anomaly = dot(drivers, vec3(1.0));
    drivers *= min(1.0, params.LatitudeAndFlow.y / max(0.0001, abs(anomaly)));
    // A metre of vertical relief here represents 100 m of atmosphere.
    float terrain = alpine.z * lee - 2.2 * rising - a.y * elevation;
    float air = a.x + dot(drivers, vec3(1.0));
    terrain = clamp(terrain, -25.0 - air, 45.0 - air);
    float temp = min(45.0, air + terrain + heat);
    imageStore(out_offsets, p, vec4(drivers.x, terrain, drivers.y, drivers.z + temp - (air + terrain)));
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
    // Standing water was protected from soil drying above. Exchange
    // only the actual water available and credit the sealed vapour store.
    float sea_loss = min(water.r * (1.0 - exposed), dt * 0.0045 * params.ExtraPhysicsParams.z * max(0.0, temp)
                       * marine * (1.0 + 0.75 * local_flow));
    if (closed) store.r += sea_loss;
    float evaporated = min(available, evaporation);
    float old_moisture = climate.g;
    climate.g *= max(0.0, 1.0 - (evaporation - evaporated) / soil_capacity);
    float spring = 0.004 * smoothstep(1.0, 12.0, heat);
    if (closed) {
        store.r += evaporated + soil_capacity * (old_moisture - climate.g);
        spring = min(spring, store.r / dt);
        store.r = max(0.0, store.r - spring * dt);
    }
    water.r = water.r * (1.0 - exposed) - sea_loss + (available - evaporated) + runoff + spring * dt;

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
