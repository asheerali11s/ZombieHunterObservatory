shader_type spatial;
render_mode unshaded, blend_add, depth_draw_never, cull_disabled, shadows_disabled;

// Flat orbit ring with dashed ticks and a rotating comet-style sweep.
uniform vec4 ring_color : source_color = vec4(0.024, 0.714, 0.831, 1.0);
uniform float intensity = 0.35;
uniform float sweep_speed = 0.06;
uniform float dash_count = 96.0;

varying vec3 local_pos;

void vertex() {
    local_pos = VERTEX;
}

void fragment() {
    float ang = atan(local_pos.z, local_pos.x) / TAU + 0.5;
    float sweep = fract(ang + TIME * sweep_speed);
    float trail = pow(sweep, 6.0);
    float head = pow(sweep, 60.0);
    float dash = 0.55 + 0.45 * step(0.35, fract(ang * dash_count));

    ALBEDO = ring_color.rgb * intensity * (dash + trail * 2.2 + head * 6.0);
}
