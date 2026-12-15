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

// Integer octave matrices preserve the period of the warped base grid.
float mist_grain(vec2 p) {
    ivec2 i = ivec2(floor(p));
    ivec2 mask = ivec2(127);
    vec2 f = smoothstep(vec2(0.0), vec2(1.0), fract(p));
    float n = mix(mix(corner_noise(i & mask), corner_noise((i+ivec2(1,0)) & mask), f.x),
                  mix(corner_noise((i+ivec2(0,1)) & mask), corner_noise((i+1) & mask), f.x), f.y);
    return mix(n, 0.5, smoothstep(0.6, 1.5, length(fwidth(p))));
}

void fragment() {
    vec4 air = sample_field(weather_tex,UV);
    float fog = max(air.g,blizzard*smoothstep(0.0002,0.003,air.a)*0.65);
    // Four slices of one continuous field. Warp in metric coordinates
    // before sampling successively rotated octave axes.
    vec2 p = ((UV-0.5)*domain_m-advection)/42.0;
    mat2 turn = mat2(vec2(2.0,1.0),vec2(-1.0,2.0));
    vec2 warp = vec2(mist_grain(p+0.23*layer),mist_grain(p.yx+17.1-0.14*layer));
    p += 1.35*(warp-0.5);
    float bank = 0.54*mist_grain(p)+0.28*mist_grain(turn*p+3.2)
               + 0.13*mist_grain(turn*turn*p)+0.05*mist_grain(turn*turn*turn*p);
    float valley = 1.0-smoothstep(1.0,14.0,altitude-water_datum);
    float edge = 1.0-smoothstep(0.435,0.5,max(abs(UV.x-0.5),abs(UV.y-0.5)));
    float column = smoothstep(0.12,0.82,bank+0.13*valley-0.32*layer);
    // Finish derivative-dependent noise before discarding. Empty slices
    // need neither the cubic bed/water reconstruction nor a blend.
    if (fog * column * edge <= 0.0) discard;
    float depth = water_depth(UV);
    float density = fog*column*edge*(0.6+0.4*valley)*(1.0-0.72*smoothstep(0.2,2.5,depth));
    ALBEDO = mix(vec3(0.78,0.88,0.93),tod_mist.rgb,0.52)*(1.0-0.65*tod_mist.a);
    ALPHA = 1.0-exp(-0.17*density);
}
