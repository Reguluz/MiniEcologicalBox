shader_type spatial;
render_mode cull_back, diffuse_burley, specular_schlick_ggx;

#include "field_sampling.gdshaderinc"
#include "toy_light.gdshaderinc"

uniform float world_size = 64.0;
uniform float sway_phase;
uniform vec2 wind = vec2(-1.0, 0.22);
instance uniform float growth_time = 0.0;
uniform bool animal = false;
uniform bool articulated = false;
uniform vec2 neck_pivot;
uniform sampler2D state_water_tex : filter_linear, repeat_disable;
uniform sampler2D state_env_tex : filter_linear, repeat_disable;
uniform bool wading;
uniform bool swimming;
uniform bool floating;
uniform bool flying;
uniform float body_height;
instance uniform bool clustered;
instance uniform vec2 plant_span = vec2(0.0, 1.0);
varying float crown;
uniform float tail_end;
// Snapshot anchor, then neck/stride/wag, wave/roll/draft or flap/bank/height.
instance uniform vec4 pose;
instance uniform float foot_lift;

mat2 turn(float a) {
    return mat2(vec2(cos(a), sin(a)), vec2(-sin(a), cos(a)));
}

void vertex() {
    // Sample the unposed mesh, before growth, wind and terrain displacement.
    crown = animal ? clamp(VERTEX.y / max(0.01, body_height), 0.0, 1.0)
                   : clamp((VERTEX.y - plant_span.x) / max(0.01, plant_span.y), 0.0, 1.0);
    vec2 uv = MODEL_MATRIX[3].xz / world_size + 0.5;
    float scale_y = max(length(MODEL_MATRIX[1].xyz), 0.00001);
    if (max(abs(uv.x-0.5),abs(uv.y-0.5))>0.5) {
        VERTEX = vec3(0.0);
    } else if (animal) {
        float ground = surface_y(uv);
        if (flying || swimming) {
            float depth = water_depth(uv) * relief(uv);
            ground += depth;
            if (flying) {
                // Rotate both wings about the shoulder, then bank the whole bird.
                float side = sign(VERTEX.z);
                float flap = -side * pose.y * smoothstep(0.09, 0.32, abs(VERTEX.z));
                vec2 hinge = vec2(0.11, side * 0.065);
                VERTEX.yz = turn(pose.z) * (turn(flap) * (VERTEX.yz - hinge) + hinge);
                NORMAL.yz = turn(pose.z + flap) * NORMAL.yz;
            } else {
                float tail = smoothstep(0.0, 1.0, -VERTEX.x / max(0.01, -tail_end));
                float wave = sin(pose.y - 14.0 * VERTEX.x);
                if (floating) {
                    VERTEX.z += 0.075 * wave * tail;
                    VERTEX.x += 0.04 * sign(VERTEX.z) * sin(pose.y) * (1.0 - smoothstep(0.0, 0.058, VERTEX.y));
                    VERTEX.yz = turn(pose.z) * VERTEX.yz;
                    NORMAL.yz = turn(pose.z) * NORMAL.yz;
                    ground += pose.w - min(pose.w, depth * 0.94);
                } else {
                    VERTEX.z += (0.014 + 0.062 * tail) * wave;
                    NORMAL.xz = turn(-0.4 * cos(pose.y - 14.0 * VERTEX.x)) * NORMAL.xz;
                    // Fit the fish between bed and surface even at a narrow shoal.
                    float fit = min(1.0, 0.86 * depth / max(0.001, scale_y * body_height));
                    VERTEX *= fit;
                    ground += pose.w - 0.48 * depth - 0.5 * body_height * scale_y * fit;
                }
            }
        } else {
            vec3 p = VERTEX;
            float leg = 1.0 - smoothstep(0.025, neck_pivot.y * 0.78, p.y);
            float diagonal = articulated ? UV.y : sign(p.z) * (wading ? 1.0 : sign(p.x));
            float swing = diagonal * pose.z;
            VERTEX.x += 0.087 * swing * leg;
            VERTEX.y += 0.059 * max(0.0, diagonal * foot_lift) * leg;
            // Saturate the weight above the shoulder so eyes, ears and horns
            // rotate as one. Keep all coincident facet vertices together.
            float head = smoothstep(neck_pivot.y, neck_pivot.y + 0.12, p.y)
                       * smoothstep(-0.02, neck_pivot.x * 0.78, p.x);
            float nod = pose.y * (articulated ? UV.x : head);
            VERTEX.xy = turn(nod) * (VERTEX.xy - neck_pivot) + neck_pivot;
            NORMAL.xy = turn(nod) * NORMAL.xy;
            float tail = smoothstep(0.53, 0.96, -p.x / max(0.01, -tail_end));
            VERTEX.z += pose.w * tail * 0.09 * smoothstep(0.05, 0.15, p.y);
            vec2 slope = terrain_gradient(uv, world_size);
            vec2 tilt = vec2(dot(slope, MODEL_MATRIX[0].xz), dot(slope, MODEL_MATRIX[2].xz)) / scale_y;
            tilt = clamp(tilt, vec2(-0.55), vec2(0.55)) + vec2(0.017, 0.035) * pose.z;
            vec3 up = normalize(vec3(-tilt.x, 1.0, -tilt.y));
            vec3 forward = normalize(vec3(1.0, tilt.x, 0.0));
            mat3 frame = mat3(forward, up, cross(forward, up));
            VERTEX = frame * VERTEX;
            NORMAL = frame * NORMAL;
        }
        // Refine CPU placement on narrow ridges without canceling a hop.
        VERTEX.y += (ground - pose.x) / scale_y;
    } else {
        float error = COLOR.a - INSTANCE_CUSTOM.r;
        float growth = INSTANCE_CUSTOM.r + (error + (INSTANCE_CUSTOM.b + error) * growth_time) * exp(-growth_time);
        // Spread roots and ground cover follow the slope. Crowns retain one rigid anchor.
        float root_weight = clustered ? 0.0 : 1.0 - smoothstep(0.08, 0.42, VERTEX.y);
        VERTEX *= growth;
        // Far meshes represent stands. Increase the footprint of the
        // whole group in three dimensions as sampling thins radially.
        // Individual near/middle trees always retain their authored size.
        vec2 site = MODEL_MATRIX[3].xz * (domain_m / 256.0);
        float stand_size = clustered ? 1.0 + 2.85 * smoothstep(28.0, 340.0, length(site)) : 1.0;
        VERTEX *= stand_size;
        vec2 root = clustered ? UV * stand_size : vec2(0.0);
        vec2 anchor = root + VERTEX.xz * root_weight;
        vec2 offset = MODEL_MATRIX[0].xz * anchor.x + MODEL_MATRIX[2].xz * anchor.y;
        vec2 ground_uv = uv + offset / world_size;
        float bed = terrain_m(ground_uv);
        float ground = max(bed * relief(ground_uv), -base_thickness + 0.25);
        vec2 flow = wind + textureLod(state_env_tex, uv, 0.0).gb;
        // Local gusts change force, never the phase of elapsed history.
        float wave = sin(sway_phase + grain(site) * TAU - dot(site, vec2(0.43, 0.21)));
        vec3 breeze = vec3(flow.x, 0.0, flow.y) * (0.84 + 0.43 * wave);
        vec3 local_wind = transpose(mat3(MODEL_MATRIX)) * breeze / scale_y;
        float bend = INSTANCE_CUSTOM.a * smoothstep(0.0, 0.18, VERTEX.y);
        VERTEX += local_wind * bend * max(VERTEX.y, 0.0);
        VERTEX.xz += root;
        if (clustered && (bed < water_datum - 0.25 ||
                max(abs(ground_uv.x - 0.5), abs(ground_uv.y - 0.5)) > 0.5)) {
            VERTEX = vec3(0.0);
            ground = 0.0;
        }
        VERTEX.y += ground / scale_y;
        vec3 straw = vec3(0.53, 0.31, 0.095) * (0.48 + dot(COLOR.rgb, vec3(0.34)));
        COLOR.rgb = mix(straw, COLOR.rgb, 0.48 + 0.52 * INSTANCE_CUSTOM.g);
    }
}

void fragment() {
    float height = smoothstep(0.0, 0.82, crown);
    float up = (mat3(INV_VIEW_MATRIX) * NORMAL).y;
    ALBEDO = COLOR.rgb * mix(animal ? 0.85 : 0.55, 1.04, height);
    AO = mix(animal ? 0.82 : 0.6, 1.0, height);
    EMISSION = ground_fill(ALBEDO, up) * mix(0.42, 0.9, height);
    ROUGHNESS = 0.83;
}

void light() {
    float nl = dot(NORMAL, LIGHT);
    DIFFUSE_LIGHT += wrapped_diffuse(nl, LIGHT_COLOR, ATTENUATION);
    float edge = edge_light(NORMAL, VIEW);
    float back = smoothstep(-0.18, 0.75, -dot(VIEW, LIGHT));
    float rim = edge * (0.12 + 0.34 * back + 0.15 * tod_bounce.a);
    SPECULAR_LIGHT += tod_rim.rgb * rim * (0.32 + 0.68 * ATTENUATION);
    if (!animal) {
        float leaf = smoothstep(0.12, 0.63, crown) * smoothstep(0.035, 0.19, ALBEDO.g);
        float transmission = leaf * back * tod_rim.a * smoothstep(-0.2, 0.75, -nl);
        SPECULAR_LIGHT += vec3(1.0, 0.51, 0.065) * transmission * (0.06 + 0.34 * ATTENUATION);
    }
}
