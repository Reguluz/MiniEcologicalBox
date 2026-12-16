extends RefCounted
## A centred crop of the PC 2 m atlas. At 1 km the 500 visible cells have a
## 102-cell margin for the 48 routing steps and bank filter. The wind samples
## another 16 cells outside that margin in phase zero.
const PROGRAMS := preload("res://Generated/Watershed.res")
const SIZE := 704
const ATLAS := SIZE + 32
const STEPS := 48
const Climate = preload("res://Ecobox/Climate.gd")
# Two six-digit seeds per geology, each row in seed % 8 order. These
# landscapes have both land and water at all three supported scales.
const STARTERS := [
	593344, 345737, 323474, 170355, 294036, 438317, 686310, 404607,
	352312, 544209, 461474, 836795, 636412, 939621, 838830, 775687,
]
const STARTER_SIZE := 512
const STARTER_PATH := "res://Generated/Starters.bin"

var heights := PackedFloat32Array()
var _stride := ATLAS
var _crop := 0
var _no_device := false
var _rd: RenderingDevice
var _resources: Array[RID] = []
var _wide := false
const ATLAS_USAGE := RenderingDevice.TEXTURE_USAGE_STORAGE_BIT | RenderingDevice.TEXTURE_USAGE_CAN_COPY_FROM_BIT


func generate(world_seed: int) -> bool:
	# Preset 4 is the authored basin, independent of random geology and
	# climate. Decode its baked master only when switching to this world.
	if world_seed == 0:
		return decode_atlas(FileAccess.get_file_as_bytes("res://Generated/Sandbox.r16"))
	var slot := STARTERS.find(world_seed)
	if slot >= 0:
		return _starter(slot)
	if _no_device:
		return false
	if RenderingServer.get_rendering_device() != null:
		_rd = RenderingServer.create_local_rendering_device()
	if not _rd:
		_no_device = true
		push_warning("No local Vulkan device. Using precomputed PICO watersheds.")
		return false
	_wide = not _rd.texture_is_format_supported_for_usage(RenderingDevice.DATA_FORMAT_R16_SFLOAT, ATLAS_USAGE)
	var bytes := _solve(world_seed)
	for i in range(_resources.size() - 1, -1, -1):
		var rid := _resources[i]
		if rid.is_valid():
			_rd.free_rid(rid)
	_resources.clear()
	_rd.free()
	_rd = null
	return decode_atlas(bytes, _wide)


func _starter(slot: int) -> bool:
	# Seek directly to one R16F tile. No RenderingDevice or GPU readback.
	const BYTES := STARTER_SIZE * STARTER_SIZE * 2
	var file := FileAccess.open(STARTER_PATH, FileAccess.READ)
	if file == null or file.get_length() != STARTERS.size() * (4 + BYTES):
		return false
	file.seek(slot * (4 + BYTES))
	if file.get_32() != STARTERS[slot]:
		return false
	return decode_atlas(file.get_buffer(BYTES), false, STARTER_SIZE)


func decode_atlas(bytes: PackedByteArray, wide := false, width := ATLAS) -> bool:
	if bytes.size() != width * width * (4 if wide else 2):
		return false
	if not wide:
		var image := Image.create_from_data(width, width, false, Image.FORMAT_RH, bytes)
		image.convert(Image.FORMAT_RF)
		bytes = image.get_data()
	_stride = width
	_crop = (ATLAS - width) >> 1
	heights = bytes.to_float32_array()
	return true


func _image(size: int, master: bool) -> RID:
	var fmt := RDTextureFormat.new()
	fmt.width = size
	fmt.height = size
	fmt.format = RenderingDevice.DATA_FORMAT_R32G32B32A32_SFLOAT
	fmt.usage_bits = RenderingDevice.TEXTURE_USAGE_STORAGE_BIT
	if master:
		fmt.format = RenderingDevice.DATA_FORMAT_R32_SFLOAT if _wide else RenderingDevice.DATA_FORMAT_R16_SFLOAT
		fmt.usage_bits = ATLAS_USAGE
	var rid := _rd.texture_create(fmt, RDTextureView.new())
	_resources.append(rid)
	return rid


func _pass(key: String, bindings: Array[RID]) -> bool:
	var code := RDShaderSPIRV.new()
	code.bytecode_compute = PROGRAMS.get_meta(key + ("_wide" if _wide else ""))
	var shader := _rd.shader_create_from_spirv(code)
	if not shader.is_valid():
		return false
	_resources.append(shader)
	var uniforms: Array[RDUniform] = []
	for i in bindings.size():
		if not bindings[i].is_valid():
			return false
		var item := RDUniform.new()
		item.uniform_type = RenderingDevice.UNIFORM_TYPE_UNIFORM_BUFFER if i == 0 else RenderingDevice.UNIFORM_TYPE_IMAGE
		item.binding = i
		item.add_id(bindings[i])
		uniforms.append(item)
	var group := _rd.uniform_set_create(uniforms, shader, 0)
	var pipeline := _rd.compute_pipeline_create(shader)
	_resources.append_array([group, pipeline])
	if not group.is_valid() or not pipeline.is_valid():
		return false
	var list := _rd.compute_list_begin()
	_rd.compute_list_bind_compute_pipeline(list, pipeline)
	_rd.compute_list_bind_uniform_set(list, group, 0)
	if key == "master":
		_rd.compute_list_dispatch(list, ATLAS / 16, ATLAS / 8, 1)
	else:
		# The phases and ordering mirror SimulationPipeline.ErodeWatershed().
		var operation := PackedByteArray([0, 0, 0, 0])
		for i in (2 * STEPS + 2):
			if i > 0:
				_rd.compute_list_add_barrier(list)
			operation[0] = 0 if i == 0 else (3 if i == 2 * STEPS + 1 else (1 if i % 2 else 2))
			_rd.compute_list_set_push_constant(list, operation, 4)
			_rd.compute_list_dispatch(list, SIZE / 16, SIZE / 8, 1)
	_rd.compute_list_end()
	return true


static func parameters(world_seed: int) -> PackedByteArray:
	var climate := Climate.roll(world_seed)
	var wind := Vector2.from_angle(climate.wind_angle)
	# std140 offsets from Scripts/Simulation/SimUniformBlock.cs.
	var data := PackedByteArray()
	data.resize(9 * 16)
	data.encode_float(40, wind.x)
	data.encode_float(44, wind.y)
	data.encode_float(56, climate.rainfall / 1000.0)
	data.encode_s32(128, 7)
	data.encode_s32(132, world_seed)
	return data


func _solve(world_seed: int) -> PackedByteArray:
	var data := parameters(world_seed)
	var params := _rd.uniform_buffer_create(data.size(), data)
	_resources.append(params)
	var master := _image(ATLAS, true)
	var state := _image(SIZE, false)
	var routes := _image(SIZE, false)
	if not _pass("master", [params, master]) or not _pass("watershed", [params, master, state, routes]):
		return PackedByteArray()
	_rd.submit()
	_rd.sync()
	return _rd.texture_get_data(master, 0)


# Use the same four-tap cubic B-spline as field_sampling.gdshaderinc, including
# when the surface is submerged. Sampling stays in metres across scale changes.
static func _weights(t: float) -> Vector4:
	var s := 1.0 - t
	return Vector4(s*s*s, 4.0 - 6.0*t*t + 3.0*t*t*t, 4.0 - 6.0*s*s + 3.0*s*s*s, t*t*t) / 6.0


func elevation(m: Vector2) -> float:
	var p := m * 0.5 + Vector2.ONE * (ATLAS * 0.5 - 0.5)
	var x := floori(p.x)
	var y := floori(p.y)
	var a := _weights(p.x - x)
	var b := _weights(p.y - y)
	var h := 0.0
	# Preserve the full atlas' floating-point coordinates. Only the integer
	# addressing changes for the centred 512-pixel starter crop.
	var i := (y - 1 - _crop) * _stride + x - 1 - _crop
	for row in 4:
		h += b[row] * a.dot(Vector4(heights[i], heights[i + 1], heights[i + 2], heights[i + 3]))
		i += _stride
	return h
