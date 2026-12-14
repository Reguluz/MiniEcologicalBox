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
    ivec4 ScenarioParams;
} params;

layout(rgba32f, set = 0, binding = 1) uniform writeonly image2D out_geo;
layout(rgba32f, set = 0, binding = 2) uniform writeonly image2D out_water;
layout(rgba32f, set = 0, binding = 3) uniform writeonly image2D out_flux;
layout(rgba32f, set = 0, binding = 4) uniform writeonly image2D out_climate;
layout(rgba32f, set = 0, binding = 5) uniform writeonly image2D out_env_mod;

float bell(float x) {
    return exp(-x * x);
}

// Stable lattice values in continuous, centred map coordinates. Changing
// the number of samples does not move ridges or reseed the coastline.
layout(r16f, set=0, binding=6) uniform readonly image2D master;

float masterHeight(vec2 metres) {
    vec2 pos = metres*0.5+4095.5;
    ivec2 p = ivec2(pos);
    vec2 t = fract(pos);
    return mix(mix(imageLoad(master,p).r,imageLoad(master,p+ivec2(1,0)).r,t.x),
               mix(imageLoad(master,p+ivec2(0,1)).r,imageLoad(master,p+1).r,t.x),t.y);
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
    // A lower, broader shoulder carries the spurs out towards the coast.
    float crest = bell((x - ridge_x) / 0.135);
    float shoulder = bell((x - ridge_x - 0.065) / 0.225);
    float ridge = (0.63 * crest + 0.37 * shoulder) *
        (0.52 + 0.48 * bell((y - 0.22) / 0.14) + 0.37 * bell((y - 0.80) / 0.15));
    float foothills = 1.5 * sin(17.0 * x + 7.0 * y) * sin(16.0 * y) + 0.55 * sin(36.0 * x - 23.0 * y);
    float bay = smoothstep(0.68, 1.0, x + 0.085 * bell((y - 0.55) / 0.24) + 0.03 * sin(16.0 * y));

    // Spur ridges concentrate sheet runoff into tributaries below the snow line.
    float spurs = sin(38.0 * y + 7.0 * x + 0.9 * sin(20.0 * x + 12.0 * y)) +
        0.55 * sin(63.0 * y - 16.0 * x + sin(26.0 * x));
    float upland = 14.0 - 18.0 * x + 27.0 * ridge + foothills +
        2.65 * spurs * smoothstep(0.10, 0.32, x) * (1.0 - smoothstep(0.48, 0.7, x));
    float bedrock = mix(mix(upland, 8.6 - 16.0 * x, valley), -12.0, bay);
    float rock = smoothstep(9.0, 34.0, bedrock);
    float alluvium = max(valley * 0.85, delta);
    float sediment = mix(mix(0.85, 2.6, alluvium), 0.15, rock);
    float hardness = mix(mix(0.37, 0.15, alluvium), 0.75, rock);

    // Uneven colluvial fans on the windward face and the upper valley walls.
    float slope = smoothstep(-0.03, 0.055, x - ridge_x) * smoothstep(5.0, 15.0, bedrock);
    float headwaters = (1.0 - smoothstep(0.31, 0.50, x)) * bell(distance_to_river / 0.14);
    float loose = max(slope, headwaters) * (1.0 - smoothstep(27.0, 35.0, bedrock));
    float flutes = sin(85.0 * y + 17.0 * x + 1.6 * sin(26.0 * x + 21.0 * y));
    float scarp = smoothstep(-0.85, 0.85, flutes + 0.6 * sin(59.0 * x - 45.0 * y) + 0.6 * sin(45.0 * y));
    sediment = mix(sediment, 1.0 + 1.4 * scarp, loose);
    hardness = mix(hardness, 0.16, loose);

    // A scoured channel opens onto a broad shallow alluvial fan. Its central
    // shoal splits the initial spring freshet into two distributaries.
    float reach = smoothstep(0.20, 0.43, x) * (1.0 - smoothstep(0.68, 0.78, x));
    float fan = smoothstep(0.52, 0.67, x);
    float width = 0.027 + 0.063 * fan;
    float channel = 1.0 - smoothstep(width * 0.55, width * 1.6, distance_to_river);
    float shelf = 1.0 - smoothstep(0.08, 0.22, distance_to_river);
    vec2 shoal = vec2((x - 0.655) / 0.057, (y - river + 0.008 * sin(56.0 * x)) / 0.059);
    float bar = bell(shoal.x * shoal.x) * bell(shoal.y * shoal.y);
    float thalweg = bell(distance_to_river / 0.016) * (1.0 - fan);
    bedrock += reach * (2.35 * shelf - 3.15 * channel - 0.85 * thalweg);
    bedrock = mix(bedrock, 2.75 - 9.0 * (x - 0.65) - sediment, bar);
    // Start the snow fringe near the melt isotherm to avoid a board-wide
    // melt pulse on warm lower slopes during the first few seconds.
    float snow = 2.65 * smoothstep(24.25, 36.0, bedrock + sediment);
    precise float h = bedrock + sediment + 0.35 * snow;

    float stream = (0.65 + 1.3 * reach) * (1.0 - smoothstep(0.004, 0.018, distance_to_river));
    float flood_level = 12.0 - 15.0 * x + 1.45 * bell((x - 0.655) / 0.055);
    float flood = (1.0 - smoothstep(0.050, 0.11, distance_to_river)) * max(0.0, flood_level - h);
    float depth = max(mix(stream, flood, smoothstep(0.25, 0.46, x)), sea - h);

    // The initial receding spring flood carries a pulse of fine sediment.
    float load = 0.65 * smoothstep(0.525, 0.615, x) * (1.0 - smoothstep(0.665, 0.705, x)) *
        smoothstep(0.05, 0.75, depth) * (1.0 - smoothstep(0.046, 0.072, distance_to_river));
    float coast = 1.0 - smoothstep(sea, sea + 3.0, h);
    float moisture = mix(0.32 - 0.18 * rock, 1.0, max(coast, valley));
    float salinity = params.ExtraPhysicsParams.w * (1.0 - smoothstep(sea - 3.0, sea + 0.5, h));
    int preset = params.ScenarioParams.x;
    if (preset != 0) {
        // Coordinates of the physical 256 m basin. Author the bed surface first
        // so sediment variation cannot accidentally breach a tidal divide.
        float wave = 0.52 * foothills + 0.38 * spurs;
        float z = y - 0.5;
        snow = 0.0;
        load = 0.0;
        salinity = 0.0;
        depth = 0.0;
        if (preset == 7) {
            vec2 m = (uv-0.5)*params.TimeAndScale.z;
            h = masterHeight(m)-sea;
            float crags = smoothstep(6.0, 29.0, h);
            float hollow = (masterHeight(m+vec2(18,0))+masterHeight(m-vec2(18,0))
                          + masterHeight(m+vec2(0,18))+masterHeight(m-vec2(0,18)))*0.25-h-sea;
            float soil = smoothstep(-1.2,1.2,hollow);
            sediment = mix(0.46 + 1.25 * soil, 0.13, crags);
            hardness = mix(0.31, 0.86, crags);
            moisture = mix(0.24 + 0.38 * soil, 1.0, 1.0 - smoothstep(0.0, 4.5, h));
            salinity = params.ExtraPhysicsParams.w * (1.0 - smoothstep(-2.5, 0.3, h));
            float temp = params.ClimateParamsA.x - params.ClimateParamsA.y * h;
            snow = 2.3 * crags * (1.0 - smoothstep(-6.0, 1.5, temp));
        } else if (preset == 1) {
            float inland = 1.0 - smoothstep(0.15, 0.58, x);
            float banks = abs(z + 0.025 * sin(21.0*x));
            float neck = bell((x - 0.68) / 0.072);
            float lagoon = 0.34 * sqrt(max(0.0, 1.0 - pow(abs(x-0.49)/0.24, 2.0)));
            float mouth = 0.078 + 0.41 * smoothstep(0.69, 0.83, x);
            float reach_width = mix(lagoon, mouth, smoothstep(0.57, 0.68, x));
            float tidal = 1.0 - smoothstep(reach_width, reach_width + 0.035, banks);
            tidal *= smoothstep(0.25, 0.33, x);
            float creek = (1.0 - smoothstep(0.013, 0.042, distance_to_river))
                        * (1.0 - smoothstep(0.27, 0.38, x));
            float ground = 0.85 + 1.4 * neck + inland * (2.8 + 7.5 * ridge + 1.15 * wave);
            // Deep enough to leave the channel open before reclamation.
            // Freshly isolated silt drains to a reed marsh; the outer
            // shelf remains below the wading depth until freshened.
            float shoal_bed = mix(-0.99, -0.54, smoothstep(0.68, 0.76, x))
                            + 0.036 * wave - 0.03 * neck;
            h = mix(ground, shoal_bed, tidal);
            h = mix(h, 2.8 - 10.0 * x, creek);
            h = mix(h, -7.5, smoothstep(0.845, 0.99, x + 0.035 * sin(21.0*y)));
            sediment = 0.85 + 0.35 * tidal + 0.22 * wave;
            hardness = mix(0.5, 0.22, tidal);
            depth = creek * (0.42 + 0.3 * inland);
            load = depth * 0.04;
            moisture = mix(0.36, 0.99, max(tidal, creek));
            salinity = params.ExtraPhysicsParams.w * tidal;
        } else if (preset == 2) {
            float shore = x + 0.041 * sin(11.0*y) + 0.014 * sin(29.0*y);
            float dunes = 0.35 * spurs + 0.25 * foothills;
            h = mix(-6.0, 1.55 + 0.85 * dunes + 1.4 * x, smoothstep(0.025, 0.21, shore));
            sediment = 1.0 + 0.22 * scarp;
            hardness = 0.38;
            moisture = 0.58 + 0.06 * wave;
            salinity = params.ExtraPhysicsParams.w * (1.0 - smoothstep(-0.2, 0.55, h));
        } else if (preset == 3) {
            float ravine = bell((x - 0.5 - 0.045 * sin(13.0*y)) / 0.119);
            float crag = sin(25.0*x + 4.0*y + 0.7*sin(18.0*y));
            h = 9.4 + 1.75 * crag + 1.25 * wave - 3.6 * ravine + 1.25 * cos(10.0*y);
            sediment = 0.035 + 0.11 * scarp + 0.16 * ravine;
            hardness = 0.71 - 0.28 * ravine;
            moisture = 0.11 + 0.06 * scarp + 0.09 * ravine;
        } else if (preset == 5) {
            // A hot, desiccated caldera with a breach on the east rim.
            vec2 r = (uv - 0.5) * vec2(0.92, 1.13);
            float rim = bell((length(r) + 0.018 * wave - 0.35) / 0.078);
            h = 1.45 + rim * (13.0 + 3.0 * wave) * (1.0 - 0.85 * valley) + 0.6 * wave;
            sediment = 1.18 - 0.95 * rim;
            hardness = 0.24 + 0.42 * rim;
            moisture = 0.11 + 0.04 * scarp;
        } else if (preset == 6) {
            // Parallel gullies draining a compact, stripped coastal hillside.
            float gullies = sin(23.0 * y + 4.0 * x + 1.2 * sin(10.0 * x));
            float land = 1.0 - smoothstep(0.73, 0.93, x + 0.05 * gullies);
            h = mix(-5.5, 2.0 + (1.0 - x) * (16.0 + 5.0 * gullies) + wave, land);
            sediment = 0.33 + 0.12 * scarp;
            hardness = 0.91;
            moisture = 0.13 + 0.65 * (1.0 - land);
            salinity = params.ExtraPhysicsParams.w * (1.0 - land);
        } else {
            vec2 q = (uv - vec2(0.56, 0.51)) * vec2(1.18, 0.93);
            float basin = length(q) + 0.035 * wave;
            h = -3.2 + 7.6 * smoothstep(0.05, 0.47, basin)
              + 7.0 * ridge + 0.84 * wave - 1.6 * valley;
            // Islands of thin topsoil keep the basin legible after succession.
            float soil_patch = smoothstep(-0.25, 0.8, wave + 0.55 * sin(10.0*x + 5.0*y));
            sediment = 0.09 + 0.55 * soil_patch + 0.045 * scarp;
            hardness = 0.37;
            moisture = 0.28 + 0.21 * soil_patch + 0.18 * valley;
            salinity = 0.06 * (1.0 - smoothstep(-2.0, 0.0, h));
        }
        h += sea;
        bedrock = h - sediment - 0.35 * snow;
        depth = max(depth, sea - h);
    }
    precise float temperature = params.ClimateParamsA.x - params.ClimateParamsA.y * max(0.0, h - sea);

    imageStore(out_env_mod, p, vec4(0.0));
    imageStore(out_geo, p, vec4(bedrock, sediment, hardness, snow));
    imageStore(out_water, p, vec4(depth, load, 0.0, 0.0));
    imageStore(out_flux, p, vec4(0.0));
    imageStore(out_climate, p, vec4(clamp(temperature, -25.0, 45.0), moisture, params.ClimateParamsB.z, salinity));
}
