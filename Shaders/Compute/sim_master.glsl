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

layout(rgba32f, set=0, binding=1) uniform readonly image2D basin;
layout(r16f, set=0, binding=2) uniform writeonly image2D master;

float lattice(ivec2 p, uint seed) {
    uint h = uint(p.x) * 0x9e3779b9u ^ uint(p.y) * 0x85ebca6bu ^ seed;
    h = (h ^ (h >> 16)) * 0x7feb352du;
    h = (h ^ (h >> 15)) * 0x846ca68bu;
    return float(h ^ (h >> 16)) / 4294967296.0;
}

float noise2d(vec2 p, uint seed) {
    ivec2 cell = ivec2(floor(p));
    vec2 t = smoothstep(vec2(0.0), vec2(1.0), fract(p));
    return mix(mix(lattice(cell, seed), lattice(cell + ivec2(1,0), seed), t.x),
               mix(lattice(cell + ivec2(0,1), seed), lattice(cell + ivec2(1), seed), t.x), t.y);
}

// Absolute metres. Warp the drainage divide before folding progressively shorter ridges.
float ranges(vec2 m, uint seed) {
    vec2 q = m / 16000.0;
    vec2 p = q * 4.2 + vec2(3.7, 9.1);
    vec2 bend = vec2(noise2d(p*1.7, seed), noise2d(p*1.7, seed+1u)) - 0.5;
    p += 0.68*bend;
    float land = 0.52 - q.x - 0.26*q.y + 0.67*(noise2d(p, seed+3u)-0.5);
    float spine = 0.0;
    float rough = 0.0;
    float gain = 0.56;
    for(int i=0; i<9; ++i) {
        p = mat2(1.67,1.21,-1.21,1.67)*p + 0.35*bend;
        float n = noise2d(p, seed+5u+uint(i));
        float ridge = 1.0 - abs(n*2.0-1.0);
        spine += gain * ridge*ridge;
        rough += gain * (n-0.5);
        gain *= 0.465;
    }
    float shelf = land + 0.36*rough;
    float rock = smoothstep(0.47, 0.91, shelf);
    float river = q.y - 0.075*sin(q.x*11.0) - 0.046*sin(q.x*29.0) + 0.14*rough;
    float gorge = smoothstep(0.002,0.062,abs(river));
    float hill = 2.0 + 17.0*(shelf-0.50) + rock*(52.0*spine + 8.0*rough);
    float h = mix(-12.0, hill, smoothstep(0.22,0.49,shelf));
    h = mix(min(h, -2.4 - 5.0*q.x), h, gorge);
    float inlet = 1.0 - smoothstep(220.0,1850.0,length(m));
    float bay = m.x/720.0 + 0.24*sin(m.y/120.0) + rough*1.2;
    return mix(h, mix(4.0 + 23.0*spine + 10.0*rough, -7.0, smoothstep(-0.22,0.48,bay)), inlet);
}

// A continuous drainage network at stand, grove and watershed scales.
// Apply the same spectrum on both sides of every atlas boundary.
float foothills(vec2 m, uint seed) {
    vec2 p = m / 185.0;
    p += 0.64 * (vec2(noise2d(p*1.4,seed+37u),noise2d(p*1.4,seed+43u))-0.5);
    float h = 0.0;
    float gain = 8.4;
    for (int i=0; i<5; ++i) {
        float f = noise2d(p,seed+53u+uint(i))-0.5;
        h += gain * (f+0.30*(0.18-abs(f)));
        gain *= 0.44;
        p = mat2(1.54,1.37,-1.37,1.54)*p;
    }
    return h;
}

// One continuous landmark on the regional watershed. Distances are in
// metres, independent of the solver window, atlas levels and UI scale.
float landmark(vec2 q, uint seed, float region, float detail) {
    float distance_m = length(q);
    if (distance_m >= 410.0) return region;
    vec2 warp = vec2(noise2d(q/49.0,seed+101u),noise2d(q/57.0,seed+102u))-0.5;
    vec2 p = q + 23.0*warp + 4.0*vec2(sin(q.y/11.0),cos(q.x/13.0));
    float r = length(p);
    float ridge = 1.0-abs(2.0*noise2d(p/32.0,seed+103u)-1.0);
    float grit = noise2d(p/11.0,seed+104u)-0.5;
    float fold = 1.6*detail + 3.8*(ridge*ridge-0.32) + 2.1*grit;
    float stream = p.y - 18.0*sin(p.x/39.0) - 6.0*sin(p.x/16.0);
    float h;
    int shape = int(uint(params.ScenarioParams.y)%6u);
    if (shape == 0) {
        float a = length((p-vec2(36,68))*vec2(0.8,1.1));
        float b = length((p+vec2(52,62))*vec2(0.92,1.0));
        float peak = max(47.0-0.61*a,39.0-0.50*b);
        h = mix(-4.0+0.18*fold, 7.0+max(0.0,peak)+fold, smoothstep(5.0,33.0,abs(stream)));
    } else if (shape == 1) {
        float spur = sin(p.y/10.0 + 0.8*sin(p.x/32.0) + 0.006*p.x);
        h = 5.0 - 0.112*p.x + 12.5*spur + 1.3*fold;
        h -= 20.0*(1.0-smoothstep(4.0,23.0,abs(stream+34.0)));
    } else if (shape == 2) {
        float bench = (19.0 - 0.18*p.x + 0.84*fold + 3.0*sin(p.y/24.0))/7.0;
        float step_h = 7.0*(floor(bench)+smoothstep(0.28,0.76,fract(bench)));
        h = step_h + 0.32*fold - 6.0 - 10.0*(1.0-smoothstep(3.0,16.0,abs(stream)));
    } else if (shape == 3) {
        float shelf = abs(r-84.0+6.0*sin(p.x/17.0));
        h = -8.0 + 19.0*(1.0-smoothstep(4.0,35.0,shelf)) + 0.92*fold;
        h -= 14.0*smoothstep(0.1,0.8,p.x/90.0)*(1.0-smoothstep(4.0,24.0,abs(stream)));
    } else if (shape == 4) {
        float rim = 1.0-smoothstep(3.0,58.0,abs(r-68.0));
        h = mix(-9.0,3.5,smoothstep(28.0,70.0,r)) + rim*(29.0+7.0*sin(p.y/14.0)) + fold;
    } else {
        float fan = smoothstep(-90.0,115.0,p.x);
        float branch = min(abs(stream),min(abs(stream-88.0*fan),abs(stream+68.0*fan)));
        h = 8.0 - 0.091*p.x + 0.82*fold - 16.0*(1.0-smoothstep(3.0,16.0,branch));
        h += 6.0*fan*ridge;
    }
    float blend = smoothstep(126.0,342.0+64.0*warp.x,distance_m);
    return mix(clamp(h,-17.0,65.0),region,blend);
}

void main() {
    ivec2 id = ivec2(gl_GlobalInvocationID.xy);
    vec2 m = (vec2(id)+0.5-4096.0)*2.0;
    float d = max(abs(m.x),abs(m.y));
    float h = 0.0;
    uint seed = uint(params.ScenarioParams.y) ^ (uint(params.ScenarioParams.x)*7127u+47u);
    // Random worlds have no authored square. The solver reads its initial
    // topography back from this same master, at the same absolute metres.
    if (params.ScenarioParams.x == 7) {
        float angle = 6.2831853 * lattice(ivec2(7),seed);
        vec2 q = mat2(cos(angle),sin(angle),-sin(angle),cos(angle))*m;
        float shelf = ranges(q,seed);
        float local = foothills(q,seed);
        float coast = noise2d(q/460.0+2.5,seed+19u)-0.5;
        h = shelf + local*(0.55+0.55*smoothstep(-4.0,8.0,shelf)) + 13.0*coast;
        imageStore(master,id,vec4(params.TimeAndScale.w+landmark(q,seed,h,local)));
        return;
    }
    // Preserve the full basin. Distance to its footprint rounds the
    // corners of the transition, and a warped width breaks straight ridges.
    float blend = 0.0;
    if (d > 128.0) {
        blend = 1.0;
        if (d < 288.0) {
            float margin = length(max(abs(m) - 128.0, vec2(0.0)));
            float width = 74.0 + 61.0 * noise2d(m / 102.0, seed + 17u)
                               + 25.0 * noise2d(m / 43.0, seed + 29u);
            blend = smoothstep(0.0, width, margin);
        }
    }
    if(blend<1.0) {
        // Integrate the hydraulic subcells into one 2 m height sample.
        // Continue the boundary along warped radial lines instead of
        // extruding edge texels into parallel streaks.
        vec2 source = m;
        if (d>128.0) {
            vec2 bend = vec2(noise2d(m/57.0,seed),noise2d(m/48.0,seed+1u))-0.5;
            source = m*(127.0/d) + (d-128.0)*(0.49*bend-0.27*m/d);
        }
        ivec2 cell = clamp(ivec2(floor(source*0.5+64.0)), ivec2(0), ivec2(127));
        int grid = params.GridAndTick.x;
        ivec2 lo=cell*grid/128, hi=max(lo+1,(cell+1)*grid/128);
        for(int j=lo.y;j<hi.y;j++) for(int i=lo.x;i<hi.x;i++){
            vec4 g=imageLoad(basin,ivec2(i,j));
            h += g.r+g.g+0.35*g.a;
        }
        h /= float((hi.x-lo.x)*(hi.y-lo.y));
    }
    if(d>128.0) {
        h = mix(h,params.TimeAndScale.w+ranges(m,seed)+foothills(m,seed),blend);
    }
    imageStore(master,id,vec4(h));
}
