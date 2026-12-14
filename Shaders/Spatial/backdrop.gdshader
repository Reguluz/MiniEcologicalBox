shader_type spatial;
render_mode ambient_light_disabled, fog_disabled, cull_disabled;

uniform vec4 zenith = vec4(0.06, 0.26, 0.58, 1.0);
uniform vec4 horizon = vec4(0.38, 0.71, 0.88, 1.0);
uniform vec3 sun_direction = vec3(0.0, 0.92, 0.39);
uniform float footprint = 33.2;
uniform vec3 weather; // overcast, snow, sheet lightning
varying vec2 ground;

void vertex() {
    // Two outer 44-unit rings form the cove and a closed roof.
    ground = VERTEX.xz;
    float extent = max(abs(ground.x), abs(ground.y));
    VERTEX.y += 290.0 * step(200.0, extent);
    if (extent > 242.0) VERTEX = vec3(0.0, 330.0, 0.0);
}

// Peak-normalized Henyey-Greenstein lobes. Squared chord distance
// stays well conditioned at the centre of the solar image.
float mie(float chord2, float g) {
    float k = (1.0-g)*(1.0-g);
    return pow(k / (k + g * chord2), 1.5);
}

vec3 sunlight(vec3 sky, vec3 ray) {
    vec3 delta = ray - sun_direction;
    float chord2 = dot(delta, delta);
    float d = sqrt(chord2);
    // Stylized 1.8 degree angular radius, independent of camera and tray size.
    float radius = 0.0314;
    float aa = max(0.00035, 0.65 * fwidth(d));
    float disc = 1.0 - smoothstep(radius-aa, radius+aa, d);
    float limb = sqrt(max(0.0, 1.0-chord2/(radius*radius)));
    float day = smoothstep(0.09, 0.59, sun_direction.y);
    float west = smoothstep(-0.35, 0.35, -sun_direction.x);
    vec3 low = mix(vec3(1.0, 0.41, 0.095), vec3(1.0, 0.16, 0.038), west);
    vec3 core = mix(mix(vec3(1.0, 0.61, 0.21), vec3(1.0, 0.37, 0.12), west),
                    vec3(1.0, 0.90, 0.69), day);
    vec3 haze = mix(low, vec3(0.67, 0.91, 1.0), day);
    float horizon_mask = smoothstep(-0.003, 0.003, ray.y);
    float rise = smoothstep(-radius, 0.025, sun_direction.y);
    vec3 bloom = 1.14 * mix(low, core, day) * mie(chord2, 0.951) + 0.52 * haze * mie(chord2, 0.842);
    sky += bloom * rise * smoothstep(-0.14, 0.055, ray.y);
    return mix(sky, core * (3.2 + 1.65 * limb), disc * horizon_mask * rise);
}

// The curved shadow receiver also carries the spherical sky. Only its
// contact shadow depends on position. VIEW points back towards the camera.
void fragment() {
    vec3 ray = normalize(mat3(INV_VIEW_MATRIX) * -VIEW);
    float facing = dot(ray.xz, sun_direction.xz);
    float sunset = 1.0 - smoothstep(0.08, 0.53, abs(sun_direction.y));
    float warmth = smoothstep(-0.78, 0.94, facing);
    vec3 cool = zenith.rgb * vec3(0.85, 1.09, 1.14);
    vec3 mist = mix(cool, horizon.rgb, mix(0.77, 0.22, sunset));
    vec3 lit = horizon.rgb * mix(vec3(1.20, 1.06, 1.0), vec3(1.32, 1.0, 0.89), sunset);
    vec3 skyline = mix(mist, lit, warmth);
    vec3 upper = mix(skyline, zenith.rgb, smoothstep(-0.07, 0.75, ray.y));
    // Continue the haze below the horizon for the tabletop's downward orbits.
    vec3 lower = mix(cool, horizon.rgb, 0.075 + 0.19 * warmth);
    vec3 sky = mix(upper, lower, smoothstep(0.02, 1.06, -ray.y));
    sky *= 1.10 + 0.20 * facing - 0.23 * max(0.0, -ray.y);
    sky *= mix(vec3(1.0), vec3(0.91, 0.65, 0.68), sunset * warmth);
    sky = sunlight(sky, ray);
    vec3 cast = mix(vec3(0.23,0.31,0.49),vec3(0.71,0.79,0.94),weather.y);
    sky = mix(sky,mix(sky,vec3(dot(sky,vec3(0.25,0.59,0.16))),0.74)*cast
             + vec3(0.09,0.13,0.19)*weather.y,weather.x);
    sky += vec3(0.042,0.067,0.115)*weather.z;
    vec2 edge = max(abs(ground) - footprint, vec2(0.0));
    float floor_mask = 1.0 - smoothstep(-0.25, -0.04, ray.y);
    float contact = floor_mask * exp(-length(edge) * 0.52);
    sky *= mix(vec3(1.0), vec3(0.51, 0.56, 0.76), contact);
    float receiver = floor_mask * (1.0 - smoothstep(4.0, 22.0, length(edge)));
    EMISSION = sky * (1.0 - receiver);
    ALBEDO = sky * receiver;
    SPECULAR = 0.0;
}

void light() {
    // Preserve authored sky brightness independently of the key's energy.
    DIFFUSE_LIGHT += mix(vec3(0.59, 0.64, 0.8), vec3(1.0), ATTENUATION);
}
