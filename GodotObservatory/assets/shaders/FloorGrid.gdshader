shader_type spatial;
render_mode unshaded, blend_add, depth_draw_never, cull_disabled, shadows_disabled;

// Procedural anti-aliased observatory floor: minor + major grid, distance fade,
// a radial kernel glow and a slow outward "heartbeat" ripple.
uniform vec4 minor_color : source_color = vec4(0.11, 0.15, 0.23, 1.0);
uniform vec4 major_color : source_color = vec4(0.024, 0.55, 0.66, 1.0);
uniform vec4 core_color : source_color = vec4(0.882, 0.114, 0.282, 1.0);
uniform float cell_size = 1.0;
uniform float major_every = 4.0;
uniform float fade_radius = 24.0;

varying vec3 world_pos;

void vertex() {
    world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
}

float grid_line(vec2 p, float size, float width) {
    vec2 coord = p / size;
    vec2 g = abs(fract(coord - 0.5) - 0.5) / max(fwidth(coord), vec2(1e-4));
    return 1.0 - min(min(g.x, g.y) / width, 1.0);
}

void fragment() {
    vec2 p = world_pos.xz;
    float r = length(p);

    float minor = grid_line(p, cell_size, 1.0);
    float major = grid_line(p, cell_size * major_every, 1.3);
    float fade = 1.0 - smoothstep(fade_radius * 0.3, fade_radius, r);

    float core = exp(-r * r * 0.09);
    float wave = fract(TIME * 0.22);
    float ripple = exp(-pow((r - wave * 14.0) * 1.6, 2.0)) * (1.0 - wave);

    vec3 col = minor_color.rgb * minor * 0.55
             + major_color.rgb * major * 0.22
             + core_color.rgb * core * 0.10
             + major_color.rgb * ripple * (0.05 + major * 0.35);

    ALBEDO = col * fade;
}
