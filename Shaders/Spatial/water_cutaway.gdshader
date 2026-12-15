shader_type spatial;
render_mode blend_mix, depth_draw_always, cull_disabled, fog_disabled;
global uniform vec4 swell_phase;
global uniform vec4 wave_phase;
global uniform vec4 shore_phase;
global uniform vec4 light_phase;

#include "field_sampling.gdshaderinc"
#include "toy_light.gdshaderinc"

uniform sampler2D current_tex : filter_linear, repeat_disable;
uniform bool show_current = false;
uniform vec2 wave_axis = vec2(1.0, 0.0);
uniform sampler2D state_climate_tex : filter_linear, repeat_disable;
uniform sampler2D state_water_tex : filter_linear, repeat_disable;
uniform sampler2D state_env_tex : filter_linear, repeat_disable;
uniform sampler2D bed_color : hint_screen_texture, filter_linear, repeat_disable;
uniform sampler2D scene_depth : hint_depth_texture, filter_nearest, repeat_disable;
uniform float world_size = 64.0;

varying vec2 v_xz;
varying float v_below_surface;
varying flat float v_top;

#include "cloud_light.gdshaderinc"

// Phase in cycles, breaker energy, wind response and open-sea flag.
uniform vec4 surf = vec4(0.0, 0.8, 0.5, 1.0);

// Local +X is downstream. All phases advance with positive longitudinal
// velocity. Opposing lateral slopes keep the two crossing trains in balance.
const vec2 PRIMARY = vec2(1.113, 0.0);
const vec2 CROSS_SEA = vec2(1.125, 0.972);
const vec2 CHOP = vec2(1.64, -2.214);

mat2 wave_frame() {
    return mat2(wave_axis, vec2(-wave_axis.y, wave_axis.x));
}

vec3 swell_phase_at(vec2 p) {
    return vec3(dot(p,PRIMARY), dot(p,CROSS_SEA), dot(p,CHOP))
         - vec3(swell_phase.x, swell_phase.y, wave_phase.x);
}

vec3 swell_amplitude() {
    return vec3(0.074,0.041,0.018) * (0.78 + 0.32*surf.z);
}

// A shallow second harmonic narrows the peak and broadens the trough.
float swell(vec2 p) {
    vec3 w = sin(swell_phase_at(p));
    w.x += 0.19*(w.x*w.x-0.5);
    return dot(w,swell_amplitude());
}

// Keep the whole waveform inside the shallow, vertically compressed column.
// Even in strong wind the absolute displacement is below 0.155 board units.
float wave_gain(float depth, float scale, float level_error) {
    float ocean = 1.0-smoothstep(0.10,0.38,level_error);
    return min(ocean*smoothstep(0.06,0.72,depth),3.0*depth*scale);
}

vec2 slope_wave(vec2 p, vec2 k, float t, float a) {
    float phase = dot(p,k) + t;
    return k*a*cos(phase)*(1.0-smoothstep(0.45,1.8,fwidth(phase)));
}

// Soft Voronoi cell boundaries. Pass the footprint in from outside the
// shoreline branch so derivatives never depend on the wet/dry decision.
float lace(vec2 p, float pixel) {
    // At this footprint the filtered result is exactly the mean.
    if (pixel >= 0.52) return 0.21;
    vec2 distances = vec2(8.0);
    for (int j=-1;j<=1;j++) {
        for (int i=-1;i<=1;i++) {
            ivec2 cell = ivec2(floor(p))+ivec2(i,j);
            vec2 offset = vec2(corner_noise(cell),corner_noise(cell+ivec2(32,55)));
            vec2 d = vec2(float(i),float(j))+0.18+0.64*offset-fract(p);
            float r = dot(d,d);
            distances.y = min(distances.y,max(r,distances.x));
            distances.x = min(distances.x,r);
        }
    }
    float gap = distances.y-distances.x;
    float thread = 1.0-smoothstep(0.012,0.105+pixel*0.55,gap);
    return mix(thread,0.21,smoothstep(0.12,0.52,pixel));
}

void vertex() {
    float h = terrain_m(UV);
    float scale = relief(UV);
    float ground = max(h*scale, -base_thickness+0.25);
    float depth = water_depth_at(UV,h);
    float level = ground + depth * scale;
    v_xz = VERTEX.xz;
    v_top = COLOR.r;
    if (COLOR.r > 0.5) {
        float edge = 0.5 * world_size - max(abs(VERTEX.x), abs(VERTEX.z));
        vec2 q = (v_xz * wave_frame()) * pow(domain_m/256.0,0.23);
        float gain = wave_gain(depth,scale,abs(h+depth-water_datum));
        VERTEX.y = level + swell(q)*gain*smoothstep(0.0,1.0,edge);
    } else {
        VERTEX.y = UV2.y > 0.5 ? level : ground;
    }
    // Top and cut faces share the same depth bias on both axes at corners.
    VERTEX.xz += sign(v_xz)*step(vec2(0.5*world_size),abs(v_xz))*0.004;
    v_below_surface = level - VERTEX.y;
}

void fragment() {
    bool top = v_top > 0.5;
    float bed_m = terrain_m(UV);
    float depth = water_depth_at(UV, bed_m);
    // Most fragments on a land board are dry. A quad with no water
    // cannot contribute even to the antialiased edge of a stream.
    if (depth + fwidth(depth) <= 0.0) discard;
    vec4 water = sample_field(state_water_tex, UV);
    float edge_fade = 1.0;
    float foam = 0.0;
    float polish = 0.0;
    vec2 shift = vec2(0.0);
    float wave_scale = pow(domain_m/256.0,0.23);
    vec2 p = v_xz * wave_scale;
    float sky = sky_visibility(v_xz);
    float sun = 1.0-0.78*tod_mist.a;
    vec3 flash = flash_light(v_xz);
    if (top) {
        vec2 grad = terrain_gradient(UV,world_size);
        float incline = degrees(atan(length(grad)));
        // A shallow film is not a breaker. Require a submerged shelf with
        // open water on at least two sides, using metres even at map scale.
        float sea = 1.0-smoothstep(0.08,0.26,abs(bed_m+depth-water_datum));
        float coast = surf.w * sea * (1.0-smoothstep(0.82,1.16,depth))
                    * (1.0-smoothstep(10.0,23.0,incline))
                    * (1.0-smoothstep(-0.045,0.0,bed_m-water_datum))
                    * step(texture(state_geo_tex,UV).a,0.0);
        if (coast > 0.0) {
            vec2 dx = vec2(5.0/domain_m,0.0);
            vec4 shelf = vec4(terrain_m(UV+dx),terrain_m(UV-dx),
                              terrain_m(UV+dx.yx),terrain_m(UV-dx.yx));
            vec4 depths = vec4(water_depth_at(UV+dx,shelf.x),water_depth_at(UV-dx,shelf.y),
                               water_depth_at(UV+dx.yx,shelf.z),water_depth_at(UV-dx.yx,shelf.w));
            vec4 wet = smoothstep(vec4(0.04),vec4(0.32),min(vec4(water_datum)-shelf,depths));
            // Reject level offshore banks and cliffs even if display relief
            // compresses their slope. Opposite samples are ten metres apart.
            float grade = length(shelf.xz-shelf.yw)*0.1;
            coast *= smoothstep(1.05,2.0,dot(wet,vec4(1.0)))
                   * smoothstep(0.002,0.018,grade)*(1.0-smoothstep(0.27,0.424,grade));
        }
        float rapid = smoothstep(2.5,5.3,length(water.ba));
        float min_d = mix(mix(0.022,0.14,smoothstep(18.0,36.0,incline)),0.013,rapid);
        float aa = min(min_d,0.5*fwidth(depth));
        edge_fade = smoothstep(-aa,mix(0.065,0.012,rapid)+aa,depth-min_d);
        mat2 frame = wave_frame();
        vec2 local_p = p * frame;
        vec3 phases = swell_phase_at(local_p);
        vec3 w = sin(phases);
        vec3 visibility = 1.0-smoothstep(vec3(0.45),vec3(1.8),fwidth(phases));
        vec3 slopes = swell_amplitude()*cos(phases)*visibility*wave_scale;
        vec2 slope = PRIMARY*slopes.x*(1.0+0.38*w.x) + CROSS_SEA*slopes.y + CHOP*slopes.z;
        float deep_water = smoothstep(0.04,0.85,depth);
        slope *= wave_gain(depth,relief(UV),abs(bed_m+depth-water_datum));
        vec2 q = local_p + vec2(0.36,-0.25)*w.y + vec2(-0.14,0.19)*w.z;
        vec2 facets = slope_wave(q,vec2(5.79,0.0),-wave_phase.x,0.006)
                    + slope_wave(q,vec2(7.15,3.8),-wave_phase.y,0.0045)
                    + slope_wave(q,vec2(5.41,-9.5),-wave_phase.w,0.0018);
        facets = frame * facets;
        slope = frame * slope + facets*(0.38+0.82*surf.z)*(0.45+0.55*deep_water);
        // Uphill water follows the bed normal. Capillary glints use a
        // sub-metre wavelength and disappear below the pixel footprint.
        vec2 metres = (UV-0.5)*domain_m;
        vec2 ripple = slope_wave(metres,vec2(10.7,6.3),-wave_phase.z,0.003)
                    + slope_wave(metres,vec2(-8.2,16.5),wave_phase.w,0.0018);
        float runoff = smoothstep(0.12,0.55,bed_m+depth-water_datum);
        slope = mix(slope, ripple+grad*(1.0-smoothstep(0.12,0.55,depth)),runoff);
        // The depth term bends incoming fronts along the local isobaths.
        // Its derivative grows towards land, compressing wavelength and
        // shoreward speed. A second, slower variation staggers the breaks.
        float shoal = sqrt(depth+0.06);
        float drift = smooth_grain(q*0.72+vec2(0.0,sin(light_phase.z)));
        float phase = surf.x + 3.1*(shoal-0.59) + 0.13*w.y + 0.28*(drift-0.5);
        float footprint = 0.5*fwidth(phase);
        float cell_pixel = length(fwidth(p*vec2(4.7,5.6)));
        float sheen = 0.0;
        if (coast > 0.0) {
            float d = fract(phase+0.5)-0.5;
            float resolved = 1.0-smoothstep(0.11,0.38,footprint);
            float crest = 1.0-smoothstep(0.024,0.123+footprint,abs(d));
            float wash = smoothstep(-0.06,0.10,d)*(1.0-smoothstep(0.12,0.47,d));
            float fold = sin(TAU*d);
            vec2 uphill = grad/max(length(grad),0.001);
            vec2 cells = (p-uphill*0.09*fold)*vec2(4.7,5.6)+drift;
            cells += 0.23*sin(cells.yx*2.12+sin(cells*1.66+shore_phase.z));
            float web = lace(cells,cell_pixel);
            float strength = coast*(0.52+0.48*surf.y)*(0.78+0.28*surf.z);
            float broken = smoothstep(0.10,0.78,drift+0.19*w.z);
            float coverage = crest*(0.38+0.46*broken) + wash*(0.045+1.12*web);
            float shelf_fade = 1.0-smoothstep(0.32,1.12,depth);
            foam = min(0.83,strength*mix(0.12,coverage,resolved)*(0.34+0.66*shelf_fade));
            // The thin film drains seaward, behind the collapsing lip.
            float retreat = fract(surf.x - 1.38*depth + 0.12*drift + 0.5)-0.5;
            sheen = strength*shelf_fade*(1.0-smoothstep(0.03,0.24+footprint,abs(retreat)))
                  * resolved*(0.035+0.060*web);
            slope += uphill*(strength*resolved*0.088*fold);
        }
        NORMAL = mat3(VIEW_MATRIX)*normalize(vec3(-slope.x,1.0,-slope.y));
        // Limit the offset even for overlapping slopes at the widest scale.
        vec2 bend_slope = slope*inversesqrt(max(1.0,16.0*dot(slope,slope)));
        shift = (mat3(VIEW_MATRIX)*vec3(bend_slope.x,0.0,bend_slope.y)).xy
              * vec2(1.0,-1.0)*smoothstep(0.06,1.4,depth)*5.0/VIEWPORT_SIZE;

        // A polished surface also catches the broad studio skylight.
        vec3 ray = mat3(INV_VIEW_MATRIX)*reflect(-VIEW,NORMAL);
        // The bright column above the strike breaks into ripples in reflection.
        vec2 to_bolt = storm_light.xy-v_xz;
        float across = dot(to_bolt,vec2(-ray.z,ray.x));
        flash *= 1.0+4.0*exp(-across*across*2.25)*smoothstep(0.0,1.4,dot(to_bolt,ray.xz));
        float strip = abs(dot(ray,normalize(vec3(0.34,0.46,0.82)))-0.085);
        polish = 0.062*(1.0-aa_ramp(0.012,0.095,strip))
               + 0.052*smoothstep(0.056,0.135,dot(slope,vec2(0.51,0.86)));
        // A directional highlight travels with the displaced long crest.
        // Keep refraction, optical depth and the cut faces independent.
        float open_sea = sea*smoothstep(0.35,1.35,min(depth,water_datum-bed_m));
        float ridge = 0.72*w.x + 0.28*w.y;
        polish *= 1.0-0.36*open_sea*smoothstep(0.18,0.88,-ridge);
        polish += sheen + open_sea*visibility.x*((0.032+0.079*drift)*aa_ramp(0.52,0.96,ridge)
                + 0.041*smoothstep(0.025,0.076,dot(facets,vec2(-0.53,0.85)))*surf.z);
        float lip = 0.5*world_size-max(abs(v_xz.x),abs(v_xz.y));
        polish += 0.67*(1.0-aa_ramp(0.0,0.075,lip));
    } else {
        float y = max(0.0,v_below_surface);
        float side = min(UV2.x,1.0-UV2.x)*world_size;
        float width = max(0.06,1.45*fwidth(y));
        float rim = 1.0-smoothstep(0.0,width,y);
        float bevel = 1.0-aa_ramp(0.0,0.095,side);
        float line = 1.0-aa_ramp(0.0,0.023,abs(y-0.116));
        float sweep = sin(UV2.x*19.0 + y*0.68 + VIEW.x*2.0);
        polish = 1.15*rim+0.17*line+0.74*bevel+0.028*smoothstep(0.5,1.0,sweep);
        shift = (NORMAL.xy*vec2(1.0,-1.0)*(0.14+2.5*bevel)+vec2(0.0,rim))/VIEWPORT_SIZE;
    }
    float brush = top ? brush_mask(UV) : 0.0;
    if ((top && edge_fade <= 0.005) || (!top && depth < 0.008)) discard;

    // Forward+ reverse Z. End the ray at the first opaque hit, including
    // swimmers and leaves. The wall's water column is not the ray length.
    float z = textureLod(scene_depth,SCREEN_UV,0.0).r;
    vec4 hit = INV_PROJECTION_MATRIX * vec4(SCREEN_UV*2.0-1.0,z,1.0);
    float travel = max(0.0,VERTEX.z-hit.z/max(hit.w,1e-6))/max(VIEW.z,0.001);
    // Near the corners the ray can leave a second face before hitting the bed.
    vec2 direction = -(mat3(INV_VIEW_MATRIX)*VIEW).xz;
    vec2 exit_distance = (0.5*world_size-sign(direction)*v_xz)/max(abs(direction),vec2(1e-5));
    travel = min(travel,max(0.0,min(exit_distance.x,exit_distance.y)));
    float path = (travel + max(v_below_surface,0.0)*(top ? 0.0 : 0.64)) / max(relief(UV),0.001);
    // Compress long grazing rays and the exaggerated relief of the miniature.
    // Keep colour differences even in the deepest basins.
    float optical = 12.0*(1.0-exp(-path/12.0));
    float deep = smoothstep(2.0,9.5,optical);
    float fresh = 1.0-smoothstep(0.15,0.72,texture(state_climate_tex,UV).a);
    float silt = 1.0-exp(-3.0*max(0.0,water.g));
    vec3 absorption = vec3(0.43,0.022+0.096*deep,0.012)
                    + fresh*vec3(-0.045,0.0,0.034) + silt*vec3(0.0,0.012,0.035);
    vec3 trans = exp(-absorption*optical);
    trans.r = mix(0.065,1.0,trans.r);
    // Reject foreground bleed at silhouettes. Keep a sharp, unshifted
    // component for subpixel features such as fins and roots.
    float refracted_z = textureLod(scene_depth,SCREEN_UV+shift,0.0).r;
    float bend = (refracted_z < FRAGCOORD.z ? 0.6 : 0.0)*smoothstep(0.0,0.24,travel);
    vec3 bed = mix(textureLod(bed_color,SCREEN_UV,0.0).rgb,
                   textureLod(bed_color,SCREEN_UV+shift,0.0).rgb,bend);
    // Redistribute some of the lost warm luminance into the transmitted
    // cyan/blue band. The tint follows the lit object, including its shadows.
    float dye = 1.0-trans.r;
    float luma = dot(bed,vec3(0.299,0.587,0.114));
    vec3 tint = mix(vec3(0.018,0.31,0.44),vec3(0.038,0.062,0.79),deep);
    tint *= vec3(1.0,1.0,1.0-0.32*fresh);
    vec3 transmitted = bed*trans + luma*dye*tint;
    // On a polished cut face, adjacent pixels can hit the near wall and
    // distant bed. A weakly dyed clear layer preserves local contrast there.
    if (!top) {
        vec3 window = bed*vec3(0.26,0.93,1.0) + luma*vec3(0.0,0.075,0.43);
        transmitted = mix(transmitted,window,0.60);
    }
    vec3 scatter = mix(vec3(0.002,0.024,0.045),vec3(0.046,0.027,0.012),silt)*dye;
    float fresnel = edge_light(NORMAL,VIEW);
    vec3 reflection = mix(vec3(0.16,0.51,0.76)*sun,tod_mist.rgb,0.5);
    vec3 gloss = reflection*(0.012+0.105*fresnel) + tod_rim.rgb*polish*sun;
    vec3 white = vec3(0.90,0.99,1.0);
    ALBEDO = mix(mix(scatter,white,foam),brush_color.rgb,brush)*sky;
    EMISSION = (1.0-brush)*((1.0-foam)*(transmitted+gloss*sky)
             + white*foam*(0.22*sun+0.14)+flash*(0.24+polish*2.6+fresnel));
    EMISSION += brush*(brush_color.rgb*0.48+vec3(0.085));
    if (top) EMISSION += (1.0-brush)*spring_light(texture(state_env_tex,UV).r);
    // Sparse travelling flecks restricted to the surface. Keep the
    // transmitted bed, polished cross section and coverage unchanged.
    if (top && show_current) {
        vec3 flow = texture(current_tex, UV).rgb;
        vec2 axis = flow.xy / max(length(flow.xy),0.001);
        float lane = dot(v_xz, vec2(-axis.y, axis.x)) * 0.28;
        // Break the regular rows without stepping the vector field. Each
        // streak stays inside its lane and wraps at the same phase as before.
        float track = floor(lane);
        float seed = corner_noise(ivec2(int(track),17));
        float center = 0.2 + 0.6*corner_noise(ivec2(int(track),31));
        float along = dot(v_xz, axis) * mix(0.098,0.184,seed) - shore_phase.w + seed;
        float tail = fract(along);
        float glint = smoothstep(0.74, 0.94, tail) * (1.0 - smoothstep(0.94, 1.0, tail))
                    * (1.0 - smoothstep(0.004, 0.044, abs(fract(lane) - center)));
        vec3 hue = mix(vec3(0.08,0.66,1.0), vec3(1.0,0.43,0.095), step(0.0,flow.z));
        EMISSION += hue * (0.65*glint) * abs(flow.z) * (1.0-foam) * (1.0-brush) * smoothstep(0.08,0.35,depth);
    }
    ALPHA = edge_fade;
    ROUGHNESS = mix(0.16,0.56,foam);
    SPECULAR = 0.12;
}

void light() {
    DIFFUSE_LIGHT += wrapped_diffuse(dot(NORMAL,LIGHT),LIGHT_COLOR,ATTENUATION);
    vec3 half_dir = LIGHT+VIEW;
    float nh = max(0.0,dot(NORMAL,half_dir*inversesqrt(max(1e-6,dot(half_dir,half_dir)))));
    SPECULAR_LIGHT += LIGHT_COLOR * ATTENUATION * (1.0-ROUGHNESS)
        * (0.014*pow(nh,48.0)+0.16*pow(nh,370.0));
}
