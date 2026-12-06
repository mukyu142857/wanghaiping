shader_type canvas_item;

uniform sampler2D intro_art : filter_nearest, repeat_disable;
uniform sampler2D dock_preview : filter_nearest, repeat_disable;
uniform ivec2 preview_origin;

void fragment() {
	// The mockup contains the original dock panel at 1:1 scale with the scroll
	// painted over it. Replace only pixels that still belong to that panel.
	ivec2 pixel = ivec2(UV * vec2(textureSize(dock_preview, 0)));
	vec3 mockup = texelFetch(intro_art, preview_origin + pixel, 0).rgb;
	vec3 dock = texelFetch(dock_preview, pixel, 0).rgb;
	COLOR.a *= step(distance(mockup, dock), 0.003);
}
