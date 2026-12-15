extends RefCounted
## The spatial renderer displays GLBs. Bake three opaque cumulus shapes once,
## then move the banks in the two clear corridors outside the flight paths.
const Climate = preload("res://Ecobox/Climate.gd")
const GOLDEN_ANGLE := 2.3999632
const UPDATES_PER_SECOND := 10.0
# Position in window metres and relative size, in order of increasing cover.
const BANKS := [
	Vector4(-0.396, 0.201, -0.102, 0.98), Vector4(0.402, 0.198, -0.154, 0.88),
	Vector4(0.447, 0.242, -0.280, 0.63), Vector4(-0.437, 0.170, 0.038, 0.62),
	Vector4(-0.422, 0.231, -0.267, 0.70), Vector4(0.428, 0.168, 0.032, 0.59),
	Vector4(0.362, 0.245, -0.031, 0.49), Vector4(-0.363, 0.157, -0.207, 0.44),
	Vector4(-0.457, 0.259, -0.123, 0.41),
]


static func compose(stage: Node3D) -> void:
	var sky := Node3D.new()
	sky.name = "Sky"
	stage.add_child(sky)
	sky.owner = stage
	var puff := SphereMesh.new()
	puff.radius = 1.0
	puff.height = 2.0
	puff.radial_segments = 10
	puff.rings = 4
	var data := puff.get_mesh_arrays()
	# SphereMesh emits collapsed triangles at the poles for its UV seam.
	# There are no UVs on a bank, so strip the zero-area faces at bake time.
	var normals: PackedVector3Array = data[Mesh.ARRAY_NORMAL]
	var source: PackedInt32Array = data[Mesh.ARRAY_INDEX]
	var triangles := PackedInt32Array()
	for j in range(0, source.size(), 3):
		var a := normals[source[j]]
		var b := normals[source[j + 1]]
		var c := normals[source[j + 2]]
		if (b - a).cross(c - a).length_squared() > 1e-12:
			triangles.append_array(source.slice(j, j + 3))
	data[Mesh.ARRAY_INDEX] = triangles
	var shapes := [
		_bank(data, [Vector4(0, 7, 0, 45), Vector4(-38, 0, 5, 31),
				Vector4(32, 0, 7, 34), Vector4(58, -4, 0, 20)]),
		_bank(data, [Vector4(-20, 9, -4, 42), Vector4(17, 4, 8, 36),
				Vector4(49, -3, 1, 25), Vector4(-51, -4, 5, 21)]),
		_bank(data, [Vector4(-32, 1, 6, 29), Vector4(6, 0, -3, 36),
				Vector4(38, 9, 3, 32)]),
	]
	for i in BANKS.size():
		var cloud := MeshInstance3D.new()
		cloud.name = "Cumulus%d" % i
		cloud.mesh = shapes[i % shapes.size()]
		cloud.cast_shadow = GeometryInstance3D.SHADOW_CASTING_SETTING_OFF
		cloud.set_meta("pico_animated", true)
		sky.add_child(cloud)
		cloud.owner = stage
	animate(sky, stage.get_meta("initial_world"), 0.0)


static func _bank(sphere: Array, lobes: Array) -> ArrayMesh:
	var st := SurfaceTool.new()
	st.begin(Mesh.PRIMITIVE_TRIANGLES)
	var material := StandardMaterial3D.new()
	material.vertex_color_use_as_albedo = true
	st.set_material(material)
	var stretch := Vector3(1, 0.56, 0.75)
	var offset := 0
	for lobe: Vector4 in lobes:
		for normal: Vector3 in sphere[Mesh.ARRAY_NORMAL]:
			var p := (Vector3(lobe.x, lobe.y, lobe.z) + normal * stretch * lobe.w) * 0.001
			st.set_normal((normal / stretch).normalized())
			st.set_color(Color("accada").lerp(Color("fff9eb"), smoothstep(-0.018, 0.012, p.y)).srgb_to_linear())
			st.add_vertex(p)
		for index in sphere[Mesh.ARRAY_INDEX]:
			st.add_index(index + offset)
		offset += sphere[Mesh.ARRAY_NORMAL].size()
	return st.commit()


static func _prepare(sky: Node3D, world: Dictionary) -> void:
	var rng := RandomNumberGenerator.new()
	rng.seed = hash(Vector2i(world.world_seed, 927))
	var wind: float = Climate.roll(world.world_seed).wind_angle
	var cover := smoothstep(0.18, 1.55, world.rainfall)
	var count := 0 if world.biome == "arid" else 2 + roundi(7.0 * cover)
	var drift := PackedVector4Array()
	for i in BANKS.size():
		var cloud := sky.get_child(i) as Node3D
		cloud.visible = i < count
		if not cloud.visible:
			continue
		var size: float = BANKS[i].w * rng.randf_range(0.87, 1.02)
		var phase := GOLDEN_ANGLE * i + rng.randf_range(-0.36, 0.36)
		cloud.rotation = Vector3(0.09 * cos(phase * sqrt(3.0)), phase, 0.12 * sin(phase * sqrt(2.0)))
		cloud.scale = Vector3(1, 0.85 + 0.18 * cover, 1) * size
		var axis := Vector2.from_angle(wind + 0.28 * sin(phase))
		var speed: float = (0.031 + 0.019 * world.wind) / size
		drift.append(Vector4(axis.x, axis.y, speed, phase + rng.randf_range(0.0, TAU)))
	sky.set_meta("_drift", drift)


static func animate(sky: Node3D, world: Dictionary, seconds: float) -> void:
	var tick := floori(seconds * UPDATES_PER_SECOND)
	var key := Vector4(world.world_seed, world.latitude, -1.0 if world.biome == "arid" else world.rainfall, world.wind)
	if sky.get_meta("_weather", Vector4.INF) != key:
		_prepare(sky, world)
		sky.set_meta("_weather", key)
	elif sky.get_meta("_tick", -1) == tick:
		return
	sky.set_meta("_tick", tick)
	var drift: PackedVector4Array = sky.get_meta("_drift")
	for i in drift.size():
		var bank: Vector4 = BANKS[i]
		var flow := drift[i]
		var angle := tick / UPDATES_PER_SECOND * flow.z + flow.w
		var along := 0.018 * sin(angle)
		var across := 0.007 * cos(angle * sqrt(2.0))
		var cloud := sky.get_child(i) as Node3D
		cloud.position = Vector3(bank.x + flow.x * along - flow.y * across,
				bank.y + 0.005 * sin(angle * sqrt(3.0)), bank.z + flow.y * along + flow.x * across)
