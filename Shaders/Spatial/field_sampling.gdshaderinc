uniform sampler2D state_geo_tex : filter_linear, repeat_disable;
uniform float height_scale = 0.25;
uniform float base_thickness = 6.0;

uniform bool brush_active = false;
uniform vec2 brush_uv;
uniform float brush_radius_uv = 0.07;
uniform vec2 brush_drag_dir;
uniform vec4 brush_color : source_color = vec4(1.0);

// A translucent wash with a broad feather on either side of the working radius.
float brush_mask(vec2 uv) {
    if (!brush_active) return 0.0;
    vec2 p = (uv - brush_uv) / max(brush_radius_uv, 0.00001);
    float r = length(p);
    float px = clamp(fwidth(r), 0.002, 0.18);
    float wash = 1.0 - smoothstep(0.3, 1.14, r);
    float glow = 1.0 - smoothstep(0.0, 0.235 + px, abs(r - 0.965));
    float mark = 0.37 * (1.0 - smoothstep(0.0, 0.085 + px, r));
    if (dot(brush_drag_dir, brush_drag_dir) > 0.5) {
        vec2 q = vec2(dot(p, brush_drag_dir), abs(dot(p, vec2(-brush_drag_dir.y, brush_drag_dir.x))));
        vec2 arm = vec2(-0.26, 0.22);
        q.x -= 0.64;
        float d = length(q - arm * clamp(dot(q, arm) / dot(arm, arm), 0.0, 1.0));
        mark = max(mark, 0.56 * (1.0 - smoothstep(0.0, 0.074 + fwidth(d), d)));
    }
    return brush_color.a * (0.14 * wash + 0.49 * glow + mark);
}

// Pair adjacent cubic B-spline weights on each axis. The four linear fetches
// reconstruct the separable 4x4 kernel, with texel centers at integer p.
vec4 cubic_tile(sampler2D field, vec2 uv, vec2 bounds_y) {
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
    // Clamp the paired taps, not just the query, to the current tile.
    lo.y = max(lo.y, bounds_y.x);
    hi.y = min(hi.y, bounds_y.y);
    return mix(mix(textureLod(field, lo, 0.0), textureLod(field, vec2(hi.x, lo.y), 0.0), b.x),
               mix(textureLod(field, vec2(lo.x, hi.y), 0.0), textureLod(field, hi, 0.0), b.x), b.y);
}

vec4 sample_field(sampler2D field, vec2 uv) {
    return cubic_tile(field, uv, vec2(0.0, 1.0));
}

float elevation(vec4 geo) {
    return geo.r + geo.g + 0.35 * geo.a;
}

uniform sampler2D master_height : filter_linear, repeat_disable;
uniform sampler2D terrain_changes : filter_linear, repeat_disable;
uniform sampler2D water_changes : filter_linear, repeat_disable;
uniform float domain_m = 256.0;
uniform float water_datum = 0.0;

vec2 tile_value(sampler2D atlas, vec2 local, float layer, float layers) {
    float half_texel = 0.5 / float(textureSize(atlas, 0).x);
    vec2 uv = vec2(local.x, (layer + local.y) / layers);
    vec2 bounds = (layer + vec2(half_texel, 1.0 - half_texel)) / layers;
    return cubic_tile(atlas, uv, bounds).rg;
}

// All windows share metre coordinates. Cross-fade in the overlap before
// the fine tile ends so neither the value nor the slope jumps at a seam.
vec2 atlas_pair(sampler2D atlas, vec2 meters) {
    vec2 size = vec2(textureSize(atlas, 0));
    float layers = size.y / size.x;
    float radius = max(abs(meters.x), abs(meters.y));
    float layer = min(layers - 1.0, ceil(log2(max(1.0, radius / 128.0))));
    vec2 local = meters / exp2(8.0 + layer);
    vec2 value = tile_value(atlas, local + 0.5, layer, layers);
    float blend = smoothstep(0.445, 0.5, max(abs(local.x), abs(local.y)));
    if (blend > 0.0 && layer + 1.0 < layers) {
        vec2 coarse = tile_value(atlas, local * 0.5 + 0.5, layer + 1.0, layers);
        value = mix(value, coarse, blend);
    }
    return value;
}

float atlas_value(sampler2D atlas, vec2 meters) {
    return atlas_pair(atlas, meters).r;
}

float terrain_m(vec2 uv) {
    vec2 m = (uv-0.5)*domain_m;
    vec2 base_uv = m/16384.0+0.5;
    // Keep the same reconstruction kernel through the full drag.
    float h = sample_field(master_height,base_uv).r;
    return h + atlas_value(terrain_changes, m);
}

float water_depth_at(vec2 uv,float h) {
    float extra = atlas_value(water_changes, (uv-0.5)*domain_m);
    return max(0.0,max(0.0,water_datum-h)+extra);
}

float water_depth(vec2 uv) {
    return water_depth_at(uv,terrain_m(uv));
}

// Compress local relief more strongly than the long mountain ranges.
// The datum, water columns, shoreline skirts and roots all use this scale.
float relief(vec2 uv) {
    float extent = 256.0/domain_m;
    float factor = min(1.0,sqrt(extent*extent + 3.0*dot(uv-0.5,uv-0.5)));
    return height_scale*pow(factor,0.56);
}

float surface_y(vec2 uv) {
    return max(terrain_m(uv)*relief(uv),-base_thickness+0.25);
}

vec2 terrain_gradient(vec2 uv, float world_size) {
    float step_uv = max(1.0/1024.0,0.92/domain_m);
    vec2 dx = vec2(step_uv,0.0);
    vec2 delta = vec2(surface_y(uv+dx)-surface_y(uv-dx),surface_y(uv+dx.yx)-surface_y(uv-dx.yx));
    return delta/(2.0*step_uv*world_size);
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

// Integer hashing gives a shared lattice corner exactly the same value
// from either side, including at large or negative metre coordinates.
float corner_noise(ivec2 cell) {
    uint h = uint(cell.x) * 0x9e3779b9u ^ uint(cell.y) * 0x85ebca6bu;
    h = (h ^ (h >> 16u)) * 0x7feb352du;
    h = (h ^ (h >> 15u)) * 0x846ca68bu;
    return float(h ^ (h >> 16u)) / 4294967296.0;
}

float smooth_grain(vec2 p) {
    ivec2 cell = ivec2(floor(p));
    vec2 f = smoothstep(vec2(0.0), vec2(1.0), fract(p));
    float value = mix(mix(corner_noise(cell), corner_noise(cell + ivec2(1, 0)), f.x),
                      mix(corner_noise(cell + ivec2(0, 1)), corner_noise(cell + ivec2(1)), f.x), f.y);
    return mix(value, 0.5, smoothstep(0.6, 1.5, length(fwidth(p))));
}
