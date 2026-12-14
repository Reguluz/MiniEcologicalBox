shader_type spatial;
render_mode unshaded, depth_test_disabled, depth_draw_never, fog_disabled, cull_disabled;
global uniform vec4 guide_phase;

#include "field_sampling.gdshaderinc"

uniform vec4 guide_path;
uniform vec2 guide_style;
uniform float world_size;

void vertex() {
    // Fit a small grid to the gesture. Keep the whole line visible through
    // canopies while following the actual bed and the water surface.
    vec2 margin = vec2(guide_style.x+0.02);
    UV = mix(max(vec2(0.0),min(guide_path.xy,guide_path.zw)-margin),
             min(vec2(1.0),max(guide_path.xy,guide_path.zw)+margin),UV);
    float h = terrain_m(UV);
    VERTEX.xz = (UV-0.5)*world_size;
    VERTEX.y = (h+water_depth_at(UV,h))*relief(UV)+0.045;
}

void fragment() {
    vec2 p = UV-guide_path.xy;
    vec2 delta = guide_path.zw-guide_path.xy;
    float span = length(delta);
    float pulse = 0.5+0.5*sin(guide_phase.x);
    float radius = guide_style.x;
    float r = length(p);
    float ring = abs(r-radius);
    float marker = r-0.006;
    float trail = 1.0;
    float flow = 1.0;
    if (span>0.001) {
        vec2 axis = delta/span;
        vec2 q = vec2(dot(p,axis),abs(dot(p,vec2(-axis.y,axis.x))));
        trail = length(q-vec2(clamp(q.x,0.0,span),0.0));
        flow = 0.56+0.44*fract(q.x/span*4.0-guide_phase.y);
        vec2 arm = vec2(-0.031,0.019);
        vec2 tip = q-vec2(span,0.0);
        float arrow = length(tip-arm*clamp(dot(tip,arm)/dot(arm,arm),0.0,1.0));
        marker = min(marker,min(arrow-0.002,length(q-vec2(span*fract(guide_phase.z),0.0))-0.007));
    }
    float line = min(ring,min(marker,trail));
    float border = 1.0-aa_ramp(0.003,0.006,line);
    float ink = 1.0-aa_ramp(0.0015,0.003,line);
    float focus = 1.0-smoothstep(0.0,radius,r);
    vec3 mint = vec3(0.22,1.0,0.68);
    vec3 color = ring<min(marker,trail) ? mint : vec3(1.0,0.70,0.14);
    ALBEDO = mix(mix(mint,vec3(0.012,0.105,0.088),border),color,ink);
    ALPHA = guide_style.y*max(0.19*focus,border*(line==trail ? flow : 0.8+0.19*pulse));
}
