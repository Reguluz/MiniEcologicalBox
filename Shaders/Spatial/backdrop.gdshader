shader_type spatial;
render_mode ambient_light_disabled, fog_disabled, cull_disabled;

global uniform vec4 tod_bounce;
uniform vec3 zenith = vec3(0.012, 0.28, 1.0);
uniform vec3 horizon = vec3(0.13, 0.76, 1.0);
uniform float footprint = 33.2;
uniform vec2 body_position = vec2(0.767, 0.175);
varying vec2 ground;

void vertex() {
    // Raise only the outer ring into a seamless cyclorama at low orbit angles.
    ground = VERTEX.xz;
    VERTEX.y += 290.0 * step(200.0, max(abs(ground.x), abs(ground.y)));
}

float stars(vec2 p) {
    vec2 cell = floor(p);
    vec3 h = fract(cell.xyx * vec3(0.1031, 0.1030, 0.0973));
    h += dot(h, h.yzx + 33.33);
    vec3 seed = fract((h.xxy + h.yzz) * h.zyx);
    vec2 q = abs(fract(p) - 0.18 - seed.xy * 0.64);
    float r = length(q);
    float spark = dot(sqrt(q), vec2(1.0, 0.83));
    float point = 1.0 - smoothstep(0.006, 0.022, r);
    float cross_glow = 1.0 - smoothstep(0.21, 0.34, spark);
    return smoothstep(0.28, 0.8, seed.z) * mix(point, cross_glow, step(0.92, seed.z))
        * (0.77 + 0.22 * sin(TIME * 1.7 + seed.x * 40.0));
}

// Flat-bottomed scalloped clouds, with a second, thinner luminous shelf.
float cloud(vec2 p) {
    p.y *= 1.5;
    float d = min(length(p - vec2(0.03, 0.03)) - 0.068,
                  length(p - vec2(-0.033, 0.008)) - 0.054);
    d = min(d, length(p - vec2(-0.081, 0.029)) - 0.044);
    d = min(d, length(p - vec2(0.097, 0.035)) - 0.035);
    float bank = (1.0 - smoothstep(-0.001, 0.002, d)) * (1.0 - smoothstep(0.012, 0.043, p.y));
    float wisp = length((p - vec2(0.053, 0.048)) * vec2(0.07, 1.0));
    return 0.33 * bank + 0.16 * (1.0 - smoothstep(0.001, 0.008, wisp));
}

void fragment() {
    vec2 uv = SCREEN_UV;
    vec2 aspect = vec2(VIEWPORT_SIZE.x / VIEWPORT_SIZE.y, 1.0);
    float night = smoothstep(0.38, 0.98, tod_bounce.a);
    float t = smoothstep(-0.05, 0.92, uv.y + 0.06 * sin(uv.x * 4.8));
    vec3 sky = mix(zenith, horizon, t);
    // Keep the gradient luminous even where the two endpoints differ in hue.
    sky /= max(0.4, max(sky.r, max(sky.g, sky.b)));
    // Compensate for the filmic shoulder without changing the board exposure.
    sky = 1.46 * mix(sky, sky * sky, 0.71) + vec3(0.021);
    float banks = cloud((uv - vec2(0.062, 0.35)) * aspect * 0.76)
                + cloud((uv - vec2(0.182, 0.292)) * aspect * 1.64)
                + cloud((uv - vec2(0.924, 0.45)) * aspect * vec2(-0.59, 0.63))
                + cloud((uv - vec2(0.864, 0.26)) * aspect * vec2(-1.03, 1.15));
    sky += banks * mix(vec3(1.0, 0.95, 0.79), vec3(0.21, 0.29, 0.61), night);
    vec2 orb = (uv - body_position) * aspect;
    float r = length(orb);
    float disc = 1.0 - smoothstep(0.035, 0.037, r);
    float crescent = smoothstep(0.031, 0.033, length(orb - vec2(0.014, -0.011)));
    vec3 radiance = mix(vec3(1.0, 0.77, 0.29), vec3(0.68, 0.93, 1.0), night);
    sky += radiance * (0.24 * exp(-r * 9.0) + 0.32 * exp(-r * 36.0));
    sky += radiance * disc * mix(1.0, crescent, night) * 2.6;
    if (night > 0.0) {
        sky += night * stars(uv * aspect * 16.0) * smoothstep(0.044, 0.07, r)
             * (1.0 - smoothstep(0.37, 0.92, uv.y)) * vec3(1.7, 1.7, 1.2);
    }
    vec2 edge = max(abs(ground) - footprint, vec2(0.0));
    float contact = exp(-length(edge) * 0.52);
    sky *= mix(vec3(1.0), vec3(0.51, 0.56, 0.76), contact);
    float receiver = 1.0 - smoothstep(4.0, 22.0, length(edge));
    EMISSION = sky * (1.0 - receiver);
    ALBEDO = sky * receiver;
    SPECULAR = 0.0;
}

void light() {
    // Preserve authored sky brightness independently of the key's energy.
    DIFFUSE_LIGHT += mix(vec3(0.59, 0.64, 0.8), vec3(1.0), ATTENUATION);
}
