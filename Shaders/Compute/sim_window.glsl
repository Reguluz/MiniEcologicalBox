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

// Seven nested 128² windows at 2, 4, ... 128 m. Capture increments
// against a solver reference so zooming without a tick is lossless.
layout(push_constant, std430) uniform Operation { int op; } job;
layout(r16f, set=0, binding=1) uniform readonly image2D master;
layout(rg32f, set=0, binding=2) uniform image2D previous;
layout(rgba32f, set=0, binding=3) uniform image2D geo;
layout(rgba32f, set=0, binding=4) uniform image2D water;
layout(rgba32f, set=0, binding=5) uniform image2D flux;
layout(rgba32f, set=0, binding=6) uniform image2D climate;
layout(rgba32f, set=0, binding=7) uniform image2D env;
layout(rgba32f, set=0, binding=8) uniform image2D weather;
layout(rgba32f, set=0, binding=9) uniform image2D storage;
layout(rgba32f, set=0, binding=10) uniform image2D driver;
layout(rgba32f, set=0, binding=11) uniform image2D bed;
layout(rgba32f, set=0, binding=12) uniform image2D liquid;
layout(rgba32f, set=0, binding=13) uniform image2D flow;
layout(rgba32f, set=0, binding=14) uniform image2D air;
layout(rgba32f, set=0, binding=15) uniform image2D modifiers;
layout(rgba32f, set=0, binding=16) uniform image2D sky;
layout(rgba32f, set=0, binding=17) uniform image2D store;
layout(rgba32f, set=0, binding=18) uniform image2D forcing;

#define SAMPLE(tex) mix(mix(imageLoad(tex,a),imageLoad(tex,ivec2(b.x,a.y)),t.x),mix(imageLoad(tex,ivec2(a.x,b.y)),imageLoad(tex,b),t.x),t.y)
float heightAt(vec2 m) {
    vec2 pos = m*0.5 + 4095.5;
    ivec2 a = ivec2(pos);
    ivec2 b = a+1;
    vec2 t = fract(pos);
    return SAMPLE(master).r;
}
float elevation(vec4 g) { return g.r + g.g + 0.35*g.a; }

void main() {
    ivec2 id = ivec2(gl_GlobalInvocationID.xy);
    int grid = params.GridAndTick.x;
    float span = params.TimeAndScale.z;
    float sea = params.TimeAndScale.w;
    if(job.op==2 || job.op==3) {
        if(any(greaterThanEqual(id,ivec2(grid)))) return;
        if(job.op==3) {
            imageStore(previous,id,vec4(elevation(imageLoad(geo,id)),imageLoad(water,id).r,0,0));
            return;
        }
        vec2 m = ((vec2(id)+0.5)/float(grid)-0.5)*span;
        float d = max(abs(m.x),abs(m.y));
        int layer = int(ceil(log2(max(1.0,d/128.0))));
        vec2 pos = clamp(m/exp2(float(layer+1))+63.5, vec2(0),vec2(127));
        ivec2 a = ivec2(pos)+ivec2(0,128*layer);
        ivec2 b = min(a+1,ivec2(127,127+128*layer));
        vec2 t = fract(pos);
        vec4 g = SAMPLE(bed);
        vec4 w = SAMPLE(liquid);
        vec4 f = SAMPLE(flow);
        vec4 c = SAMPLE(air);
        vec4 e = SAMPLE(modifiers);
        vec4 v = SAMPLE(sky);
        vec4 r = SAMPLE(store);
        vec4 u = SAMPLE(forcing);
        float blend = smoothstep(0.445,0.5,d/exp2(8.0+float(layer)));
        if (blend>0.0 && layer<6) {
            pos = m/exp2(float(layer+2))+63.5;
            a = ivec2(pos)+ivec2(0,128*(layer+1));
            b = a+1;
            t = fract(pos);
            g = mix(g,SAMPLE(bed),blend);
            w = mix(w,SAMPLE(liquid),blend);
            f = mix(f,SAMPLE(flow),blend);
            c = mix(c,SAMPLE(air),blend);
            e = mix(e,SAMPLE(modifiers),blend);
            v = mix(v,SAMPLE(sky),blend);
            r = mix(r,SAMPLE(store),blend);
            u = mix(u,SAMPLE(forcing),blend);
        }
        float h = heightAt(m)+g.r;
        g.r = h - g.g - 0.35*g.a;
        w.r = max(0.0, w.r+max(0.0,sea-h));
        imageStore(geo,id,g);
        imageStore(water,id,w);
        imageStore(flux,id,f*params.WaterParams.z);
        imageStore(climate,id,c);
        imageStore(env,id,e);
        imageStore(weather,id,v);
        imageStore(storage,id,r);
        imageStore(driver,id,u);
        imageStore(previous,id,vec4(h,w.r,0,0));
        return;
    }
    int layer = id.y/128;
    vec2 m = (vec2(id%128)-63.5)*exp2(float(layer+1));
    if(job.op==0 && layer>0) {
        float h = heightAt(m)-sea;
        float rock = smoothstep(6.0,29.0,h);
        // Use metre-space hillslope relief to vary topsoil and retention.
        float hollow = (heightAt(m+vec2(18,0))+heightAt(m-vec2(18,0))
                      + heightAt(m+vec2(0,18))+heightAt(m-vec2(0,18)))*0.25-h-sea;
        float soil = smoothstep(-1.2,1.2,hollow);
        float moisture = mix(0.24+0.38*soil,1.0,1.0-smoothstep(0.0,4.5,h));
        float temp = params.ClimateParamsA.x-params.ClimateParamsA.y*max(h,0.0);
        float salt = params.ExtraPhysicsParams.w*(1.0-smoothstep(-2.5,0.3,h));
        imageStore(bed,id,vec4(0.0,mix(0.46+1.25*soil,0.13,rock),0.31+0.55*rock,2.3*rock*(1.0-smoothstep(-6.0,1.5,temp))));
        imageStore(air,id,vec4(clamp(temp,-25.0,45.0),moisture,params.ClimateParamsB.z,salt));
        imageStore(liquid,id,vec4(0));
        imageStore(flow,id,vec4(0));
        imageStore(modifiers,id,vec4(0));
        imageStore(sky,id,vec4(0));
        imageStore(store,id,vec4(0));
        imageStore(forcing,id,vec4(0));
        return;
    }
    if(max(abs(m.x),abs(m.y))>0.5*span) return;
    vec2 pos = clamp((m/span+0.5)*float(grid)-0.5,vec2(0),vec2(grid-1));
    ivec2 a = ivec2(pos);
    ivec2 b = min(a+1,ivec2(grid-1));
    vec2 t = fract(pos);
    vec4 g = SAMPLE(geo);
    vec4 w = SAMPLE(water);
    if(job.op==0) {
        g.r = 0.0;
        w.r -= max(0.0,sea-heightAt(m));
    } else {
        vec2 before = SAMPLE(previous).rg;
        float oldH = heightAt(m) + imageLoad(bed,id).r;
        float oldDepth = max(0.0,sea-oldH) + imageLoad(liquid,id).r;
        g.r = imageLoad(bed,id).r + (elevation(g)-before.x);
        w.r = max(0.0,oldDepth+(w.r-before.y)) - max(0.0,sea-heightAt(m)-g.r);
    }
    imageStore(bed,id,g);
    imageStore(liquid,id,w);
    imageStore(flow,id,SAMPLE(flux)/params.WaterParams.z);
    imageStore(air,id,SAMPLE(climate));
    imageStore(modifiers,id,SAMPLE(env));
    imageStore(sky,id,SAMPLE(weather));
    imageStore(store,id,SAMPLE(storage));
    imageStore(forcing,id,SAMPLE(driver));
}
