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

// Random worlds only. The datum cuts a tilted platform, drowned trough,
// volcanic chain or group of uplifts. All distances are absolute metres.
// Keep the same strata and wavelengths right through the solver boundaries.
float strata(vec2 p, uint seed) {
    return noise2d(p + vec2(6.39, 1.74), seed) - 0.5;
}

float geology(vec2 m, uint seed) {
    float angle = 6.2831853 * lattice(ivec2(7),seed);
    vec2 q = mat2(cos(angle),sin(angle),-sin(angle),cos(angle))*m;
    float strike = lattice(ivec2(3,8),seed);
    float age = lattice(ivec2(4,2),seed);
    float stretch = mix(0.68,1.45,strike);
    int province = int(uint(params.ScenarioParams.y) % 8u);

    // The outcrop grades into a broader formation. Change spectral
    // amplitudes continuously in metre space, independent of zoom or tile.
    vec2 bend = vec2(strata(q/154.0,seed+1u),strata(q/195.0,seed+2u));
    vec2 p = q + 51.0*bend;
    float local = 1.0/(1.0+dot(p,p)/(415.0*415.0));
    vec2 shear = vec2(strata(q/470.0,seed+31u),strata(q/530.0,seed+32u));
    p += 265.0*(1.0-local)*shear;
    float continental = strata(p/1300.0,seed+3u) - strata(vec2(0),seed+3u);
    float shelf = strata(p/395.0,seed+4u) - strata(vec2(0),seed+4u);
    float coast = 38.0*continental + 21.0*shelf;
    float upland = mix(strata(p/vec2(542.0,351.0*stretch),seed+21u),
                       strata(p/vec2(143.0,98.0*stretch),seed+5u),local);
    float axis = (p.y + 88.0*strata(p/333.0,seed+6u)
                      + 64.0*strata(vec2(p.x/89.0,0.0),seed+24u))*mix(0.38,1.0,local);
    float h;
    if (province == 0) {
        // A flooded valley crossing two uneven mountain shoulders.
        float bank = 1.0-exp(-axis*axis/(4225.0*stretch*stretch));
        h = -5.5 + 0.52*coast - 8.0*tanh(q.x/230.0) + bank*(31.0+38.0*upland);
    } else if (province == 1) {
        // A secondary fracture offsets part of the main fault block.
        float slip = tanh((p.y+70.0*upland+65.0*(age-0.5))/32.0);
        h = 5.0 + coast + 23.0*tanh((p.x+41.0*slip+32.0*upland)/54.0)
          + 18.0*upland - 9.0*slip;
    } else if (province == 2) {
        // Separate uplift centres, with saddles between their catchments.
        h = 0.86*coast + 27.0*upland - 4.0;
        for (int i=0;i<4;i++) {
            vec2 location = vec2(lattice(ivec2(i,11),seed),lattice(ivec2(i,12),seed));
            vec2 d = (p-208.0*(location-0.5))/vec2(39.0+30.0*age,54.0*stretch);
            h += (22.0+21.0*lattice(ivec2(i,13),seed))*exp(-dot(d,d));
        }
    } else if (province == 3) {
        // Shoals separated by narrow, drowned straits.
        float shoals = mix(strata(p/vec2(317.0,395.0),seed+22u),
                           strata(p/vec2(76.0,105.0),seed+7u),local);
        h = -4.5 + 0.58*coast + 34.0*shoals + 17.0*upland;
    } else if (province == 4) {
        // An asymmetric vent with a subsided interior and a breached rim.
        float r = length((p+vec2(22,-15))*vec2(1.0,0.84+0.33*strike));
        h = -7.0 + coast + 22.0*upland + (53.0+0.20*p.x)*exp(-r*r/8440.0)
            - 58.0*exp(-r*r/1490.0);
    } else if (province == 5) {
        float spur = exp(-axis*axis/(3000.0*stretch) - p.x*p.x/79000.0);
        h = -3.0 + coast + 18.0*upland - 19.0*tanh(p.x/98.0) + spur*(25.0+16.0*upland);
    } else if (province == 6) {
        // Resistant cap above a soft coastal plain.
        float table = upland - 0.38*tanh(p.y/105.0) + 0.018*coast;
        h = 0.32*coast + 12.0*table + 27.0*smoothstep(-0.09,0.23,table);
    } else {
        float blocks = mix(strata(p/vec2(642.0,202.0*stretch),seed+23u),
                           strata(p/vec2(231.0,56.0*stretch),seed+9u),local);
        h = 6.0 + coast + 42.0*blocks + 18.0*upland - 11.0*tanh(q.x/92.0);
    }
    // Differently oriented bedding, with progressively less relief on the shelf.
    // No absolute-value folds or terracing. Channels form in sim_watershed.
    vec2 v = mat2(0.76,0.65,-0.65,0.76)*p;
    float strata_m = 13.0*strata(v/56.0,seed+11u) + 6.2*strata(q/29.0,seed+12u)
                   + 2.9*strata(v/14.0,seed+13u) + 1.28*strata(q/6.5,seed+14u);
    h += (0.28+0.72*smoothstep(-9.0,5.0,h))*(0.71+0.63*age)
       * mix(6.0*strata(v/166.0,seed+15u)+0.18*strata_m,strata_m,local);
    return h < 0.0 ? 15.0*tanh(h/15.0) : 65.0*tanh(h/65.0);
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
        imageStore(master,id,vec4(params.TimeAndScale.w+geology(m,seed)));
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
