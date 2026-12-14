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
layout(rgba32f, set = 0, binding = 3) uniform readonly image2D in_flow;
layout(rgba32f, set = 0, binding = 4) uniform writeonly image2D out_flow;

const ivec2 faces[4] = ivec2[](ivec2(-1,0), ivec2(1,0), ivec2(0,-1), ivec2(0,1));

bool channel(ivec2 p) {
    vec4 g = imageLoad(in_geo, p);
    return g.r + g.g + 0.35*g.a < params.TimeAndScale.w && imageLoad(in_water, p).r >= 0.08;
}

// A directed thermal tracer. It never injects water, momentum or salt.
// Each crossed face must be wet. Positive path cost extinguishes isolated
// loops after a closure, while lateral paths can turn around a headland.
void main() {
    ivec2 p = ivec2(gl_GlobalInvocationID.xy);
    int n = params.GridAndTick.x;
    if (any(greaterThanEqual(p, ivec2(n)))) return;
    vec4 source = params.CurrentSource;
    if (source.w == 0.0 || !channel(p)) {
        imageStore(out_flow, p, vec4(0.0));
        return;
    }
    vec2 dir = params.LatitudeAndFlow.zw;
    vec2 pos = ((vec2(p)+0.5)/float(n)-0.5)*params.TimeAndScale.z;
    bool inlet = source.z > 0.0 && distance(pos, source.xy) <= source.z;
    float reach = 0.0;
    vec2 tangent = dir;
    for (int i = 0; i < 4; ++i) {
        vec2 axis = vec2(faces[i]);
        float alignment = dot(axis, dir);
        if (alignment < -0.35) continue;
        float cost = (1.0 + 3.5 * (1.0-alignment)) / (1.8 * float(n));
        for (int j = 1; j <= 4; ++j) {
            ivec2 q = p - j * faces[i];
            if (any(lessThan(q,ivec2(0))) || any(greaterThanEqual(q,ivec2(n)))) {
                if (source.z == 0.0 && alignment > 0.05) inlet = true;
                break;
            }
            if (!channel(q)) break;
            vec4 upstream = imageLoad(in_flow, q);
            float candidate = upstream.a - cost * float(j);
            if (candidate > reach && upstream.b * source.w > 0.0) {
                reach = candidate;
                tangent = normalize(mix(dir, axis, 0.58));
            }
        }
    }
    if (inlet) { reach = 1.0; tangent = dir; }
    imageStore(out_flow, p, reach > 0.0 ? vec4(tangent, source.w * reach, reach) : vec4(0.0));
}
