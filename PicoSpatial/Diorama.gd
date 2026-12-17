extends Node3D
## The last complete box stays visible until PICO acknowledges its replacement.
const World = preload("res://Ecobox/World.gd")
const Soundscape = preload("res://Ecobox/Soundscape.gd")
const Dial = preload("res://Ecobox/LatitudeDial.gd")
const CloudBanks = preload("res://Ecobox/Sky.gd")
const PanelDock = preload("res://Ecobox/PanelDock.gd")
const ExploreView = preload("res://Ecobox/ExploreView.gd")
const TableView = preload("res://Ecobox/TableView.gd")
const FieldGuide = preload("res://Ecobox/FieldGuide.gd")
const Book = preload("res://Ecobox/Book.gd")
const TRACK_X := 0.018
const TRACK_LENGTH := 0.16
const SETTINGS := "user://ecobox.cfg"
const STAGE_SECONDS := 32.0
const PUBLISH_TIMEOUT := 20.0
const FIRST_TILT := TableView.HOME_TILT
const FIRST_ROTATION := TableView.HOME_YAW
# The seven impacts of shore.wav and their neighbours across the loop seam.
const BREAKERS := [Vector2(-3.51, 0.64), Vector2(1.10, 0.94), Vector2(3.62, 0.53),
		Vector2(8.59, 0.78), Vector2(12.38, 1.0), Vector2(14.57, 0.48),
		Vector2(19.28, 0.89), Vector2(22.49, 0.64), Vector2(27.10, 0.94)]

@onready var table: Node3D = $Tilt/Turntable
@onready var landscape: MeshInstance3D = $Tilt/Turntable/Landscape
@onready var dial := Dial.new($Latitude, $Tilt/Turntable/Bands)
@onready var dock := PanelDock.new(self)
@onready var walk := ExploreView.new($Tilt, table, $Sky, $Explore)
@onready var view := TableView.new($Tilt, table, $Sky)
var guide := FieldGuide.new()
@onready var book := Book.new($Book, guide)

var current: Dictionary
var paused := false
var busy := false
var _world_ready := false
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
var _slider := -1
var _reset_view := false
var _dial_drag := false
var _dock_drag := false
var _latitude_goal := 999
var _latitude_job := 999
var _latitude_delay := 0.0
var _hidden_press := false
@onready var sound := Soundscape.new()
var _rng := RandomNumberGenerator.new()


func _ready() -> void:
	_rng.randomize()
	dock.restore()
	dial.changed.connect(_queue_latitude)
	current = get_meta("initial_world")
	view.set_summit(current.summit)
	table.add_child(sound)
	sound.set_world(current)
	_refresh_mix()
	$PicoSpatialRuntime.entity_tapped.connect(_tap)
	$PicoSpatialRuntime.entity_dragged.connect(_drag)
	if Engine.has_singleton("PicoSpatialBridge"):
		_bridge = Engine.get_singleton("PicoSpatialBridge")
		_bridge.connect("ecobox_published_token", _on_token)
		_bridge.connect("table_transformed", _on_transform)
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
	# The first model must be playable before any device-side compute dispatch.
	_request(World.starter_seed(_rng), span, 0)


func _roll() -> int:
	var value := _rng.randi_range(100000, 999999)
	# Adjacent rolls have a different silhouette, even within the same climate.
	while current.world_seed != 0 and value % World.FORMS.size() == current.world_seed % World.FORMS.size():
		value = _rng.randi_range(100000, 999999)
	return value


func _request(world_seed: int, meters: int, age: int, latitude := 999, reset_view := false, tuning := false) -> void:
	if busy:
		return
	_latitude_job = latitude if tuning else 999
	if not tuning:
		_latitude_goal = 999
	busy = true
	_reset_view = reset_view
	_failed = false
	_refresh()
	if _worker.start(_world.prepare.bind(world_seed, meters, age, _bridge != null, latitude)) != OK:
		_fail()


func _queue_latitude(degrees: int) -> void:
	# Keep the latest target, never a queue of obsolete full-size GLBs.
	# Start soon even when the user is dragging continuously.
	if _latitude_goal == 999:
		_latitude_delay = 0.09
	_latitude_goal = degrees


func _advance_latitude(delta: float) -> void:
	if _latitude_goal == 999:
		return
	_latitude_delay -= delta
	if busy:
		return
	if _latitude_goal == current.latitude:
		_latitude_goal = 999
		_refresh_buttons()
	elif _latitude_delay <= 0.0:
		_latitude_delay = 0.24
		_request(current.world_seed, current.meters, current.age, _latitude_goal, false, true)


func _process(delta: float) -> void:
	if _worker.is_started() and not _worker.is_alive():
		var result: Variant = _worker.wait_to_finish()
		if _latitude_job != 999 and _latitude_goal == current.latitude:
			# The user restored the visible setting before the job was sent.
			busy = false
			_latitude_job = 999
			_refresh()
		elif result is Dictionary and result.has("model" if _bridge else "surfaces"):
			_present(result)
		else:
			_fail()
	elif _waiting > 0:
		_waiting -= delta
		if _waiting <= 0:
			_fail()
	dock.advance(delta)
	_advance_latitude(delta)
	walk.advance(delta)
	if paused:
		return
	if not walk.active and not busy and not _failed and not $Latitude.visible and _latitude_goal == 999 and current.age < 2:
		_age_time += delta
		if _age_time >= STAGE_SECONDS:
			_request(current.world_seed, current.meters, current.age + 1, current.latitude)
	_flight_time += delta
	_anim_time += delta
	if _anim_time >= 1.0 / 30.0:
		_anim_time = fmod(_anim_time, 1.0 / 30.0)
		_animate_sky()
		_animate_surf()


func _present(result: Dictionary) -> void:
	# Only published models consume a revision. A cancelled latitude job
	# never leaves the worker or changes the visible world's token.
	_revision += 1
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
	var advanced: bool = _pending.age > current.age
	current = _pending
	guide.observe(current)
	if $Book.visible:
		book.refresh()
	view.set_summit(current.summit)
	if _reset_view:
		_reset_pose()
		_reset_view = false
	sound.set_world(current)
	if advanced and not paused:
		sound.touch("complete" if current.age == 2 else "step")
	_pending = {}
	_waiting = 0
	busy = false
	if _latitude_job == 999:
		_age_time = 0
		if current.age == 0:
			_flight_time = 0
	elif _latitude_goal == current.latitude:
		_latitude_goal = 999
	_latitude_job = 999
	if current.meters != old_span:
		var prefs := ConfigFile.new()
		prefs.set_value("eco", "meters", current.meters)
		if prefs.save(SETTINGS) != OK:
			push_warning("Could not save the ecobox scale.")
	if walk.active:
		# A growth update may have crossed the platform's Stage prompt.
		walk.enter(current)
	_refresh()
	# The native model swap alone does not prove its ACK reached the game.
	if _bridge and not _world_ready:
		_world_ready = true
		_refresh_buttons()
		_bridge.call("world_ready")


func _fail() -> void:
	if _latitude_job != 999 and _latitude_job == _latitude_goal:
		_latitude_goal = 999
		if $Latitude.visible:
			dial.open(current.latitude, current.rainfall)
	_latitude_job = 999
	_reset_view = false
	_pending = {}
	_waiting = 0
	busy = false
	_failed = true
	_refresh()
	push_warning("Ecobox replacement failed. Keeping the previous landscape.")


func _refresh() -> void:
	_only($Header/Landforms, current.landform)
	_only($Header/Biomes, current.biome)
	$Header/Seed.visible = current.world_seed != 0
	$Header/BasinTitle.visible = current.world_seed == 0
	var digits := "%06d" % current.world_seed
	for slot in $Header/Seed.get_children():
		_only(slot, "N" + digits[slot.get_index()])
	var phase := "Phase%d" % current.age
	_only($Header/Status, "Busy" if busy else ("Retry" if _failed else phase))
	_only($Controls/Scale/Faces, "M%d" % current.meters)
	_only($Controls/Pause/Faces, "Play" if paused else "Pause")
	_refresh_buttons()
	_animate_sky()
	_animate_surf()


func _refresh_buttons() -> void:
	$Header/Enter/Disabled.visible = busy or not _world_ready or _latitude_goal != 999
	$View/Pan/Active.visible = view.pan_mode
	$View/Rotate/Active.visible = not view.pan_mode
	$View/In/Disabled.visible = view.zoom >= view.max_zoom - 0.0001
	$View/Out/Disabled.visible = view.zoom <= TableView.MIN_ZOOM + 0.0001
	$Controls/Pause/Active.visible = paused
	$Controls/Volume/Active.visible = $Mixer.visible
	$Header/BookTab/Active.visible = $Book.visible
	$Header/Latitude/Active.visible = $Latitude.visible
	$Header/Latitude/Disabled.visible = busy and not $Latitude.visible
	for button: Node3D in [$Controls/Shuffle, $Controls/Default, $Controls/Reset, $Controls/Scale]:
		button.get_node("Disabled").visible = busy


func _only(group: Node, active: String) -> void:
	for item: Node3D in group.get_children():
		item.visible = item.name == active


func _close_panels() -> void:
	dial.close()
	book.close()
	_dial_drag = false
	_slider = -1
	$Mixer.hide()
	_refresh_mix()
	_refresh_buttons()


func _set_ui(visible_ui: bool) -> void:
	_close_panels()
	$Dock.visible = visible_ui
	$Header.visible = visible_ui
	$Controls.visible = visible_ui
	$View.visible = visible_ui
	_hidden_press = false
	_dock_drag = false
	sound.touch()


func _explore(entering: bool) -> void:
	if walk.active == entering:
		return
	_set_ui(not entering)
	for piece: Node3D in [$Tilt/Turntable/Foot, $Tilt/Turntable/Tray, $Tilt/Turntable/Inlay, $Tilt/Turntable/Rim]:
		piece.visible = not entering
	$Explore.visible = entering
	sound.set_exploring(entering)
	if entering:
		walk.enter(current)
	else:
		walk.leave()
		view.set_summit(current.summit)
		_refresh_buttons()


func _tap(target: Node3D) -> void:
	# The platform sends these only after Stage admission / on release.
	# An age update can make the entry button busy while PICO asks for consent.
	if target == $Header/Enter:
		if _world_ready and $Header.visible:
			_explore(true)
		return
	if walk.active:
		if target.has_node("Disabled") and target.get_node("Disabled").visible:
			return
		match String(get_path_to(target)):
			"Explore/Leave":
				_explore(false)
				return
			"Explore/Center", "View/Center": walk.reset()
			"Explore/In": walk.transform_by(Vector3.ZERO, 1.35, 0.0)
			"Explore/Out": walk.transform_by(Vector3.ZERO, 1.0 / 1.35, 0.0)
			"Explore/Lift": walk.transform_by(Vector3.DOWN * 0.35, 1.0, 0.0)
			"Explore/Lower": walk.transform_by(Vector3.UP * 0.35, 1.0, 0.0)
			_: return
		sound.touch()
		return
	if target == $View/Center and not $Header.visible:
		_reset_pose()
		return
	if not target.is_visible_in_tree() or (target.has_node("Disabled") and target.get_node("Disabled").visible):
		return
	_activate(target)
	_refresh_buttons()


func _activate(target: Node3D) -> void:
	if target == $Dock/Home:
		dock.reset()
		sound.touch()
		return
	if target == table:
		if not $Header.visible:
			_set_ui(true)
		return
	if target == $Header/Hide:
		_set_ui(false)
		return
	if target == $Header/BookTab:
		var opening: bool = not $Book.visible
		_close_panels()
		if opening:
			book.open()
		sound.touch()
		return
	if $Book.is_ancestor_of(target):
		book.tap(target)
		sound.touch()
		return
	if $View.is_ancestor_of(target):
		_close_panels()
		match target.name:
			&"Rotate", &"Pan":
				view.pan_mode = target == $View/Pan
			&"In": view.transform_by(Vector3.ZERO, TableView.STEP, 0)
			&"Out": view.transform_by(Vector3.ZERO, 1.0 / TableView.STEP, 0)
			&"Center": _reset_pose()
		sound.touch()
		return
	if target == $Header/Latitude:
		if busy and not $Latitude.visible:
			return
		var opening: bool = not $Latitude.visible
		_close_panels()
		if opening:
			dial.open(current.latitude, current.rainfall)
		sound.touch()
		return
	if $Latitude.is_ancestor_of(target):
		sound.touch()
		match target.name:
			&"LatLess": dial.step(-1)
			&"LatMore": dial.step(1)
			&"Restore":
				_queue_latitude(dial.original)
				_close_panels()
			&"Done": _close_panels()
		if not $Latitude.visible:
			_advance_latitude(0.10)
		return
	if target == $Controls/Volume:
		book.close()
		dial.close()
		_dial_drag = false
		$Mixer.visible = not $Mixer.visible
		_slider = -1
		_refresh_mix()
		sound.touch()
		return
	if $Mixer.is_ancestor_of(target):
		var i := Soundscape.BUSES.find(target.get_parent().name)
		if i >= 0:
			if target.name == &"Toggle":
				sound.set_mix(i, sound.level(i), not sound.muted(i))
			else:
				sound.set_mix(i, sound.level(i) + (0.05 if target.name == &"More" else -0.05), false)
			_refresh_mix()
			sound.touch()
		return
	if target == $Controls/Pause:
		paused = not paused
		sound.set_paused(paused)
		sound.touch()
		_refresh()
	elif not busy:
		sound.touch()
		_close_panels()
		if target == $Controls/Shuffle:
			_request(_roll(), current.meters, 0)
		elif target == $Controls/Default:
			_request(0, World.SPANS[0], 0, 999, true)
		elif target == $Controls/Reset:
			_request(current.world_seed, current.meters, 0, 999, true)
		elif target == $Controls/Scale:
			_scale_world(1)


func _refresh_mix() -> void:
	_only($Controls/Volume/Faces, "CloseMix" if $Mixer.visible else "Volume")
	for i in Soundscape.BUSES.size():
		var row := $Mixer.get_node(NodePath(Soundscape.BUSES[i]))
		var value := sound.level(i)
		row.get_node("Track/Knob").position = Vector3((value - 0.5) * TRACK_LENGTH, 0, 0.015)
		var fill: Node3D = row.get_node("Track/Fill")
		fill.visible = not sound.muted(i) and value > 0.0
		fill.scale.x = maxf(0.001, value)
		fill.position.x = (value - 1.0) * TRACK_LENGTH * 0.5
		_only(row.get_node("Toggle/Faces"), "Unmute" if sound.muted(i) else "Mute")


func _scale_world(direction: int) -> void:
	if busy or _panel_open() or not $Header.visible:
		return
	var index := World.SPANS.find(current.meters)
	var span: int = World.SPANS[wrapi(index + direction, 0, World.SPANS.size())]
	_request(current.world_seed, span, current.age, current.latitude)


func _panel_open() -> bool:
	return $Mixer.visible or $Latitude.visible or $Book.visible


func _reset_pose() -> void:
	view.reset()
	_refresh_buttons()


func _on_transform(data: PackedFloat32Array) -> void:
	if data.size() != 5 or _panel_open():
		return
	var movement := Vector3(data[0], data[1], data[2])
	if walk.active:
		walk.transform_by(movement, data[3], data[4])
		return
	view.transform_by(movement, data[3], data[4])
	_refresh_buttons()


func _drag(target: Node3D, delta: Vector3) -> void:
	if target == $Explore/Surface:
		target.position -= delta
		if walk.active:
			walk.drag(delta)
		return
	if target == $Dock/Handle:
		target.position = PanelDock.HANDLE
		if target.is_visible_in_tree():
			dock.move(delta)
		return
	if target == $Latitude/Track:
		target.position = Vector3.ZERO
		if target.is_visible_in_tree():
			dial.drag(delta.x)
		return
	if target.name == &"Track" and $Mixer.is_ancestor_of(target):
		target.position = Vector3(TRACK_X, 0, 0)
		var i := Soundscape.BUSES.find(target.get_parent().name)
		if i >= 0 and $Mixer.visible:
			sound.set_mix(i, sound.level(i) + delta.x / TRACK_LENGTH, false)
			_refresh_mix()
		return
	if target == table:
		table.position = Vector3.ZERO
		if walk.active:
			walk.drag(delta)
		elif not _panel_open():
			view.drag(delta)
			_refresh_buttons()


static func breaker_phase(seconds: float) -> Vector2:
	# Same Hermite interpolation as DioramaRenderer.BreakerPhase.
	var t := fmod(seconds, 26.0)
	var i := 1
	while t >= BREAKERS[i].x:
		i += 1
	var a: Vector2 = BREAKERS[i - 1]
	var b: Vector2 = BREAKERS[i]
	var u := (t - a.x) / (b.x - a.x)
	var ease := smoothstep(0.0, 1.0, u)
	return Vector2(ease + 0.25 * (b.x - a.x) * (u - ease), lerpf(a.y, b.y, ease))


func _animate_surf() -> void:
	_animate_swells()
	var zones: Array = current.surf
	var surf := breaker_phase(sound.surf_time)
	var wind := smoothstep(0.0, 2.5, current.wind)
	for wave: Node3D in $Tilt/Turntable/Surf.get_children():
		var i := wave.get_index()
		if i >= zones.size():
			wave.hide()
			continue
		var zone: Transform3D = zones[i]
		# Different points along the same shore break a little apart.
		var downwind := Vector2(zone.origin.x, zone.origin.z).dot(current.wave_axis)
		var u := fposmod(surf.x + 0.7 - 0.19 * downwind, 1.0)
		var foam := smoothstep(0.0, 0.55, u) * (1.0 - smoothstep(0.72, 1.0, u))
		wave.visible = foam > 0.04
		if not wave.visible:
			continue
		var strength := foam * (0.52 + 0.48 * surf.y) * (0.78 + 0.22 * wind)
		var along := 0.06 * sin(i * 4.1 + TAU * u)
		var advance := -0.29 + 0.58 * smoothstep(0.0, 0.78, u) - 0.13 * smoothstep(0.78, 1.0, u)
		var pos := zone * Vector3(along, 0.00052, advance)
		var axes := Basis(zone.basis.x * (0.24 + strength * 0.64), Vector3.UP, zone.basis.z * strength)
		wave.transform = Transform3D(axes, pos)


func _animate_swells() -> void:
	var centres: PackedVector3Array = current.swells
	var axis: Vector2 = current.wave_axis
	var front := Vector3(axis.x, 0, axis.y)
	var across := Vector3.UP.cross(front)
	# Match the PC primary phase speed (0.92 rad/s) and the baked
	# wavelength. Move the normals themselves instead of drawing tracers.
	var length_m := TAU * 0.01 / (1.113 * pow(current.meters / 256.0, 0.23))
	for patch: Node3D in $Tilt/Turntable/Swells.get_children():
		var i := patch.get_index()
		if i >= centres.size():
			patch.hide()
			continue
		var u := fposmod(sound.surf_time * 0.92 / TAU + i * 0.618034, 1.0)
		var strength := sin(PI * u)
		patch.visible = strength > 0.08
		if not patch.visible:
			continue
		var origin := centres[i] + Vector3.UP * 0.0005 + front * ((u - 0.5) * length_m)
		patch.transform = Transform3D(Basis(across, Vector3.UP, front).scaled(Vector3.ONE * strength), origin)


func _animate_sky() -> void:
	var t := _flight_time
	World.Habitat.Fauna.animate($Tilt/Turntable/Fauna, current.fauna, t)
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
	CloudBanks.animate($Sky, current, t)


func _unhandled_input(event: InputEvent) -> void:
	if _bridge:
		return
	if event is InputEventKey and event.pressed and not event.echo:
		match event.keycode:
			KEY_F1: _set_ui(not $Header.visible)
			KEY_HOME: _tap($Controls/Default)
			KEY_L: _tap($Header/Latitude)
			KEY_N: _tap($Controls/Shuffle)
			KEY_R: _tap($Controls/Reset)
			KEY_M: _tap($Controls/Volume)
			KEY_J: _tap($Header/BookTab)
			KEY_ESCAPE:
				if not $Header.visible:
					_set_ui(true)
				else:
					_close_panels()
			KEY_SPACE: _tap($Controls/Pause)
			KEY_S: _scale_world(1)
			KEY_A, KEY_D:
				if not _panel_open():
					view.transform_by(Vector3.ZERO, 1.0, (-PI if event.keycode == KEY_A else PI) / 8)
					_refresh_buttons()
	elif event is InputEventMouseMotion and _dock_drag:
		var camera := get_viewport().get_camera_3d()
		var normal := camera.global_basis.z
		var plane := Plane(normal, dock.position)
		var a: Variant = plane.intersects_ray(camera.global_position, camera.project_ray_normal(event.position - event.relative))
		var b: Variant = plane.intersects_ray(camera.global_position, camera.project_ray_normal(event.position))
		if a != null and b != null:
			dock.move(b - a)
	elif event is InputEventMouseMotion and _dial_drag:
		_desktop_latitude(event.position)
	elif event is InputEventMouseMotion and _slider >= 0:
		_desktop_mixer(event.position)
	elif event is InputEventMouseMotion and _dragging:
		_hidden_press = false
		_drag(table, Vector3(event.relative.x, -event.relative.y, 0) * 0.001)
	elif event is InputEventMouseButton:
		if event.pressed and event.button_index in [MOUSE_BUTTON_WHEEL_UP, MOUSE_BUTTON_WHEEL_DOWN]:
			if $Latitude.visible:
				dial.step(1 if event.button_index == MOUSE_BUTTON_WHEEL_UP else -1)
			elif not _panel_open():
				var factor := TableView.STEP if event.button_index == MOUSE_BUTTON_WHEEL_UP else 1.0 / TableView.STEP
				view.transform_by(Vector3.ZERO, factor, 0.0)
				_refresh_buttons()
		if event.button_index == MOUSE_BUTTON_LEFT:
			_dock_drag = false
			_slider = -1
			_dial_drag = false
			if not event.pressed and _hidden_press:
				_set_ui(true)
			_hidden_press = event.pressed and not $Header.visible
			_dragging = event.pressed and not _desktop_button(event.position)


func _desktop_button(point: Vector2) -> bool:
	if not $Header.visible:
		return false
	if $Latitude.visible and _desktop_latitude(point):
		return true
	if $Mixer.visible and _desktop_mixer(point):
		return true
	var camera := get_viewport().get_camera_3d()
	if not camera:
		return false
	if $Book.visible:
		var panel: Node3D = $Book
		var at: Variant = Plane(panel.global_basis.z, panel.global_position).intersects_ray(
				camera.project_ray_origin(point), camera.project_ray_normal(point))
		if at != null and book.hit(panel.to_local(at)):
			return true
	for button: Node3D in $Controls.get_children() + $View.get_children() + [
			$Header/Latitude, $Header/Hide, $Header/BookTab, $Dock/Handle, $Dock/Home]:
		if not button.has_meta("pico_hit_size"):
			continue
		var ray := camera.project_ray_normal(point)
		var hit: Variant = Plane(button.global_basis.z, button.global_position).intersects_ray(
				camera.project_ray_origin(point), ray)
		if hit != null:
			var local := button.to_local(hit)
			var half: Vector3 = button.get_meta("pico_hit_size") * 0.5
			if absf(local.x) < half.x and absf(local.y) < half.y:
				if button == $Dock/Handle:
					_dock_drag = true
				else:
					_tap(button)
				return true
	return false


func _desktop_latitude(point: Vector2) -> bool:
	var camera := get_viewport().get_camera_3d()
	if not camera:
		return false
	var panel: Node3D = $Latitude
	var hit: Variant = Plane(panel.global_basis.z, panel.global_position).intersects_ray(
			camera.project_ray_origin(point), camera.project_ray_normal(point))
	if hit == null:
		return false
	var local := panel.to_local(hit)
	if _dial_drag or (absf(local.y) < 0.023 and absf(local.x) < Dial.LENGTH * 0.54):
		_dial_drag = true
		dial.step(roundi(local.x / Dial.LENGTH * 2 * Dial.LIMIT) - dial.value())
		return true
	for key in ["LatLess", "LatMore", "Restore", "Done"]:
		var button: Node3D = panel.get_node(key)
		if absf(local.y - button.position.y) < 0.026 and absf(local.x - button.position.x) < (
				0.036 if key.begins_with("Lat") else 0.062):
			_tap(button)
			return true
	return absf(local.x) < 0.285 and absf(local.y) < 0.093


func _desktop_mixer(point: Vector2) -> bool:
	var camera := get_viewport().get_camera_3d()
	var panel: Node3D = $Mixer
	var hit: Variant = Plane(panel.global_basis.z, panel.global_position).intersects_ray(
			camera.project_ray_origin(point), camera.project_ray_normal(point))
	if hit == null:
		return false
	var local := panel.to_local(hit)
	for i in Soundscape.BUSES.size():
		var row: Node3D = panel.get_node(NodePath(Soundscape.BUSES[i]))
		if _slider == i or (_slider < 0 and absf(local.y - row.position.y) < 0.028):
			if _slider == i or absf(local.x - TRACK_X) <= TRACK_LENGTH * 0.55:
				_slider = i
				sound.set_mix(i, (local.x - TRACK_X) / TRACK_LENGTH + 0.5, false)
				_refresh_mix()
				return true
			for action in ["Less", "More", "Toggle"]:
				var button: Node3D = row.get_node(action)
				if absf(local.x - button.position.x) < (0.042 if action == "Toggle" else 0.027):
					_tap(button)
					return true
	return absf(local.x) < 0.285 and absf(local.y) < 0.191


func _exit_tree() -> void:
	if dock:
		dock.advance(1.0)
	if _worker.is_started():
		_worker.wait_to_finish()
