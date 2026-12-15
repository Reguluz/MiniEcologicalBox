shader_type spatial;
render_mode cull_back, diffuse_burley, specular_schlick_ggx;
global uniform vec4 light_phase;

#include "field_sampling.gdshaderinc"
#include "toy_light.gdshaderinc"
#include "cloud_light.gdshaderinc"

uniform sampler2D state_climate_tex : filter_linear, repeat_disable;
uniform float world_size = 64.0;
uniform sampler2D state_env_tex : filter_linear, repeat_disable;
uniform float sea_level;
uniform sampler2D plant_cover : filter_linear, repeat_disable;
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
        // A footprint spanning most of an eight-metre tile converges to
        // its final mip. Skip the three stochastic taps once fully integrated.
        float coarse = smoothstep(0.19, 0.43, max(length(grid.dx),length(grid.dy)));
        SamplePair layer = mean;
        if (coarse < 1.0) {
            SamplePair detail = StochasticSampling(grid, slice, mean);
            layer = SamplePair(mix(detail.shape,mean.shape,coarse),mix(detail.paint,mean.paint,coarse));
        }
        // High stones protrude through snow, grass and silt. Preserve differences
        // between biome means, compensating variance only in the local details.
        float weight = coverage[i] * exp2(3.5 * (layer.shape.b - mean.shape.b));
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

// Compact gradient kernels on a triangular lattice. Both the value and
// slope vanish at the support radius, including across triangle edges.
float sand_kernel(ivec2 cell, vec2 d) {
    float r = max(0.5 - dot(d,d), 0.0);
    float a = TAU * corner_noise(cell);
    r *= r;
    return r*r*dot(d,vec2(cos(a),sin(a)));
}

float sand_noise(vec2 p) {
    vec2 cell = floor(p + dot(p,vec2(0.366025404)));
    vec2 d = p - cell + dot(cell,vec2(0.211324865));
    ivec2 step_dir = d.x > d.y ? ivec2(1,0) : ivec2(0,1);
    ivec2 i = ivec2(cell);
    float n = sand_kernel(i,d) + sand_kernel(i+step_dir,d-vec2(step_dir)+0.211324865)
            + sand_kernel(i+ivec2(1),d-0.577350269);
    return 48.0*n*(1.0-smoothstep(0.28,0.89,length(fwidth(p))));
}

void vertex() {
    VERTEX.y = surface_y(UV);
    v_world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
}

void fragment() {
    vec4 geo = sample_field(state_geo_tex, UV);
    vec4 climate = sample_field(state_climate_tex, UV);
    vec2 gradient = terrain_gradient(UV, world_size);
    vec3 world_normal = normalize(MODEL_NORMAL_MATRIX * vec3(-gradient.x, 1.0, -gradient.y));
    NORMAL = mat3(VIEW_MATRIX) * world_normal;

    float h = terrain_m(UV);
    float depth_m = water_depth_at(UV,h);
    float wet = max(climate.g, smoothstep(0.0, 0.12, depth_m));
    vec2 meters = (UV-0.5)*domain_m;
    vec2 p = meters * 0.25;
    // Rotate the metric noise bands independently of both simulation grids.
    // Warp only the cover lookup, leaving terrain, water and roots registered.
    vec2 q = mat2(vec2(0.8,0.6), vec2(-0.6,0.8)) * meters;
    // In water a single square value-noise field used to control gravel,
    // tint AND slope classification. Its 4.35 m cells survived refraction.
    float submerged = smoothstep(0.0,0.32,depth_m);
    vec2 bar = vec2(sand_noise(q*0.031+4.7),sand_noise(meters*0.043-8.2));
    vec2 bed_uv = meters + 4.2*bar;
    float shoal = sand_noise(bed_uv*vec2(0.049,0.088));
    float wash = sand_noise((q+bar.yx*1.6)*0.176);
    float patch = mix(smooth_grain(q * 0.23),0.5+0.29*wash+0.21*shoal,submerged);
    float broad_patch = smooth_grain(q * 0.037 + 0.52 * patch);
    float fleck = smooth_grain(meters * 0.87);
    float organic = 0.54 * patch + 0.30 * broad_patch + 0.16 * fleck - 0.5;
    float reach = 1.0 + 0.005 * length(meters);
    vec2 drift = vec2(organic, smooth_grain(q * 0.17 + 4.3) - 0.5);
    vec2 stands = atlas_pair(plant_cover, meters + drift * (2.5 * reach));
    float cover = stands.r;
    cover = clamp(cover + 1.7 * organic * cover * (1.0 - cover), 0.0, 1.0);

    // Classify the hillside on a wider baseline than the shading normal.
    // Ignore small talus ripples and the tray's vertical exaggeration.
    float run = max(3.0, domain_m / 640.0);
    vec2 dx = vec2(run / domain_m, 0.0);
    vec2 rise = vec2(terrain_m(UV + dx) - terrain_m(UV - dx),
                     terrain_m(UV + dx.yx) - terrain_m(UV - dx.yx));
    float incline = degrees(atan(length(rise) / (2.0 * run))) + 12.0 * organic;
    vec2 texel = vec2(1.4 / float(textureSize(state_geo_tex, 0).x), 0.0);
    float sediment = 0.25 * (texture(state_geo_tex, UV + texel).g + texture(state_geo_tex, UV - texel).g
                           + texture(state_geo_tex, UV + texel.yx).g + texture(state_geo_tex, UV - texel.yx).g);
    sediment = mix(sediment, geo.g, 0.3) * (1.0 + 0.65 * organic);
    float shore = 1.0 - aa_ramp(0.08, 3.25, abs(h - sea_level) + 1.2 * organic);
    float gentle = 1.0 - aa_ramp(12.0, 32.0, incline);
    float fresh = 1.0 - aa_ramp(0.12, 0.52, climate.a);
    float green = gentle * fresh * aa_ramp(-1.0, 7.0, climate.r);
    float marsh = shore * green * aa_ramp(0.52, 0.88, wet) * aa_ramp(0.1, 0.42, sediment)
                * (1.0 - aa_ramp(0.24, 0.62, depth_m));
    // Established cover also survives moderately dry soil. Keep the
    // broad meadow patches independent of the active window's resolution.
    float grove = smooth_grain(q*0.009 + vec2(broad_patch,patch)*0.36);
    float moisture = wet + 0.19 * cover + 0.24 * (grove-0.5) + 0.32 * organic + 0.16 * (broad_patch - 0.5);
    float turf = green * aa_ramp(0.18, 0.70, moisture)
               * (1.0 - aa_ramp(0.015, 0.09, depth_m));
    turf = max(turf * (1.0 - shore), 0.78 * marsh) * smoothstep(0.025,0.68,cover);
    // Classify exposed ground from local temperature and retained soil
    // water. Established cover cannot turn a hot, dry sand sheet green.
    float hot = aa_ramp(18.0,25.5,climate.r);
    float dryland = 1.0-aa_ramp(0.16,0.32,wet+0.08*organic);
    float desert = dryland * aa_ramp(9.0,19.0,climate.r);
    float jungle = hot * aa_ramp(0.44,0.65,wet);
    float savanna = hot * (1.0-dryland) * (1.0-aa_ramp(0.41,0.60,wet));
    float cold = 1.0-aa_ramp(2.0,11.0,climate.r);
    turf *= (1.0-desert)*(1.0-0.65*savanna);
    float mud = shore * aa_ramp(0.37, 0.84, wet) * (1.0 - aa_ramp(0.05, 0.32, depth_m));
    float loam = (1.0 - shore) * aa_ramp(0.10, 0.50, wet);
    loam = mix(loam,0.0,desert);
    float rock = max(aa_ramp(21.0, 43.0, incline), 1.0 - aa_ramp(0.01, 0.22, sediment));
    float scree = max(aa_ramp(12.0, 32.0, incline), 1.0 - aa_ramp(0.06, 0.36, sediment));
    scree = max(scree, cold*(0.4+0.45*patch));
    // A few centimetres already hide most of the exposed soil.
    float snow = aa_ramp(0.008, 0.135, geo.a);

    float loose = (1.0 - snow) * (1.0 - rock);
    float soil = loose * (1.0 - scree);
    float earth = soil * (1.0 - turf);
    float dry = earth * (1.0 - mud);
    float coverage[7] = {dry*(1.0-loam), dry*loam, soil*turf, earth*mud,
                         loose*scree, (1.0-snow)*rock, snow};
    // Fine sand settles in hollows. Exposed flanks retain gravel. Keep
    // these weights independent of the coarse land cover and colour masks.
    float scour = smoothstep(4.0,31.0,incline);
    float stones = 0.13 + 0.28*scour + 0.23*smoothstep(-0.55,0.61,bar.x-0.44*shoal);
    float silt = (0.15+0.22*smoothstep(0.26,1.55,sediment))*(1.0-scour);
    float sand = 1.0-stones-silt;
    float exposed_bed = smoothstep(24.0,49.0,incline);
    for (int i = 0; i < 7; i++) coverage[i] *= 1.0 - submerged;
    coverage[0] += submerged*sand*(1.0-exposed_bed);
    coverage[1] += submerged*silt;
    coverage[4] += submerged*stones;
    coverage[5] += submerged*sand*exposed_bed;

    // One eight-metre tile at every domain size. The vertical coordinate
    // includes the tray's display relief, keeping grains round on a cliff.
    vec3 metric = v_world_pos * (domain_m / world_size);
    vec3 uvw = metric * 0.125;
    Lattice top = triangle_grid(uvw.xz);
    Lattice side = triangle_grid(uvw.zy);
    Lattice front = triangle_grid(uvw.xy);
    vec3 w = max(abs(world_normal) - 0.22, vec3(0.0));
    w *= w;
    w *= w;
    // Drop projections below a thousandth of the total contribution,
    // then normalize again so flat colours keep their original energy.
    w *= step(vec3(0.001 * dot(w,vec3(1.0))), w);
    w /= dot(w, vec3(1.0));
    vec4 paint = vec4(0.0);
    vec3 bump = vec3(0.0);
    float cavity_ao = 0.0;
    // Derivatives were taken before branching. Transform each gradient
    // back into its own world axes before projecting into the tangent plane.
    if (w.y > 0.0) {
        SamplePair layer = terrain_layers(top, coverage);
        paint += w.y * layer.paint;
        cavity_ao += w.y * layer.shape.a;
        bump.xz += w.y * (layer.shape.rg - 0.5);
    }
    if (w.x > 0.0) {
        SamplePair layer = terrain_layers(side, coverage);
        paint += w.x * layer.paint;
        cavity_ao += w.x * layer.shape.a;
        bump.zy += w.x * (layer.shape.rg - 0.5);
    }
    if (w.z > 0.0) {
        SamplePair layer = terrain_layers(front, coverage);
        paint += w.z * layer.paint;
        cavity_ao += w.z * layer.shape.a;
        bump.xy += w.z * (layer.shape.rg - 0.5);
    }
    // Mips integrate subpixel grit. Distant colour comes from broad mineral
    // stains and vegetation patches, never enlarged copies of the scree.
    float footprint = max(length(dFdx(metric)), length(dFdy(metric)));
    vec3 tint = paint.rgb * (1.0 + (patch-0.5) * mix(0.28, 0.065, snow));
    float channel = abs(2.0*smooth_grain(meters*0.016 + 0.6*patch)-1.0);
    tint *= 1.0 + (0.12+0.16*rock)*(channel-0.37);
    float iron = smooth_grain(vec2(metric.x + 0.65*metric.z, metric.y) * vec2(0.09,0.32) + 0.23*patch);
    tint *= 1.0 + coverage[5] * vec3(0.47, 0.25, 0.075) * (iron-0.5);
    // Preserve the triplanar grains and slope normals. Warm oxide bands
    // and cool lichen bleach the exposed minerals as well as the ground litter.
    float exposed = (1.0-snow)*(1.0-smoothstep(0.01,0.28,depth_m));
    float lightness = dot(tint,vec3(0.3,0.58,0.12));
    vec3 palette = mix(tint,tint*vec3(0.74,1.18,0.93),turf);
    palette = mix(palette,lightness*vec3(0.24,0.79,0.45)*(0.72+0.38*fleck),jungle*0.91);
    vec3 oxide = mix(vec3(1.19,0.38,0.14),vec3(1.93,1.39,0.38),smoothstep(0.21,0.74,grove+organic));
    palette = mix(palette,lightness*oxide,savanna);
    vec3 dune = mix(vec3(1.7,0.56,0.16),vec3(2.1,1.28,0.5),broad_patch);
    palette = mix(palette,(lightness+0.065)*dune,desert);
    vec3 frost = mix(vec3(0.51,0.76,0.85),vec3(0.97,1.04,0.75),patch);
    palette = mix(palette,lightness*frost,cold*0.91);
    tint = mix(tint,palette,exposed);
    // Refracted sun patterns on the bed, attenuated in deep water.
    vec2 caustic = p + 0.64*bar + vec2(0.42,-0.34)*wash;
    float web = abs(sin(2.7*caustic.x+sin(caustic.y*2.3+light_phase.x))
                  + sin(3.1*caustic.y+0.8*sin(caustic.x+light_phase.y)));
    tint *= 1.0 + 0.36*(1.0-aa_ramp(0.0,0.18,web))*smoothstep(0.1,1.0,depth_m)
                  * exp(-depth_m*0.24)*(1.0-smoothstep(0.55,1.95,footprint));
    tint *= 1.0 + 0.18 * coverage[5] * organic;
    // Resolve groups of crowns even after individual leaves become subpixel.
    float canopy = coverage[2] * smoothstep(0.3,2.6,footprint);
    tint *= 1.0 + canopy * (vec3(0.47,0.29,0.19)*(grove-0.5)
          + vec3(0.39,0.31,0.17)*(broad_patch-0.5));
    float forest = smoothstep(0.08,0.54,stands.g) * smoothstep(0.52,2.5,footprint)
                 * exposed * (1.0-desert) * (1.0-0.82*rock);
    float crowns = smooth_grain(q*0.106 + 0.38*patch);
    float gaps = smoothstep(0.26,0.68,0.50*grove + 0.27*broad_patch + 0.23*crowns);
    vec3 needles = mix(vec3(0.13,0.28,0.051),vec3(0.027,0.133,0.095),max(cold,jungle));
    tint = mix(tint,needles*(0.45+1.1*crowns),forest*(0.18+0.72*gaps));
    bump -= world_normal * dot(world_normal, bump);
    NORMAL = mat3(VIEW_MATRIX) * normalize(world_normal + 2.0 * bump);
    AO = clamp(cavity_ao, 0.0, 1.0);
    AO_LIGHT_AFFECT = 0.35;
    if (overlay_mode == 1) {
        tint = mix(tint, vec3(0.07036, 0.42869, 0.51492), 0.53 * climate.g);
        tint = mix(tint, vec3(0.79130, 0.32314, 0.05613), 0.60 * climate.a);
    } else if (overlay_mode == 2) {
        tint = mix(tint, mix(vec3(0.12477, 0.32314, 0.68669), vec3(1.00000, 0.40724, 0.16203), aa_ramp(-8.0, 28.0, climate.r)), 0.58);
    } else if (overlay_mode == 3) {
        float slope_deg = degrees(atan(length(gradient)));
        float level = h / 5.0;
        float edge = max(fwidth(level), 0.005);
        float line = 1.0 - smoothstep(0.0, edge, abs(fract(level + 0.5) - 0.5));
        tint = mix(tint, vec3(0.62396, 0.19120, 0.08022), 0.54 * aa_ramp(24.0, 40.0, slope_deg));
        tint = mix(tint, vec3(0.09990, 0.09759, 0.05613), 0.52 * line);
    }
    float brush = brush_mask(UV) * (1.0 - smoothstep(0.04, 0.16, depth_m));
    ALBEDO = mix(clamp(tint, vec3(0.0), vec3(1.0)), brush_color.rgb, brush);
    float clear = (overlay_mode == 0 && !niche_active) ? 1.0 - brush : 0.0;
    snow_glaze = clear * snow;
    ALBEDO *= mix(1.0, sky_visibility(v_world_pos.xz), clear);
    EMISSION = brush * (brush_color.rgb * 0.43 + vec3(0.085));
    EMISSION += clear * flash_light(v_world_pos.xz) * (0.15 + 1.3 * ALBEDO);
    EMISSION += ground_fill(ALBEDO, world_normal.y);
    EMISSION += clear * spring_light(texture(state_env_tex, UV).r) * (1.0 - smoothstep(0.0, 0.34, depth_m));
    ALBEDO *= mix(vec3(1.0),vec3(0.53,0.72,0.94),snow_glaze*storm_light.w);
    EMISSION += snow_glaze * (0.065 * tod_mist.rgb + 0.21 * edge_light(NORMAL, VIEW) * tod_rim.rgb);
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
    ROUGHNESS = clamp(paint.a - 0.09 * wet * (1.0 - snow), 0.32, 1.0);
    SPECULAR = 0.24;
}

void light() {
    DIFFUSE_LIGHT += wrapped_diffuse(dot(NORMAL, LIGHT), LIGHT_COLOR, ATTENUATION);
    float nh = max(dot(NORMAL, normalize(VIEW + LIGHT)), 0.0);
    float sheen = mix(0.085 * (1.0 - ROUGHNESS), 0.32, snow_glaze);
    SPECULAR_LIGHT += tod_rim.rgb * smoothstep(0.95, 0.998, nh) * sheen * ATTENUATION;
}
