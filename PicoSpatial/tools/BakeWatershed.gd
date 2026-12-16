extends SceneTree
## Compile the same geology and routing functions used by the desktop solver.
## Runtime templates only need the SPIR-V, never a shader compiler or the PC project.
const OUTPUT := "res://Generated/Watershed.res"


func _initialize() -> void:
	# Godot's headless display driver has no RenderingDevice. Compile the
	# actual compute programs with glslang, without creating any swapchain.
	var compiler := OS.get_cmdline_user_args()[0]
	var out_dir := OS.get_cmdline_user_args()[1]
	var asset := Resource.new()
	var directory := ProjectSettings.globalize_path("res://").path_join("../Shaders/Compute")
	var sources := {"master": "master", "watershed": "watershed",
			"sandbox_init": "init_terrain", "sandbox_master": "master"}
	for key: String in sources:
		var path := directory.path_join("sim_" + sources[key] + ".glsl")
		var source := FileAccess.get_file_as_string(path).replace("\r", "").trim_prefix("#[compute]\n")
		if key == "sandbox_init":
			source = _basin_only(source)
		elif key == "sandbox_master":
			# Reuse the solver's image slots. The master still averages the
			# basin's 4 x 4 hydraulic cells for each central two-metre sample.
			source = source.replace("binding=1) uniform readonly", "binding=2) uniform readonly")
			source = source.replace("binding=2) uniform writeonly", "binding=1) uniform writeonly")
			source = source.replace("4096.0", "(0.5 * vec2(imageSize(master)))")
		elif key == "master":
			# Random worlds need no basin. Centre on the same odd-metre samples.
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
			var file := out_dir.path_join(key + suffix)
			var input := FileAccess.open(file + ".comp", FileAccess.WRITE)
			input.store_string(source if suffix.is_empty() else _wide_storage(source))
			input.close()
			var log := []
			if OS.execute(compiler, ["-V", file + ".comp", "-o", file + ".spv"], log, true) != 0:
				push_error(path + " " + str(log))
				quit(1)
				return
			if not key.begins_with("sandbox_"):
				asset.set_meta(key + suffix, FileAccess.get_file_as_bytes(file + ".spv"))
	if ResourceSaver.save(asset, OUTPUT, ResourceSaver.FLAG_COMPRESS) != OK:
		quit(1)
		return
	# Load only after saving the program resource on clean checkouts.
	var offline = load("res://tools/OfflineHeight.gd")
	var seeds := FileAccess.open(out_dir.path_join("starters.txt"), FileAccess.WRITE)
	for world_seed in offline.STARTERS:
		seeds.store_line(str(world_seed))
	seeds.close()
	for world_seed in offline.probes() + offline.STARTERS:
		var params := FileAccess.open(out_dir.path_join("%d.params" % world_seed), FileAccess.WRITE)
		params.store_buffer(offline.parameters(world_seed))
		params.close()
	quit()


func _basin_only(source: String) -> String:
	# Only Geo is read back by sim_master. Discard the other simulation
	# outputs while keeping the authored presets and their arithmetic intact.
	var lines := PackedStringArray()
	for line in source.split("\n"):
		if line.contains("image2D out_") or line.contains("imageStore(out_"):
			if not line.contains("out_geo"):
				continue
			line = line.replace("binding = 1", "binding = 2")
		lines.append(line.replace("binding=6", "binding=1"))
	return "\n".join(lines)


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
	source = source.replace("layout(r16f,", "layout(r32f,")
	if not source.contains("imageStore(master,"):
		return source
	return source.replace(
			"imageStore(master,", "store_height(").replace("void main()", store + "void main()")
