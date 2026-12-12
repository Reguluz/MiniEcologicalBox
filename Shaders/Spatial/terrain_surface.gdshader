shader_type spatial;
render_mode cull_back, diffuse_burley, specular_schlick_ggx;

uniform sampler2D state_water_tex : filter_linear, repeat_disable;
uniform sampler2D state_climate_tex : filter_linear, repeat_disable;
uniform float world_size = 64.0;
uniform int grid_res = 256;
uniform int overlay_mode = 0;

varying vec3 v_local_pos;
varying vec3 v_world_pos;
varying vec3 v_world_normal;
varying vec4 v_geo;
varying vec4 v_water;
varying vec4 v_climate;
varying float v_slope_deg;

uniform sampler2D state_geo_tex : filter_linear, repeat_disable;
uniform float height_scale = 0.25;
uniform float base_thickness = 6.0;

float elevation(vec4 geo) {
    return geo.r + geo.g + 0.35 * geo.a;
}

float surface_y(vec4 geo) {
    return max(elevation(geo) * height_scale, -base_thickness + 0.25);
}

float sample_y(vec2 uv) {
    return surface_y(textureLod(state_geo_tex, uv, 0.0));
}

void vertex() {
    v_geo = textureLod(state_geo_tex, UV, 0.0);
    v_water = textureLod(state_water_tex, UV, 0.0);
    v_climate = textureLod(state_climate_tex, UV, 0.0);
    VERTEX.y = surface_y(v_geo);

    float texel = 1.0 / float(grid_res);
    vec2 step_x = vec2(texel, 0.0);
    vec2 step_z = vec2(0.0, texel);
    vec2 delta = vec2(sample_y(UV + step_x) - sample_y(UV - step_x),
                      sample_y(UV + step_z) - sample_y(UV - step_z));
    // Clamp sampling duplicates the outside neighbor, so use one-sided differences there.
    vec2 span = vec2(1.0) + step(vec2(texel), min(UV, 1.0 - UV));
    vec2 gradient = delta / (span * world_size / float(grid_res - 1));
    NORMAL = normalize(vec3(-gradient.x, 1.0, -gradient.y));
    v_slope_deg = degrees(atan(length(gradient)));
    v_local_pos = VERTEX;
    v_world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
    v_world_normal = MODEL_NORMAL_MATRIX * NORMAL;
}

float grain(vec2 p) {
    vec3 q = fract(p.xyx * vec3(0.1031, 0.1030, 0.0973));
    q += dot(q, q.yzx + 33.33);
    return fract((q.x + q.y) * q.z);
}

float stone(vec2 p) {
    float fold = 0.42 * sin(p.x * 0.79 + sin(p.y)) + 0.11 * sin(p.x * 2.3);
    return 0.5 + 0.28 * sin(p.y * 3.2 + fold) + 0.16 * sin(p.x * 1.35 + p.y + fold);
}

void fragment() {
    float h = elevation(v_geo);
    float wet = max(v_climate.g, smoothstep(0.0, 0.12, v_water.r));
    vec3 soil = mix(vec3(0.73791, 0.55201, 0.34191), vec3(0.47353, 0.39676, 0.27050), wet);
    float moss = smoothstep(0.34, 0.95, wet) * (1.0 - v_climate.a);
    moss *= (1.0 - smoothstep(0.015, 0.06, v_water.r))
          * (1.0 - smoothstep(16.0, 26.0, v_slope_deg))
          * smoothstep(2.0, 9.0, v_climate.r);
    soil = mix(soil, vec3(0.34670, 0.47932, 0.26636), 0.46 * moss);
    soil = mix(soil, vec3(0.80695, 0.67954, 0.48515), 1.0 - smoothstep(0.1, 2.85, abs(h)));

    float cliff = max(smoothstep(28.0, 36.0, v_slope_deg), 1.0 - smoothstep(0.035, 0.08, v_geo.g));
    vec3 w = pow(abs(normalize(v_world_normal)), vec3(4.0));
    w /= dot(w, vec3(1.0));
    float veins = dot(w, vec3(stone(v_world_pos.zy), stone(v_world_pos.xz), stone(v_world_pos.xy)));
    vec3 rock = mix(vec3(0.32314, 0.31399, 0.30054), vec3(0.21223, 0.22323, 0.24228), veins);
    vec3 tint = mix(soil, rock, cliff);
    tint *= 0.973 + 0.054 * grain(floor(v_world_pos.xz * 9.0));
    float snow = smoothstep(0.02, 0.55, v_geo.a);
    tint = mix(tint, vec3(0.90466, 0.93011, 0.96469), snow);

    if (overlay_mode == 1) {
        tint = mix(tint, vec3(0.07036, 0.42869, 0.51492), 0.53 * v_climate.g);
        tint = mix(tint, vec3(0.79130, 0.32314, 0.05613), 0.60 * v_climate.a);
    } else if (overlay_mode == 2) {
        tint = mix(tint, mix(vec3(0.12477, 0.32314, 0.68669), vec3(1.00000, 0.40724, 0.16203), smoothstep(-8.0, 28.0, v_climate.r)), 0.58);
    } else if (overlay_mode == 3) {
        float level = v_local_pos.y / (5.0 * height_scale);
        float edge = max(fwidth(level), 0.005);
        float line = 1.0 - smoothstep(0.0, edge, abs(fract(level + 0.5) - 0.5));
        tint = mix(tint, vec3(0.62396, 0.19120, 0.08022), 0.54 * smoothstep(24.0, 40.0, v_slope_deg));
        tint = mix(tint, vec3(0.09990, 0.09759, 0.05613), 0.52 * line);
    }
    ALBEDO = tint;
    ROUGHNESS = mix(0.93, 0.75, wet);
    SPECULAR = 0.24;
}
