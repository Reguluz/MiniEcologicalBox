shader_type spatial;
render_mode blend_mix, cull_disabled, depth_draw_never;
#include "toy_light.gdshaderinc"

uniform vec4 glass : source_color;
uniform float polish;
varying vec3 local;

void vertex() {
    local = VERTEX;
}

void fragment() {
    float edge = edge_light(NORMAL, VIEW);
    float lip = smoothstep(0.4, 0.8, glass.a);
    // Paired thin bands suggest the inner and outer reflections of blown glass.
    float axis = local.x + local.z - local.y * 0.42;
    float band = abs(fract(axis * 0.039 + 0.26) - 0.5);
    float strip = 1.0 - smoothstep(0.008, 0.022, band);
    strip += 0.46 * (1.0 - smoothstep(0.002, 0.009, abs(band - 0.035)));
    vec3 sky = mix(tod_mist.rgb, vec3(0.68, 0.96, 1.0), 0.48);
    ALBEDO = glass.rgb * 0.64;
    EMISSION = sky * (0.17 + edge * 0.68 + lip * 0.23) + tod_rim.rgb * strip * 0.45;
    ALPHA = min(0.93, glass.a * 0.72 + 0.45 * edge + 0.16 * strip);
    ROUGHNESS = polish;
}

void light() {
    DIFFUSE_LIGHT += wrapped_diffuse(dot(NORMAL, LIGHT), LIGHT_COLOR, ATTENUATION);
    float nh = abs(dot(NORMAL, normalize(LIGHT + VIEW)));
    SPECULAR_LIGHT += tod_rim.rgb * smoothstep(0.994 - 0.14 * ROUGHNESS, 1.0, nh) * 1.3;
}
