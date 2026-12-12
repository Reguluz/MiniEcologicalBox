shader_type spatial;
render_mode blend_mix, depth_draw_always, cull_disabled;

uniform sampler2D state_geo_tex : filter_linear, repeat_disable;
uniform sampler2D state_water_tex : filter_linear, repeat_disable;
uniform float height_scale = 0.25;
uniform float world_size = 64.0;

varying float v_water_d;
varying float v_slope_deg;
varying float v_suspended_sed;
varying vec2 v_flow;
varying vec2 v_xz;
varying float v_below_surface;
varying flat float v_top;

float terrain_y(vec2 uv) {
    vec4 geo = textureLod(state_geo_tex, uv, 0.0);
    return (geo.r + geo.g + 0.35 * geo.a) * height_scale;
}

void vertex() {
    vec4 geo = textureLod(state_geo_tex, UV, 0.0);
    vec4 water = textureLod(state_water_tex, UV, 0.0);
    float h = geo.r + geo.g + 0.35 * geo.a;
    v_water_d = water.r;
    v_suspended_sed = water.g;
    v_flow = water.ba;
    v_xz = VERTEX.xz;
    v_top = COLOR.r;
    v_slope_deg = 0.0;
    float level = (h + water.r) * height_scale;
    if (COLOR.r > 0.5) {
        float grid_res = float(textureSize(state_geo_tex, 0).x);
        float texel = 1.0 / grid_res;
        vec2 step_x = vec2(texel, 0.0);
        vec2 step_z = vec2(0.0, texel);
        vec2 delta = vec2(terrain_y(UV + step_x) - terrain_y(UV - step_x),
                          terrain_y(UV + step_z) - terrain_y(UV - step_z));
        // Match the terrain's one-sided slope at the rim.
        vec2 span = vec2(1.0) + step(vec2(texel), min(UV, 1.0 - UV));
        vec2 gradient = delta / (span * world_size / max(grid_res - 1.0, 1.0));
        v_slope_deg = degrees(atan(length(gradient)));
        float eff_d = mix(-0.04, water.r, smoothstep(0.004, 0.035, water.r));
        float edge = 0.5 * world_size - max(abs(VERTEX.x), abs(VERTEX.z));
        float ripple = sin(dot(v_xz, vec2(0.82, 1.31)) + TIME * 0.88)
                     * sin(dot(v_xz, vec2(1.25, -0.47)) - TIME * 0.63);
        float amplitude = 0.012 * smoothstep(0.06, 0.55, water.r) * smoothstep(0.0, 1.0, edge);
        VERTEX.y = (h + eff_d) * height_scale + ripple * amplitude;
    } else {
        VERTEX.y = UV2.y > 0.5 ? level : h * height_scale;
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
    float min_d = mix(0.022, 0.14, smoothstep(18.0, 36.0, v_slope_deg));
    float edge_fade = smoothstep(min_d, min_d + 0.065, v_water_d);
    if ((top && edge_fade <= 0.005) || (!top && v_water_d < 0.008)) {
        discard;
    }

    float absorption = 1.0 - exp(-0.22 * v_water_d);
    // The top blends over warm sand, while the cut faces retain their original tint.
    vec3 shallow = top ? vec3(0.15593, 0.52099, 0.66539) : vec3(0.27050, 0.66539, 0.63760);
    vec3 sediment = top ? vec3(0.59720, 0.33245, 0.13843) : vec3(0.49102, 0.38133, 0.21586);
    vec3 tint = mix(shallow, vec3(0.04971, 0.25016, 0.34191), absorption);
    tint = mix(tint, sediment, 0.65 * (1.0 - exp(-3.0 * v_suspended_sed)));
    float opacity = mix(0.42, 0.82, absorption);
    float highlight;
    if (top) {
        float speed = length(v_flow);
        vec2 axis = speed > 0.001 ? v_flow / speed : vec2(0.8, -0.6);
        float along = dot(v_xz, axis);
        float across = dot(v_xz, vec2(-axis.y, axis.x));
        float phase = along * 1.4 - TIME * (0.6 + min(speed, 1.0));
        float ripple = sin(across * 6.3 + TIME * 0.8 + sin(phase + across * 0.85));
        float patches = sin(phase * 1.7 + across) * cos(0.65 * phase - across * 2.2);
        float glint = smoothstep(0.83, 1.0, ripple) * smoothstep(0.12, 0.9, patches)
                    * (0.17 + 0.16 * min(speed, 1.0));
        float foam = (1.0 - smoothstep(0.03, 0.27, v_water_d)) * (0.21 + 0.075 * ripple) * edge_fade;
        highlight = glint + foam;
    } else {
        float width = max(0.055, 1.45 * fwidth(v_below_surface));
        highlight = 0.65 * (1.0 - smoothstep(0.0, width, v_below_surface));
    }
    ALBEDO = mix(tint, vec3(0.77582, 0.97345, 0.89627), highlight);
    ALPHA = min(0.94, opacity + highlight * 0.36) * (top ? edge_fade : 1.0);
    ROUGHNESS = top ? 0.43 : 0.50;
    SPECULAR = 0.22;
}
