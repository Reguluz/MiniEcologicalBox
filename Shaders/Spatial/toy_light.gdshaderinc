// Linear RGB. Alpha carries moon intensity and the grazing-daylight mask.
global uniform vec4 tod_bounce;
global uniform vec4 tod_rim;
global uniform vec4 tod_mist;

float edge_light(vec3 n, vec3 v) {
    float edge = 1.0 - clamp(abs(dot(n, v)), 0.0, 1.0);
    return edge * edge * edge;
}

vec3 ground_fill(vec3 albedo, float up) {
    return (albedo + 0.035) * tod_bounce.rgb * (0.07 + 0.17 * (1.0 - up));
}

vec3 wrapped_diffuse(float nl, vec3 key, float attenuation) {
    float wrapped = clamp((nl + 0.38) / 1.38, 0.0, 1.0);
    return wrapped * (0.72 + 0.28 * smoothstep(0.13, 0.73, wrapped)) * key * (attenuation / PI);
}

vec3 spring_light(float heat) {
    float active_heat = smoothstep(0.3, 10.0, heat);
    return vec3(1.0, 0.32, 0.048) * active_heat * (0.055 + tod_bounce.a * 0.75);
}
