shader_type spatial;
render_mode blend_mix, depth_draw_opaque, cull_back;

uniform vec4 base_color : source_color = vec4(0.024, 0.714, 0.831, 1.0);
uniform vec4 glow_color : source_color = vec4(0.024, 0.714, 0.831, 1.0);
uniform float pulse_speed : hint_range(0.0, 20.0) = 2.5;
uniform float pulse_intensity : hint_range(0.0, 5.0) = 1.35;
uniform float fresnel_power : hint_range(0.5, 8.0) = 2.4;
uniform float dim_factor : hint_range(0.05, 1.0) = 1.0;

void fragment() {
    float fresnel = pow(1.0 - clamp(dot(NORMAL, VIEW), 0.0, 1.0), fresnel_power);
    float wave = 0.5 + 0.5 * sin(TIME * pulse_speed);
    float energy = mix(0.65, 1.0 + pulse_intensity, wave);

    ALBEDO = base_color.rgb * dim_factor;
    ROUGHNESS = 0.25;
    METALLIC = 0.35;
    EMISSION = glow_color.rgb * (fresnel * 1.6 + 0.35) * energy * dim_factor;
    ALPHA = base_color.a * mix(0.22, 1.0, (dim_factor - 0.05) / 0.95);
}
