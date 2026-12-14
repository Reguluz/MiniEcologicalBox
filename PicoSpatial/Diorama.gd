extends Node3D
## The last complete box stays visible until PICO acknowledges its replacement.
const World = preload("res://Ecobox/World.gd")
const SETTINGS := "user://ecobox.cfg"
const STAGE_SECONDS := 32.0
const PUBLISH_TIMEOUT := 20.0
const FIRST_TILT := 0.17
const FIRST_ROTATION := -PI * 0.25

@onready var table: Node3D = $Tilt/Turntable
@onready var landscape: MeshInstance3D = $Tilt/Turntable/Landscape

var current: Dictionary
var paused := false
var busy := false
var _age_time := 0.0
var _flight_time := 0.0
var _anim_time := 0.0
var _bridge: Object
var _worker := Thread.new()
var _world := World.new()
var _revision := 0
var _pending: Dictionary
var _waiting := 0.0
var _failed := false
var _dragging := false
var _rng := RandomNumberGenerator.new()


func _ready() -> void:
	_rng.randomize()
	current = get_meta("initial_world")
	$PicoSpatialRuntime.entity_tapped.connect(_tap)
	$PicoSpatialRuntime.entity_dragged.connect(_drag)
	if Engine.has_singleton("PicoSpatialBridge"):
		_bridge = Engine.get_singleton("PicoSpatialBridge")
		_bridge.connect("ecobox_published_token", _on_token)
	_refresh()
	# The plugin connects its singleton on a deferred call.
	_start_world.call_deferred()


func _start_world() -> void:
	var prefs := ConfigFile.new()
	var span: int = current.meters
	if prefs.load(SETTINGS) == OK:
		var saved: Variant = prefs.get_value("eco", "meters", span)
		if saved is int:
			span = World.Terrain.valid_span(saved)
	_request(_roll(), span, 0)


func _roll() -> int:
	var value := _rng.randi_range(100000, 999999)
	# Adjacent rolls have a different silhouette, even within the same climate.
	while value % World.FORMS.size() == current.world_seed % World.FORMS.size():
		value = _rng.randi_range(100000, 999999)
	return value


func _request(world_seed: int, meters: int, age: int) -> void:
	if busy:
		return
	busy = true
	_failed = false
	_revision += 1
	_refresh()
	if _worker.start(_world.prepare.bind(world_seed, meters, age, _bridge != null)) != OK:
		_fail()


func _process(delta: float) -> void:
	if _worker.is_started() and not _worker.is_alive():
		var result: Variant = _worker.wait_to_finish()
		if result is Dictionary and result.has("model" if _bridge else "surfaces"):
			_present(result)
		else:
			_fail()
	elif _waiting > 0:
		_waiting -= delta
		if _waiting <= 0:
			_fail()
	if paused:
		return
	if not busy and not _failed and current.age < 2:
		_age_time += delta
		if _age_time >= STAGE_SECONDS:
			_request(current.world_seed, current.meters, current.age + 1)
	_flight_time += delta
	_anim_time += delta
	if _anim_time >= 1.0 / 30.0:
		_anim_time = 0
		_animate_sky()


func _present(result: Dictionary) -> void:
	var bytes: PackedByteArray = result.get("model", PackedByteArray())
	if not _bridge:
		landscape.mesh = World.mesh_from(result.surfaces)
	result.erase("model")
	result.erase("surfaces")
	_pending = result
	if not _bridge:
		_published(_revision, true)
		return
	if bytes.size() < 20 or bytes.size() > 24 * 1024 * 1024:
		_fail()
		return
	_waiting = PUBLISH_TIMEOUT
	_bridge.call("publish_ecobox", _revision, bytes)


func _on_token(token: String) -> void:
	var parts := token.split(":", false, 1)
	if parts.size() == 2 and parts[0].is_valid_int():
		_published(int(parts[0]), parts[1] == "1")


func _published(revision: int, success: bool) -> void:
	if revision != _revision or not busy or _pending.is_empty():
		return
	if not success:
		_fail()
		return
	var old_span: int = current.meters
	current = _pending
	_pending = {}
	_waiting = 0
	busy = false
	_age_time = 0
	if current.age == 0:
		_flight_time = 0
	if current.meters != old_span:
		var prefs := ConfigFile.new()
		prefs.set_value("eco", "meters", current.meters)
		if prefs.save(SETTINGS) != OK:
			push_warning("Could not save the ecobox scale.")
	_refresh()


func _fail() -> void:
	_pending = {}
	_waiting = 0
	busy = false
	_failed = true
	_refresh()
	push_warning("Ecobox replacement failed. Keeping the previous landscape.")


func _refresh() -> void:
	_only($Header/Landforms, current.landform)
	_only($Header/Biomes, current.biome)
	var digits := "%06d" % current.world_seed
	for slot in $Header/Seed.get_children():
		_only(slot, "N" + digits[slot.get_index()])
	var phase := "Phase%d" % current.age
	_only($Header/Status, "Busy" if busy else ("Retry" if _failed else phase))
	_only($Controls/Scale/Faces, "M%d" % current.meters)
	_only($Controls/Pause/Faces, "Play" if paused else "Pause")
	_animate_sky()


func _only(group: Node, active: String) -> void:
	for item: Node3D in group.get_children():
		item.visible = item.name == active


func _tap(target: Node3D) -> void:
	if target == $Controls/Pause:
		paused = not paused
		_refresh()
	elif not busy:
		if target == $Controls/Shuffle:
			_request(_roll(), current.meters, 0)
		elif target == $Controls/Reset:
			table.rotation.y = FIRST_ROTATION
			$Tilt.rotation.x = FIRST_TILT
			_request(current.world_seed, current.meters, 0)
		elif target == $Controls/Scale:
			_scale_world(1)


func _scale_world(direction: int) -> void:
	var index := World.SPANS.find(current.meters)
	var span: int = World.SPANS[wrapi(index + direction, 0, World.SPANS.size())]
	_request(current.world_seed, span, current.age)


func _drag(target: Node3D, delta: Vector3) -> void:
	if target == table:
		table.position = Vector3.ZERO
		table.rotate_y(delta.x * 5.0)
		$Tilt.rotation.x = clampf($Tilt.rotation.x - delta.y * 2.0, 0.08, 0.46)


func _animate_sky() -> void:
	var t := _flight_time
	# Keep the flight paths clear of the highest canopy and inside the volume.
	var height := maxf(0.128, current.summit + 0.026)
	for bird: Node3D in $Tilt/Turntable/Birds.get_children():
		var i := bird.get_index()
		var angle := t * (0.41 if i == 0 else -0.61) + i * 0.48
		var rx := 0.231 - 0.023 * i
		var rz := 0.157 + 0.024 * i
		bird.position = Vector3(rx * cos(angle), height + 0.016 * sin(t + i), rz * sin(angle))
		var heading := atan2(-rz * cos(angle), -rx * sin(angle))
		bird.rotation = Vector3(0.17 * sin(angle), heading + (PI if i else 0.0), 0.04 * cos(t + i))
		bird.visible = i < 3 or current.rainfall < 0.8
	for cloud: Node3D in $Sky.get_children():
		var i := cloud.get_index()
		var phi: float = t * (0.055 + 0.025 * current.wind) + i * PI + current.latitude * 0.02
		cloud.position = Vector3((0.381 + 0.034 * sin(phi)) * (-1 if i == 0 else 1),
				0.203 + 0.02 * cos(phi), -0.105 + 0.084 * sin(phi))
		cloud.visible = current.biome != "arid" and (i == 0 or current.rainfall > 0.36)


func _unhandled_input(event: InputEvent) -> void:
	if _bridge:
		return
	if event is InputEventKey and event.pressed and not event.echo:
		match event.keycode:
			KEY_N: _tap($Controls/Shuffle)
			KEY_R: _tap($Controls/Reset)
			KEY_SPACE: _tap($Controls/Pause)
			KEY_S: _scale_world(1)
			KEY_A: table.rotate_y(-PI / 8)
			KEY_D: table.rotate_y(PI / 8)
	elif event is InputEventMouseMotion and _dragging:
		_drag(table, Vector3(event.relative.x, -event.relative.y, 0) * 0.001)
	elif event is InputEventMouseButton:
		if event.pressed and event.button_index in [MOUSE_BUTTON_WHEEL_UP, MOUSE_BUTTON_WHEEL_DOWN]:
			_scale_world(-1 if event.button_index == MOUSE_BUTTON_WHEEL_UP else 1)
		if event.button_index == MOUSE_BUTTON_LEFT:
			_dragging = event.pressed and not _desktop_button(event.position)


func _desktop_button(point: Vector2) -> bool:
	var camera := get_viewport().get_camera_3d()
	if not camera:
		return false
	for button: Node3D in $Controls.get_children():
		var ray := camera.project_ray_normal(point)
		var hit: Variant = Plane(button.global_basis.z, button.global_position).intersects_ray(
				camera.project_ray_origin(point), ray)
		if hit != null:
			var local := button.to_local(hit)
			if absf(local.x) < 0.077 and absf(local.y) < 0.034:
				_tap(button)
				return true
	return false


func _exit_tree() -> void:
	if _worker.is_started():
		_worker.wait_to_finish()
