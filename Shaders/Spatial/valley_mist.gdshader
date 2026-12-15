shader_type spatial;
render_mode unshaded, cull_disabled, depth_draw_never, blend_mix, fog_disabled;

#include "field_sampling.gdshaderinc"
#include "toy_light.gdshaderinc"

uniform sampler2D weather_tex : filter_linear, repeat_disable;
uniform float blizzard;
uniform vec2 advection;
varying float layer;
varying float altitude;
varying vec2 mist_uv;

void vertex() {
    layer = (float(INSTANCE_ID) + 0.5) * 0.25;
    vec2 axis = INSTANCE_CUSTOM.xy;
    vec2 metres = (UV-0.5)*domain_m - advection*(0.92+0.16*layer);
    mist_uv = mat2(axis,vec2(-axis.y,axis.x))*metres/17.0 + INSTANCE_CUSTOM.zw;
    float bed = terrain_m(UV);
    altitude = bed + water_depth_at(UV,bed);
    VERTEX.y = altitude*relief(UV) + 0.09 + layer*(1.25+blizzard);
}

void fragment() {
    vec4 air = sample_field(weather_tex,UV);
    float fog = max(air.g,blizzard*smoothstep(0.0002,0.003,air.a)*0.65);
    // Reuse the two long waves for sparse banks. Full integer hashes avoid
    // a shared tile and the four frequencies do not share a lattice.
    vec2 warp = vec2(smooth_grain(mist_uv*0.223607+9.3),
                     smooth_grain(mist_uv.yx*0.317837-13.8));
    float envelope = smoothstep(0.12,0.43,dot(warp,vec2(0.58,0.42)));
    vec2 p = mist_uv + 3.4*(warp-0.5);
    mat2 turn = mat2(vec2(0.8,0.6),vec2(-0.6,0.8));
    vec2 q = turn*p;
    float bank = 0.44*smooth_grain(p) + 0.31*smooth_grain(q*1.732051+3.2)
               + 0.17*smooth_grain((turn*q)*3.141593-7.6)
               + 0.08*smooth_grain((p*turn)*5.385165+17.4);
    float valley = 1.0-smoothstep(1.0,14.0,altitude-water_datum);
    float edge = 1.0-smoothstep(0.435,0.5,max(abs(UV.x-0.5),abs(UV.y-0.5)));
    float column = envelope*smoothstep(0.15,0.79,bank+0.13*valley-0.32*layer);
    // Finish derivative-dependent noise before discarding. Empty slices
    // need neither the cubic bed/water reconstruction nor a blend.
    if (fog * column * edge <= 0.0) discard;
    float depth = water_depth(UV);
    float density = fog*column*edge*(0.6+0.4*valley)*(1.0-0.72*smoothstep(0.2,2.5,depth));
    ALBEDO = mix(vec3(0.78,0.88,0.93),tod_mist.rgb,0.52)*(1.0-0.65*tod_mist.a);
    ALPHA = 1.0-exp(-0.17*density);
}
