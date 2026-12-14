shader_type spatial;
render_mode unshaded, cull_disabled, depth_draw_never, fog_disabled;

instance uniform float visibility_weight = 1.0;
instance uniform float emphasis = 0.0;

void fragment() {
    vec2 p = abs(UV - 0.5) * vec2(4.0, 1.0);
    vec2 corner = p - vec2(1.925, 0.425);
    float edge = length(max(corner, vec2(0.0))) + min(max(corner.x, corner.y), 0.0) - 0.056;
    float aa = max(fwidth(edge), 0.001);
    float width = mix(0.003, 0.008, emphasis);
    float line = 1.0 - smoothstep(width, width + aa, abs(edge));
    float inside = 1.0 - smoothstep(-aa, aa, edge);
    vec3 tint = mix(vec3(0.36, 0.91, 1.0), vec3(1.0, 0.56, 0.13), emphasis);
    ALBEDO = tint * (0.88 + line * (0.95 + 0.8 * emphasis));
    ALPHA = visibility_weight * (min(1.0, (0.83 + 0.17 * emphasis) * line + inside * (0.018 + 0.075 * p.y)));
}
