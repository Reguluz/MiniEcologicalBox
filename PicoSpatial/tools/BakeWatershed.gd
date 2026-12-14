extends SceneTree
## Compile the same geology and routing functions used by the desktop solver.
## Runtime templates only need the SPIR-V, never a shader compiler or the PC project.
const OUTPUT := "res://Generated/Watershed.res"


func _initialize() -> void:
	var rd := RenderingServer.create_local_rendering_device()
	if not rd:
		push_error("Vulkan is required to build and verify the PICO watershed.")
		quit(1)
		return
	var asset := Resource.new()
	var directory := ProjectSettings.globalize_path("res://").path_join("../Shaders/Compute")
	for key in ["master", "watershed"]:
		var path := directory.path_join("sim_" + key + ".glsl")
		var source := FileAccess.get_file_as_string(path).replace("\r", "").trim_prefix("#[compute]\n")
		if key == "master":
			# No authored basin on PICO. Crop the atlas around the same odd-metre samples.
			source = source.get_slice("void main()", 0).replace(
					"layout(rgba32f, set=0, binding=1) uniform readonly image2D basin;", "")
			source = source.replace("binding=2", "binding=1")
			source += """
void main() {
	ivec2 id = ivec2(gl_GlobalInvocationID.xy);
	vec2 m = (vec2(id) + 0.5 - vec2(imageSize(master)) * 0.5) * 2.0;
	uint seed = uint(params.ScenarioParams.y) ^ (uint(params.ScenarioParams.x)*7127u+47u);
	imageStore(master, id, vec4(geology(m, seed)));
}
"""
		# The 128-invocation workgroups fit the Vulkan mobile minimum.
		source = source.replace("local_size_y = 16", "local_size_y = 8")
		for suffix in ["", "_wide"]:
			var shader := RDShaderSource.new()
			shader.source_compute = source if suffix.is_empty() else _wide_storage(source)
			var spirv := rd.shader_compile_spirv_from_source(shader)
			if not spirv.compile_error_compute.is_empty() or spirv.bytecode_compute.is_empty():
				push_error(path + " " + spirv.compile_error_compute)
				rd.free()
				quit(1)
				return
			asset.set_meta(key + suffix, spirv.bytecode_compute)
	rd.free()
	quit(0 if ResourceSaver.save(asset, OUTPUT, ResourceSaver.FLAG_COMPRESS) == OK else 1)


func _wide_storage(source: String) -> String:
	# Some Vulkan devices cannot write R16F storage images. Match the PC
	# atlas' truncation at both stores, before any slope/routing decision.
	var store := """
void store_height(ivec2 p, vec4 value) {
	float h = value.x;
	float rounded = abs(h) < exp2(-14.0) ? trunc(h * exp2(24.0)) * exp2(-24.0)
			: uintBitsToFloat(floatBitsToUint(h) & 0xffffe000u);
	imageStore(master, p, vec4(rounded));
}
"""
	return source.replace("layout(r16f,", "layout(r32f,").replace(
			"imageStore(master,", "store_height(").replace("void main()", store + "void main()")
