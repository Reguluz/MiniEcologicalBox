extends Node3D
## PICO renders the baked states. Godot owns the active step and interaction.

@onready var table: Node3D = $Tilt/Turntable
@onready var maps: Node3D = $Tilt/Turntable/Maps
@onready var grip: Node3D = $Tilt/Turntable/Grip
@onready var guide: Node3D = $Tilt/Turntable/Guide
@onready var destination: Node3D = $Tilt/Turntable/Guide/Destination

var scenario := 0
var step := 0
var _start := Vector3.ZERO
var _end := Vector3.ZERO
var _motion: Tween


func _ready() -> void:
	$PicoSpatialRuntime.entity_tapped.connect(_tap)
	$PicoSpatialRuntime.entity_dragged.connect(_drag)
	_select(0)


func _select(index: int) -> void:
	if _motion:
		_motion.kill()
		_motion = null
	scenario = wrapi(index, 0, maps.get_child_count())
	step = 0
	table.rotation.y = 0
	_show_step()


func _show_step() -> void:
	var board := maps.get_child(scenario)
	var state := board.get_child(step) as Node3D
	for group: Node3D in maps.get_children():
		group.visible = group == board
	for terrain: Node3D in board.get_children():
		terrain.visible = terrain == state
	for label: Node3D in $Panel/Labels.get_children():
		label.visible = label.name == state.name

	grip.visible = state.has_meta("stroke_start")
	guide.visible = false
	if not grip.visible:
		return
	_start = state.get_meta("stroke_start")
	_end = state.get_meta("stroke_end")
	grip.position = _start
	guide.visible = not _start.is_equal_approx(_end)
	destination.position = _end
	for dot: Node3D in $Tilt/Turntable/Guide/Dots.get_children():
		dot.position = _start.lerp(_end, (dot.get_index() + 1) / 6.0)


func _tap(target: Node3D) -> void:
	if target == $Previous:
		_select(scenario - 1)
	elif target == $Next:
		_select(scenario + 1)
	elif target == $Reset:
		_select(scenario)
	elif target == grip and grip.visible and not _motion:
		_apply_tool()


func _drag(target: Node3D, delta: Vector3) -> void:
	# The plugin already moved the target. Convert that translation to a turn
	# or a position along the tutorial stroke, keeping the model in the volume.
	if target == table:
		table.position = Vector3.ZERO
		table.rotate_y(delta.x * 5.0)
	elif target == grip:
		if _motion or not grip.visible:
			grip.position -= delta
			return
		var axis := _end - _start
		if axis.is_zero_approx():
			grip.position = _start
			return
		var progress := clampf((grip.position - _start).dot(axis) / axis.length_squared(), 0, 1)
		grip.position = _start.lerp(_end, progress)
		if progress >= 0.85:
			_apply_tool()


func _apply_tool() -> void:
	_motion = create_tween().set_trans(Tween.TRANS_SINE)
	if guide.visible:
		_motion.tween_property(grip, "position", _end, 0.42)
	else:
		_motion.tween_property(grip, "position", _start + Vector3.DOWN * 0.025, 0.25)
		_motion.tween_property(grip, "position", _start, 0.2)
	_motion.tween_callback(_finish_step)


func _finish_step() -> void:
	_motion = null
	step += 1
	_show_step()


func _unhandled_key_input(event: InputEvent) -> void:
	if not event.is_pressed() or event.is_echo():
		return
	match event.keycode:
		KEY_LEFT: _tap($Previous)
		KEY_RIGHT: _tap($Next)
		KEY_R: _tap($Reset)
		KEY_SPACE: _tap(grip)
		KEY_A: table.rotate_y(-PI / 8)
		KEY_D: table.rotate_y(PI / 8)
