shader_type spatial;
render_mode blend_mix, depth_draw_always, cull_disabled, fog_disabled;
global uniform vec4 swell_phase;
global uniform vec4 wave_phase;
global uniform vec4 shore_phase;
global uniform vec4 light_phase;

#include "field_sampling.gdshaderinc"
#include "toy_light.gdshaderinc"

uniform sampler2D current_tex : filter_linear, repeat_disable;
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

vec2 current(vec2 p) {
    return p+vec2(0.62*sin(p.y*0.71+shore_phase.x)+0.42*sin(dot(p,vec2(0.51,0.37))),
                  0.74*sin(p.x*0.62-shore_phase.y)+0.38*sin(dot(p,vec2(-0.37,0.58))));
}

// A shared set of long swells drives displacement and analytic slopes.
// Only the last two capillary waves are normal-only.
float swell(vec2 p) {
    return 0.068*sin(dot(p,vec2(0.61,0.98))-swell_phase.z) + 0.023*sin(dot(p,vec2(0.78,1.28))-swell_phase.x)
         + 0.023*sin(dot(p,vec2(-1.48,1.69))+swell_phase.y)
         + 0.012*sin(dot(p,vec2(2.15,3.04))-swell_phase.z);
}

vec2 slope_wave(vec2 p, vec2 k, float t, float a) {
    float phase = dot(p,k) + t;
    return k*a*cos(phase)*(1.0-smoothstep(0.45,1.8,fwidth(phase)));
}

// Soft Voronoi cell boundaries. Fade to mean coverage below pixel size.
float lace(vec2 p) {
    float pixel = length(fwidth(p));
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
        vec2 q = v_xz * pow(domain_m/256.0,0.23);
        VERTEX.y = level + swell(current(q))*(1.0-smoothstep(0.10,0.38,abs(h+depth-water_datum)))*smoothstep(0.06,0.72,depth)*smoothstep(0.0,1.0,edge);
    } else {
        VERTEX.y = UV2.y > 0.5 ? level : ground;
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
    vec2 p = v_xz * pow(domain_m/256.0,0.23);
    float sky = sky_visibility(v_xz);
    float sun = 1.0-0.78*tod_mist.a;
    vec3 flash = flash_light(v_xz);
    if (top) {
        vec2 grad = terrain_gradient(UV,world_size);
        float incline = degrees(atan(length(grad)));
        // A shallow film is not a breaker. Require a submerged shelf with
        // open water on at least two sides, using metres even at map scale.
        float coast = (1.0-smoothstep(0.08,0.26,abs(bed_m+depth-water_datum)))
                    * (1.0-smoothstep(10.0,23.0,incline))
                    * (1.0-smoothstep(-0.045,0.0,bed_m-water_datum))
                    * (1.0-smoothstep(0.0,0.008,texture(state_geo_tex,UV).a));
        if (coast > 0.0) {
            vec2 dx = vec2(5.0/domain_m,0.0);
            vec4 shelf = vec4(terrain_m(UV+dx),terrain_m(UV-dx),
                              terrain_m(UV+dx.yx),terrain_m(UV-dx.yx));
            vec4 depths = vec4(water_depth_at(UV+dx,shelf.x),water_depth_at(UV-dx,shelf.y),
                               water_depth_at(UV+dx.yx,shelf.z),water_depth_at(UV-dx.yx,shelf.w));
            vec4 wet = smoothstep(vec4(0.04),vec4(0.32),min(vec4(water_datum)-shelf,depths));
            coast *= smoothstep(1.05,2.0,dot(wet,vec4(1.0)));
        }
        float rapid = smoothstep(2.5,5.3,length(water.ba));
        float min_d = mix(mix(0.022,0.14,smoothstep(18.0,36.0,incline)),0.013,rapid);
        float aa = min(min_d,0.5*fwidth(depth));
        edge_fade = smoothstep(-aa,mix(0.065,0.012,rapid)+aa,depth-min_d);
        p = current(p);
        float wave = dot(p,vec2(0.61,0.98))-swell_phase.z;
        vec2 q = p + vec2(0.42,-0.31)*sin(dot(p,vec2(-0.64,0.53))+swell_phase.w);
        vec2 slope = slope_wave(p,vec2(0.61,0.98),-swell_phase.z,0.068)
                   + slope_wave(p,vec2(0.78,1.28),-swell_phase.x,0.023)
                   + slope_wave(p,vec2(-1.48,1.69),swell_phase.y,0.023)
                   + slope_wave(p,vec2(2.15,3.04),-swell_phase.z,0.012)
                   + slope_wave(q,vec2(-2.71,5.11),wave_phase.x,0.005)
                   + slope_wave(q,vec2(5.48,6.2),-wave_phase.y,0.002);
        slope *= 0.68+0.32*smoothstep(0.03,0.7,depth);
        // Uphill water follows the bed normal. Capillary glints use a
        // sub-metre wavelength and disappear below the pixel footprint.
        vec2 metres = (UV-0.5)*domain_m;
        vec2 ripple = slope_wave(metres,vec2(10.7,6.3),-wave_phase.z,0.003)
                    + slope_wave(metres,vec2(-8.2,16.5),wave_phase.w,0.0018);
        float runoff = smoothstep(0.12,0.55,bed_m+depth-water_datum);
        slope = mix(slope, ripple+grad*(1.0-smoothstep(0.12,0.55,depth)),runoff);
        NORMAL = mat3(VIEW_MATRIX)*normalize(vec3(-slope.x,1.0,-slope.y));
        shift = (mat3(VIEW_MATRIX)*vec3(slope.x,0.0,slope.y)).xy
              * vec2(1.0,-1.0)*smoothstep(0.06,1.4,depth)*5.0/VIEWPORT_SIZE;

        // Shore.wav breaks every four seconds. Follow local depth contours
        // in a short advance and a longer draining backwash. Vary the arrival
        // along the beach without breaking the front into unrelated patches.
        float drift = smooth_grain(q*0.92+vec2(0.0,sin(light_phase.z)));
        float phase = swell_phase.z + 0.35*sin(dot(p,vec2(-0.58,0.37))) + (drift-0.5)*0.46;
        float runup = 0.5-0.5*cos(phase+0.53*(1.0-cos(phase)));
        float front = mix(0.64,0.095,runup) + (drift-0.5)*0.086;
        float d = depth-front;
        vec2 cells = p*vec2(4.7,5.6)+vec2(0.34,0.91)*sin(phase)+drift;
        cells += 0.24*sin(cells.yx*2.12+sin(cells*1.66+shore_phase.z));
        float web = lace(cells);
        float crest = 1.0-aa_ramp(0.012,0.085,abs(d));
        float wash = aa_ramp(-0.035,0.06,d)*(1.0-aa_ramp(0.10,0.40,d));
        float veil = 1.0-aa_ramp(0.012,0.10,abs(d-0.29-0.08*drift));
        float breaking = smoothstep(-0.80,0.40,sin(phase));
        foam = coast * clamp((crest*(0.56+0.39*drift)+wash*(0.045+web*1.18)
                   + veil*(0.08+web*0.66)*drift)*(0.40+0.60*breaking),0.0,0.88);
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
        float open_sea = (1.0-smoothstep(0.08,0.26,abs(bed_m+depth-water_datum)))
                       * smoothstep(0.35,1.35,min(depth,water_datum-bed_m));
        polish += open_sea*(0.027+0.067*drift)*aa_ramp(0.79,1.0,sin(wave))
                * (1.0-smoothstep(0.35,1.35,fwidth(wave)));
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
    if (top) {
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
