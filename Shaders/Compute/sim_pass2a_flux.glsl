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
layout(rgba32f, set = 0, binding = 4) uniform writeonly image2D out_flux;

float level(ivec2 p) {
    vec4 g = imageLoad(in_geo, p);
    return g.r + g.g + 0.35 * g.a + imageLoad(in_water, p).r;
}

void main() {
    ivec2 p = ivec2(gl_GlobalInvocationID.xy);
    int last = params.GridAndTick.x - 1;
    if (any(greaterThan(p, ivec2(last)))) return;

    vec4 pipe = params.WaterParams;
    float dt_sub = 0.5 * params.TimeAndScale.x;
    float cell = max(pipe.z, 1e-5);
    float sea = params.TimeAndScale.w;
    // Open edges see a sea-level reservoir. Inflow is handled by relaxation in 2B.
    vec4 adjacent = vec4(p.x > 0 ? level(p - ivec2(1, 0)) : sea,
                         p.x < last ? level(p + ivec2(1, 0)) : sea,
                         p.y > 0 ? level(p - ivec2(0, 1)) : sea,
                         p.y < last ? level(p + ivec2(0, 1)) : sea);
    vec4 flux = max(vec4(0.0), imageLoad(in_flux, p) * max(0.0, 1.0 - pipe.w * dt_sub)
                  + (dt_sub * pipe.y * pipe.x / cell) * (level(p) - adjacent));
    if (params.GridAndTick.z == 1) {
        if (p.x == 0) flux.r = 0.0;
        if (p.x == last) flux.g = 0.0;
        if (p.y == 0) flux.b = 0.0;
        if (p.y == last) flux.a = 0.0;
    }
    // Limit each face to its wetted cross-section times the 2B velocity cap.
    // Otherwise a thin stream can empty a whole cell in 25 ms (20 m/s).
    float depth = imageLoad(in_water, p).r;
    flux = min(flux, vec4(depth * cell * 6.0));
    float volume = depth * cell * cell;
    float scale = min(1.0, volume / max((dot(flux, vec4(1.0)) + 1e-6) * dt_sub, 1e-5));
    imageStore(out_flux, p, flux * scale);
}
