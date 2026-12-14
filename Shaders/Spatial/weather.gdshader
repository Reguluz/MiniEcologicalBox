shader_type spatial;
render_mode unshaded, cull_disabled, depth_draw_never, blend_mix;
global uniform vec4 air_phase;

#include "field_sampling.gdshaderinc"
#include "toy_light.gdshaderinc"

uniform sampler2D weather_tex : filter_nearest, repeat_disable;
uniform sampler2D environment_tex : filter_linear, repeat_disable;
uniform float world_size;
uniform vec2 wind;

uniform float blizzard;

varying float opacity;
varying float phase;
varying float seed;
varying float snow;
varying float impact;


void vertex() {
    vec2 uv = INSTANCE_CUSTOM.xy;
    seed = INSTANCE_CUSTOM.z;
    vec4 weather = textureLod(weather_tex, uv, 0.0);
    snow = step(0.000001, weather.a);
    float mm = weather.b * 1000.0;
    float strength = smoothstep(0.45, 4.2, mm);
    float threshold = INSTANCE_CUSTOM.w;
    // Use the local liquid rate for both drop count and energy. Reserve
    // long, bright streaks for sustained heavy precipitation.
    float density = mix(strength, smoothstep(0.00008, 0.0028, weather.a), snow);
    opacity = smoothstep(threshold, threshold + 0.055, density);
    if (snow > 0.5) opacity *= 1.0-smoothstep(0.49,0.65,threshold);
    else opacity *= mix(0.16, 1.0, smoothstep(0.85, 3.6, mm));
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
        float y = surface_y(uv) + water_depth(uv) * relief(uv);
        vec3 center = vec3(xz.x, y, xz.y);
        // Keep tiny flakes and streaks at least a pixel wide in an overview.
        float distance_to_eye = length(CAMERA_POSITION_WORLD - center);
        float pixel = clamp(distance_to_eye / VIEWPORT_SIZE.y, 0.002, 0.085);
        opacity *= smoothstep(0.4, 2.0, distance_to_eye);
        if (snow > 0.5) {
            phase = fract(air_phase.w * round(26.0 + 13.0 * seed) + seed);
            float fall = 1.0 - phase;
            float sway = air_phase.y + seed * 90.0;
            center.xz += -flow * fall * (0.64+blizzard*2.5)
                       + vec2(sin(sway), cos(air_phase.z + seed * 63.0)) * (0.16+blizzard*0.47);
            center.y += fall * (4.4+blizzard*(5.0+6.0*seed));
            opacity *= smoothstep(0.0, 0.14, fall) * smoothstep(0.0, 0.24, phase) * 0.88;
            vec3 gust = vec3(-flow.x,1.0,-flow.y);
            VERTEX = center + (side*corner.x + (up+0.29*blizzard*gust)*corner.y)
                   * (0.014+0.036*seed+pixel*(0.52+0.62*seed));
        } else {
            phase = fract(air_phase.w * round(152.0 + seed * 58.0) + seed);
            if (phase < 0.86) {
                vec3 slope = vec3(-flow.x * 0.14, 1.0, -flow.y * 0.14);
                center += slope * ((2.2+(6.4+5.5*seed)*strength) * (1.0 - phase / 0.86));
                opacity *= smoothstep(0.0, 0.24, phase) * (0.18 + 0.14 * strength);
                vec3 across = normalize(cross(slope, INV_VIEW_MATRIX[2].xyz) + 0.0001 * side);
                VERTEX = center + across * corner.x * (0.0035 + pixel * 0.52)
                       + slope * corner.y * (0.035 + strength * (0.065 + 0.095 * seed + pixel));
            } else {
                impact = (phase - 0.86) / 0.14;
                opacity *= 0.72 * (1.0 - impact);
                center.y += 0.018;
                VERTEX = center + vec3(corner.x, 0.0, corner.y) * (0.028 + 0.095 * impact);
            }
        }
    }
}

void fragment() {
    vec2 p = UV * 2.0 - 1.0;
    float radius = length(p);
    float alpha = opacity;
    vec3 tint = vec3(0.74, 0.89, 1.0);
    if (snow > 0.5) {
        alpha *= 1.0 - smoothstep(0.43, 1.0, radius);
        tint = vec3(1.0);
    } else if (impact > 0.0) {
        alpha *= 1.0 - smoothstep(0.04, 0.23, abs(radius - 0.72));
    } else {
        // MSAA may shade at a pixel centre outside a subpixel, end-on streak.
        // Extrapolated UVs must never subtract HDR light from the background.
        alpha *= (1.0 - smoothstep(0.0, 1.0, abs(p.x))) * max(0.0, 1.0 - p.y * p.y);
    }
    ALBEDO = mix(tint, tod_mist.rgb, 0.16);
    ALPHA = clamp(alpha, 0.0, 1.0);
}
