shader_type spatial;
#include "toy_light.gdshaderinc"

uniform vec4 wood : source_color;
uniform float polish;
varying vec3 local;

void vertex() {
    local = VERTEX;
}

void fragment() {
    float along = local.x + local.z;
    float across = local.y + max(abs(local.x), abs(local.z));
    float ring = across * 12.0 + sin(0.46 * along + across) + 0.5 * sin(1.22 * along);
    float grain = sin(ring) * 0.065 + sin(2.8 * ring) * 0.035;
    ALBEDO = wood.rgb * (1.0 + grain * (1.0 - smoothstep(0.6, 2.0, fwidth(ring))));
    float up = (mat3(INV_VIEW_MATRIX) * NORMAL).y;
    EMISSION = ground_fill(ALBEDO, up) + 0.065 * tod_rim.rgb * max(up, 0.0);
    ROUGHNESS = polish;
}

void light() {
    DIFFUSE_LIGHT += wrapped_diffuse(dot(NORMAL, LIGHT), LIGHT_COLOR, ATTENUATION);
    float nh = dot(NORMAL, normalize(LIGHT + VIEW));
    SPECULAR_LIGHT += tod_rim.rgb * (1.0 - ROUGHNESS) * smoothstep(0.77, 1.0, nh) * 0.42 * ATTENUATION;
}
