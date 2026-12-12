shader_type spatial;
render_mode cull_back, diffuse_burley, specular_schlick_ggx;

#include "field_sampling.gdshaderinc"

uniform sampler2D state_water_tex : filter_linear, repeat_disable;
uniform sampler2D state_climate_tex : filter_linear, repeat_disable;
uniform float world_size = 64.0;
uniform int overlay_mode = 0;

varying vec3 v_world_pos;

void vertex() {
    VERTEX.y = surface_y(UV);
    v_world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
}

float stone(vec2 p) {
    float fold = 0.42 * sin(p.x * 0.79 + sin(p.y)) + 0.11 * sin(p.x * 2.3);
    return 0.5 + 0.28 * sin(p.y * 3.2 + fold) + 0.16 * sin(p.x * 1.35 + p.y + fold);
}

void fragment() {
    vec4 geo = sample_field(state_geo_tex, UV);
    vec4 water = sample_field(state_water_tex, UV);
    vec4 climate = sample_field(state_climate_tex, UV);
    vec2 gradient = terrain_gradient(UV, world_size);
    float slope_deg = degrees(atan(length(gradient)));
    vec3 world_normal = normalize(MODEL_NORMAL_MATRIX * vec3(-gradient.x, 1.0, -gradient.y));
    NORMAL = mat3(VIEW_MATRIX) * world_normal;

    float h = elevation(geo);
    float wet = max(climate.g, smoothstep(0.0, 0.12, water.r));
    vec3 soil = mix(vec3(0.73791, 0.55201, 0.34191), vec3(0.47353, 0.39676, 0.27050), wet);
    float moss = aa_ramp(0.34, 0.95, wet) * (1.0 - climate.a);
    moss *= (1.0 - aa_ramp(0.015, 0.06, water.r))
          * (1.0 - aa_ramp(16.0, 26.0, slope_deg))
          * aa_ramp(2.0, 9.0, climate.r);
    soil = mix(soil, vec3(0.34670, 0.47932, 0.26636), 0.46 * moss);
    soil = mix(soil, vec3(0.80695, 0.67954, 0.48515), 1.0 - aa_ramp(0.1, 2.85, abs(h)));

    float cliff = max(aa_ramp(28.0, 36.0, slope_deg), 1.0 - aa_ramp(0.035, 0.08, geo.g));
    vec3 w = pow(abs(world_normal), vec3(4.0));
    w /= dot(w, vec3(1.0));
    float veins = dot(w, vec3(stone(v_world_pos.zy), stone(v_world_pos.xz), stone(v_world_pos.xy)));
    vec3 rock = mix(vec3(0.32314, 0.31399, 0.30054), vec3(0.21223, 0.22323, 0.24228), veins);
    vec3 tint = mix(soil, rock, cliff);
    tint *= 0.973 + 0.054 * smooth_grain(v_world_pos.xz * 9.0);
    float snow = aa_ramp(0.02, 0.55, geo.a);
    tint = mix(tint, vec3(0.90466, 0.93011, 0.96469), snow);

    if (overlay_mode == 1) {
        tint = mix(tint, vec3(0.07036, 0.42869, 0.51492), 0.53 * climate.g);
        tint = mix(tint, vec3(0.79130, 0.32314, 0.05613), 0.60 * climate.a);
    } else if (overlay_mode == 2) {
        tint = mix(tint, mix(vec3(0.12477, 0.32314, 0.68669), vec3(1.00000, 0.40724, 0.16203), aa_ramp(-8.0, 28.0, climate.r)), 0.58);
    } else if (overlay_mode == 3) {
        float level = h / 5.0;
        float edge = max(fwidth(level), 0.005);
        float line = 1.0 - smoothstep(0.0, edge, abs(fract(level + 0.5) - 0.5));
        tint = mix(tint, vec3(0.62396, 0.19120, 0.08022), 0.54 * aa_ramp(24.0, 40.0, slope_deg));
        tint = mix(tint, vec3(0.09990, 0.09759, 0.05613), 0.52 * line);
    }
    float brush = brush_mask(UV) * (1.0 - smoothstep(0.04, 0.16, water.r));
    ALBEDO = mix(tint, brush_color.rgb, brush);
    EMISSION = brush * (brush_color.rgb * 0.78 + vec3(0.11));
    ROUGHNESS = mix(0.93, 0.75, wet);
    SPECULAR = 0.24;
}
