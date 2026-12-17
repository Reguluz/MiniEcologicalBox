extends SceneTree
## Exercise the actual Android pack without the source tree or a device.
class Bridge extends Object:
	signal entity_tapped(id: String)
	signal entity_dragged(id: String, delta: PackedFloat32Array)
	signal table_transformed(components: PackedFloat32Array)
	signal ecobox_published_token(token: String)
	var ready := false
	var confirmations := 0
	var states := {}
	var revision := 0
	var model := PackedByteArray()

	func runtime_ready() -> void:
		ready = true

	func world_ready() -> void:
		confirmations += 1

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
const BUSES := ["Master", "Weather", "Water", "Biota", "Sfx"]
const MIX := "user://audio_settings.cfg"
var offline
var checked_surf := false
var checked_swells := false


class CoastProbe:
	const SEA := 0.06
	const WIDTH := 0.64
	var rainfall := 0.12
	var wet := true

	func sample(uv: Vector2) -> Vector4:
		var ocean := wet and uv.x > 0.45
		return Vector4(SEA if ocean else 0.09, float(ocean), 0.7, 0.1)

	func open_sea(_uv: Vector2) -> bool:
		return wet

	func local_temperature(_height: float, _uv: Vector2) -> float:
		return 19.0


func _initialize() -> void:
	Engine.register_singleton("PicoSpatialBridge", bridge)
	_run.call_deferred()


func _check(ok: bool, message: String) -> void:
	if not ok:
		failed = true
		push_error(message)


func _check_desktop_reference() -> void:
	# PC R16F atlas at (1 m, 1 m) after erosion, one seed per geology.
	var field = offline.new()
	var master = load("res://Ecobox/MasterHeight.gd").new()
	_check(master.STARTERS.size() == 16, "Incomplete first-world bank")
	for seed_id in master.STARTERS:
		var path := OS.get_cmdline_user_args()[-1].path_join(str(seed_id) + ".bin")
		var full := FileAccess.get_file_as_bytes(path)
		if not master.generate(seed_id) or not field.decode_atlas(full):
			_check(false, "Missing first-world data for %d" % seed_id)
			return
		var edge: int = master.STARTER_SIZE
		var crop: int = (master.ATLAS - edge) >> 1
		for row in edge:
			var offset: int = (row + crop) * master.ATLAS + crop
			if master.heights.slice(row * edge, (row + 1) * edge) != field.heights.slice(offset, offset + edge):
				_check(false, "Wrong first-world crop for %d" % seed_id)
				return
	for key in ["master", "watershed", "master_wide", "watershed_wide"]:
		var path := OS.get_cmdline_user_args()[-1].path_join(key + ".spv")
		_check(field.PROGRAMS.get_meta(key) == FileAccess.get_file_as_bytes(path), "Stale SPIR-V " + key)
	var reference := [-3.205078, 0.510742, 0.000778, -0.838379, 7.738281, 17.203125, -2.470703, -0.413086]
	for i in reference.size():
		if not field.generate(40 + i):
			_check(false, "Watershed dispatch failed")
			return
		var h: float = field.heights[(field.ATLAS >> 1) * (field.ATLAS + 1)]
		_check(absf(h - reference[i]) < 0.05, "Terrain drifted from PC seed %d" % (40 + i))
	_check(field.generate(0) and absf(field.heights[(field.ATLAS >> 1) * (field.ATLAS + 1)] + 4.296875) < 0.005,
			"Missing or incorrect preset 4 lake basin")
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
		if BUSES[i] != "Water":
			prefs.set_value(BUSES[i], "level", 0.6)
			prefs.set_value(BUSES[i], "mute", BUSES[i] == "Weather")
	_check(prefs.save(MIX) == OK, "Could not initialize mixer settings")
	_check(AudioServer.get_bus_effect_count(0) == 1 and AudioServer.get_bus_effect(0, 0) is AudioEffectHardLimiter,
			"Missing master limiter")
	var bank := ConfigFile.new()
	_check(bank.load("res://Generated/Audio/foley.cfg") == OK and bank.get_sections().size() == 34,
			"Incomplete Foley registry")
	var audio = load("res://Ecobox/Soundscape.gd")
	_check(bank.has_section("otter") and not bank.has_section("splash") and
			not ResourceLoader.exists("res://Generated/Audio/splash.wav"), "Stale otter call")
	for id in bank.get_sections():
		var wav := load("res://Generated/Audio/" + id + ".wav") as AudioStreamWAV
		_check(wav != null and not wav.stereo and wav.get_length() > 0, "Invalid mono sample " + id)
		_check(audio.expected_bus(id) == bank.get_value(id, "bus"), "Incorrect channel for " + id)
		if wav:
			var src := OS.get_cmdline_user_args()[3].path_join(id + ".wav")
			var original := AudioStreamWAV.load_from_file(src, {"compress/mode": 2 if wav.format == AudioStreamWAV.FORMAT_QOA else 0})
			_check(original != null and original.data == wav.data and original.mix_rate == wav.mix_rate,
					"Packaged audio differs from source " + id)
			if id in ["shore", "current"]:
				_check(absf(wav.get_length() - (26.0 if id == "shore" else 23.0)) < 0.01, "Stale wave loop")


func _test_mixer() -> void:
	var sound = game.sound
	var listener := root.get_camera_3d()
	var wind := sound.get_node("wind") as AudioStreamPlayer3D
	_check(listener != null and root.audio_listener_enable_3d and wind.bus == &"Weather", "No 3D audio path")
	_check(sound.muted(1) and sound.muted(2) and is_equal_approx(sound.level(2), 0.6), "Legacy water migration failed")
	sound.set_mix(1, 0.6, false)
	_check(sound.muted(2), "Water remained tied to Weather")
	sound.set_mix(2, 0.6, false)
	sound._process(0.25)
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


func _check_sound_gates() -> void:
	var land := CoastProbe.new()
	var audio = game.sound
	for state in ["coast", "dry", "rain", "dry"]:
		land.wet = state == "coast"
		land.rainfall = 1.8 if state == "rain" else 0.12
		var sites: Dictionary = audio.scan(land, {}, 42)
		audio.set_world({"acoustics": sites, "temperature": 19.0, "wind": 0.24,
				"age": 2, "meters": 500, "summit": 0.13})
		audio._process(0.6)
		for player in audio.get_children():
			if player is AudioStreamPlayer3D:
				var units := 34.0 if player.name == &"shore" else (28.0 if player.name == &"current" else 39.0)
				_check(player.max_db <= 0 and player.max_db <= player.volume_db + linear_to_db(units / 18.0) + 0.001,
						"Near-field audio gain escaped the envelope on " + str(player.name))
		_check(audio.get_node("shore").playing == land.wet, "Incorrect shore sound on " + state)
		_check(audio.get_node("rain").playing == (state == "rain"), "Incorrect rain sound on " + state)
		if not land.wet:
			for id in ["brook", "current", "otter"]:
				_check(not audio.get_node(id).playing, "Dry box retained " + id)
	audio.set_world(game.current)


func _check_surf() -> void:
	if checked_surf or game.current.surf.is_empty():
		return
	var wave: Node3D = game.table.get_node("Surf/Wave0")
	var zone: Transform3D = game.current.surf[0]
	var old_time: float = game.sound.surf_time
	var previous := Vector3.ZERO
	var moved := false
	for i in 261:
		game.sound.surf_time = i * 0.1
		game._animate_surf()
		if not wave.visible:
			continue
		var pose := zone.affine_inverse() * wave.transform
		_check(pose.is_finite() and pose.basis.determinant() > 0.0, "Invalid PICO breaker transform")
		_check(absf(pose.origin.x) + pose.basis.x.length() * 0.5 <= 0.5 and
				absf(pose.origin.z) + pose.basis.z.length() * 0.2 <= 0.5, "Foam escaped shore bounds")
		moved = moved or (previous != Vector3.ZERO and previous.distance_to(pose.origin) > 0.005)
		previous = pose.origin
	game.sound.surf_time = old_time
	game._animate_surf()
	_check(moved and game.breaker_phase(0.0).is_equal_approx(game.breaker_phase(26.0)), "Broken surf loop")
	checked_surf = true


func _check_swells() -> void:
	var group: Node3D = game.table.get_node("Swells")
	for patch: Node3D in group.get_children():
		if patch.get_index() >= game.current.swells.size():
			_check(not patch.visible, "A swell survived a change to dry land or closed water")
	if checked_swells or game.current.swells.is_empty():
		return
	var first: Node3D = group.get_node("Swell0")
	var old_time: float = game.sound.surf_time
	game.sound.surf_time = 1.0
	game._animate_swells()
	var start := first.position
	_check(first.visible and first.transform.basis.determinant() > 0.0, "Invalid swell orientation")
	game.sound.surf_time = 1.4
	game._animate_swells()
	var direction := (first.position - start).normalized()
	var axis: Vector2 = game.current.wave_axis
	_check(first.visible and direction.dot(Vector3(axis.x, 0, axis.y)) > 0.999, "Swell drifted off the main wave axis")
	game.sound.surf_time = old_time
	game._animate_swells()
	checked_swells = true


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
			for key in ["Mixer", "Latitude", "Book"]:
				var panel: Node3D = game.get_node(key)
				var distance := panel.global_basis.z.normalized().dot(panel.global_position - game.table.global_position)
				_check(sqrt(radius) < distance - 0.013, "Rotated landscape could intersect " + key)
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
	var previous_sightings: Dictionary = game.guide._first.duplicate()
	bridge.ecobox_published_token.emit("%d:1" % (last_revision - 1))
	_check(game.busy and old_seed == game.current.world_seed, "Stale response replaced the displayed box")
	bridge.ecobox_published_token.emit("%d:%d" % [last_revision, int(accept)])
	await process_frame
	await process_frame
	_check(not game.busy, "Controls did not recover after publication")
	for body: Node3D in game.table.get_node("Fauna").get_children():
		var visible: bool = game.current.fauna.has(String(body.name))
		var id := "Tilt/Turntable/Fauna/" + String(body.name)
		_check(body.visible == visible and bridge.states[id].visible == visible, "Stale animal " + id)
	_check(not bridge.states["Controls/Shuffle/Disabled"].visible, "Controls stayed disabled after publication")
	_check(not bridge.states["Header/Status/Busy"].visible, "Generation indicator stayed visible")
	if not accept:
		_check(game.guide._first == previous_sightings, "Failed replacement unlocked species")
	_check(game.guide._here == game.current.sightings, "Journal out of sync with the visible box")
	_check_surf()
	_check_swells()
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
	var basin: bool = game.current.world_seed == 0
	_check(bridge.states["Header/BasinTitle"].visible == basin, "Incorrect sandbox title")
	for i in 6:
		_check(bridge.states["Header/Seed/Digit%d/N%s" % [i, digits[i]]].visible != basin, "Stale seed digit")
	if not game.current.dominant_current.is_zero_approx():
		_check(game.current.wave_axis.dot(game.current.dominant_current.normalized()) > 0.999,
				"Ocean normals lost upstream direction")
	return hash(bytes)


func _check_dock(limit: Vector3) -> void:
	var view: Transform3D = game.table.global_transform
	var start: Vector3 = game.dock.position
	var controls := {}
	for id: String in game.PanelDock.PANELS:
		controls[id] = game.get_node(id).position
	var move := Vector3(0.11, 0.09, -0.03)
	bridge.entity_tapped.emit("Controls/Volume")
	bridge.entity_dragged.emit("Dock/Handle", PackedFloat32Array([move.x, move.y, move.z]))
	await process_frame
	await process_frame
	_check(bridge.states["Controls/Volume/Active"].visible, "No active audio tab")
	for id: String in controls:
		_check(game.get_node(id).position.is_equal_approx(controls[id] + move), "Dock lost " + id)
		if game.get_node(id).visible:
			_check(is_equal_approx(bridge.states[id].position[0], game.get_node(id).position.x), "Stale dock " + id)
	_check(game.get_node("Dock/Handle").position.is_equal_approx(game.PanelDock.HANDLE), "Handle drifted")
	game.dock.advance(1.0)
	var saved = game.PanelDock.new(game)
	saved.restore()
	_check(saved.position.is_equal_approx(start + move), "Dock location not saved")
	for sign_value in [-1, 1]:
		game.dock.move(Vector3.ONE * sign_value * 5.0)
		_check_panels(limit)
	_check(view.is_equal_approx(game.table.global_transform), "Moving UI moved the tray")
	bridge.entity_tapped.emit("Dock/Home")
	bridge.entity_tapped.emit("Controls/Volume")
	_check(game.dock.position.is_equal_approx(start) and not game.get_node("Controls/Volume/Active").visible,
			"Dock reset or tab feedback failed")


func _check_fauna() -> void:
	var group: Node3D = game.table.get_node("Fauna")
	_check(group.get_child_count() == 13 and not game.current.fauna.is_empty(), "Missing animal pool")
	var visible := 0
	for body: Node3D in group.get_children():
		if body.visible:
			visible += 1
			var pose := body.transform
			game._flight_time += 0.61
			game._animate_sky()
			_check(not body.transform.is_equal_approx(pose), "Stationary animal " + body.name)
			await process_frame
			await process_frame
			_check(bridge.states["Tilt/Turntable/Fauna/" + String(body.name)].visible, "Animal not sent")
	_check(visible == game.current.fauna.size(), "Stale animal poses")


func _check_navigation(limit: Vector3) -> void:
	var view = game.view
	var tilt: Node3D = game.get_node("Tilt")
	var sky: Node3D = game.get_node("Sky")
	var home := tilt.transform
	var home_sky := sky.transform
	var base_y: float = home.origin.y - 0.036 * game.view.zoom
	_check(limit.is_equal_approx(Vector3(0.61, 0.38, 0.72)) and is_zero_approx(view.pitch)
			and is_zero_approx(view.yaw) and is_equal_approx(base_y, -limit.y + 0.008)
			and is_equal_approx(view.zoom, 1.18), "Spatial launch must be level and aligned to the floor")
	var controls: Transform3D = game.get_node("Controls").transform
	var revision := bridge.revision
	var world: Dictionary = game.current.duplicate()
	bridge.entity_tapped.emit("View/Pan")
	bridge.entity_dragged.emit("Tilt/Turntable", PackedFloat32Array([0.071, 0.042, -0.02]))
	_check(tilt.position.is_equal_approx(home.origin + Vector3(0.071, 0.042, -0.02)) and
			game.table.position.is_zero_approx() and is_equal_approx(view.yaw, game.FIRST_ROTATION), "One-hand pan")
	bridge.entity_tapped.emit("View/Rotate")
	bridge.entity_dragged.emit("Tilt/Turntable", PackedFloat32Array([0.06, -0.03, 0]))
	_check(is_equal_approx(view.yaw, game.FIRST_ROTATION + 0.3) and
			is_equal_approx(view.pitch, game.FIRST_TILT + 0.06), "One-hand turn or pitch")
	bridge.entity_tapped.emit("View/Center")
	bridge.table_transformed.emit(PackedFloat32Array([0.032, 0.016, -0.05, 1.05, 0.18]))
	await process_frame
	var size: float = game.TableView.HOME_ZOOM * 1.05
	_check(is_equal_approx(tilt.scale.x, size) and is_equal_approx(sky.scale.x, 0.82 * size) and
			is_equal_approx(view.yaw, game.FIRST_ROTATION + 0.18) and
			tilt.position.is_equal_approx(home.origin + Vector3(0.032, 0.016 + (size - 1.18) * 0.036, -0.05)),
			"Combined pinch/turn/pan")
	_check(is_equal_approx(bridge.states.Tilt.scale[0], size) and
			is_equal_approx(bridge.states.Sky.scale[0], 0.82 * size), "Missing spatial view update")
	var pose := tilt.transform
	for invalid in [[1.0], [0, 0, 0, NAN, 0], [0, 0, 0, 0, 0], [INF, 0, 0, 1, 1], [0, 0, 0, 1, INF]]:
		bridge.table_transformed.emit(PackedFloat32Array(invalid))
	_check(tilt.transform == pose, "Malformed pointer event reached the view")
	for zoom_button in ["View/In", "View/Out"]:
		bridge.entity_tapped.emit("View/Center")
		for repeat in 19:
			bridge.entity_tapped.emit(zoom_button)
		var expected: float = game.TableView.MAX_ZOOM if zoom_button == "View/In" else game.TableView.MIN_ZOOM
		_check(is_equal_approx(view.zoom, expected) and game.get_node(zoom_button + "/Disabled").visible,
				"Zoom limit " + zoom_button)
		for sign_x in [-1.0, 1.0]:
			for sign_y in [-1.0, 1.0]:
				for sign_z in [-1.0, 1.0]:
					bridge.entity_dragged.emit("Tilt/Turntable", PackedFloat32Array([0, sign_y, 0]))
					for angle in 24:
						bridge.table_transformed.emit(PackedFloat32Array([sign_x, sign_y, sign_z, 1.0, TAU / 24.0]))
						for x in [-0.337, 0.337]:
							for y in [-0.036, game.current.summit + 0.005]:
								for z in [-0.337, 0.337]:
									var p: Vector3 = game.table.to_global(Vector3(x, y, z))
									_check(p.abs().x < limit.x and p.abs().y < limit.y and absf(p.z) < limit.z and
											p.z <= game.TableView.FRONT + 0.000001, "Tray crossed the window or UI %s dz %.9f" % [p, p.z - game.TableView.FRONT])
	bridge.entity_tapped.emit("View/Center")
	_check(tilt.transform.is_equal_approx(home) and sky.transform.is_equal_approx(home_sky)
			and is_equal_approx(view.yaw, game.FIRST_ROTATION) and not view.pan_mode, "View reset")
	_check(bridge.revision == revision and not game.busy and game.current == world and
			game.get_node("Controls").transform == controls, "View navigation mutated the world or controls")


func _check_exploration() -> void:
	var walk = game.walk
	var tilt: Node3D = game.get_node("Tilt")
	var sky: Node3D = game.get_node("Sky")
	var revision := bridge.revision
	var world_seed: int = game.current.world_seed
	var listener: Camera3D = game.sound.get_node("WindowListener")
	var ears := listener.global_transform
	_check(not game.get_node("Header/Enter/Disabled").visible, "Stage entry is locked after world ACK")
	bridge.entity_dragged.emit("Tilt/Turntable", PackedFloat32Array([0.05, -0.04, 0]))
	var prior := [tilt.transform, game.table.transform, sky.transform]
	bridge.entity_tapped.emit("Header/Enter")
	await process_frame
	_check(walk.active and bridge.states["Explore/Leave/Frame"].visible and not bridge.states["Header"].visible
			and not bridge.states["Tilt/Turntable/Tray"].visible and bridge.states["Tilt/Turntable/Landscape"].visible,
			"Stage lost its live world or retained table controls")
	_check(listener.global_transform.is_equal_approx(Transform3D.IDENTITY), "Window listener remained in Stage")
	_check(is_equal_approx(tilt.scale.x, 40.0) and tilt.basis.y.normalized().is_equal_approx(Vector3.UP), "Stage entry not level")
	var first: Vector2 = walk.focus
	bridge.entity_dragged.emit("Tilt/Turntable", PackedFloat32Array([0.10, -0.04, 0]))
	walk.advance(0.9)
	_check(walk.focus.x < first.x and walk.focus.y < first.y, "Ground drag did not pan")
	bridge.table_transformed.emit(PackedFloat32Array([0.03, -0.18, 0.05, 1.6, 0.3]))
	walk.advance(0.9)
	_check(is_equal_approx(walk.zoom, 64.0) and is_equal_approx(walk.yaw, 0.3) and is_equal_approx(walk.height, 1.04),
			"Combined Stage controls")
	for key in ["In", "Out", "Lift", "Lower"]:
		for i in 18:
			bridge.entity_tapped.emit("Explore/" + key)
		walk.advance(0.9)
		var value: float = walk.zoom if key in ["In", "Out"] else walk.height
		var expected: float = {"In": 96.0, "Out": 8.0, "Lift": 4.0, "Lower": 0.55}[key]
		_check(is_equal_approx(value, expected) and game.get_node("Explore/" + key + "/Disabled").visible,
				"Stage limit or disabled state " + key)
	bridge.entity_tapped.emit("View/Center")
	for i in 32:
		bridge.table_transformed.emit(PackedFloat32Array([0.12, 0.012, 0.4, 1.12, 0.13]))
		walk.advance(0.08)
		var eye: Vector3 = game.table.to_local(Vector3.ZERO)
		var y: float = walk.surface(Vector2(eye.x, eye.z))
		_check((eye.y - y) * walk.zoom >= 0.549 and tilt.transform.is_finite(), "Stage eye entered ground")
	_check(walk.zoom > 90.0 and tilt.scale.x / game.view.zoom > 50.0, "Close range fell back to volume zoom")
	for corner in [Vector2(-1, -1), Vector2(-1, 1), Vector2(1, -1), Vector2.ONE]:
		bridge.table_transformed.emit(PackedFloat32Array([corner.x * 100, 0, corner.y * 100, 0.01, 1.57]))
		walk.advance(1.0)
		var edge: Vector3 = game.table.to_local(Vector3.ZERO)
		_check(maxf(absf(edge.x), absf(edge.z)) <= walk.LIMIT + 0.0001, "Stage crossed a terrain edge")
	bridge.entity_tapped.emit("Explore/Center")
	_check(walk.focus.is_equal_approx(first) and is_zero_approx(walk.yaw), "Stage recenter")
	bridge.entity_tapped.emit("Controls/Shuffle")
	bridge.entity_tapped.emit("Tilt/Turntable")
	_check(not game.busy and not game.get_node("Header").visible, "Window input leaked into Stage")
	bridge.entity_tapped.emit("Explore/Leave")
	await process_frame
	_check(not walk.active and not bridge.states["Explore/Surface"].visible and bridge.states["Tilt/Turntable/Tray"].visible
			and bridge.states["Header/Enter/Frame"].visible, "Stage did not return input to the window")
	_check(tilt.transform.is_equal_approx(prior[0]) and game.table.transform.is_equal_approx(prior[1]) and
			sky.transform.is_equal_approx(prior[2]) and listener.global_transform.is_equal_approx(ears), "Lost table or audio pose")
	bridge.entity_tapped.emit("Controls/Pause")
	bridge.entity_tapped.emit("Header/Enter")
	bridge.entity_tapped.emit("Explore/In")
	game._process(34.0)
	_check(walk.zoom > 40.0 and game.paused and not game.busy, "Paused exploration lost movement")
	bridge.entity_tapped.emit("Explore/Leave")
	bridge.entity_tapped.emit("Controls/Pause")
	_check(bridge.revision == revision and game.current.world_seed == world_seed, "Stage regenerated the world")
	bridge.entity_tapped.emit("View/Center")


func _check_book() -> void:
	var total: int = game.guide.count()
	var saved = game.FieldGuide.new("user://test_field_guide.cfg")
	_check(total == game.current.sightings.size() and total == saved.count(), "Initial guide includes placeholder sightings")
	bridge.entity_tapped.emit("Header/BookTab")
	await process_frame
	_check(bridge.states["Book/State/Now"].visible and game.guide.present(game.book.index), "Guide first page")
	var pose: Transform3D = game.get_node("Tilt").transform
	bridge.table_transformed.emit(PackedFloat32Array([0.12, 0.1, 0.15, 1.3, 0.1]))
	bridge.entity_dragged.emit("Tilt/Turntable", PackedFloat32Array([0.1, 0, 0]))
	_check(game.get_node("Tilt").transform == pose and is_equal_approx(game.view.yaw, game.FIRST_ROTATION),
			"Guide interaction moved table")
	var start: int = game.book.index
	for i in game.FieldGuide.COUNT:
		var page: int = game.book.index
		var seen: bool = saved.seen(page)
		_check(page == (start + i) % game.FieldGuide.COUNT and
				bridge.states["Book/Pages/Page%d" % page].visible and
				bridge.states["Book/Specimens/Model%d" % page].visible == seen and
				bridge.states["Book/Mystery"].visible != seen, "Wrong entry or specimen on page %d" % page)
		bridge.entity_tapped.emit("Book/Forward")
		await process_frame
	bridge.entity_tapped.emit("Book/Back")
	bridge.entity_tapped.emit("Book/Here")
	_check(game.guide.present(game.book.index), "Current-box filter")
	bridge.entity_tapped.emit("Book/Close")
	_check(not game.get_node("Book").visible, "Book close")
	bridge.entity_tapped.emit("Header/BookTab")
	bridge.entity_tapped.emit("Header/Latitude")
	_check(not game.get_node("Book").visible and game.get_node("Latitude").visible, "Panel overlap")
	bridge.entity_tapped.emit("Latitude/Restore")


func _check_view_mode() -> void:
	bridge.entity_tapped.emit("Controls/Volume")
	bridge.entity_tapped.emit("Header/Hide")
	await process_frame
	for id: String in bridge.states:
		if id.get_slice("/", 0) in ["Header", "Controls", "Latitude", "Mixer", "View", "Book", "Dock"] or id.begins_with("Tilt/Turntable/Bands"):
			_check(not bridge.states[id].visible, "Hidden interface leaked " + id)
	bridge.entity_tapped.emit("Controls/Shuffle")
	bridge.entity_tapped.emit("Header/Latitude")
	game._scale_world(1)
	_check(not game.busy and not game.get_node("Latitude").visible, "Hidden controls still received taps")
	bridge.entity_dragged.emit("Tilt/Turntable", PackedFloat32Array([0.02, 0.0, 0]))
	bridge.table_transformed.emit(PackedFloat32Array([0.02, 0.01, 0, 0.9, 0.06]))
	_check(not game.get_node("Header").visible and is_equal_approx(game.view.zoom, game.TableView.HOME_ZOOM * 0.9), "Hidden UI blocked navigation")
	bridge.entity_tapped.emit("Tilt/Turntable")
	await process_frame
	_check(bridge.states["Controls/Default/Frame"].visible and bridge.states["Header/Hide/Frame"].visible and
			not bridge.states["Mixer"].visible, "Tray tap did not restore interface")
	bridge.entity_tapped.emit("View/Center")


func _check_sandbox() -> void:
	var last_world: Dictionary = game.current.duplicate()
	var yaw: float = game.table.rotation.y
	bridge.entity_tapped.emit("Controls/Default")
	await _receive(false)
	_check(last_world == game.current and is_equal_approx(yaw, game.table.rotation.y), "Rejected basin changed pose")
	bridge.entity_tapped.emit("Controls/Default")
	var original := await _receive()
	_check(game.current.world_seed == 0 and game.current.meters == 250 and game.current.age == 0 and
			game.current.latitude == 38 and game.current.landform == "basin" and game.current.surf.is_empty() and
			game.current.dominant_current.is_zero_approx() and not game.sound.get_node("shore").playing,
			"Starter lake inherited ocean or random settings")
	bridge.entity_tapped.emit("Header/Latitude")
	await process_frame
	_check(bridge.states["Latitude/Track/Rail"].visible and bridge.states["Tilt/Turntable/Bands/Active"].visible,
			"Missing latitude dial or slice")
	bridge.entity_dragged.emit("Latitude/Track", PackedFloat32Array([1.0, 0.7, 0.4]))
	_check(game.dial.value() == 80 and is_equal_approx(game.get_node("Latitude/Track/Marker").position.x, 0.17)
			and game.get_node("Latitude/Zone/tundra").visible
			and game.get_node("Latitude/Track").position.is_zero_approx(), "Latitude feedback did not follow drag")
	_check(game.get_node("Latitude/LatMore/Disabled").visible, "North limit not indicated")
	var frozen := await _receive()
	_check(game.current.latitude == 80 and game.current.biome == "tundra" and frozen != original
			and game.get_node("Latitude").visible, "Latitude should change the landscape before closing")
	bridge.entity_tapped.emit("Latitude/Restore")
	var reverted := await _receive()
	_check(game.current.latitude == 38 and reverted == original, "Restore did not recover the original latitude")
	bridge.entity_tapped.emit("Header/Latitude")
	var before := bridge.revision
	# A cancelled in-flight preview must never be sent to the headset.
	bridge.entity_dragged.emit("Latitude/Track", PackedFloat32Array([-0.18, 0, 0]))
	game._advance_latitude(0.1)
	_check(game.busy and game.get_node("Controls/Shuffle/Disabled").visible, "Expected a live latitude job")
	bridge.entity_tapped.emit("Latitude/Restore")
	var timeout := Time.get_ticks_msec() + 10000
	while game.busy and Time.get_ticks_msec() < timeout:
		await process_frame
	_check(not game.busy and bridge.revision == before and game.current.latitude == 38,
			"Superseded latitude preview was published")
	bridge.entity_tapped.emit("Header/Latitude")
	bridge.entity_dragged.emit("Latitude/Track", PackedFloat32Array([-0.18, 0, 0]))
	bridge.entity_dragged.emit("Latitude/Track", PackedFloat32Array([-0.18, 0, 0]))
	bridge.entity_tapped.emit("Latitude/LatMore")
	_check(game.dial.value() == -79, "Wrong final latitude")
	bridge.entity_tapped.emit("Latitude/Done")
	var polar := await _receive()
	_check(bridge.revision == before + 1 and game.current.latitude == -79 and game.current.world_seed == 0
			and polar != original, "Rapid latitude adjustments did not coalesce")
	# The fast path must be identical to a fresh, uncached terrain job.
	var rebuilt: Dictionary = game.World.new().prepare(0, 250, 0, true, -79)
	_check(hash(rebuilt.model) == polar and rebuilt.fauna == game.current.fauna,
			"Live latitude differs from an independent full rebuild")
	bridge.entity_tapped.emit("Controls/Scale")
	await _receive()
	_check(game.current.latitude == -79 and game.current.meters == 500, "Scale lost latitude")
	bridge.entity_tapped.emit("Controls/Default")
	var restored := await _receive()
	_check(game.current.latitude == 38 and restored == original, "Basin restoration was not reproducible")


func _check_panels(limit: Vector3) -> void:
	var panels := {"Dock/Handle": Vector3(0.090, 0.032, 0.012), "Dock/Home": Vector3(0.051, 0.029, 0.009),
			"Mixer": Vector3(0.285, 0.191, 0.019), "Book": Vector3(0.253, 0.188, 0.065),
			"Latitude": Vector3(0.285, 0.093, 0.021), "Header": Vector3(0.526, 0.054, 0.016),
			"View": Vector3(0.518, 0.035, 0.010), "Controls": Vector3(0.504, 0.033, 0.003)}
	for id: String in panels:
		var panel: Node3D = game.get_node(id)
		var extent: Vector3 = panels[id]
		for x in [-extent.x, extent.x]:
			for y in [-extent.y, extent.y]:
				for z in [-0.013, extent.z]:
					var p := panel.to_global(Vector3(x, y, z))
					_check(absf(p.x) < limit.x and absf(p.y) < limit.y and p.z < limit.z and
							p.z > game.TableView.FRONT, "Panel intersects table or exceeds window: " + id)


func _run() -> void:
	offline = load(OS.get_cmdline_user_args()[2])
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
	_check(manifest.window.title == "迷你生态盒", "Incorrect PICO application title")
	var entry: String = ProjectSettings.get_setting("application/run/main_scene")
	_check(entry == manifest.runtime_scene, "Runtime entry does not match spatial scene")
	_check(ProjectSettings.get_setting("application/run/max_fps", 0) == 0, "Desktop frame cap in Android pack")
	for directory in ["Resources/Scenarios", "Resources/Tools", "Scripts/Teaching", "Scenes/Main", "Tests"]:
		_check(not DirAccess.dir_exists_absolute("res://" + directory), "Desktop content in Android pack: " + directory)
	# Build.ps1 supplies a dedicated APPDATA directory for this test.
	var prefs := ConfigFile.new()
	prefs.set_value("eco", "meters", 4000)
	prefs.save("user://ecobox.cfg")
	game = load(entry).instantiate()
	# Use an empty isolated journal each run, even for incremental builds.
	var guide_path := "user://test_field_guide.cfg"
	if FileAccess.file_exists(game.PanelDock.SETTINGS):
		DirAccess.remove_absolute(game.PanelDock.SETTINGS)
	if FileAccess.file_exists(guide_path):
		DirAccess.remove_absolute(guide_path)
	game.guide = game.FieldGuide.new(guide_path)
	root.add_child(game)
	game._rng.seed = offline.TEST_SEED
	await process_frame
	await process_frame
	_check(bridge.ready and bridge.states.size() == manifest.nodes.size(), "Missing scene bridge or nodes")
	var limit := Vector3(manifest.window.size_m[0], manifest.window.size_m[1], manifest.window.size_m[2]) / 2
	_check(limit.is_equal_approx(game.TableView.WINDOW * 0.5), "Gesture bounds differ from PICO volume")
	_check_panels(limit)
	var selectors := []
	var drags := []
	var boxes := 0
	for entity in manifest.nodes:
		_check(bridge.states.has(entity.id), "Missing entity " + entity.id)
		var interactive: bool = entity.get("selectable", false) or entity.get("draggable", false)
		_check(entity.has("hit_box") == interactive, "Incorrect input target: " + entity.id)
		if entity.has("hit_box"):
			boxes += 1
			var box: Dictionary = entity.hit_box
			_check(box.size_m.size() == 3 and box.center_m.size() == 3 and box.size_m.min() > 0.0,
					"Invalid input bounds: " + entity.id)
		if entity.get("selectable", false):
			selectors.append(entity.id)
		if entity.get("draggable", false):
			drags.append(entity.id)
		for obsolete in ["Scenario", "Stage0", "Previous", "Next", "Grip", "Guide", "Tutorial", "Lesson", "Brush", "Journey", "M2000", "M4000"]:
			_check(obsolete not in entity.id, "Demo node still packaged: " + entity.id)
	var buttons := ["Tilt/Turntable", "Header/Latitude", "Header/Hide", "Header/BookTab", "Header/Enter", "Controls/Shuffle",
			"Controls/Default", "Controls/Reset", "Controls/Scale", "Controls/Pause", "Controls/Volume"]
	var tracks := ["Tilt/Turntable"]
	for bus in BUSES:
		tracks.append("Mixer/" + bus + "/Track")
		for key in ["Less", "More", "Toggle"]:
			buttons.append("Mixer/" + bus + "/" + key)
	buttons.append_array(["Latitude/LatLess","Latitude/LatMore","Latitude/Restore","Latitude/Done"])
	buttons.append_array(["View/Rotate","View/Pan","View/Out","View/In","View/Center",
			"Book/Back","Book/Forward","Book/Here","Book/Close","Dock/Home",
			"Explore/Leave","Explore/Center","Explore/In","Explore/Out","Explore/Lift","Explore/Lower"])
	tracks.append_array(["Latitude/Track", "Dock/Handle", "Explore/Surface"])
	_check(selectors == buttons and drags == tracks and boxes == 54, "Incorrect controls")
	_check(game.get_node("Sky").get_child_count() == 9, "Missing independent cloud banks")
	_check(bridge.states.has("Tilt/Turntable/Landscape"), "Missing native landscape anchor")
	var initial := await _receive()
	var first: Dictionary = game.current.duplicate()
	_check(bridge.confirmations == 1, "Did not acknowledge the first playable world")
	_check(not game.busy and first.age == 0 and first.world_seed in game.World.Terrain.MasterHeight.STARTERS,
			"Initial world did not become interactive using the packed terrain bank")
	prefs.load("user://ecobox.cfg")
	_check(first.meters == 1000 and prefs.get_value("eco", "meters") == 1000, "Old scale not capped at 1 km")
	_check(first.world_seed != game.get_meta("initial_world").world_seed, "Boot did not roll a fresh box")
	await _test_mixer()
	_check_sound_gates()
	await _check_dock(limit)
	await _check_fauna()
	await _check_navigation(limit)
	await _check_exploration()
	await _check_book()
	await _check_view_mode()
	bridge.entity_dragged.emit("Tilt/Turntable", PackedFloat32Array([0.11, 0.05, 0]))
	_check(game.table.position.is_zero_approx() and game.table.rotation.y > game.FIRST_ROTATION + 0.1, "Drag should rotate in place")
	bridge.entity_tapped.emit("Controls/Pause")
	var bird: Node3D = game.get_node("Tilt/Turntable/Birds/Bird0")
	var position := bird.position
	var animal: Node3D = game.table.get_node("Fauna/" + game.current.fauna.keys()[0])
	var still := animal.transform
	var wave_time: float = game.sound.surf_time
	game.sound._process(0.25)
	game._process(40.0)
	_check(game.paused and not game.busy and bird.position == position and animal.transform == still and
			game.get_node("Controls/Pause/Active").visible and
			wave_time == game.sound.surf_time, "Pause failed")
	bridge.entity_tapped.emit("Controls/Pause")
	game._process(0.81)
	_check(not animal.transform.is_equal_approx(still), "Animal did not resume")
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
	# Only subsequent, on-demand Vulkan terrain jobs use command-line probes.
	game._world._atlas = offline.new()
	bridge.entity_tapped.emit("Controls/Shuffle")
	bridge.entity_tapped.emit("Controls/Shuffle")
	await _receive(false)
	_check(game.current == first, "Rejected model changed the active state")
	bridge.entity_tapped.emit("Controls/Shuffle")
	var replacement := await _receive()
	_check(game.current.landform != first.landform and game.current.world_seed != first.world_seed and
			replacement != initial, "Shuffle repeated the old box")
	await _check_sandbox()
	# A real headless host has no rendering device. Exercise the exact APK
	# path used by the compatibility service, including two consecutive rolls.
	game._world = game.World.new()
	for i in 2:
		var prior: int = game.current.world_seed
		bridge.entity_tapped.emit("Controls/Shuffle")
		await _receive()
		_check(game.current.world_seed in game.World.Terrain.MasterHeight.STARTERS and
				game.current.world_seed != prior and not game._failed, "Cannot shuffle without Vulkan")
		bridge.entity_tapped.emit("View/Pan")
		_check(game.view.pan_mode, "Controls unresponsive after compatibility shuffle")
		bridge.entity_tapped.emit("View/Center")
	_check(bridge.confirmations == 1, "More than one startup confirmation")
	_check(checked_surf, "Probes did not exercise a breaking wave")
	_check(checked_swells, "Probes did not exercise open water")
	if not failed:
		print("PICO_RUNTIME_PASS models=", last_revision, " entities=", bridge.states.size(), " max_bytes=", peak_size)
	game.free()
	await create_timer(0.3).timeout
	Engine.unregister_singleton("PicoSpatialBridge")
	bridge.free()
	quit(1 if failed else 0)
