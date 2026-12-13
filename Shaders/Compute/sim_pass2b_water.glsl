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
layout(rgba32f, set = 0, binding = 3) uniform readonly image2D in_flux;
layout(rgba32f, set = 0, binding = 4) uniform writeonly image2D out_water;
layout(rgba32f, set = 0, binding = 5) uniform readonly image2D in_store;
layout(rgba32f, set = 0, binding = 6) uniform writeonly image2D out_store;
layout(rgba32f, set = 0, binding = 7) uniform readonly image2D in_climate;

float concentration(ivec2 p) {
    float solvent = imageLoad(in_water, p).r + 0.060 * imageLoad(in_climate, p).g;
    return min(1.0, imageLoad(in_store, p).g / max(solvent, 1e-8));
}

void main() {
    ivec2 p = ivec2(gl_GlobalInvocationID.xy);
    int last = params.GridAndTick.x - 1;
    if (any(greaterThan(p, ivec2(last)))) return;

    vec4 water = imageLoad(in_water, p);
    vec4 outgoing = imageLoad(in_flux, p);
    vec4 incoming = vec4(p.x > 0 ? imageLoad(in_flux, p - ivec2(1, 0)).g : 0.0,
                         p.x < last ? imageLoad(in_flux, p + ivec2(1, 0)).r : 0.0,
                         p.y > 0 ? imageLoad(in_flux, p - ivec2(0, 1)).a : 0.0,
                         p.y < last ? imageLoad(in_flux, p + ivec2(0, 1)).b : 0.0);
    vec4 net = incoming - outgoing;
    float cell = max(params.WaterParams.z, 1e-5);
    float dt_sub = 0.5 * params.TimeAndScale.x;
    float depth = max(0.0, water.r + dt_sub * dot(net, vec4(1.0)) / (cell * cell));
    // Resolve the velocity of shallow overtopping jets for erosion, but
    // suppress velocity noise in sub-centimetre rain films.
    float avg = max(0.012, (water.r + depth) * 0.5);
    water.ba = clamp((net.rb - net.ga) / (2.0 * cell * avg), vec2(-6.0), vec2(6.0));

    if (params.GridAndTick.z == 0 && (p.x == 0 || p.y == 0 || p.x == last || p.y == last)) {
        vec4 g = imageLoad(in_geo, p);
        float target = params.TimeAndScale.w - (g.r + g.g + 0.35 * g.a);
        // Two half steps retain the original per-tick reservoir relaxation.
        depth = target > 0.0 ? mix(target, depth, sqrt(0.65)) : depth * sqrt(0.85);
    }
    if (params.GridAndTick.z == 1) {
        // Each face transfers the same quantity that its donor loses. Excess
        // salt stays in dry sediment until water returns.
        vec4 store = imageLoad(in_store, p);
        vec4 source = vec4(concentration(max(p - ivec2(1,0), ivec2(0))),
                           concentration(min(p + ivec2(1,0), ivec2(last))),
                           concentration(max(p - ivec2(0,1), ivec2(0))),
                           concentration(min(p + ivec2(0,1), ivec2(last))));
        float transfer = dot(incoming, source) - dot(outgoing, vec4(concentration(p)));
        store.g = max(0.0, store.g + transfer * dt_sub / (cell * cell));
        imageStore(out_store, p, store);
    }
    water.r = depth;
    imageStore(out_water, p, water);
}
