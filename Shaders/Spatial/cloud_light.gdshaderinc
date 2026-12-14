// xz centre, inverse radius squared, opacity. Projected towards the key
// at the mean surface height. Soft footprints keep the board legible.
uniform vec4 cloud_shadows[9];
uniform vec4 storm_light; // strike xz, irradiance, overcast

float sky_visibility(vec2 p) {
    float shade = 0.0;
    for (int i = 0; i < 9; i++) {
        vec4 cloud = cloud_shadows[i];
        vec2 d = p - cloud.xy;
        float falloff = max(0.0, 1.0 - dot(d,d) * cloud.z);
        shade += cloud.w * falloff * falloff;
    }
    return (1.0 - 0.36*min(shade,1.0)) * (1.0 - 0.47*storm_light.w);
}

vec3 flash_light(vec2 p) {
    vec2 d = p - storm_light.xy;
    return vec3(0.48,0.72,1.0) * storm_light.z / (1.0 + 0.009*dot(d,d));
}
