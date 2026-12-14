extends SceneTree
## Create the editor scene and a mesh-free twin for the headless Android service.
## Both have identical node paths so the plugin can address the native entities.

const Exporter = preload("res://addons/pico_spatial/scene_exporter.gd")
const Runtime = preload("res://addons/pico_spatial/pico_spatial_runtime.gd")
const Game = preload("res://Diorama.gd")
const GENERATED := "res://Generated/"
const RUNTIME_SCENE := GENERATED + "Runtime.tscn"
const TEAL := Color("123736")
const HONEY := Color("ffaf2f")
const JADE := Color("43f2c4")
const FACE := Vector2(0.66, 0.132)

var stage := Node3D.new()


func _initialize() -> void:
	var ok := _compose()
	stage.free()
	quit(0 if ok else 1)


func _compose() -> bool:
	var data: Variant = JSON.parse_string(FileAccess.get_file_as_string(GENERATED + "scenarios.json"))
	if not data is Array or data.is_empty():
		push_error("Bake the project scenarios before composing the spatial scene.")
		return false
	stage.name = "InModifiedYear"
	stage.set_script(Game)
	stage.set_meta("pico_window_title", "InModifiedYear")
	stage.set_meta("pico_window_size_m", Vector3(1.08, 0.8, 1.18))
	var bridge := _add(stage, Node.new(), "PicoSpatialRuntime")
	bridge.set_script(Runtime)
	bridge.set_meta("pico_ignore", true)

	var panel := _group(stage, "Panel", Vector3(0, 0.267, -0.392))
	panel.rotation.x = -0.14
	_box(panel, "Frame", Vector3(0.677, 0.149, 0.016), TEAL, Vector3(0, 0, -0.009))
	var labels := _group(panel, "Labels")
	for i in 3:
		if not _button(["Previous", "Reset", "Next"][i], (i - 1) * 0.18):
			return false

	var tilt := _group(stage, "Tilt", Vector3(0, -0.112, -0.025))
	tilt.rotation.x = 0.29
	var table := _group(tilt, "Turntable")
	table.set_meta("pico_draggable", true)
	_box(table, "Base", Vector3(0.664, 0.027, 0.664), TEAL, Vector3(0, -0.017, 0))
	_box(table, "Rim", Vector3(0.653, 0.004, 0.653), Color("d8af65"), Vector3(0, -0.002, 0))
	var maps := _group(table, "Maps")
	# The two boxes provide the hit surface. Avoid building collisions on
	# every tree, animal and triangle in all hidden versions of the map.
	maps.set_meta("pico_draggable", false)
	for index in data.size():
		var scenario: Dictionary = data[index]
		var board := _group(maps, "Scenario%02d" % (index + 1))
		board.visible = index == 0
		for step in range(scenario.steps.size() + 1):
			var suffix := "" if step == 0 else "_Step%02d" % step
			var mesh := load(GENERATED + board.name + suffix + ".res") as ArrayMesh
			if not mesh or mesh.get_surface_count() == 0:
				push_error("Missing terrain for %s%s." % [board.name, suffix])
				return false
			var key := "Stage%02d_%02d" % [index + 1, step]
			var terrain := _mesh(board, key, mesh)
			terrain.visible = step == 0
			var label := _label(labels, key, FACE)
			if not label:
				return false
			label.visible = board.visible and terrain.visible
			if step < scenario.steps.size():
				var stroke: Dictionary = scenario.steps[step]
				var height := mesh.get_aabb().end.y + 0.045
				terrain.set_meta("stroke_start", _point(stroke.start, height))
				terrain.set_meta("stroke_end", _point(stroke.end, height))
	_markers(table, maps.get_child(0).get_child(0))
	_desktop_preview()
	if not _save(GENERATED + "Diorama.scn"):
		return false

	# The native host loads all graphics from the GLBs, once. The PCK only
	# needs the transforms, visibility, tutorial metadata and scripts.
	stage.scene_file_path = RUNTIME_SCENE
	var result := Exporter.export_scene(stage, "res://build/pico_spatial/scene.json")
	if not result.ok:
		push_error(str(result.errors))
		return false
	for geometry: MeshInstance3D in stage.find_children("*", "MeshInstance3D"):
		geometry.mesh = null
	stage.get_node("DesktopPreview").free()
	print("Spatial export: %d entities, %d GLBs." % [result.scene.nodes.size(), result.assets.size()])
	return _save(RUNTIME_SCENE)


func _save(path: String) -> bool:
	var packed := PackedScene.new()
	if packed.pack(stage) != OK or ResourceSaver.save(packed, path, ResourceSaver.FLAG_COMPRESS) != OK:
		push_error("Could not save " + path)
		return false
	return true


func _point(uv: Array, height: float) -> Vector3:
	return Vector3((uv[0] - 0.5) * 0.64, height, (uv[1] - 0.5) * 0.64)


func _add(parent: Node, child: Node, id: String) -> Node:
	child.name = id
	parent.add_child(child)
	child.owner = stage
	return child


func _group(parent: Node, id: String, pos := Vector3.ZERO) -> Node3D:
	var node := _add(parent, Node3D.new(), id) as Node3D
	node.position = pos
	return node


func _mesh(parent: Node, id: String, mesh: Mesh, pos := Vector3.ZERO) -> MeshInstance3D:
	var item := _add(parent, MeshInstance3D.new(), id) as MeshInstance3D
	item.mesh = mesh
	item.position = pos
	return item


func _material(color: Color) -> StandardMaterial3D:
	var material := StandardMaterial3D.new()
	material.albedo_color = color
	return material


func _box(parent: Node, id: String, size: Vector3, color: Color, pos: Vector3) -> void:
	var box := BoxMesh.new()
	box.size = size
	box.material = _material(color)
	_mesh(parent, id, box, pos)


func _label(parent: Node, id: String, size: Vector2) -> MeshInstance3D:
	var material := _material(Color.WHITE)
	# Load source pixels so the first build works before an editor import.
	var image := Image.new()
	var png := FileAccess.get_file_as_bytes(GENERATED + "Labels/" + id + ".png")
	if image.load_png_from_buffer(png) != OK:
		push_error("Missing label " + id)
		return null
	image.generate_mipmaps()
	material.albedo_texture = ImageTexture.create_from_image(image)
	material.shading_mode = BaseMaterial3D.SHADING_MODE_UNSHADED
	var quad := QuadMesh.new()
	quad.size = size
	quad.material = material
	return _mesh(parent, id, quad)


func _button(id: String, x: float) -> bool:
	var button := _group(stage, id, Vector3(x, -0.317, 0.475))
	button.rotation.x = -0.66
	button.set_meta("pico_selectable", true)
	_box(button, "Frame", Vector3(0.158, 0.066, 0.016), TEAL, Vector3(0, 0, -0.009))
	var label := _label(button, id, Vector2(0.15, 0.058))
	if label:
		# Only the solid button underneath needs a collision shape.
		label.set_meta("pico_selectable", false)
	return label != null


func _sphere(radius: float, color: Color) -> SphereMesh:
	var ball := SphereMesh.new()
	ball.radius = radius
	ball.height = radius * 2
	ball.radial_segments = 24
	ball.rings = 12
	ball.material = _material(color)
	return ball


func _markers(table: Node3D, first: Node3D) -> void:
	var start: Vector3 = first.get_meta("stroke_start")
	var end: Vector3 = first.get_meta("stroke_end")
	var grip := _mesh(table, "Grip", _sphere(0.029, HONEY), start)
	grip.set_meta("pico_selectable", true)
	grip.set_meta("pico_draggable", true)
	var guide := _group(table, "Guide")
	guide.set_meta("pico_draggable", false)
	var ring := TorusMesh.new()
	ring.inner_radius = 0.028
	ring.outer_radius = 0.039
	ring.material = _material(JADE)
	_mesh(guide, "Destination", ring, end)
	var dot := _sphere(0.005, Color("f9edcc"))
	var dots := _group(guide, "Dots")
	for i in 5:
		_mesh(dots, "Dot%d" % i, dot, start.lerp(end, (i + 1) / 6.0))


func _desktop_preview() -> void:
	var preview := _group(stage, "DesktopPreview")
	preview.set_meta("pico_ignore", true)
	var camera := _add(preview, Camera3D.new(), "Camera") as Camera3D
	camera.position = Vector3(0, 0.73, 1.52)
	camera.rotation.x = -0.5
	camera.fov = 41
	camera.current = true
	var light := _add(preview, DirectionalLight3D.new(), "Sun") as DirectionalLight3D
	light.rotation = Vector3(-1, -0.65, 0)
	light.light_energy = 0.96
	var environment := Environment.new()
	environment.background_mode = Environment.BG_COLOR
	environment.background_color = Color("d8e4df")
	environment.ambient_light_source = Environment.AMBIENT_SOURCE_COLOR
	environment.ambient_light_color = Color.WHITE
	environment.ambient_light_energy = 0.45
	camera.environment = environment
