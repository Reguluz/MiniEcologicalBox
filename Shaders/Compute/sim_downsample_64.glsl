#[compute]
#version 450

layout(local_size_x = 8, local_size_y = 8, local_size_z = 1) in;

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
layout(rgba32f, set = 0, binding = 4) uniform writeonly image2D out_summary_a;
layout(rgba32f, set = 0, binding = 5) uniform writeonly image2D out_summary_b;
layout(rgba32f, set = 0, binding = 6) uniform readonly image2D in_weather;
layout(rgba32f, set = 0, binding = 7) uniform writeonly image2D out_weather;

layout(rgba32f, set = 0, binding = 8) uniform readonly image2D in_offsets;
layout(rgba32f, set = 0, binding = 9) uniform writeonly image2D out_offsets;
layout(rgba32f, set = 0, binding = 10) uniform readonly image2D in_current;

float surface_height(vec4 geo) {
    return geo.r + geo.g + 0.35 * geo.a;
}

float height_at(ivec2 p) {
    return surface_height(imageLoad(in_geo, clamp(p, ivec2(0), ivec2(params.GridAndTick.x - 1))));
}

float slope_degrees(ivec2 p) {
    ivec2 dx = ivec2(1, 0);
    ivec2 dy = ivec2(0, 1);
    vec2 difference = vec2(height_at(p + dx) - height_at(p - dx),
                           height_at(p + dy) - height_at(p - dy));
    return degrees(atan(length(difference) / max(2.0 * params.WaterParams.z, 1e-5)));
}

void main() {
    ivec2 cell = ivec2(gl_GlobalInvocationID.xy);
    int grid = params.GridAndTick.x;
    int resolution = params.GridAndTick.y;
    if (any(greaterThanEqual(cell, ivec2(resolution)))) return;

    // Integer endpoints also cover every source texel for non-divisible resolutions.
    ivec2 start = cell * grid / resolution;
    ivec2 end = (cell + 1) * grid / resolution;
    vec4 a = vec4(0.0);
    vec4 b = vec4(0.0);
    vec4 offsets = vec4(0.0);
    vec4 weather = vec4(0.0);
    vec3 strongest = vec3(0.0);
    float peak = -1e20;
    for (int y = start.y; y < end.y; ++y) {
        for (int x = start.x; x < end.x; ++x) {
            ivec2 p = ivec2(x, y);
            vec4 geo = imageLoad(in_geo, p);
            vec4 climate = imageLoad(in_climate, p);
            vec4 water = imageLoad(in_water, p);
            float ground = surface_height(geo);
            peak = max(peak, ground + water.r);
            if (ground < params.TimeAndScale.w && water.r >= 0.08) {
                vec3 flow = imageLoad(in_current, p).xyz;
                // The sign encodes water temperature, never travel direction.
                if (abs(flow.z) > strongest.z && dot(flow.xy,flow.xy) > 0.5)
                    strongest = vec3(flow.xy, abs(flow.z));
            }
            a += vec4(ground, geo.g, water.r, slope_degrees(p));
            offsets += imageLoad(in_offsets, p);
            // Only the CPU summary reuses the tide slot. Ignore fast rain
            // films and average the speed of moving water, not its direction.
            weather += vec4(length(water.ba) * smoothstep(0.035, 0.12, water.r),
                            imageLoad(in_weather, p).gba);
            b += vec4(climate.r, climate.g, climate.a, geo.a);
        }
    }
    float count = max(1.0, float((end.x - start.x) * (end.y - start.y)));
    imageStore(out_summary_a, cell, a / count);
    imageStore(out_summary_b, cell, b / count);
    imageStore(out_offsets, cell, offsets / count);
    // Append extrema below the averages in the existing summary readback.
    imageStore(out_offsets, cell + ivec2(0, resolution), vec4(strongest, peak));
    imageStore(out_weather, cell, weather / count);
}
