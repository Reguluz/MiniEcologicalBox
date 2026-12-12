uniform sampler2D state_geo_tex : filter_linear, repeat_disable;
uniform float height_scale = 0.25;
uniform float base_thickness = 6.0;

uniform bool brush_active = false;
uniform vec2 brush_uv;
uniform float brush_radius_uv = 0.07;
uniform vec2 brush_drag_dir;
uniform vec4 brush_color : source_color = vec4(1.0);

// A constant screen-space rim surrounds a soft wash. The chevron follows the drag.
float brush_mask(vec2 uv) {
    if (!brush_active) return 0.0;
    vec2 p = (uv - brush_uv) / max(brush_radius_uv, 0.00001);
    float r = length(p);
    float px = clamp(fwidth(r), 0.002, 0.18);
    float rim = 1.0 - smoothstep(0.55 * px, 1.75 * px, abs(r - 1.0));
    float glow = 1.0 - smoothstep(0.0, 0.09 + px, abs(r - 1.0));
    float mark = 1.0 - smoothstep(px, 2.3 * px, r);
    if (dot(brush_drag_dir, brush_drag_dir) > 0.5) {
        vec2 q = vec2(dot(p, brush_drag_dir), abs(dot(p, vec2(-brush_drag_dir.y, brush_drag_dir.x))));
        vec2 arm = vec2(-0.26, 0.22);
        q.x -= 0.64;
        float d = length(q - arm * clamp(dot(q, arm) / dot(arm, arm), 0.0, 1.0));
        mark = max(mark, 1.0 - smoothstep(0.015, 0.025 + fwidth(d), d));
    }
    return brush_color.a * clamp(max(rim, mark) + 0.24 * glow + 0.09 * (1.0 - smoothstep(0.7, 1.0, r)), 0.0, 1.0);
}

// Pair adjacent cubic B-spline weights on each axis. The four linear fetches
// reconstruct the separable 4x4 kernel, with texel centers at integer p.
vec4 sample_field(sampler2D field, vec2 uv) {
    vec2 size = vec2(textureSize(field, 0));
    vec2 p = uv * size - 0.5;
    vec2 t = fract(p);
    vec2 s = 1.0 - t;
    vec2 w0 = s * s * s / 6.0;
    vec2 w1 = (4.0 - 6.0 * t * t + 3.0 * t * t * t) / 6.0;
    vec2 w3 = t * t * t / 6.0;
    vec2 a = w0 + w1;
    vec2 b = 1.0 - a;
    vec2 center = floor(p) + 0.5;
    vec2 lo = (center - w0 / a) / size;
    vec2 hi = (center + 1.0 + w3 / b) / size;
    return mix(mix(textureLod(field, lo, 0.0), textureLod(field, vec2(hi.x, lo.y), 0.0), b.x),
               mix(textureLod(field, vec2(lo.x, hi.y), 0.0), textureLod(field, hi, 0.0), b.x), b.y);
}

float elevation(vec4 geo) {
    return geo.r + geo.g + 0.35 * geo.a;
}

float surface_y(vec2 uv) {
    return max(elevation(sample_field(state_geo_tex, uv)) * height_scale, -base_thickness + 0.25);
}

vec2 terrain_gradient(vec2 uv, float world_size) {
    vec2 size = vec2(textureSize(state_geo_tex, 0));
    vec2 texel = 1.0 / size;
    // Shorten the difference interval continuously at the four outer cell centers.
    vec2 lo = max(uv - texel, 0.5 * texel);
    vec2 hi = min(uv + texel, 1.0 - 0.5 * texel);
    vec2 delta = vec2(surface_y(vec2(hi.x, uv.y)) - surface_y(vec2(lo.x, uv.y)),
                      surface_y(vec2(uv.x, hi.y)) - surface_y(vec2(uv.x, lo.y)));
    return delta * (size - 1.0) / ((hi - lo) * size * world_size);
}

float aa_ramp(float low, float high, float value) {
    float half_pixel = 0.5 * fwidth(value);
    return smoothstep(low - half_pixel, high + half_pixel, value);
}

float grain(vec2 p) {
    vec3 q = fract(p.xyx * vec3(0.1031, 0.1030, 0.0973));
    q += dot(q, q.yzx + 33.33);
    return fract((q.x + q.y) * q.z);
}

float smooth_grain(vec2 p) {
    vec2 cell = floor(p);
    vec2 f = smoothstep(vec2(0.0), vec2(1.0), fract(p));
    float value = mix(mix(grain(cell), grain(cell + vec2(1.0, 0.0)), f.x),
                      mix(grain(cell + vec2(0.0, 1.0)), grain(cell + vec2(1.0)), f.x), f.y);
    return mix(value, 0.5, smoothstep(0.6, 1.5, length(fwidth(p))));
}
