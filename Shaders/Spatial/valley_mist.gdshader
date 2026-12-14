shader_type spatial;
render_mode unshaded, cull_disabled, depth_draw_never, blend_mix, fog_disabled;

#include "field_sampling.gdshaderinc"
#include "toy_light.gdshaderinc"

uniform sampler2D weather_tex : filter_linear, repeat_disable;
uniform float blizzard;
uniform vec2 advection;
varying float layer;
varying float altitude;

void vertex() {
    layer = (float(INSTANCE_ID) + 0.5) * 0.25;
    float bed = terrain_m(UV);
    altitude = bed + water_depth_at(UV,bed);
    VERTEX.y = altitude*relief(UV) + 0.09 + layer*(1.25+blizzard);
}

void fragment() {
    // Four slices of one continuous field. Warp in metric coordinates
    // before sampling successively rotated octave axes.
    vec2 p = ((UV-0.5)*domain_m-advection)/42.0;
    mat2 turn = mat2(vec2(1.63,1.21),vec2(-1.21,1.63));
    vec2 warp = vec2(smooth_grain(p+0.23*layer),smooth_grain(p.yx+17.1-0.14*layer));
    p += 1.35*(warp-0.5);
    float bank = 0.54*smooth_grain(p)+0.28*smooth_grain(turn*p+3.2)
               + 0.13*smooth_grain(turn*turn*p)+0.05*smooth_grain(turn*turn*turn*p);
    vec4 air = sample_field(weather_tex,UV);
    float fog = max(air.g,blizzard*smoothstep(0.0002,0.003,air.a)*0.65);
    float valley = 1.0-smoothstep(1.0,14.0,altitude-water_datum);
    float edge = 1.0-smoothstep(0.435,0.5,max(abs(UV.x-0.5),abs(UV.y-0.5)));
    float column = smoothstep(0.12,0.82,bank+0.13*valley-0.32*layer);
    float depth = water_depth(UV);
    float density = fog*column*edge*(0.6+0.4*valley)*(1.0-0.72*smoothstep(0.2,2.5,depth));
    ALBEDO = mix(vec3(0.78,0.88,0.93),tod_mist.rgb,0.52)*(1.0-0.65*tod_mist.a);
    ALPHA = 1.0-exp(-0.17*density);
}
