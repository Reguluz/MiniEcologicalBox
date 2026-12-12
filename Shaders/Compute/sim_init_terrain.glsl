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

layout(rgba32f, set = 0, binding = 1) uniform writeonly image2D out_geo;
layout(rgba32f, set = 0, binding = 2) uniform writeonly image2D out_water;
layout(rgba32f, set = 0, binding = 3) uniform writeonly image2D out_flux;
layout(rgba32f, set = 0, binding = 4) uniform writeonly image2D out_climate;

float bell(float x) {
    return exp(-x * x);
}

void main() {
    ivec2 p = ivec2(gl_GlobalInvocationID.xy);
    int grid = params.GridAndTick.x;
    if (any(greaterThanEqual(p, ivec2(grid)))) return;

    vec2 uv = (vec2(p) + 0.5) / float(grid);
    float x = uv.x;
    float y = uv.y;
    float sea = params.TimeAndScale.w;
    float river = 0.51 + 0.062 * sin(10.0 * x) + 0.022 * sin(24.0 * x);
    float distance_to_river = abs(y - river);
    float valley = bell(distance_to_river / (0.06 + 0.05 * x));
    float delta = bell((x - 0.65) / 0.14) * bell(distance_to_river / 0.16);
    float ridge_x = 0.17 + 0.05 * sin(12.0 * y) + 0.018 * sin(31.0 * y);
    float ridge = bell((x - ridge_x) / 0.15) *
        (0.52 + 0.48 * bell((y - 0.22) / 0.14) + 0.37 * bell((y - 0.80) / 0.15));
    float foothills = 1.5 * sin(17.0 * x + 7.0 * y) * sin(16.0 * y) + 0.55 * sin(36.0 * x - 23.0 * y);
    float bay = smoothstep(0.68, 1.0, x + 0.085 * bell((y - 0.55) / 0.24) + 0.03 * sin(16.0 * y));

    float upland = 14.0 - 18.0 * x + 27.0 * ridge + foothills;
    float bedrock = mix(mix(upland, 8.6 - 16.0 * x, valley), -12.0, bay);
    float rock = smoothstep(9.0, 34.0, bedrock);
    float alluvium = max(valley * 0.85, delta);
    float sediment = mix(mix(0.85, 2.6, alluvium), 0.15, rock);
    float hardness = mix(mix(0.37, 0.15, alluvium), 0.75, rock);
    float snow = 1.4 * smoothstep(26.0, 36.0, bedrock + sediment);
    precise float h = bedrock + sediment + 0.35 * snow;

    float stream = (0.15 + 0.4 * smoothstep(0.0, 0.68, x)) *
        (1.0 - smoothstep(0.005, 0.018, distance_to_river)) * smoothstep(sea - 0.5, sea, h);
    float depth = max(stream, sea - h);
    float coast = 1.0 - smoothstep(sea, sea + 3.0, h);
    float moisture = mix(0.32 - 0.18 * rock, 1.0, max(coast, valley));
    float salinity = 1.0 - smoothstep(sea - 3.0, sea + 0.5, h);
    precise float temperature = params.ClimateParamsA.x - params.ClimateParamsA.y * max(0.0, h - sea);

    imageStore(out_geo, p, vec4(bedrock, sediment, hardness, snow));
    imageStore(out_water, p, vec4(depth, 0.0, 0.0, 0.0));
    imageStore(out_flux, p, vec4(0.0));
    imageStore(out_climate, p, vec4(temperature, moisture, params.ClimateParamsB.z, salinity));
}
