shader_type spatial;
render_mode unshaded, cull_disabled, depth_draw_never;
global uniform vec4 air_phase;

#include "field_sampling.gdshaderinc"
#include "toy_light.gdshaderinc"

uniform sampler2D state_water_tex : filter_linear, repeat_disable;
uniform float world_size;
uniform vec2 offset_uv;
uniform vec2 direction;
uniform float intensity;
uniform float strength;
varying float visibility;

float top_at(vec2 uv) {
    return surface_y(uv) + water_depth(uv) * relief(uv);
}

void vertex() {
    float seed = VERTEX.y;
    vec2 center = (fract(VERTEX.xz + offset_uv) - 0.5) * world_size;
    float t = UV.x;
    float arc = sin(seed * 42.0 + air_phase.x + 5.0 * t);
    vec2 lateral = vec2(-direction.y, direction.x);
    vec2 p = center + direction * ((t - 0.5) * (2.6 + seed * 3.4 + intensity * 3.0))
                    + lateral * arc * (0.14 + 0.28 * seed);
    vec2 uv = p / world_size + 0.5;
    // Smooth the streamline over jagged ridges and sharp water banks.
    vec2 step_uv = direction * 0.48 / world_size;
    float floor_y = 0.375 * top_at(uv)
                  + 0.25 * (top_at(uv - step_uv) + top_at(uv + step_uv))
                  + 0.0625 * (top_at(uv - 2.0 * step_uv) + top_at(uv + 2.0 * step_uv));
    float lift = 0.75 + seed * 2.6 + 0.21 * arc;
    float width = (0.032 + 0.104 * intensity) * sin(3.14159 * t);
    VERTEX = vec3(p.x, floor_y + lift, p.y);
    VERTEX += INV_VIEW_MATRIX[1].xyz * ((UV.y - 0.5) * width * 1.7);
    visibility = smoothstep(0.0, 2.0, world_size * 0.5 - max(abs(p.x), abs(p.y)))
               * smoothstep(0.0, 2.0, world_size * 0.5 - max(abs(center.x), abs(center.y)));
}

void fragment() {
    float edge = 1.0 - smoothstep(0.2, 0.5, abs(UV.y - 0.5));
    float pulse = smoothstep(0.0, 0.75, UV.x) * (1.0 - smoothstep(0.8, 1.0, UV.x));
    ALBEDO = mix(vec3(0.74, 1.06, 1.12), tod_rim.rgb, 0.21);
    ALPHA = visibility * edge * strength * (0.24 + intensity * 0.76) * (0.45 + 0.55 * pulse);
}
