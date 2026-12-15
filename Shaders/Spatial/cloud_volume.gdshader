shader_type spatial;
render_mode unshaded, cull_back, depth_draw_never, blend_mix, fog_disabled;

#include "toy_light.gdshaderinc"

uniform sampler3D density_map : filter_linear, repeat_disable;
uniform vec3 source_dir;
uniform vec4 weather; // overcast, snow, sheet, opacity
uniform vec3 charge;
uniform vec4 billow; // height shear XZ, crown tilt XZ
varying vec3 entry;
varying vec3 eye;
varying vec3 sun_step;

vec3 bank_space(vec3 p) {
    return p + vec3(billow.x*p.y, dot(billow.zw,p.xz), billow.y*p.y);
}

void vertex() {
    entry = VERTEX;
    mat4 local = inverse(MODEL_MATRIX);
    eye = (local*vec4(CAMERA_POSITION_WORLD,1.0)).xyz;
    sun_step = bank_space(normalize(mat3(local)*source_dir));
}

float density(vec3 uv) {
    vec3 edge = min(uv,1.0-uv);
    return textureLod(density_map,uv,0.0).r * smoothstep(0.0,0.067,min(edge.x,min(edge.y,edge.z)));
}

void fragment() {
    // Unit box entry is rasterised. Integrate up to the nearest exit face.
    vec3 ray = normalize(entry-eye);
    vec3 exits = (0.5-sign(ray)*entry)/max(abs(ray),vec3(0.00001));
    float path = max(0.0,min(exits.x,min(exits.y,exits.z)));
    // A short grazing chord needs fewer samples than a full crossing.
    // Centre each interval to keep the silhouette stable under wind.
    int steps = int(clamp(ceil(path*28.0), 8.0, 32.0));
    float ds = path / float(steps);
    vec3 p = entry+0.5+ray*ds*0.5;
    // Affine drift through the shared volume, including the light probes.
    // Compute the transformed step once, outside the integration loop.
    vec3 sample_pos = bank_space(p-0.5)+0.5;
    vec3 sample_step = bank_space(ray)*ds;
    float overcast = weather.x;
    float night = tod_mist.a;
    vec3 view_ray = mat3(INV_VIEW_MATRIX)*(-VIEW);
    float mu = clamp(dot(view_ray,source_dir),-1.0,1.0);
    float g = 0.6;
    float hg = (1.0-g*g)/pow(1.0+g*g-2.0*g*mu,1.5);
    vec3 silver = mix(vec3(1.0),tod_rim.rgb,0.67)*(1.0-night*0.7);
    silver = mix(silver,vec3(0.53,0.69,0.94)*(1.0-night*0.75),overcast*0.9);
    vec3 base = mix(vec3(0.36,0.52,0.71),vec3(0.038,0.070,0.14)+weather.y*vec3(0.09,0.14,0.2),overcast);
    base *= 1.0-0.84*night;
    float trans = 1.0;
    vec3 sum = vec3(0.0);
    for (int i=0;i<steps;i++) {
        float rho = density(sample_pos);
        if (rho>0.001) {
            float tau = 0.82*density(sample_pos+sun_step*0.061)+1.16*density(sample_pos+sun_step*0.147)
                      + 1.48*density(sample_pos+sun_step*0.277);
            float beam = exp(-tau*(0.91+overcast*0.64));
            float scatter = (0.53+0.86*p.y)*(1.0-0.48*overcast);
            vec3 lit = base*(0.52+p.y*0.91) + silver*(scatter+0.22*hg)*beam*1.65;
            if (weather.z > 0.0) {
                vec3 delta = (MODEL_MATRIX*vec4(p-0.5,1.0)).xyz - charge;
                lit += vec3(0.43,0.62,1.0)*weather.z*(0.025+4.2*exp(-dot(delta,delta)*0.034));
            }
            float alpha = 1.0-exp(-rho*ds*(12.0+overcast*11.0));
            sum += lit*alpha*trans;
            trans *= 1.0-alpha;
            if (trans<0.01) break;
        }
        p += ds*ray;
        sample_pos += sample_step;
    }
    if (trans >= 1.0) discard;
    ALBEDO = sum / max(0.0001,1.0-trans);
    ALPHA = clamp((1.0-trans)*weather.w,0.0,1.0);
}
