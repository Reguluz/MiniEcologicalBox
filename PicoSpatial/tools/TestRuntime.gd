extends SceneTree
## Exercise the actual Android pack without the source tree or a device.
class Bridge extends Object:
	signal entity_tapped(id: String)
	signal entity_dragged(id: String, delta: PackedFloat32Array)
	signal ecobox_published_token(token: String)
	var ready := false
	var states := {}
	var revision := 0
	var model := PackedByteArray()

	func runtime_ready() -> void:
		ready = true

	func submit_transforms(payload: String) -> void:
		for update in JSON.parse_string(payload):
			states[update.id] = update

	func publish_ecobox(id: int, bytes: PackedByteArray) -> void:
		revision = id
		model = bytes


var bridge := Bridge.new()
var failed := false
var game
var last_revision := 0
var peak_size := 0
const BUSES := ["Master", "Weather", "Biota", "Sfx"]
const MIX := "user://audio_settings.cfg"


func _initialize() -> void:
	Engine.register_singleton("PicoSpatialBridge", bridge)
	_run.call_deferred()


func _check(ok: bool, message: String) -> void:
	if not ok:
		failed = true
		push_error(message)


func _check_desktop_reference() -> void:
	# PC R16F atlas at (1 m, 1 m) after erosion, one seed per geology.
	var field = load("res://Ecobox/MasterHeight.gd").new()
	var reference := [-3.205078, 0.510742, 0.000778, -0.838379, 7.738281, 17.203125, -2.470703, -0.413086]
	for i in reference.size():
		if not field.generate(40 + i):
			_check(false, "Watershed dispatch failed")
			return
		var h: float = field.heights[(field.ATLAS >> 1) * (field.ATLAS + 1)]
		_check(absf(h - reference[i]) < 0.05, "Terrain drifted from PC seed %d" % (40 + i))
	var climate: Dictionary = load("res://Ecobox/Climate.gd").roll(7)
	_check(climate.latitude == -19 and absf(climate.wind - 1.671381) < 0.00001 and
			absf(climate.rainfall - 0.06324) < 0.00001 and absf(climate.salinity - 0.965016) < 0.00001,
			"Seeded PC climate stream changed")
	var terrain = load("res://Ecobox/Terrain.gd")
	_check(terrain.valid_span(2000) == 1000 and terrain.valid_span(4000) == 1000, "Invalid PICO scale ceiling")


func _check_audio_bank() -> void:
	var prefs := ConfigFile.new()
	_check(AudioServer.bus_count == BUSES.size(), "Missing bus layout")
	for i in BUSES.size():
		_check(AudioServer.get_bus_index(BUSES[i]) == i, "Incorrect audio bus " + BUSES[i])
		if i > 0:
			_check(AudioServer.get_bus_send(i) == &"Master", "Missing Master send")
		prefs.set_value(BUSES[i], "level", 0.6)
		prefs.set_value(BUSES[i], "mute", false)
	_check(prefs.save(MIX) == OK, "Could not initialize mixer settings")
	_check(AudioServer.get_bus_effect_count(0) == 1 and AudioServer.get_bus_effect(0, 0) is AudioEffectHardLimiter,
			"Missing master limiter")
	var bank := ConfigFile.new()
	_check(bank.load("res://Generated/Audio/foley.cfg") == OK and bank.get_sections().size() == 34,
			"Incomplete Foley registry")
	for id in bank.get_sections():
		var wav := load("res://Generated/Audio/" + id + ".wav") as AudioStreamWAV
		_check(wav != null and not wav.stereo and wav.get_length() > 0, "Invalid mono sample " + id)


func _test_mixer() -> void:
	var sound = game.sound
	var listener := root.get_camera_3d()
	var wind := sound.get_node("wind") as AudioStreamPlayer3D
	_check(listener != null and root.audio_listener_enable_3d and wind.bus == &"Weather", "No 3D audio path")
	bridge.entity_tapped.emit("Mixer/Weather/Toggle")
	_check(not sound.muted(1) and not bridge.states["Mixer"].visible, "Hidden mixer accepted input")
	bridge.entity_tapped.emit("Controls/Volume")
	var angle: float = game.table.rotation.y
	bridge.entity_dragged.emit("Tilt/Turntable", PackedFloat32Array([0.05, 0, 0]))
	await process_frame
	_check(bridge.states["Mixer"].visible and is_equal_approx(angle, game.table.rotation.y), "Mixer drag hit table")
	for i in BUSES.size():
		var path: String = "Mixer/" + BUSES[i] + "/"
		for hit in ["Track/Rail", "Track/Knob/Frame", "More/Frame", "Less/Frame", "Toggle/Frame"]:
			_check(bridge.states[path + hit].visible, "Disabled mixer target " + path + hit)
		_check(is_equal_approx(sound.level(i), 0.6), "Channel setting not restored")
		bridge.entity_tapped.emit(path + "Less")
		_check(is_equal_approx(sound.level(i), 0.55), "Volume down failed")
		bridge.entity_tapped.emit(path + "More")
		bridge.entity_dragged.emit(path + "Track", PackedFloat32Array([-0.032, 0.9, 0.2]))
		var track: Node3D = game.get_node(path + "Track")
		_check(is_equal_approx(sound.level(i), 0.4) and track.position.is_equal_approx(Vector3(game.TRACK_X, 0, 0)),
				"Slider drifted out of its row")
		bridge.entity_tapped.emit(path + "Toggle")
		sound._process(0.25)
		await process_frame
		_check(AudioServer.is_bus_mute(i) and bridge.states[path + "Toggle/Faces/Unmute"].visible and
				not bridge.states[path + "Track/Fill"].visible, "Mute state mismatch on " + BUSES[i])
		var prefs := ConfigFile.new()
		_check(prefs.load(MIX) == OK and prefs.get_value(BUSES[i], "mute") and
				is_equal_approx(prefs.get_value(BUSES[i], "level"), 0.4), "Mixer did not persist")
		bridge.entity_tapped.emit(path + "Toggle")
		sound._process(0.25)
		_check(not AudioServer.is_bus_mute(i) and is_equal_approx(db_to_linear(AudioServer.get_bus_volume_db(i)), 0.16),
				"Incorrect gain on " + BUSES[i])
	bridge.entity_tapped.emit("Controls/Volume")
	await process_frame
	_check(not bridge.states["Mixer/Biota/Track/Knob"].visible, "Mixer did not close")


func _check_materials(document: GLTFDocument, state: GLTFState) -> void:
	var scene := document.generate_scene(state)
	var model := scene as MeshInstance3D
	if not model:
		var children := scene.find_children("*", "MeshInstance3D")
		if not children.is_empty():
			model = children[0]
	_check(model != null and model.mesh.get_surface_count() == 3, "Missing landscape surfaces")
	if model:
		# The rotating landscape must stay behind the rear of the audio
		# panel at every allowed yaw and tilt, even with the tallest trees.
		var radius := 0.0
		for i in model.mesh.get_surface_count():
			var material := model.get_active_material(i) as StandardMaterial3D
			_check(material != null and material.vertex_color_use_as_albedo and not material.vertex_color_is_srgb,
					"Importer dropped linear vertex colors on surface %d" % i)
			for p: Vector3 in model.mesh.surface_get_arrays(i)[Mesh.ARRAY_VERTEX]:
				radius = maxf(radius, p.length_squared())
		if game:
			var panel: Node3D = game.get_node("Mixer")
			var distance := panel.global_basis.z.dot(panel.global_position - game.table.global_position)
			_check(sqrt(radius) < distance - 0.013, "Rotated landscape could intersect mixer")
	scene.free()


func _receive(accept := true) -> int:
	var deadline := Time.get_ticks_msec() + 12000
	while bridge.revision == last_revision and Time.get_ticks_msec() < deadline:
		await process_frame
	_check(bridge.revision == last_revision + 1, "Missing or duplicated landscape publication")
	if failed:
		quit(1)
		return 0
	last_revision = bridge.revision
	var bytes := bridge.model
	peak_size = maxi(peak_size, bytes.size())
	_check(bytes.size() > 100000 and bytes.size() < 24 * 1024 * 1024, "Unexpected landscape size")
	_check(bytes.decode_u32(0) == 0x46546c67 and bytes.decode_u32(8) == bytes.size(), "Corrupt GLB")
	var state := GLTFState.new()
	var document := GLTFDocument.new()
	_check(document.append_from_buffer(bytes, "", state) == OK, "GLB round trip failed")
	_check_materials(document, state)
	var primitives: Array = state.json.meshes[0].primitives
	_check(primitives.size() == 3, "Expected terrain, cutaway and habitat")
	for primitive in primitives:
		for attribute in ["POSITION", "NORMAL", "COLOR_0"]:
			_check(attribute in primitive.attributes, "Missing " + attribute)
		var colors: Dictionary = state.json.accessors[int(primitive.attributes.COLOR_0)]
		var positions: Dictionary = state.json.accessors[int(primitive.attributes.POSITION)]
		_check(colors.type == "VEC4" and colors.componentType == 5126 and colors.count == positions.count,
				"Missing linear RGBA data")
	var old_seed: int = game.current.world_seed
	bridge.ecobox_published_token.emit("%d:1" % (last_revision - 1))
	_check(game.busy and old_seed == game.current.world_seed, "Stale response replaced the displayed box")
	bridge.ecobox_published_token.emit("%d:%d" % [last_revision, int(accept)])
	await process_frame
	await process_frame
	_check(not game.busy, "Controls did not recover after publication")
	for prefix in ["Header/Landforms/", "Header/Biomes/", "Header/Status/", "Controls/Scale/Faces/"]:
		var visible := 0
		for id: String in bridge.states:
			if id.begins_with(prefix) and bridge.states[id].visible:
				visible += 1
		_check(visible == 1, "Overlapping or missing label under " + prefix)
	_check(bridge.states["Controls/Scale/Faces/M%d" % game.current.meters].visible,
			"Displayed scale did not track the active model")
	_check(bridge.states["Header/Landforms/" + game.current.landform].visible and
			bridge.states["Header/Biomes/" + game.current.biome].visible, "Stale landscape labels")
	var digits := "%06d" % game.current.world_seed
	for i in 6:
		_check(bridge.states["Header/Seed/Digit%d/N%s" % [i, digits[i]]].visible, "Stale seed digit")
	return hash(bytes)


func _run() -> void:
	_check_desktop_reference()
	_check_audio_bank()
	if failed:
		quit(1)
		return
	var initial_glb := GLTFDocument.new()
	var state := GLTFState.new()
	_check(initial_glb.append_from_file(OS.get_cmdline_user_args()[1], state) == OK, "Invalid initial GLB")
	_check_materials(initial_glb, state)
	var manifest: Dictionary = JSON.parse_string(FileAccess.get_file_as_string(OS.get_cmdline_user_args()[0]))
	var entry: String = ProjectSettings.get_setting("application/run/main_scene")
	_check(entry == manifest.runtime_scene, "Runtime entry does not match spatial scene")
	# Build.ps1 supplies a dedicated APPDATA directory for this test.
	var prefs := ConfigFile.new()
	prefs.set_value("eco", "meters", 4000)
	prefs.save("user://ecobox.cfg")
	game = load(entry).instantiate()
	root.add_child(game)
	await process_frame
	await process_frame
	_check(bridge.ready and bridge.states.size() == manifest.nodes.size(), "Missing scene bridge or nodes")
	var panel: Node3D = game.get_node("Mixer")
	var limit := Vector3(manifest.window.size_m[0], manifest.window.size_m[1], manifest.window.size_m[2]) / 2
	for x in [-0.285, 0.285]:
		for y in [-0.191, 0.191]:
			for z in [-0.013, 0.019]:
				var p := panel.to_global(Vector3(x, y, z)).abs()
				_check(p.x < limit.x and p.y < limit.y and p.z < limit.z, "Mixer extends outside PICO window")
	var selectors := []
	var drags := []
	for entity in manifest.nodes:
		_check(bridge.states.has(entity.id), "Missing entity " + entity.id)
		if entity.get("selectable", false):
			selectors.append(entity.id)
		if entity.get("draggable", false):
			drags.append(entity.id)
		for obsolete in ["Scenario", "Stage0", "Previous", "Next", "Grip", "Guide", "Tutorial", "M2000", "M4000"]:
			_check(obsolete not in entity.id, "Demo node still packaged: " + entity.id)
	var buttons := ["Controls/Shuffle", "Controls/Reset", "Controls/Scale", "Controls/Pause", "Controls/Volume"]
	var tracks := ["Tilt/Turntable"]
	for bus in BUSES:
		tracks.append("Mixer/" + bus + "/Track")
		for key in ["Less", "More", "Toggle"]:
			buttons.append("Mixer/" + bus + "/" + key)
	_check(selectors == buttons and drags == tracks, "Incorrect controls")
	_check(bridge.states.has("Tilt/Turntable/Landscape"), "Missing native landscape anchor")
	var initial := await _receive()
	var first: Dictionary = game.current.duplicate()
	prefs.load("user://ecobox.cfg")
	_check(first.meters == 1000 and prefs.get_value("eco", "meters") == 1000, "Old scale not capped at 1 km")
	_check(first.world_seed != game.get_meta("initial_world").world_seed, "Boot did not roll a fresh box")
	await _test_mixer()
	bridge.entity_dragged.emit("Tilt/Turntable", PackedFloat32Array([0.11, 0.05, 0]))
	_check(game.table.position.is_zero_approx() and game.table.rotation.y > game.FIRST_ROTATION + 0.1, "Drag should rotate in place")
	bridge.entity_tapped.emit("Controls/Pause")
	var bird: Node3D = game.get_node("Tilt/Turntable/Birds/Bird0")
	var position := bird.position
	game._process(40.0)
	_check(game.paused and not game.busy and bird.position == position, "Pause failed")
	bridge.entity_tapped.emit("Controls/Pause")
	game._process(33.0)
	var second := await _receive()
	_check(game.current.age == 1 and game.current.world_seed == first.world_seed and second != initial, "Missing growth")
	game._process(33.0)
	var mature := await _receive()
	_check(game.current.age == 2 and mature != second, "Missing mature landscape")
	bridge.entity_tapped.emit("Controls/Reset")
	var reset := await _receive()
	_check(reset == initial and game.current == first and is_equal_approx(game.table.rotation.y, game.FIRST_ROTATION), "Reset must restore the same world")
	for meters in [250, 500, 1000]:
		bridge.entity_tapped.emit("Controls/Scale")
		await _receive()
		prefs.load("user://ecobox.cfg")
		_check(game.current.world_seed == first.world_seed and game.current.meters == meters and
				prefs.get_value("eco", "meters") == meters, "Scale or seed changed unexpectedly")
	bridge.entity_tapped.emit("Controls/Shuffle")
	bridge.entity_tapped.emit("Controls/Shuffle")
	await _receive(false)
	_check(game.current == first, "Rejected model changed the active state")
	bridge.entity_tapped.emit("Controls/Shuffle")
	var replacement := await _receive()
	_check(game.current.landform != first.landform and game.current.world_seed != first.world_seed and
			replacement != initial, "Shuffle repeated the old box")
	if not failed:
		print("PICO_RUNTIME_PASS models=", last_revision, " entities=", bridge.states.size(), " max_bytes=", peak_size)
	game.free()
	await create_timer(0.3).timeout
	Engine.unregister_singleton("PicoSpatialBridge")
	bridge.free()
	quit(1 if failed else 0)
