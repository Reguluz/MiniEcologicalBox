#[compute]
#version 450

layout(local_size_x = 16, local_size_y = 16) in;

layout(std140, set=0, binding=0) uniform SimParamsBlock {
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

// Transient geological time, independent of the player's clock and water budget.
// The 2 m grid extends beyond every selectable window by 152 cells per side.
layout(push_constant, std430) uniform Operation { int phase; } job;
layout(r16f, set=0, binding=1) uniform image2D master;
layout(rgba32f, set=0, binding=2) uniform image2D state; // elevation above sea, discharge, mobile load, rainfall
layout(rgba32f, set=0, binding=3) uniform image2D routes; // elevation, discharge/weight, load/weight, steepest descent

const ivec2 edge[8] = ivec2[](ivec2(1,0),ivec2(-1,0),ivec2(0,1),ivec2(0,-1),
                              ivec2(1,1),ivec2(-1,1),ivec2(-1,-1),ivec2(1,-1));
const float cell = 2.0;

float slope_weight(float s) {
    float s2 = max(0.0,s)*max(0.0,s);
    return s2*s2;
}

void main() {
    ivec2 p = ivec2(gl_GlobalInvocationID.xy);
    ivec2 size = imageSize(state);
    ivec2 at = p + (imageSize(master)-size)/2;
    float sea = params.TimeAndScale.w;
    if (job.phase == 0) {
        float h = imageLoad(master,at).r-sea;
        // Relative palaeorainfall. Orographic lift and rain shadow break up
        // parallel rills on otherwise uniform slopes. Freeze for this epoch.
        ivec2 wind = ivec2(round(params.ClimateParamsA.zw*16.0));
        float lift = imageLoad(master,at+wind).r - imageLoad(master,at-wind).r;
        float rain = mix(0.44,1.52,smoothstep(-20.0,20.0,lift))
                   * mix(0.82,1.16,smoothstep(0.0,0.0018,params.ClimateParamsB.z));
        imageStore(state,p,vec4(h,step(0.0,h)*rain,0.0,rain));
        return;
    }
    if (job.phase == 3) {
        // Export only solid terrain. A river's remaining suspended load
        // must not turn into a spike. Taper only in the unreachable halo.
        // Two short bank-creep steps after runoff ceases, combined into
        // one binomial stencil. Relax single-cell cuts into a channel bed.
        const float weights[5] = float[](1.0,4.0,6.0,4.0,1.0);
        float bed = 0.0;
        for (int j=-2;j<=2;j++) for (int i=-2;i<=2;i++) {
            ivec2 q = clamp(p+ivec2(i,j),ivec2(0),size-1);
            bed += weights[i+2]*weights[j+2]*imageLoad(state,q).x;
        }
        ivec2 margin = min(p,size-1-p);
        float fade = smoothstep(0.0,96.0,float(min(margin.x,margin.y)));
        float h = mix(imageLoad(master,at).r,sea+bed/256.0,fade);
        imageStore(master,at,vec4(h));
        return;
    }

    if (job.phase == 1) {
        // Multiple-flow routing. The fourth power concentrates tributaries
        // without snapping an entire catchment to a single compass direction.
        vec4 s = imageLoad(state,p);
        float total = 0.0;
        float steepest = 0.0;
        for (int k=0;k<8;k++) {
            ivec2 q = p+edge[k];
            if (any(lessThan(q,ivec2(0))) || any(greaterThanEqual(q,size))) continue;
            float slope = (s.x-imageLoad(state,q).x)/(k<4 ? cell : cell*sqrt(2.0));
            total += slope_weight(slope);
            steepest = max(steepest,slope);
        }
        if (total < 1e-24) steepest = 0.0;
        vec2 flow = steepest>0.0 ? s.yz/total : vec2(0.0);
        imageStore(routes,p,vec4(s.x,flow,steepest));
        return;
    }

    // Both ends see the same unmodified slopes and donor weights. Gather
    // downhill runoff and sediment, and exchange equal/opposite talus fluxes.
    vec4 here = imageLoad(routes,p);
    vec4 prior = imageLoad(state,p);
    float h = here.x;
    vec2 inflow = vec2(0.0);
    float slide = 0.0;
    for (int k=0;k<8;k++) {
        ivec2 q = p+edge[k];
        if (any(lessThan(q,ivec2(0))) || any(greaterThanEqual(q,size))) continue;
        vec4 neighbor = imageLoad(routes,q);
        float distance_m = k<4 ? cell : cell*sqrt(2.0);
        float slope = (neighbor.x-h)/distance_m;
        inflow += neighbor.yz*slope_weight(slope);
        float limit = 0.48+0.19*smoothstep(3.0,28.0,max(h,neighbor.x));
        slide += cell*(0.0055*slope + 0.084*sign(slope)*max(0.0,abs(slope)-limit));
    }

    // Stream power and transport capacity. Losing grade at a valley floor
    // or entering the sea drops the excess load across the receiving fan.
    float land = smoothstep(-0.6,0.6,h);
    float discharge = land*(prior.w + 0.985*inflow.x);
    float load = inflow.y + (here.w==0.0 ? prior.z : 0.0);
    float power = max(0.0,sqrt(discharge)-1.74)*here.w;
    float capacity = 1.35*discharge*here.w;
    float alluvium = h+sea-imageLoad(master,at).r;
    float erodibility = mix(0.19,0.29,smoothstep(0.0,0.48,alluvium));
    float cut = min(0.84*here.w,erodibility*power)*max(0.0,1.0-load/max(capacity,1e-6));
    float settle = min(0.18,mix(0.38,0.14,land)*max(0.0,load-capacity));
    // Swash planes a narrow bench and returns abraded fines to the flow.
    float abrasion = (1.0-smoothstep(0.0,2.2,abs(h)))*max(0.0,h+0.45)*0.018;
    cut += abrasion;
    imageStore(state,p,vec4(h+slide+settle-cut,discharge,load+cut-settle,prior.w));
}
