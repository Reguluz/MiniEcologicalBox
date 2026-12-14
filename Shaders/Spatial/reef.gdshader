shader_type spatial;
render_mode cull_back;

#include "field_sampling.gdshaderinc"
#include "toy_light.gdshaderinc"

uniform sampler2D state_climate_tex : filter_linear, repeat_disable;
uniform float world_size = 64.0;
uniform vec3 reef_phase;

mat2 rotation(float a) {
    return mat2(vec2(cos(a),sin(a)),vec2(-sin(a),cos(a)));
}

void vertex() {
    vec2 meters = INSTANCE_CUSTOM.xy;
    float seed = INSTANCE_CUSTOM.z;
    bool grass = INSTANCE_CUSTOM.w < 0.5;
    bool turtle = INSTANCE_CUSTOM.w > 1.5;
    float angle = seed*TAU;
    if (turtle) {
        float phase = reef_phase.x*round(23.0+seed*12.0)+angle;
        meters += 5.0*vec2(sin(phase),-cos(phase));
        angle = phase;
        if (UV.x > 0.5) {
            float side = sign(VERTEX.z);
            mat2 stroke = rotation(side*0.51*sin(reef_phase.y+seed*TAU));
            vec2 hinge = vec2(-0.04,side*0.195);
            VERTEX.yz = hinge + stroke*(VERTEX.yz-hinge);
            NORMAL.yz = stroke*NORMAL.yz;
        }
    } else if (grass) {
        VERTEX.x += VERTEX.y*VERTEX.y*0.43*sin(reef_phase.z+angle);
    }
    vec2 uv = meters/domain_m+0.5;
    float inset = domain_m*0.5-max(abs(meters.x),abs(meters.y));
    if (inset <= 0.0) {
        VERTEX = vec3(0.0);
    } else {
        float h = terrain_m(uv);
        float depth = water_depth_at(uv,h);
        float scale = relief(uv);
        float bed = max(h*scale,-base_thickness+0.25);
        vec4 climate = textureLod(state_climate_tex,uv,0.0);
        float fit = smoothstep(0.42,1.8,depth)*smoothstep(0.2,3.8,inset);
        if (!grass) fit *= smoothstep(0.24,0.62,climate.a)*smoothstep(12.0,21.0,climate.r);
        float size = (0.54+0.94*seed)*256.0/domain_m;
        size = min(size,depth*scale*1.34);
        VERTEX.xz = rotation(angle)*VERTEX.xz;
        NORMAL.xz = rotation(angle)*NORMAL.xz;
        VERTEX *= fit*size;
        VERTEX.xz += meters*world_size/domain_m;
        VERTEX.y += bed + (turtle ? depth*scale*(0.55+0.08*sin(angle*2.0)) : 0.0);
        COLOR.rgb *= mix(0.72,1.24,fract(seed*19.0));
    }
}

void fragment() {
    ALBEDO = COLOR.rgb;
    EMISSION = ground_fill(ALBEDO,(mat3(INV_VIEW_MATRIX)*NORMAL).y);
    ROUGHNESS = 0.81;
}

void light() {
    DIFFUSE_LIGHT += wrapped_diffuse(dot(NORMAL,LIGHT),LIGHT_COLOR,ATTENUATION);
    SPECULAR_LIGHT += 0.08*tod_rim.rgb*edge_light(NORMAL,VIEW)*ATTENUATION;
}
