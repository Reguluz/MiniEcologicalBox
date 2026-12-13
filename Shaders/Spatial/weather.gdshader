shader_type spatial;
render_mode unshaded, cull_disabled, depth_draw_never, blend_mix;

#include "field_sampling.gdshaderinc"
#include "toy_light.gdshaderinc"

uniform sampler2D weather_tex : filter_nearest, repeat_disable;
uniform sampler2D environment_tex : filter_linear, repeat_disable;
uniform sampler2D state_water_tex : filter_linear, repeat_disable;
uniform float world_size;
uniform vec2 wind;
uniform bool mist;

varying float opacity;
varying float phase;
varying float seed;
varying float snow;
varying float impact;
varying vec3 board_pos;

void vertex() {
    vec2 uv = INSTANCE_CUSTOM.xy;
    seed = INSTANCE_CUSTOM.z;
    vec4 weather = textureLod(weather_tex, uv, 0.0);
    snow = step(0.000001, weather.a);
    float rate = weather.b + weather.a;
    float strength = smoothstep(0.00048, 0.0038, rate);
    float density = mix(strength, smoothstep(0.00008, 0.0028, rate), snow);
    float threshold = INSTANCE_CUSTOM.w;
    opacity = mist ? weather.g * weather.g : smoothstep(threshold, threshold + 0.07, density);
    impact = 0.0;
    phase = 0.0;
    if (opacity < 0.005) {
        VERTEX = vec3(0.0);
    } else {
        vec2 flow = wind + textureLod(environment_tex, uv, 0.0).gb;
        vec3 side = INV_VIEW_MATRIX[0].xyz;
        vec3 up = INV_VIEW_MATRIX[1].xyz;
        vec2 corner = VERTEX.xy * 2.0;
        vec2 xz = (uv - 0.5) * world_size;
        float y = surface_y(uv) + sample_field(state_water_tex, uv).r * height_scale;
        vec3 center = vec3(xz.x, y, xz.y);
        // Keep tiny flakes and streaks at least a pixel wide in an overview.
        float distance_to_eye = length(CAMERA_POSITION_WORLD - center);
        float pixel = clamp(distance_to_eye / VIEWPORT_SIZE.y, 0.002, 0.085);
        opacity *= smoothstep(0.4, 2.0, distance_to_eye);
        if (mist) {
            phase = fract(TIME * 0.047 + seed);
            center.xz += (phase - 0.5) * flow * 1.65;
            center.y += 0.28 + threshold * 0.67 + 0.09 * sin(TIME * 0.58 + seed * 52.0);
            opacity *= sin(phase * 3.14159) * 0.41;
            VERTEX = center + side * corner.x * (2.6 + seed)
                   + up * corner.y * (0.86 + 0.52 * threshold);
        } else if (snow > 0.5) {
            phase = fract(TIME * (0.26 + 0.13 * seed) + seed);
            float fall = 1.0 - phase;
            float sway = TIME * 1.75 + seed * 90.0;
            center.xz += -flow * fall * 0.64 + vec2(sin(sway), cos(sway * 0.7)) * 0.16;
            center.y += fall * 4.4;
            opacity *= smoothstep(0.0, 0.14, fall) * smoothstep(0.0, 0.09, phase) * 0.92;
            VERTEX = center + (side * corner.x + up * corner.y) * (0.011 + 0.022 * seed + pixel * 1.4);
        } else {
            phase = fract(TIME * (1.52 + seed * 0.58) + seed);
            if (phase < 0.86) {
                vec3 slope = vec3(-flow.x * 0.14, 1.0, -flow.y * 0.14);
                center += slope * (4.6 * (1.0 - phase / 0.86));
                opacity *= smoothstep(0.0, 0.08, phase) * (0.36 + 0.29 * strength);
                vec3 across = normalize(cross(slope, INV_VIEW_MATRIX[2].xyz) + 0.0001 * side);
                VERTEX = center + across * corner.x * (0.0035 + pixel * 0.76)
                       + slope * corner.y * (0.125 + 0.115 * seed + pixel * 2.0);
            } else {
                impact = (phase - 0.86) / 0.14;
                opacity *= 0.72 * (1.0 - impact);
                center.y += 0.018;
                VERTEX = center + vec3(corner.x, 0.0, corner.y) * (0.028 + 0.095 * impact);
            }
        }
    }
    board_pos = VERTEX;
}

void fragment() {
    vec2 p = UV * 2.0 - 1.0;
    float radius = length(p);
    float alpha = opacity;
    vec3 tint = vec3(0.74, 0.89, 1.0);
    if (mist) {
        // The transparent water writes depth. Feather each bank at the
        // local waterline so it never ends in a hard horizontal cut.
        vec2 uv = board_pos.xz / world_size + 0.5;
        float level = elevation(textureLod(state_geo_tex, uv, 0.0)) + textureLod(state_water_tex, uv, 0.0).r;
        alpha *= smoothstep(0.0, 0.4, board_pos.y - level * height_scale);
        alpha *= 1.0 - smoothstep(0.476, 0.5, max(abs(uv.x - 0.5), abs(uv.y - 0.5)));
        float drift = smooth_grain(p * vec2(3.0, 2.0) + vec2(seed * 72.0, phase));
        alpha *= (1.0 - smoothstep(0.08, 1.0, radius)) * (0.48 + 0.63 * drift);
        tint = vec3(0.85, 0.92, 0.96);
    } else if (snow > 0.5) {
        alpha *= 1.0 - smoothstep(0.43, 1.0, radius);
        tint = vec3(1.0);
    } else if (impact > 0.0) {
        alpha *= 1.0 - smoothstep(0.04, 0.23, abs(radius - 0.72));
    } else {
        alpha *= (1.0 - smoothstep(0.0, 1.0, abs(p.x))) * (1.0 - p.y * p.y);
    }
    ALBEDO = mix(tint, tod_mist.rgb, mist ? 0.48 : 0.16);
    ALPHA = alpha;
}
