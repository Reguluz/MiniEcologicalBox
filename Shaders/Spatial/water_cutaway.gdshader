shader_type spatial;
render_mode blend_mix, depth_draw_always, cull_disabled;

#include "field_sampling.gdshaderinc"
#include "toy_light.gdshaderinc"

uniform sampler2D state_climate_tex : filter_linear, repeat_disable;
uniform sampler2D state_water_tex : filter_linear, repeat_disable;
uniform sampler2D state_env_tex : filter_linear, repeat_disable;
uniform float world_size = 64.0;

varying vec2 v_xz;
varying float v_below_surface;
varying flat float v_top;

void vertex() {
    float ground = surface_y(UV);
    float depth = sample_field(state_water_tex, UV).r;
    float level = ground + depth * height_scale;
    v_xz = VERTEX.xz;
    v_top = COLOR.r;
    if (COLOR.r > 0.5) {
        float edge = 0.5 * world_size - max(abs(VERTEX.x), abs(VERTEX.z));
        float ripple = sin(dot(v_xz, vec2(0.82, 1.31)) + TIME * 0.88)
                     * sin(dot(v_xz, vec2(1.25, -0.47)) - TIME * 0.63);
        float amplitude = 0.012 * smoothstep(0.06, 0.55, depth) * smoothstep(0.0, 1.0, edge);
        VERTEX.y = level + ripple * amplitude;
    } else {
        VERTEX.y = UV2.y > 0.5 ? level : ground;
        VERTEX.xz += NORMAL.xz * 0.004;
        // Extend both walls to the same mitred corner after the depth bias.
        if (UV2.x == 0.0 || UV2.x == 1.0) {
            VERTEX.xz += sign(v_xz) * (1.0 - abs(NORMAL.xz)) * 0.004;
        }
    }
    v_below_surface = level - VERTEX.y;
}

void fragment() {
    bool top = v_top > 0.5;
    vec4 water = sample_field(state_water_tex, UV);
    float edge_fade = 1.0;
    float foam_mask = 0.0;
    if (top) {
        float slope = degrees(atan(length(terrain_gradient(UV, world_size))));
        float min_d = mix(0.022, 0.14, smoothstep(18.0, 36.0, slope));
        // Fast, concentrated rills are much shallower than quiet standing water.
        // Keep the old cutoff for still films and diffuse hillside runoff.
        float rapid = smoothstep(2.5, 5.3, length(water.ba));
        min_d = mix(min_d, 0.013, rapid);
        float excess = water.r - min_d;
        // Limit filter expansion so a dry pixel never contributes water.
        float aa = min(min_d, 0.5 * fwidth(excess));
        edge_fade = smoothstep(-aa, mix(0.065, 0.012, rapid) + aa, excess);
        foam_mask = 1.0 - aa_ramp(0.03, 0.27, water.r);
    }
    float absorption = 1.0 - exp(-0.22 * water.r);
    // The top blends over warm sand, while the cut faces retain their original tint.
    vec3 shallow = top ? vec3(0.075, 0.49, 0.67) : vec3(0.27050, 0.66539, 0.63760);
    // Fresh shallow water reflects the olive marsh floor, brine stays blue.
    float fresh = 1.0 - smoothstep(0.15, 0.72, texture(state_climate_tex, UV).a);
    if (top) shallow = mix(shallow, vec3(0.075, 0.42, 0.29), fresh);
    vec3 sediment = top ? vec3(0.59720, 0.33245, 0.13843) : vec3(0.49102, 0.38133, 0.21586);
    vec3 tint = mix(shallow, vec3(0.04971, 0.25016, 0.34191), absorption);
    tint = mix(tint, sediment, 0.65 * (1.0 - exp(-3.0 * water.g)));
    float opacity = mix(0.42, 0.82, absorption);
    float highlight;
    if (top) {
        float speed = length(water.ba);
        opacity += 0.24 * smoothstep(0.12, 0.65, speed) * (1.0 - absorption);
        vec2 axis = speed > 0.001 ? water.ba / speed : vec2(0.8, -0.6);
        float along = dot(v_xz, axis);
        float across = dot(v_xz, vec2(-axis.y, axis.x));
        float phase = along * 1.4 - TIME * (0.6 + min(speed, 1.0));
        float wave = across * 6.3 + TIME * 0.8 + sin(phase + across * 0.85);
        // Rapid changes of flow direction can compress a glint below one pixel.
        float resolved = 1.0 - smoothstep(0.45, 1.6, fwidth(wave));
        float ripple = sin(wave);
        float patches = sin(phase * 1.7 + across) * cos(0.65 * phase - across * 2.2);
        float glint = smoothstep(0.83, 1.0, ripple) * smoothstep(0.12, 0.9, patches)
                    * (0.17 + 0.16 * min(speed, 1.0)) * resolved;
        float foam = foam_mask * (0.21 + 0.075 * ripple * resolved) * edge_fade;
        vec2 wave_slope = vec2(cos(wave), sin(phase)) * (0.066 * resolved);
        NORMAL = mat3(VIEW_MATRIX) * normalize(vec3(wave_slope.x, 1.0, wave_slope.y));
        highlight = glint + foam;
    } else {
        float width = max(0.055, 1.45 * fwidth(v_below_surface));
        highlight = 0.65 * (1.0 - smoothstep(0.0, width, v_below_surface));
    }
    float brush = top ? brush_mask(UV) : 0.0;
    if ((top && edge_fade <= 0.005) || (!top && water.r < 0.008)) {
        discard;
    }
    tint *= vec3(0.76, 1.03, 1.1);
    ALBEDO = mix(tint, vec3(0.77582, 0.97345, 0.89627), highlight);
    ALBEDO = mix(ALBEDO, brush_color.rgb, brush);
    float fresnel = edge_light(NORMAL, VIEW);
    vec3 reflection = mix(vec3(0.025, 0.6, 0.87), tod_mist.rgb, 0.35);
    EMISSION = brush * (brush_color.rgb * 0.48 + vec3(0.085));
    EMISSION += (1.0 - brush) * (reflection * (0.085 + fresnel * 0.4) + tod_rim.rgb * highlight * 0.74);
    if (top) EMISSION += (1.0 - brush) * spring_light(texture(state_env_tex, UV).r);
    ALPHA = min(0.96, opacity + highlight * 0.36 + brush * 0.32) * (top ? edge_fade : 1.0);
    ROUGHNESS = top ? 0.43 : 0.50;
    SPECULAR = 0.22;
}

void light() {
    DIFFUSE_LIGHT += wrapped_diffuse(dot(NORMAL, LIGHT), LIGHT_COLOR, ATTENUATION);
    float nh = max(dot(NORMAL, normalize(LIGHT + VIEW)), 0.0);
    SPECULAR_LIGHT += tod_rim.rgb * (0.17 * smoothstep(0.945, 0.995, nh)
                    + 0.67 * smoothstep(0.995, 0.9995, nh)) * ATTENUATION;
}
