shader_type spatial;
render_mode cull_back, diffuse_burley, specular_schlick_ggx;

#include "field_sampling.gdshaderinc"
#include "toy_light.gdshaderinc"

uniform sampler2D state_water_tex : filter_linear, repeat_disable;
uniform sampler2D state_climate_tex : filter_linear, repeat_disable;
uniform float world_size = 64.0;
uniform sampler2D state_env_tex : filter_linear, repeat_disable;
uniform float sea_level;
varying float snow_glaze;
uniform int overlay_mode = 0;

uniform sampler2DArray substrates : filter_linear_mipmap_anisotropic, repeat_enable;
varying vec3 v_world_pos;

// Paired linear slices: tangent slopes / height / AO, then albedo / roughness.
struct Lattice {
    vec2 a;
    vec2 b;
    vec2 c;
    vec3 bary;
    vec2 dx;
    vec2 dy;
};

vec2 vertex_offset(vec2 cell) {
    uvec2 h = uvec2(ivec2(cell)) * 1664525u + 1013904223u;
    h.x += h.y * 1664525u;
    h.y += h.x * 1664525u;
    h ^= h >> uvec2(16u);
    h *= 2246822519u;
    h ^= h >> uvec2(13u);
    return vec2(h >> uvec2(8u)) * (1.0 / 16777216.0);
}

Lattice triangle_grid(vec2 uv) {
    // Differentiate before the discontinuous cell lookup, outside material branches.
    vec2 dx = dFdx(uv);
    vec2 dy = dFdy(uv);
    vec2 grid = vec2(uv.x - uv.y * 0.57735027, uv.y * 1.15470054) * 1.55;
    vec2 cell = floor(grid);
    vec2 f = fract(grid);
    float upper = step(1.0, f.x + f.y);
    vec3 bary = vec3(abs(1.0 - f.x - f.y), mix(f, 1.0 - f.yx, upper));
    return Lattice(uv + vertex_offset(cell + upper),
                   uv + vertex_offset(cell + vec2(1.0, 0.0)),
                   uv + vertex_offset(cell + vec2(0.0, 1.0)), bary, dx, dy);
}

struct SamplePair {
    vec4 shape;
    vec4 paint;
};

SamplePair tap(vec2 uv, float slice, vec2 dx, vec2 dy) {
    return SamplePair(textureGrad(substrates, vec3(uv, slice), dx, dy),
                      textureGrad(substrates, vec3(uv, slice + 1.0), dx, dy));
}

SamplePair StochasticSampling(Lattice grid, float slice, SamplePair mean) {
    SamplePair a = tap(grid.a, slice, grid.dx, grid.dy);
    SamplePair b = tap(grid.b, slice, grid.dx, grid.dy);
    SamplePair c = tap(grid.c, slice, grid.dx, grid.dy);
    // Preserve zero mass on shared edges. Normalize the actual height-biased
    // weights by their L2 norm (equivalent to L1 blending then variance gain).
    vec3 height = vec3(a.shape.b, b.shape.b, c.shape.b);
    vec3 w = grid.bary * grid.bary * exp2(2.1 * (height - mean.shape.b));
    w *= inversesqrt(dot(w, w));
    return SamplePair(mean.shape + w.x*(a.shape-mean.shape) + w.y*(b.shape-mean.shape) + w.z*(c.shape-mean.shape),
                      mean.paint + w.x*(a.paint-mean.paint) + w.y*(b.paint-mean.paint) + w.z*(c.paint-mean.paint));
}

SamplePair terrain_layers(Lattice grid, float coverage[7]) {
    vec4 mean_shape = vec4(0.0);
    vec4 mean_paint = vec4(0.0);
    vec4 shape = vec4(0.0);
    vec4 paint = vec4(0.0);
    float mass = 0.0;
    float energy = 0.0;
    for (int i = 0; i < 7; i++) {
        if (coverage[i] <= 0.0001) { continue; }
        float slice = 2.0 * float(i);
        // The final 1x1 mip is the per-material mean in linear space.
        SamplePair mean = SamplePair(textureLod(substrates, vec3(0.5, 0.5, slice), 9.0),
                                     textureLod(substrates, vec3(0.5, 0.5, slice+1.0), 9.0));
        SamplePair layer = StochasticSampling(grid, slice, mean);
        // High stones protrude through snow, grass and silt. Preserve differences
        // between biome means, compensating variance only in the local details.
        float weight = coverage[i] * coverage[i] * exp2(10.0 * (layer.shape.b - mean.shape.b));
        mass += weight;
        energy += weight * weight;
        mean_shape += weight * mean.shape;
        mean_paint += weight * mean.paint;
        shape += weight * (layer.shape - mean.shape);
        paint += weight * (layer.paint - mean.paint);
    }
    float gain = inversesqrt(max(energy, 1e-10));
    return SamplePair(mean_shape / max(mass, 1e-5) + shape * gain,
                      mean_paint / max(mass, 1e-5) + paint * gain);
}

uniform sampler2D niche_highlight_tex : filter_linear, repeat_disable;
uniform bool niche_active = false;

void vertex() {
    VERTEX.y = surface_y(UV);
    v_world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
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
    vec2 p = v_world_pos.xz;
    float patch = smooth_grain(p * 0.92);
    float shore = 1.0 - aa_ramp(0.1, 2.85, abs(h - sea_level));
    float gentle = 1.0 - aa_ramp(16.0, 27.0, slope_deg);
    float fresh = 1.0 - aa_ramp(0.12, 0.52, climate.a);
    float green = gentle * fresh * aa_ramp(1.5, 9.0, climate.r);
    float marsh = shore * green * aa_ramp(0.52, 0.88, wet) * aa_ramp(0.1, 0.42, geo.g)
                * (1.0 - aa_ramp(0.24, 0.62, water.r));
    float turf = green * aa_ramp(0.24, 0.74, wet + 0.20*(patch-0.5))
               * (1.0 - aa_ramp(0.015, 0.09, water.r));
    turf = max(turf * (1.0 - shore), 0.78 * marsh);
    float mud = shore * aa_ramp(0.37, 0.84, wet) * (1.0 - aa_ramp(0.05, 0.32, water.r));
    float loam = (1.0 - shore) * aa_ramp(0.10, 0.50, wet);
    float rock = max(aa_ramp(28.0, 36.0, slope_deg), 1.0 - aa_ramp(0.035, 0.08, geo.g));
    float scree = max(aa_ramp(16.0, 28.0, slope_deg), 1.0 - aa_ramp(0.08, 0.25, geo.g));
    float snow = aa_ramp(0.02, 0.48, geo.a);

    float loose = (1.0 - snow) * (1.0 - rock);
    float soil = loose * (1.0 - scree);
    float earth = soil * (1.0 - turf);
    float dry = earth * (1.0 - mud);
    float coverage[7] = {dry*(1.0-loam), dry*loam, soil*turf, earth*mud,
                         loose*scree, (1.0-snow)*rock, snow};
    Lattice grid = triangle_grid(p * 0.65);
    SamplePair detail = terrain_layers(grid, coverage);
    float clarity = 1.0 - smoothstep(0.045, 0.24, length(grid.dx) + length(grid.dy));
    vec3 tint = detail.paint.rgb * (1.0 + (patch-0.5) * mix(0.18, 0.045, snow));
    // Keep bedding visible from the normal play distance on steep slopes.
    float strata = v_world_pos.y*10.5 + p.x*1.8 + p.y*2.4 + 2.0*patch;
    tint *= 1.0 + 0.13*coverage[5]*sin(strata)*(1.0-smoothstep(0.8, 2.8, fwidth(strata)));
    // Surface gradient of the XZ projection; both components stay in the
    // same frame for all three translations, even on steep faces.
    vec3 bump = vec3(detail.shape.r - 0.5, 0.0, detail.shape.g - 0.5) * 2.0;
    bump -= world_normal * dot(world_normal, bump);
    NORMAL = mat3(VIEW_MATRIX) * normalize(world_normal + bump * clarity);
    AO = clamp(detail.shape.a, 0.0, 1.0);
    AO_LIGHT_AFFECT = 0.35;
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
    ALBEDO = mix(clamp(tint, vec3(0.0), vec3(1.0)), brush_color.rgb, brush);
    float clear = (overlay_mode == 0 && !niche_active) ? 1.0 - brush : 0.0;
    snow_glaze = clear * snow;
    EMISSION = brush * (brush_color.rgb * 0.43 + vec3(0.085));
    EMISSION += ground_fill(ALBEDO, world_normal.y);
    EMISSION += clear * spring_light(texture(state_env_tex, UV).r) * (1.0 - smoothstep(0.0, 0.34, water.r));
    EMISSION += snow_glaze * (0.1 * tod_mist.rgb + 0.28 * edge_light(NORMAL, VIEW) * tod_rim.rgb);
    if (niche_active) {
        // Interpolate the two masks independently to keep the outline soft
        // without inventing amber strips along a green-to-empty transition.
        vec2 fit = texture(niche_highlight_tex, UV).rg;
        float mask = max(fit.r, fit.g);
        float border = 1.0 - smoothstep(0.0, 0.22, abs(mask - 0.5));
        vec3 ink = mix(vec3(1.0, 0.47, 0.065), vec3(0.055, 0.95, 0.32), smoothstep(0.0, 0.46, fit.r));
        ALBEDO = mix(ALBEDO, ink, 0.42 * mask);
        EMISSION += ink * (0.24 * mask + 1.45 * border);
    }
    ROUGHNESS = clamp(detail.paint.a - 0.09 * wet * (1.0 - snow), 0.32, 1.0);
    SPECULAR = 0.24;
}

void light() {
    DIFFUSE_LIGHT += wrapped_diffuse(dot(NORMAL, LIGHT), LIGHT_COLOR, ATTENUATION);
    float nh = max(dot(NORMAL, normalize(VIEW + LIGHT)), 0.0);
    float sheen = mix(0.085 * (1.0 - ROUGHNESS), 0.32, snow_glaze);
    SPECULAR_LIGHT += tod_rim.rgb * smoothstep(0.95, 0.998, nh) * sheen * ATTENUATION;
}
