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
} params;

layout(rgba32f, set = 0, binding = 1) uniform readonly image2D in_geo;
layout(rgba32f, set = 0, binding = 2) uniform readonly image2D in_water;
layout(rgba32f, set = 0, binding = 3) uniform readonly image2D in_flux;
layout(rgba32f, set = 0, binding = 4) uniform readonly image2D in_climate;
layout(rgba32f, set = 0, binding = 5) uniform writeonly image2D out_geo;
layout(rgba32f, set = 0, binding = 6) uniform writeonly image2D out_water;
layout(rgba32f, set = 0, binding = 7) uniform writeonly image2D out_flux;
layout(rgba32f, set = 0, binding = 8) uniform writeonly image2D out_climate;

void main() {
    ivec2 p = ivec2(gl_GlobalInvocationID.xy);
    if (any(greaterThanEqual(p, ivec2(params.GridAndTick.x)))) return;

    vec4 geo = imageLoad(in_geo, p);
    vec4 water = imageLoad(in_water, p);
    vec4 flux = imageLoad(in_flux, p);
    vec4 climate = imageLoad(in_climate, p);
    geo.ga = max(geo.ga, vec2(0.0));
    geo.b = clamp(geo.b, 0.0, 1.0);
    water.rg = max(water.rg, vec2(0.0)); // Velocities remain signed.
    climate.ga = clamp(climate.ga, 0.0, 1.0);
    precise float h = geo.r + geo.g + 0.35 * geo.a;
    precise float temperature = params.ClimateParamsA.x - params.ClimateParamsA.y * max(0.0, h - params.TimeAndScale.w);
    climate.r = temperature;

    imageStore(out_geo, p, geo);
    imageStore(out_water, p, water);
    imageStore(out_flux, p, max(flux, vec4(0.0)));
    imageStore(out_climate, p, climate);
}
