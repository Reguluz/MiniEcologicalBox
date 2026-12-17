extends SceneTree
## Produce one startup landscape and the matching lightweight runtime hierarchy.
const Exporter = preload("res://addons/pico_spatial/scene_exporter.gd")
const Runtime = preload("res://addons/pico_spatial/pico_spatial_runtime.gd")
const Game = preload("res://Diorama.gd")
const CloudBanks = preload("res://Ecobox/Sky.gd")
const ComposeFauna = preload("res://tools/ComposeFauna.gd")
const ComposeBook = preload("res://tools/ComposeBook.gd")
const World = preload("res://Ecobox/World.gd")
const GENERATED := "res://Generated/"
const RUNTIME_SCENE := GENERATED + "Runtime.tscn"
const CREAM := Color("fff0c9")

var stage := Node3D.new()
var faces := {}
var missing := false


func _initialize() -> void:
	var ok := _compose()
	stage.free()
	quit(0 if ok else 1)


func _compose() -> bool:
	var generator := World.new()
	generator._atlas = preload("res://tools/OfflineHeight.gd").new()
	var first := generator.prepare(World.START_SEED, World.SPANS[0], 0, false)
	if first.is_empty():
		return false
	stage.name = "Ecobox"
	stage.set_script(Game)
	# The Android launcher and the spatial window both use this title.
	stage.set_meta("pico_window_title", "迷你生态盒")
	stage.set_meta("pico_track_changes", true)
	stage.set_meta("pico_window_size_m", Game.TableView.WINDOW)
	var bridge := _add(stage, Node.new(), "PicoSpatialRuntime")
	bridge.set_script(Runtime)
	bridge.set_meta("pico_ignore", true)
	var tilt := _group(stage, "Tilt", Game.TableView.HOME)
	tilt.rotation.x = Game.FIRST_TILT
	var table := _group(tilt, "Turntable")
	table.rotation.y = Game.FIRST_ROTATION
	table.set_meta("pico_draggable", true)
	table.set_meta("pico_selectable", true)
	# One continuous target survives replacement of the landscape GLB.
	table.set_meta("pico_hit_size", Vector3(0.674, 0.044, 0.674))
	table.set_meta("pico_hit_center", Vector3(0, -0.014, 0))
	_box(table, "Foot", Vector3(0.646, 0.012, 0.646), Color("986d50"), Vector3(0, -0.03, 0))
	_box(table, "Tray", Vector3(0.672, 0.02, 0.672), Color("bb8961"), Vector3(0, -0.015, 0))
	_box(table, "Inlay", Vector3(0.674, 0.002, 0.674), Color("cb9e77"), Vector3(0, -0.009, 0))
	_box(table, "Rim", Vector3(0.658, 0.005, 0.658), Color("d9b18a"), Vector3(0, -0.0025, 0))
	var landscape := _mesh(table, "Landscape", World.mesh_from(first.surfaces))
	landscape.set_meta("pico_draggable", false)
	landscape.set_meta("pico_selectable", false)
	first.erase("surfaces")
	first.erase("navigation") # Only acknowledged live worlds can open the Stage.
	stage.set_meta("initial_world", first)
	_header(first)
	_controls()
	_mixer()
	_latitude(table)
	_view_controls()
	ComposeBook.compose(self)
	_dock()
	_explore()
	for key: String in Game.PanelDock.PANELS:
		stage.get_node(key).set_meta("pico_animated", true)
	Game.PanelDock.new(stage).apply_layout()
	_birds(table)
	ComposeFauna.compose(self, table, first.fauna)
	CloudBanks.compose(stage)
	Game.TableView.new(tilt, table, stage.get_node("Sky")).set_summit(first.summit)
	_breakers(table)
	_swells(table)
	for moving in [tilt, table, stage.get_node("Sky")] + table.get_node("Birds").get_children():
		moving.set_meta("pico_animated", true)
	_desktop_preview()
	if missing or not _save(GENERATED + "Diorama.scn"):
		return false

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


func _box(parent: Node, id: String, size: Vector3, color: Color, pos: Vector3) -> void:
	var box := BoxMesh.new()
	box.size = size
	var material := StandardMaterial3D.new()
	material.albedo_color = color
	if color.a < 1.0:
		material.transparency = BaseMaterial3D.TRANSPARENCY_ALPHA
	box.material = material
	_mesh(parent, id, box, pos)


# Opaque, rounded geometry keeps the PC card silhouette without relying on
# transparent texture sorting in the shared space. Frames are also hit targets.
func _card(size: Vector2, depth: float, material: StandardMaterial3D) -> ArrayMesh:
	var st := SurfaceTool.new()
	st.begin(Mesh.PRIMITIVE_TRIANGLES)
	st.set_material(material)
	var edge := PackedVector3Array()
	var r := minf(0.038, minf(size.x, size.y) * 0.45)
	for corner in 4:
		var angle := PI * 0.5 * corner
		var center := Vector2.from_angle(angle + PI * 0.25).sign() * (size * 0.5 - Vector2.ONE * r)
		for step in 9:
			var point := center + Vector2.from_angle(angle + PI * step / 16) * r
			edge.append(Vector3(point.x, point.y, 0))
	for i in edge.size():
		var a := edge[i]
		var b := edge[(i + 1) % edge.size()]
		for p: Vector3 in [Vector3.ZERO, b, a]:
			st.set_uv(Vector2(p.x, -p.y) / size + Vector2(0.5, 0.5))
			st.set_normal(Vector3.BACK)
			st.add_vertex(p)
		if depth > 0:
			var back := Vector3.FORWARD * depth
			var outward := (b - a).cross(Vector3.BACK).normalized()
			for p: Vector3 in [a, b, b + back, b + back, a + back, a]:
				st.set_normal(outward)
				st.add_vertex(p)
			for p: Vector3 in [back, a + back, b + back]:
				st.set_normal(Vector3.FORWARD)
				st.add_vertex(p)
	return st.commit()


func _frame(parent: Node3D, size: Vector2, color := CREAM) -> void:
	if parent.get_meta("pico_selectable", false):
		# Cover the face and the bevel. The artwork itself is not a collider.
		parent.set_meta("pico_hit_size", Vector3(size.x, size.y, 0.022))
		parent.set_meta("pico_hit_center", Vector3(0, 0, -0.002))
	var material := StandardMaterial3D.new()
	material.albedo_color = color
	material.shading_mode = BaseMaterial3D.SHADING_MODE_UNSHADED
	_mesh(parent, "Frame", _card(size, 0.012, material), Vector3(0, 0, -0.001))


func _face(parent: Node, id: String, size: Vector2, pos := Vector3.ZERO) -> MeshInstance3D:
	if not faces.has(id):
		var png := FileAccess.get_file_as_bytes(GENERATED + "EcoLabels/" + id + ".png")
		var image := Image.new()
		if image.load_png_from_buffer(png) != OK:
			missing = true
			push_error("Missing ecobox label " + id)
			return null
		image.generate_mipmaps()
		var material := StandardMaterial3D.new()
		material.shading_mode = BaseMaterial3D.SHADING_MODE_UNSHADED
		material.albedo_texture = ImageTexture.create_from_image(image)
		if id in ["Header", "MixPanel", "Less", "More", "Mute", "Unmute", "Done", "Restore", "LatLess", "LatMore",
				"BookTab", "BookLeaf", "Back", "Forward", "Here", "Close", "Rotate", "Pan", "Out", "In", "Center",
				"Handle", "Home", "Enter", "Leave", "Lift", "Lower"] or is_equal_approx(size.x, 0.15):
			faces[id] = _card(size, 0, material)
		else:
			var quad := QuadMesh.new()
			quad.size = size
			quad.material = material
			faces[id] = quad
	return _mesh(parent, id, faces[id], pos)


func _legend(parent: Node, id: String, keys: Array, active: String, at: Vector2, size: Vector2) -> void:
	var group := _group(parent, id, Vector3(at.x - 1050, 150 - at.y, 5) / 3000.0)
	for key in keys:
		_face(group, key, size / 3000.0).visible = key == active


func _header(first: Dictionary) -> void:
	var header := _group(stage, "Header")
	_frame(header, Vector2(0.708, 0.108))
	_face(header, "Header", Vector2(0.7, 0.1))
	_legend(header, "Landforms", World.FORMS + ["basin"], first.landform, Vector2(1195, 98), Vector2(486, 124))
	_legend(header, "Biomes", World.BIOMES, first.biome, Vector2(1195, 214), Vector2(486, 98))
	_legend(header, "Status", ["Phase0", "Phase1", "Phase2", "Busy", "Retry"], "Phase0",
			Vector2(1777, 98), Vector2(510, 124))
	var digits := "%06d" % first.world_seed
	var slots := _group(header, "Seed")
	var glyphs := range(10).map(func(n): return "N%d" % n)
	for i in 6:
		_legend(slots, "Digit%d" % i, glyphs, "N" + digits[i], Vector2(481 + i * 51, 214), Vector2(46, 75))
	_face(header, "BasinTitle", Vector2(0.18, 0.028), Vector3(-0.166, -0.021, 0.002)).hide()
	_button(header, "Latitude", Vector3(-0.446, 0, 0.002), Vector2(0.15, 0.068))
	_button(header, "Hide", Vector3(0.446, 0, 0.002), Vector2(0.15, 0.068))
	_button(header, "BookTab", Vector3(-0.20, 0.0195, 0.015), Vector2(0.222, 0.05))
	_button(header, "Enter", Vector3(0.24233, -0.0255, 0.015), Vector2(0.168, 0.034))


func _button(parent: Node3D, key: String, at: Vector3, size: Vector2) -> void:
	var button := _group(parent, key, at)
	button.set_meta("pico_selectable", true)
	_frame(button, size + Vector2(0.008, 0.008))
	_button_state(button, key, size)
	var label := _face(button, key, size)
	label.set_meta("pico_selectable", false)


func _button_state(button: Node3D, key: String, size: Vector2) -> void:
	if key in ["Rotate", "Pan", "BookTab", "Latitude", "Pause", "Volume"]:
		# A jade rim remains visible even after the button springs back up.
		var material := StandardMaterial3D.new()
		material.albedo_color = Color("36806a")
		material.shading_mode = BaseMaterial3D.SHADING_MODE_UNSHADED
		var rim := _mesh(button, "Active", _card(size + Vector2(0.018, 0.018), 0.004, material),
				Vector3(0, 0, -0.005))
		rim.visible = key == "Rotate"
	if button.get_parent().name == &"Explore" or key in [
			"Enter", "Shuffle", "Default", "Scale", "Reset", "Latitude", "In", "Out", "LatLess", "LatMore"]:
		var veil := StandardMaterial3D.new()
		veil.transparency = BaseMaterial3D.TRANSPARENCY_ALPHA
		veil.shading_mode = BaseMaterial3D.SHADING_MODE_UNSHADED
		veil.albedo_color = Color("d4cabcaa")
		var disabled := _mesh(button, "Disabled", _card(size, 0.0, veil), Vector3(0, 0, 0.002))
		disabled.visible = key == "Enter"


func _dock() -> void:
	var dock := _group(stage, "Dock")
	var handle := _group(dock, "Handle", Game.PanelDock.HANDLE)
	handle.set_meta("pico_draggable", true)
	handle.set_meta("pico_hit_size", Vector3(0.18, 0.064, 0.023))
	_frame(handle, Vector2(0.18, 0.058), Color("467360"))
	_face(handle, "Handle", Vector2(0.172, 0.05))
	_button(dock, "Home", Vector3(0.024 * Game.PanelDock.SCALE, 0, 0), Vector2(0.094, 0.05))
	for control: Node3D in dock.get_children():
		control.rotation.x = Game.PanelDock.TILT
		control.scale = Vector3.ONE * Game.PanelDock.SCALE


func _explore() -> void:
	const PANEL_SCALE := 0.76
	var panel := _group(stage, "Explore", Vector3(0, -0.32, -0.9))
	panel.set_meta("pico_animated", true)
	panel.hide()
	# Group the controls in pairs. Only the buttons tilt up toward the eye.
	var edge := -0.487
	for key: String in ["Leave", "Center", "In", "Out", "Lift", "Lower"]:
		var width := 0.184 if key == "Leave" else 0.128
		var frame := width + 0.008
		_button(panel, key, Vector3((edge + frame * 0.5) * PANEL_SCALE, 0, 0), Vector2(width, 0.05))
		var control := panel.get_child(-1) as Node3D
		control.rotation.x = -atan2(0.32, 0.9)
		control.scale = Vector3.ONE * PANEL_SCALE
		edge += frame + (0.030 if key in ["Center", "Out"] else 0.014)
	# Keep the invisible gesture target behind the buttons and centred on the eye.
	var surface := _group(panel, "Surface", Vector3(0, 0.32, -0.7))
	surface.set_meta("pico_draggable", true)
	surface.set_meta("pico_hit_size", Vector3(2.6, 1.8, 0.018))


func _view_controls() -> void:
	var row := _group(stage, "View")
	var x := -0.443
	for id in ["Rotate", "Pan", "Out", "In", "Center"]:
		if id == "Out":
			x = 0.147
		_button(row, id, Vector3(x, 0, 0), Vector2(0.128, 0.05))
		x += 0.148


func _controls() -> void:
	var controls := _group(stage, "Controls")
	for id: String in ["Shuffle", "Default", "Reset", "Scale", "Pause", "Volume"]:
		var x := (controls.get_child_count() - 2.5) * 0.17
		var button := _group(controls, id, Vector3(x, 0, 0))
		button.set_meta("pico_selectable", true)
		_frame(button, Vector2(0.158, 0.066))
		_button_state(button, id, Vector2(0.15, 0.058))
		var labels := _group(button, "Faces")
		labels.set_meta("pico_selectable", false)
		var keys := [id]
		if id == "Scale":
			keys = World.SPANS.map(func(span): return "M%d" % span)
		elif id == "Pause":
			keys.append("Play")
		elif id == "Volume":
			keys.append("CloseMix")
		for key in keys:
			_face(labels, key, Vector2(0.15, 0.058)).visible = key == keys[0]


func _mixer() -> void:
	var mixer := _group(stage, "Mixer")
	_frame(mixer, Vector2(0.57, 0.382))
	_face(mixer, "MixPanel", Vector2(0.56, 0.372))
	var colors := ["ca9251", "639eae", "438e92", "6aa276", "b28b73"]
	for i in Game.Soundscape.BUSES.size():
		var row := _group(mixer, Game.Soundscape.BUSES[i], Vector3(0, (266 - 180 * i) / 3000.0, 0.004))
		var track := _group(row, "Track", Vector3(Game.TRACK_X, 0, 0))
		track.set_meta("pico_draggable", true)
		track.set_meta("pico_hit_size", Vector3(Game.TRACK_LENGTH + 0.018, 0.046, 0.026))
		track.set_meta("pico_hit_center", Vector3(0, 0, 0.009))
		track.set_meta("pico_animated", true)
		_box(track, "Rail", Vector3(Game.TRACK_LENGTH, 0.011, 0.005), Color("c5c8bc"), Vector3.ZERO)
		var fill := _group(track, "Fill")
		fill.set_meta("pico_animated", true)
		_box(fill, "Ink", Vector3(Game.TRACK_LENGTH, 0.012, 0.005), Color(colors[i]), Vector3(0, 0, 0.003))
		var knob := _group(track, "Knob")
		knob.set_meta("pico_animated", true)
		_frame(knob, Vector2(0.027, 0.044), Color("345f53"))
		for key in ["Less", "More", "Toggle"]:
			var x := Game.TRACK_X + (-0.118 if key == "Less" else 0.118)
			if key == "Toggle":
				x = 0.217
			var button := _group(row, key, Vector3(x, 0, 0))
			button.set_meta("pico_selectable", true)
			var size := Vector2(0.08 if key == "Toggle" else 0.05, 0.05)
			_frame(button, size + Vector2(0.004, 0.004))
			var labels := _group(button, "Faces")
			labels.set_meta("pico_selectable", false)
			for label in (["Mute", "Unmute"] if key == "Toggle" else [key]):
				_face(labels, label, size).visible = label != "Unmute"
	mixer.hide()


func _breakers(table: Node3D) -> void:
	# One instanced GLB per exposed shoal. Use small, broken opaque ribbons
	# to leave the underlying water visible without sorted transparency.
	var group := _group(table, "Surf")
	group.set_meta("pico_draggable", false)
	group.set_meta("pico_selectable", false)
	var st := SurfaceTool.new()
	st.begin(Mesh.PRIMITIVE_TRIANGLES)
	var mat := StandardMaterial3D.new()
	mat.vertex_color_use_as_albedo = true
	mat.shading_mode = BaseMaterial3D.SHADING_MODE_UNSHADED
	st.set_material(mat)
	var start := 0
	for band: Vector4 in [Vector4(-0.49, 0.26, 0.074, 0.03), Vector4(0.28, 0.48, 0.047, 0.012),
			Vector4(-0.21, 0.38, 0.034, -0.105), Vector4(-0.39, -0.26, 0.028, -0.09)]:
		for j in 9:
			var u := j / 8.0
			var x := lerpf(band.x, band.y, u)
			var z := band.w + 0.03 * sin(x * 13.0) + 0.009 * sin(x * 31.0)
			var half_width := band.z * (0.06 + 0.94 * sin(u * PI))
			for side in [-1, 1]:
				st.set_color(Color(0.9, 0.98, 1.0) if side > 0 else Color(0.49, 0.82, 0.86))
				st.set_normal(Vector3.UP)
				st.add_vertex(Vector3(x, 0, z + side * half_width))
			if j > 0:
				var a := start + (j - 1) * 2
				for index in [a, a + 2, a + 1, a + 1, a + 2, a + 3]:
					st.add_index(index)
		start += 18
	var crest := st.commit()
	for i in World.Terrain.MAX_SURF:
		var instance := _mesh(group, "Wave%d" % i, crest)
		instance.cast_shadow = GeometryInstance3D.SHADOW_CASTING_SETTING_OFF
		instance.set_meta("pico_animated", true)
		instance.hide()


func _swells(table: Node3D) -> void:
	# Shallow, smooth specular lobes with feathered edges. The same
	# translucent mesh travels over open water without a screen texture.
	var group := _group(table, "Swells")
	group.set_meta("pico_draggable", false)
	group.set_meta("pico_selectable", false)
	var st := SurfaceTool.new()
	st.begin(Mesh.PRIMITIVE_TRIANGLES)
	var mat := StandardMaterial3D.new()
	mat.vertex_color_use_as_albedo = true
	mat.transparency = BaseMaterial3D.TRANSPARENCY_ALPHA
	mat.roughness = 0.24
	st.set_material(mat)
	for z in 7:
		for x in 11:
			var u := (x - 5) / 5.0
			var v := (z - 3) / 3.0
			var weight := (1.0 - u * u) * (1.0 - v * v)
			var bend := 0.0014 * sin(5.4 * u)
			st.set_color(Color(0.65, 0.91, 1.0, 0.19 * weight * weight))
			st.set_normal(Vector3(0.065 * u, 1.0, 0.21 * v).normalized())
			st.add_vertex(Vector3(0.02 * u, 0.00055 * weight, 0.0075 * v + bend))
			if x > 0 and z > 0:
				var a := z * 11 + x - 12
				for k in [a, a+1, a+11, a+11, a+1, a+12]:
					st.add_index(k)
	var model := st.commit()
	for i in World.Terrain.MAX_SWELLS:
		var patch := _mesh(group, "Swell%d" % i, model)
		patch.cast_shadow = GeometryInstance3D.SHADOW_CASTING_SETTING_OFF
		patch.set_meta("pico_animated", true)
		patch.hide()


func _latitude(table: Node3D) -> void:
	var panel := _group(stage, "Latitude")
	_frame(panel, Vector2(0.57, 0.186))
	# The exact value stays centred. Muted geographic ticks glide past it.
	var reading := _group(panel, "Reading", Vector3(0, 0.053, 0.003))
	var side := _group(reading, "Side", Vector3(-0.031, 0, 0))
	for key in ["North", "South", "Equator"]:
		_face(side, key, Vector2(0.056, 0.032))
	for i in 2:
		var slot := _group(reading, "Digit%d" % i, Vector3(0.012 + i * 0.019, 0, 0))
		for digit in 10:
			_face(slot, "N%d" % digit, Vector2(0.019, 0.031)).scale = Vector3.ONE * 1.2
	_face(reading, "Degree", Vector2(0.016, 0.028), Vector3(0.05, 0, 0))
	var ticks := _group(panel, "Ticks")
	for i in 17:
		_face(ticks, "Tick%d" % i, Vector2(0.061, 0.027)).set_meta("pico_animated", true)
	var track := _group(panel, "Track")
	track.set_meta("pico_draggable", true)
	track.set_meta("pico_hit_size", Vector3(Game.Dial.LENGTH + 0.028, 0.048, 0.026))
	track.set_meta("pico_hit_center", Vector3(0, 0, 0.009))
	_box(track, "Rail", Vector3(Game.Dial.LENGTH, 0.025, 0.005), Color("c8d9cb"), Vector3.ZERO)
	var marker := _group(track, "Marker")
	marker.set_meta("pico_animated", true)
	_frame(marker, Vector2(0.028, 0.047), Color("336150"))
	_button(panel, "LatLess", Vector3(-0.23, 0, 0.003), Vector2(0.062, 0.045))
	_button(panel, "LatMore", Vector3(0.23, 0, 0.003), Vector2(0.062, 0.045))
	_button(panel, "Restore", Vector3(-0.201, -0.055, 0.002), Vector2(0.116, 0.042))
	_button(panel, "Done", Vector3(0.201, -0.055, 0.002), Vector2(0.116, 0.042))
	var zone := _group(panel, "Zone", Vector3(0, -0.055, 0.003))
	for biome: String in World.BIOMES:
		_face(zone, biome, Vector2(0.162, 0.03267)).hide()
	panel.hide()
	# Thin translucent boxes map directly to Spatial SDK materials.
	var planes := _group(table, "Bands", Vector3(0, 0.119, 0))
	planes.set_meta("pico_draggable", false)
	planes.set_meta("pico_selectable", false)
	_box(planes, "Active", Vector3(0.62, 0.118, 0.001), Color("ffbf5366"), Vector3.ZERO)
	for i in 6:
		_box(planes, "Slice%d" % i, Vector3(0.60, 0.106, 0.001), Color("77bec93c"), Vector3.ZERO)
		planes.get_child(-1).set_meta("pico_animated", true)
	planes.hide()


func _birds(table: Node3D) -> void:
	var birds := _group(table, "Birds")
	birds.set_meta("pico_draggable", false)
	birds.set_meta("pico_selectable", false)
	var gull := World.Habitat.bird_mesh(false)
	for i in 4:
		var bird := _mesh(birds, "Bird%d" % i, World.Habitat.bird_mesh(true) if i == 0 else gull,
				Vector3(-0.15 + 0.09 * i, 0.286, 0.08))
		bird.scale = Vector3.ONE * (1.15 if i == 0 else 0.69)


func _desktop_preview() -> void:
	var preview := _group(stage, "DesktopPreview")
	preview.set_meta("pico_ignore", true)
	var camera := _add(preview, Camera3D.new(), "Camera") as Camera3D
	camera.position = Vector3(0, 0.90, 1.98)
	camera.rotation.x = -0.55
	camera.fov = 44
	camera.current = true
	var light := _add(preview, DirectionalLight3D.new(), "Sun") as DirectionalLight3D
	light.rotation = Vector3(-1, -0.65, 0)
	# Noon phase of Resources/Configs/CartoonDay.tres.
	light.light_color = Color(1.0, 0.9529, 0.8471)
	light.light_energy = 1.13
	light.shadow_enabled = true
	light.directional_shadow_max_distance = 3.0
	light.shadow_bias = 0.1
	light.shadow_normal_bias = 1.0
	var env := Environment.new()
	env.background_mode = Environment.BG_COLOR
	env.background_color = Color("9cc9da")
	env.ambient_light_source = Environment.AMBIENT_SOURCE_COLOR
	env.ambient_light_color = Color(0.8157, 0.9059, 1.0)
	env.ambient_light_energy = 0.48
	env.tonemap_mode = Environment.TONE_MAPPER_FILMIC
	env.tonemap_white = 5.0
	env.adjustment_enabled = true
	env.adjustment_contrast = 1.075
	env.adjustment_saturation = 1.04
	camera.environment = env
