shader_type spatial;
render_mode unshaded, cull_disabled, blend_add, depth_draw_never, fog_disabled;

uniform float pulse;

void vertex() {
    vec3 eye = normalize(CAMERA_POSITION_WORLD-VERTEX);
    vec3 side = cross(NORMAL,eye);
    VERTEX += side * inversesqrt(max(dot(side,side),0.0001)) * UV.x * UV.y;
}

void fragment() {
    float d = abs(UV.x);
    float core = 1.0-smoothstep(0.018,0.10+fwidth(d)*0.42,d);
    ALBEDO = vec3(2.3,3.3,5.0)*core + vec3(0.31,0.57,1.0)*exp(-d*4.5);
    ALPHA = pulse * (1.0-smoothstep(0.65,1.0,d));
}
