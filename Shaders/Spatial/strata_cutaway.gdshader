shader_type spatial;
render_mode cull_back, diffuse_burley, specular_schlick_ggx;

#include "field_sampling.gdshaderinc"
#include "toy_light.gdshaderinc"

varying vec3 v_local_pos;

void vertex() {
    VERTEX.y = UV2.y > 0.5 ? surface_y(UV) : -base_thickness;
    v_local_pos = VERTEX;
}

void fragment() {
    vec4 geo = sample_field(state_geo_tex, UV);
    float h_phys = v_local_pos.y / height_scale;
    float across = (v_local_pos.x + v_local_pos.z) / height_scale;
    float fold = 0.44 * sin(across * 0.056) + 0.18 * sin(across * 0.17 + 0.2 * h_phys);
    float level = h_phys + fold;
    float bands = 0.5 + 0.32 * sin(1.52 * level) + 0.14 * sin(4.4 * level);
    vec3 tint = mix(vec3(0.15593, 0.14413, 0.14126), vec3(0.20508, 0.18782, 0.17789), bands);
    float relative = h_phys - geo.r;
    float aa = clamp(0.5 * fwidth(relative), 0.015, 0.24);
    tint = mix(tint, vec3(0.32778, 0.26636, 0.19462), smoothstep(-1.8 - aa, -1.8 + aa, relative));
    float fleck = smooth_grain(vec2(across, h_phys) * 3.5);
    vec3 sand = vec3(0.68669, 0.53948, 0.33716) * (0.94 + 0.12 * fleck);
    tint = mix(tint, sand, smoothstep(-aa, aa, relative));
    float snow = smoothstep(0.0, aa, 0.35 * geo.a) * smoothstep(-aa, aa, relative - geo.g);
    tint = mix(tint, vec3(0.90466, 0.93011, 0.96469), snow);
    float foot = smoothstep(0.0, 2.0, v_local_pos.y + base_thickness);
    ALBEDO = tint * mix(0.72, 1.0, foot);
    EMISSION = ground_fill(ALBEDO, 0.0) + 0.04 * tod_rim.rgb * edge_light(NORMAL, VIEW);
    ROUGHNESS = 0.94;
    SPECULAR = 0.19;
}

void light() {
    DIFFUSE_LIGHT += wrapped_diffuse(dot(NORMAL, LIGHT), LIGHT_COLOR, ATTENUATION);
}
