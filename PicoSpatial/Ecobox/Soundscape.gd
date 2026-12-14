extends Node3D
## The soundstage is a child of the turntable. Only the listener stays in the
## window's frame, so dragging the landscape also moves its rivers and trees.
const AUDIO := "res://Generated/Audio/"
const SETTINGS := "user://audio_settings.cfg"
const BUSES := [&"Master", &"Weather", &"Biota", &"Sfx"]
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
	var pitch := 1.0
	var point: Vector3
	var bird: Node3D


var _voices: Dictionary[String, Voice] = {}
var _ui: Dictionary[String, AudioStreamPlayer] = {}
var _birds: Node3D
var _paused := false
var _rng := RandomNumberGenerator.new()
var _settings := ConfigFile.new()
var _levels := [0.86, 0.82, 0.88, 0.80]
var _muted := [false, false, false, false]
var _volume := [-1.0, -1.0, -1.0, -1.0]
var _save_in := 0.0


# Run once on the generation worker. Keep only real occupied positions in the
# snapshot. Averaging a crescent of trees could place a bird in open water.
static func scan(land, species: Dictionary) -> Dictionary:
	var sites := {}
	var best := {}
	var snow := 0.0
	var water := 0
	const SIDE := 24
	for z in SIDE:
		for x in SIDE:
			var uv := (Vector2(x, z) + Vector2(0.5, 0.5)) / SIDE
			var cell: Vector4 = land.sample(uv)
			var xy: Vector2 = (uv - Vector2(0.5, 0.5)) * land.WIDTH
			var p := Vector3(xy.x, cell.x, xy.y)
			var near_center := 1.0 / (1.0 + 10.0 * xy.length_squared())
			var temp: float = land.local_temperature(cell.x, uv)
			var frost := 1.0 - smoothstep(-2.0, 3.0, temp)
			snow += frost
			_pick(sites, best, "wind", p + Vector3.UP * 0.07, near_center * (1.0 + cell.w))
			_pick(sites, best, "ridge", p, (cell.x - land.SEA) * near_center)
			_pick(sites, best, "rain", p, near_center * (1.0 - frost) * cell.z)
			_pick(sites, best, "snow", p, near_center * frost * cell.x)
			if cell.y <= 0.025:
				if temp > 9.0 and cell.z > 0.62:
					_pick(sites, best, "marsh", p, near_center * cell.z * (1.0 - cell.w))
				continue
			water += 1
			_pick(sites, best, "current", p, near_center * smoothstep(0.6, 6.0, cell.y))
			var flow := smoothstep(0.01, 0.18, cell.w) * (1.0 - smoothstep(0.2, 1.8, cell.y))
			_pick(sites, best, "brook", p, near_center * flow)
			for direction: Vector2 in [Vector2.LEFT, Vector2.RIGHT, Vector2.UP, Vector2.DOWN]:
				if land.sample(uv + direction / SIDE).y < 0.025:
					_pick(sites, best, "shore", p, near_center / (1.0 + cell.y))
					break
	sites["frost"] = snow / (SIDE * SIDE)
	sites["water"] = float(water) / (SIDE * SIDE)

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


static func _pick(sites: Dictionary, best: Dictionary, id: String, point: Vector3, weight: float) -> void:
	if weight > best.get(id, 0.0):
		best[id] = weight
		sites[id] = point


func _init() -> void:
	set_meta("pico_ignore", true)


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
	_update_mix(1.0)
	var scale_m := _listener_distance()
	var cfg := ConfigFile.new()
	if cfg.load(AUDIO + "foley.cfg") != OK:
		push_error("Missing ecobox Foley registry.")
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
		player.max_db = 0.0
		player.volume_db = -90.0
		player.panning_strength = 2.0
		player.attenuation_filter_cutoff_hz = 6500.0
		player.attenuation_filter_db = -18.0
		add_child(player)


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
		camera.position = Vector3(0.0, 0.32, 0.72)
		add_child(camera)
		camera.look_at(Vector3.ZERO)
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
	_settings.set_value(BUSES[i], "level", _levels[i])
	_settings.set_value(BUSES[i], "mute", mute)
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
	if _save_in > 0.0 and _settings.save(SETTINGS) != OK:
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
	var air := clampf(world.wind / 2.4, 0.0, 1.0)
	var wet := smoothstep(0.24, 1.7, world.rainfall)
	var rain := wet * sqrt(1.0 - sites.frost)
	var snow := wet * sqrt(sites.frost)
	var calm := 1.0 - 0.68 * wet
	var warmth := smoothstep(19.0, 26.0, world.temperature)
	var growth := 0.75 + 0.125 * int(world.age)
	var scale_gain := 1.0 - 0.115 * log(world.meters / 250.0) / log(2.0)
	_place("wind", sites.get("wind"), 0.17 + 0.70 * air, 0.87 + 0.25 * air)
	_place("ridge", sites.get("ridge"), air * smoothstep(0.09, 0.17, world.summit), 0.80 + 0.35 * air)
	_place("drizzle", sites.get("rain"), smoothstep(0.0, 0.26, rain) * (1.0 - 0.70 * rain))
	_place("rain", sites.get("rain"), smoothstep(0.25, 1.0, rain), 0.94 + 0.13 * air)
	_place("snow", sites.get("snow"), smoothstep(0.0, 0.42, snow))
	_place("blizzard", sites.get("snow"), smoothstep(0.20, 0.94, snow) * air, 0.88 + 0.24 * air)
	_place("shore", sites.get("shore"), (0.52 + 0.48 * air) * world.salinity)
	_place("current", sites.get("current"), smoothstep(0.025, 0.55, sites.water) * world.salinity)
	_place("brook", sites.get("brook"), (1.0 - world.salinity) * (0.68 + 0.32 * wet))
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
		if id == "splash":
			_place(id, focus, (0.42 + 0.17 * total) * calm)
		else:
			var weight := warmth if id == "palm" else (1.0 - warmth if id == "leaves" else 1.0)
			var cover := sqrt(minf(1.0, total / 110.0)) * growth
			_place(id, focus, cover * (0.24 + 0.76 * air) * weight, 0.91 + 0.20 * air)
	var activity := smoothstep(5.0, 18.0, world.temperature) * calm * growth
	_place("bird", sites.get("forest"), calm * growth)
	_place("insects", sites.get("meadow"), activity * 0.68)
	_place("frog", sites.get("marsh"), activity * wet)
	if _birds and _birds.get_child_count() > 1:
		_place("eagle", Vector3.ZERO, calm * 0.59)
		_place("gull", Vector3.ZERO, calm * 0.86)
	for voice: Voice in _voices.values():
		voice.target *= scale_gain


func _place(id: String, point: Variant, amount: float, pitch := 1.0) -> void:
	if point == null or amount < 0.003:
		return
	var voice := _voices[id]
	voice.point = point
	voice.target = minf(1.0, amount) * voice.gain
	voice.pitch = pitch


func _process(dt: float) -> void:
	_update_mix(dt)
	var blend := 1.0 - exp(-4.0 * dt)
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
				player.play()
			player.position = to_local(voice.bird.global_position) if voice.bird else voice.point
		else:
			if not player.playing:
				if target <= 0.0:
					continue
				voice.level = 0.0
				player.position = voice.point
				player.play(_rng.randf() * player.stream.get_length())
			if target > 0.0:
				player.position = player.position.lerp(voice.point, blend)
			player.pitch_scale = lerpf(player.pitch_scale, voice.pitch, blend)
		voice.level = lerpf(voice.level, target, blend)
		if target == 0.0 and voice.level < 0.0001:
			player.stop()
		else:
			player.volume_db = linear_to_db(maxf(0.00003, voice.level))
