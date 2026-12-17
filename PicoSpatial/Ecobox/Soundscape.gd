extends Node3D
## The soundstage is a child of the turntable. Only the listener stays in the
## window's frame, so dragging the landscape also moves its rivers and trees.
const AUDIO := "res://Generated/Audio/"
const SETTINGS := "user://audio_settings.cfg"
const BUSES := [&"Master", &"Weather", &"Water", &"Biota", &"Sfx"]
const Climate = preload("res://Ecobox/Climate.gd")
const SIDE := 32
const AREA := SIDE * SIDE
# Map the visual companion forms back to the species listed in foley.cfg.
const SPECIES := {
	"populus": "populus_euphratica", "date_palm": "populus_euphratica",
	"palm": "reed", "saguaro": "saxoul", "emergent": "meadow_grass", "acacia": "meadow_grass",
}
const TREES := ["beech", "spruce", "populus", "mangrove", "palm", "date_palm", "emergent", "acacia"]


class Voice:
	var player := AudioStreamPlayer3D.new()
	var species: PackedStringArray
	var gain: float
	var interval: float
	var delay: float
	var level: float
	var target: float
	var near_gain_db: float
	var pitch := 1.0
	var point: Vector3
	var bird: Node3D


var _voices: Dictionary[String, Voice] = {}
var _ui: Dictionary[String, AudioStreamPlayer] = {}
var _birds: Node3D
var _paused := false
var _rng := RandomNumberGenerator.new()
var _settings := ConfigFile.new()
var _levels := [0.86, 0.82, 0.78, 0.88, 0.80]
var _muted := [false, false, false, false, false]
var _volume := [-1.0, -1.0, -1.0, -1.0, -1.0]
var _save_in := 0.0
var surf_time := 0.0


# Run once on the generation worker. Keep only real occupied positions in the
# snapshot. Averaging a crescent of trees could place a bird in open water.
static func scan(land, species: Dictionary, world_seed: int) -> Dictionary:
	var sites := {"exposure": 0.0, "current_level": 0.0}
	var best := {}
	var rain := 0.0
	var snow := 0.0
	var showers := 0
	var storm_core := 0.0
	var water := 0
	var cells := PackedVector4Array()
	cells.resize(AREA)
	var points := PackedVector3Array()
	points.resize(AREA)
	for z in SIDE:
		for x in SIDE:
			var i := z * SIDE + x
			var uv := (Vector2(x, z) + Vector2(0.5, 0.5)) / SIDE
			var cell: Vector4 = land.sample(uv)
			var xy: Vector2 = (uv - Vector2(0.5, 0.5)) * land.WIDTH
			var p := Vector3(xy.x, cell.x, xy.y)
			var near_center := 1.0 / (1.0 + 6.0 * uv.distance_squared_to(Vector2(0.5, 0.5)))
			var temp: float = land.local_temperature(cell.x, uv)
			# Static tray climate has no evolving fronts. Use the dry and
			# marine vapour limits from sim_pass1_climate, in mm/s.
			var rate: float = land.rainfall * (0.74 + 0.26 * smoothstep(0.04, 0.35, cell.y))
			var liquid := rate * smoothstep(-2.0, 3.0, temp)
			rain += liquid
			snow += rate - liquid
			showers += int(liquid >= 1.2)
			storm_core += smoothstep(2.0, 4.2, liquid)
			_pick(sites, best, "wind", p + Vector3.UP * 0.07, near_center * (1.0 if cell.y < 0.05 else 0.5))
			_pick(sites, best, "ridge", p, (cell.x - land.SEA) * near_center)
			_pick(sites, best, "rain", p, near_center * liquid)
			_pick(sites, best, "snow", p, near_center * (rate - liquid))
			if cell.y <= 0.025 and temp > 9.0 and cell.z > 0.62:
				_pick(sites, best, "marsh", p, near_center * cell.z * (1.0 - cell.w))
			var marine: bool = cell.y > 0.06 and land.open_sea(uv)
			cells[i] = Vector4(cell.y, cell.w * 90.0, near_center, float(marine))
			points[i] = p
			water += int(marine)
	var mean := rain / AREA
	sites["rain_presence"] = maxf(smoothstep(0.45, 0.8, mean), maxf(
			smoothstep(0.01, 0.06, float(showers) / AREA), smoothstep(0.003, 0.032, storm_core / AREA)))
	sites["rain_level"] = _precipitation(mean, best.get("rain", 0.0))
	sites["snow_level"] = _precipitation(snow / AREA, best.get("snow", 0.0))
	if water >= 16:
		_find_coast(sites, cells, points, Climate.roll(world_seed))

	# Count plants per 8 cm patch. Save one actual member of the densest
	# patch and the total visible population, including low-detail instances.
	var bins := {}
	var counts := {}
	for key: String in species:
		var model := key.trim_suffix("_small")
		var kind: String = SPECIES.get(model, model)
		var tiles: Dictionary = bins.get_or_add(kind, {})
		counts[kind] = counts.get(kind, 0) + species[key].size()
		for pos: Vector3 in species[key]:
			var tile := Vector2i(floorf(pos.x / 0.08), floorf(pos.z / 0.08))
			tiles[tile] = tiles.get(tile, 0) + 1
			var mass: int = tiles[tile]
			_pick(sites, best, kind, pos, mass)
			if model in TREES:
				_pick(sites, best, "forest", pos + Vector3.UP * 0.016, mass)
			elif model in ["meadow_grass", "reed", "sea_buckthorn", "desert_grass", "kobresia"]:
				_pick(sites, best, "meadow", pos, mass)
	sites["counts"] = counts
	return sites


static func _precipitation(mean: float, core: float) -> float:
	return lerpf(mean, maxf(mean, core * 0.8), smoothstep(0.1, 0.65, mean))


# Approximate sim_current with one upwind sweep. Only wet faces can carry
# a tracer inward. A lee shore beyond a closed headland has no local flow.
static func _current(cells: PackedVector4Array, climate: Dictionary) -> PackedFloat32Array:
	var reach := PackedFloat32Array()
	reach.resize(AREA)
	var direction := Vector2.from_angle(climate.current_angle)
	var step_x := 1 if direction.x >= 0 else -1
	var step_z := SIDE if direction.y >= 0 else -SIDE
	var origin := (0 if step_x > 0 else SIDE - 1) + (0 if step_z > 0 else AREA - SIDE)
	var axis := direction.abs()
	var cost := (Vector2.ONE + 3.5 * (Vector2.ONE - axis)) / (1.8 * SIDE)
	for z in SIDE:
		for x in SIDE:
			var i := origin + x * step_x + z * step_z
			if cells[i].w == 0.0 or cells[i].x < 0.08:
				continue
			var a := reach[i - step_x] - cost.x if x > 0 else float(axis.x > 0.05)
			var b := reach[i - step_z] - cost.y if z > 0 else float(axis.y > 0.05)
			reach[i] = maxf(0.0, maxf(a, b))
	return reach


static func _find_coast(sites: Dictionary, cells: PackedVector4Array, points: PackedVector3Array, climate: Dictionary) -> void:
	var flow := _current(cells, climate)
	var visited := PackedByteArray()
	visited.resize(AREA)
	var queue := PackedInt32Array()
	queue.resize(AREA)
	var best_shore := 0.0
	var best_current := 0.0
	# The full mesh already rejects inland lakes. Score each connected
	# patch separately so a distant sea cannot amplify a sheltered cove.
	const STEPS := [-1, 1, -SIDE, SIDE]
	for start in AREA:
		if visited[start] or cells[start].w == 0.0:
			continue
		visited[start] = 1
		queue[0] = start
		var count := 1
		var head := 0
		var interior := 0
		var beach := 0
		var shore := -1
		var current := -1
		var strength := 0.0
		while head < count:
			var i := queue[head]
			head += 1
			var wet := 0
			var land := false
			for step: int in STEPS:
				var j := i + step
				if j < 0 or j >= AREA or (step == -1 and i % SIDE == 0) or (step == 1 and i % SIDE == SIDE - 1):
					continue
				if cells[j].w == 0.0:
					land = land or cells[j].x == 0.0
					continue
				wet += 1
				if not visited[j]:
					visited[j] = 1
					queue[count] = j
					count += 1
			if wet == 4 and cells[i].x > 0.32:
				interior += 1
				if flow[i] * cells[i].z > strength:
					current = i
					strength = flow[i] * cells[i].z
			if land and wet >= 2 and cells[i].y < 23.0:
				beach += 1
				if shore == -1 or cells[i].z > cells[shore].z:
					shore = i
		if count < 16 or interior < 4 or beach < 2:
			continue
		var exposure := sqrt(smoothstep(0.0, SIDE, beach) * smoothstep(0.0, 0.08 * AREA, interior))
		var score := cells[shore].z * (0.65 + 0.35 * exposure)
		if score > best_shore:
			best_shore = score
			sites["shore"] = points[shore]
			sites["exposure"] = exposure
		if strength > best_current:
			best_current = strength
			sites["current"] = points[current]
			sites["current_level"] = flow[current] * absf(climate.current_strength)


static func _pick(sites: Dictionary, best: Dictionary, id: String, point: Vector3, weight: float) -> void:
	if weight > best.get(id, 0.0):
		best[id] = weight
		sites[id] = point


func _init() -> void:
	set_meta("pico_ignore", true)


static func expected_bus(id: String) -> StringName:
	match id:
		"wind", "ridge", "drizzle", "rain", "snow", "blizzard", "crack", "rumble":
			return &"Weather"
		"shore", "brook", "current":
			return &"Water"
		"leaves", "pine", "palm", "grass", "insects", "frog", "bird", "gull", "eagle", "otter":
			return &"Biota"
	return &"Sfx"


func _ready() -> void:
	_birds = get_node_or_null("../Birds")
	_rng.randomize()
	if _settings.load(SETTINGS) == OK:
		for i in BUSES.size():
			var saved: Variant = _settings.get_value(BUSES[i], "level", _levels[i])
			if (saved is float or saved is int) and is_finite(saved):
				_levels[i] = clampf(saved, 0.0, 1.0)
			var mute: Variant = _settings.get_value(BUSES[i], "mute", false)
			_muted[i] = mute is bool and mute
		if _settings.has_section("Weather") and not _settings.has_section("Water"):
			set_mix(2, _levels[1], _muted[1])
	for bus in BUSES:
		if AudioServer.get_bus_index(bus) < 0:
			push_error("Missing ecobox audio bus " + bus)
			return
	_update_mix(1.0)
	var scale_m := _listener_distance()
	var cfg := ConfigFile.new()
	if cfg.load(AUDIO + "foley.cfg") != OK:
		push_error("Missing ecobox Foley registry.")
		return
	for id in cfg.get_sections():
		if cfg.get_value(id, "bus", "") != expected_bus(id):
			push_error("Invalid Foley bus for " + id)
			return
	for id in cfg.get_sections():
		var bus: StringName = cfg.get_value(id, "bus")
		var gain_db: float = cfg.get_value(id, "gain_db")
		var loop: bool = cfg.get_value(id, "loop", false)
		var interval: float = cfg.get_value(id, "interval", 0.0)
		if bus == &"Sfx":
			if not cfg.has_section_key(id, "tool"):
				var button := AudioStreamPlayer.new()
				button.name = id
				button.bus = bus
				button.stream = load(AUDIO + id + ".wav")
				button.max_polyphony = 4
				button.volume_db = gain_db
				add_child(button)
				_ui[id] = button
			continue
		# Thunder is triggered by lightning on PC. No flashes in the diorama.
		if not loop and interval <= 0.0:
			continue
		var wave: AudioStreamWAV = load(AUDIO + id + ".wav")
		if loop:
			wave.loop_end = roundi(wave.get_length() * wave.mix_rate)
			wave.loop_mode = AudioStreamWAV.LOOP_FORWARD
		var voice := Voice.new()
		_voices[id] = voice
		voice.gain = db_to_linear(gain_db)
		voice.interval = interval
		voice.species = String(cfg.get_value(id, "species", "")).split(",", false)
		var player := voice.player
		player.name = id
		player.bus = bus
		player.stream = wave
		player.unit_size = scale_m
		player.max_db = -90.0
		player.volume_db = -90.0
		player.panning_strength = 1.65
		if id == "shore" or id == "current":
			player.unit_size *= (34.0 if id == "shore" else 28.0) / 39.0
			player.panning_strength = 1.1 if id == "shore" else 0.8
		# The reference listening distance maps to 39 desktop units.
		# Keep the same 18-unit near limit for every source, including
		# marine beds whose reference levels use smaller unit sizes.
		voice.near_gain_db = linear_to_db(player.unit_size / (scale_m * 18.0 / 39.0))
		player.attenuation_filter_db = -18.0
		add_child(player)


func set_exploring(inside: bool) -> void:
	var listener := get_node_or_null("WindowListener") as Camera3D
	if listener:
		listener.global_transform = Transform3D.IDENTITY
		if not inside:
			_position_window_listener(listener)


func _position_window_listener(camera: Camera3D) -> void:
	camera.global_position = Vector3(0.0, 0.32, 0.72)
	camera.look_at(Vector3.ZERO)


func _listener_distance() -> float:
	var viewport := get_viewport()
	viewport.audio_listener_enable_3d = true
	var camera := viewport.get_camera_3d()
	if not camera:
		# A camera must register the viewport in World3D even with rendering
		# disabled. AudioListener3D alone leaves all spatial buses silent.
		camera = Camera3D.new()
		camera.name = "WindowListener"
		camera.top_level = true
		add_child(camera)
		_position_window_listener(camera)
		camera.make_current()
	return maxf(0.32, camera.global_position.distance_to(to_global(Vector3.UP * 0.08)))


func level(i: int) -> float:
	return _levels[i]


func muted(i: int) -> bool:
	return _muted[i]


func set_mix(i: int, value: float, mute: bool) -> void:
	if not is_finite(value):
		return
	_levels[i] = clampf(value, 0.0, 1.0)
	_muted[i] = mute
	_save_in = 0.22


func _update_mix(dt: float) -> void:
	for i in BUSES.size():
		var target: float = 0.0 if _muted[i] else _levels[i] * _levels[i]
		if _volume[i] == target:
			continue
		_volume[i] = move_toward(_volume[i], target, dt * 12.0)
		var bus := AudioServer.get_bus_index(BUSES[i])
		AudioServer.set_bus_volume_db(bus, linear_to_db(maxf(0.00001, _volume[i])))
		AudioServer.set_bus_mute(bus, _volume[i] == 0.0)
	if _save_in > 0.0:
		if _save_in <= dt:
			_flush()
		else:
			_save_in -= dt


func _flush() -> void:
	if _save_in <= 0.0:
		return
	# Persist untouched buses too: a lone Weather edit on a fresh install
	# must not be interpreted as a four-channel save at next launch.
	for i in BUSES.size():
		_settings.set_value(BUSES[i], "level", _levels[i])
		_settings.set_value(BUSES[i], "mute", _muted[i])
	if _settings.save(SETTINGS) != OK:
		push_warning("Could not save audio settings.")
	_save_in = 0.0


func _notification(what: int) -> void:
	if what == NOTIFICATION_APPLICATION_PAUSED:
		_flush()


func _exit_tree() -> void:
	_flush()
	for voice: Voice in _voices.values():
		voice.player.stop()
	for player: AudioStreamPlayer in _ui.values():
		player.stop()


func set_paused(value: bool) -> void:
	_paused = value
	if _voices.has("shore"):
		_voices["shore"].player.stream_paused = value


func touch(id := "tap") -> void:
	if _ui.has(id):
		_ui[id].pitch_scale = _rng.randf_range(0.94, 1.06) if id == "tap" else 1.0
		_ui[id].play()


func set_world(world: Dictionary) -> void:
	if _voices.is_empty():
		return
	var sites: Dictionary = world.acoustics
	for voice: Voice in _voices.values():
		voice.target = 0.0
		if voice.interval > 0.0:
			voice.delay = 0.5 + voice.interval * _rng.randf() * 0.45
	var air := smoothstep(0.0, 2.5, world.wind)
	var gust := 0.73 * smoothstep(1.85, 2.65, world.wind) + 0.27 * smoothstep(2.5, 4.5, world.wind)
	var rain: float = sites.rain_level
	var snow: float = sites.snow_level
	var calm := 1.0 - smoothstep(1.25, 3.2, maxf(rain, snow))
	var warmth := smoothstep(19.0, 26.0, world.temperature)
	var growth := 0.75 + 0.125 * int(world.age)
	var distance := log(world.meters / 250.0) / log(16.0)
	_place("wind", sites.get("wind"), 0.054 * air + 0.83 * gust, 0.94 + 0.14 * gust)
	_place("ridge", sites.get("ridge"), gust * smoothstep(0.068, 0.14, world.summit), 0.94 + 0.17 * gust)
	_place("drizzle", sites.get("rain"), sites.rain_presence * smoothstep(0.025, 0.8, rain)
			* (1.0 - 0.65 * smoothstep(1.0, 3.0, rain)))
	_place("rain", sites.get("rain"), sites.rain_presence * smoothstep(0.64, 3.6, rain), 0.94 + 0.13 * air)
	_place("snow", sites.get("snow"), smoothstep(0.03, 0.9, snow))
	_place("blizzard", sites.get("snow"), smoothstep(0.4, 2.0, snow) * gust, 0.88 + 0.24 * air)
	var surf: float = (0.50 + 0.36 * air + 0.14 * gust) * (0.68 + 0.32 * sites.exposure)
	_place("shore", sites.get("shore"), surf)
	_place("current", sites.get("current"), sites.current_level * (1.0 - 0.30 * surf))
	# The tray only has a sea-level surface. No stream velocity or
	# freshwater reaches are simulated, so never infer a brook from slope.
	for id in _voices:
		var voice := _voices[id]
		var total := 0
		var largest := 0
		var focus: Vector3
		for kind in voice.species:
			var count: int = sites.counts.get(kind, 0)
			if count > largest:
				largest = count
				focus = sites[kind]
			total += count
		if total == 0:
			continue
		if id == "otter":
			_place(id, focus, (0.42 + 0.17 * total) * calm)
		else:
			var weight := warmth if id == "palm" else (1.0 - warmth if id == "leaves" else 1.0)
			var cover := sqrt(minf(1.0, total / 110.0) * weight) * growth
			_place(id, focus, cover * (0.09 + 0.45 * air + 0.46 * gust) * calm, 0.91 + 0.20 * air)
	var activity := smoothstep(5.0, 18.0, world.temperature) * calm * growth
	_place("bird", sites.get("forest"), calm * growth)
	_place("insects", sites.get("meadow"), activity * 0.18)
	_place("frog", sites.get("marsh"), activity * sites.rain_presence * 0.18)
	if _birds and _birds.get_child_count() > 1:
		_place("eagle", Vector3.ZERO, calm * 0.59)
		_place("gull", Vector3.ZERO, calm * 0.86)
	for id in _voices:
		var voice := _voices[id]
		var player := voice.player
		voice.target *= 1.0 - 0.46 * distance
		if id == "shore":
			player.attenuation_filter_cutoff_hz = lerpf(4700, 1550, distance)
		elif id == "current":
			player.attenuation_filter_cutoff_hz = lerpf(2200, 850, distance)
		else:
			player.attenuation_filter_cutoff_hz = lerpf(7800, 1900, distance)
		if voice.target == 0.0 and (player.bus == &"Water" or id == "otter"):
			# A newly published dry box must be dry on the very first frame.
			player.stop()
			player.max_db = -90.0
			player.volume_db = -90.0
			voice.level = 0.0


func _place(id: String, point: Variant, amount: float, pitch := 1.0) -> void:
	if point == null or amount < 0.003:
		return
	var voice := _voices[id]
	voice.point = point
	voice.target = minf(1.0, amount) * voice.gain
	voice.pitch = pitch


static func _set_spatial_level(voice: Voice) -> void:
	var db := linear_to_db(maxf(0.00003, voice.level))
	voice.player.max_db = minf(0.0, db + voice.near_gain_db)
	voice.player.volume_db = db


func _process(dt: float) -> void:
	_update_mix(dt)
	if not _paused:
		surf_time += dt
	var blend := 1.0 - exp(-4.0 * dt)
	var release := 1.0 - exp(-18.0 * dt)
	for id in _voices:
		var voice := _voices[id]
		var player := voice.player
		var target := voice.target * (0.19 if _paused else 1.0)
		if voice.interval > 0.0:
			if not _paused:
				voice.delay -= dt
			if not player.playing:
				if _paused or voice.delay > 0.0 or target <= 0.0:
					continue
				if id == "eagle" or id == "gull":
					var i := 0 if id == "eagle" else _rng.randi_range(1, _birds.get_child_count() - 1)
					voice.bird = _birds.get_child(i)
					if not voice.bird.visible:
						voice.bird = _birds.get_child(1)
				voice.level = target
				voice.delay = voice.interval * _rng.randf_range(0.75, 1.6) / maxf(0.5, target / voice.gain)
				player.pitch_scale = _rng.randf_range(0.928, 1.072)
				_set_spatial_level(voice)
				player.play()
			player.position = to_local(voice.bird.global_position) if voice.bird else voice.point
		else:
			if _paused and id == "shore":
				continue
			if not player.playing:
				if target <= 0.0:
					continue
				voice.level = 0.0
				player.max_db = -90.0
				player.volume_db = -90.0
				player.position = voice.point
				var length := player.stream.get_length()
				player.play(fmod(surf_time, length) if id == "shore" else _rng.randf() * length)
			if target > 0.0:
				player.position = player.position.lerp(voice.point, blend)
			player.pitch_scale = lerpf(player.pitch_scale, voice.pitch, blend)
		var dry := target == 0.0 and (id == "rain" or id == "drizzle")
		voice.level = lerpf(voice.level, target, release if dry else blend)
		if target == 0.0 and voice.level < 0.0001:
			player.stop()
		else:
			_set_spatial_level(voice)
