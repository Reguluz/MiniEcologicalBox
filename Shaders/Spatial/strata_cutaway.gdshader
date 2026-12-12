shader_type spatial;
render_mode cull_back, diffuse_burley, specular_schlick_ggx;

varying vec3 v_local_pos;
varying vec4 v_geo;

uniform sampler2D state_geo_tex : filter_linear, repeat_disable;
uniform float height_scale = 0.25;
uniform float base_thickness = 6.0;

float elevation(vec4 geo) {
    return geo.r + geo.g + 0.35 * geo.a;
}

float surface_y(vec4 geo) {
    return max(elevation(geo) * height_scale, -base_thickness + 0.25);
}

void vertex() {
    // The two ends of each column carry identical geology, including at the four corners.
    v_geo = textureLod(state_geo_tex, UV, 0.0);
    VERTEX.y = UV2.y > 0.5 ? surface_y(v_geo) : -base_thickness;
    v_local_pos = VERTEX;
}

void fragment() {
    float h_phys = v_local_pos.y / height_scale;
    float across = (v_local_pos.x + v_local_pos.z) / height_scale;
    float fold = 0.44 * sin(across * 0.056) + 0.18 * sin(across * 0.17 + 0.2 * h_phys);
    float level = h_phys + fold;
    float bands = 0.5 + 0.32 * sin(1.52 * level) + 0.14 * sin(4.4 * level);
    vec3 tint = mix(vec3(0.15593, 0.14413, 0.14126), vec3(0.20508, 0.18782, 0.17789), bands);
    float relative = h_phys - v_geo.r;
    float aa = clamp(0.5 * fwidth(relative), 0.015, 0.24);
    tint = mix(tint, vec3(0.32778, 0.26636, 0.19462), smoothstep(-1.8 - aa, -1.8 + aa, relative));
    vec2 cell = floor(vec2(across, h_phys) * 3.5);
    float fleck = fract(52.982 * fract(dot(cell, vec2(0.06711, 0.00584))));
    vec3 sand = vec3(0.68669, 0.53948, 0.33716) * (0.94 + 0.12 * fleck);
    tint = mix(tint, sand, smoothstep(-aa, aa, relative));
    if (v_geo.a > 0.0) {
        tint = mix(tint, vec3(0.90466, 0.93011, 0.96469), smoothstep(-aa, aa, relative - v_geo.g));
    }
    ALBEDO = tint;
    ROUGHNESS = 0.94;
    SPECULAR = 0.19;
}
