extends RefCounted
## The marker and biome follow the user's hand on the next spatial frame.
## The owner coalesces expensive model updates independently.
const Terrain = preload("res://Ecobox/Terrain.gd")
signal changed(degrees: int)
const LENGTH := 0.34
const LIMIT := 80
var _panel: Node3D
var _planes: Node3D
var _target := 0.0
var original := 0
var _rainfall := 0.0
var _last := 999


func _init(panel: Node3D, planes: Node3D) -> void:
	_panel = panel
	_planes = planes


func open(degrees: int, rainfall: float) -> void:
	original = degrees
	_rainfall = rainfall
	_last = 999
	_target = degrees
	_panel.show()
	_planes.show()
	_sync()


func close() -> void:
	_panel.hide()
	_planes.hide()


func value() -> int:
	return roundi(_target)


func step(direction: int) -> void:
	_set_target(clampi(value() + direction, -LIMIT, LIMIT))


func drag(movement: float) -> void:
	if is_finite(movement):
		_set_target(clampf(_target + movement * (2.0 * LIMIT / LENGTH), -LIMIT, LIMIT))


func _set_target(degrees: float) -> void:
	var old := value()
	_target = degrees
	_sync()
	if old != value():
		changed.emit(value())


func _sync() -> void:
	var degrees := value()
	if degrees != _last:
		_last = degrees
		_panel.get_node("LatLess/Disabled").visible = degrees == -LIMIT
		_panel.get_node("LatMore/Disabled").visible = degrees == LIMIT
		var biome := Terrain.biome_at(degrees, _rainfall)
		for zone: Node3D in _panel.get_node("Zone").get_children():
			zone.visible = zone.name == biome
		var reading := _panel.get_node("Reading")
		var key := "Equator" if degrees == 0 else ("North" if degrees > 0 else "South")
		for side: Node3D in reading.get_node("Side").get_children():
			side.visible = side.name == key
		var digits := "%02d" % absi(degrees)
		for i in 2:
			for digit: Node3D in reading.get_node("Digit%d" % i).get_children():
				digit.visible = digit.name == "N" + digits[i]
	_panel.get_node("Track/Marker").position = Vector3(_target / LIMIT * LENGTH * 0.5, 0, 0.016)
	var index := 1
	for tick: Node3D in _panel.get_node("Ticks").get_children():
		var offset := (tick.get_index() - 8) - _target * 0.1
		var distance := absf(offset)
		# Fade the label beneath the active reading and the outer slices
		# through projected size. The native bridge transmits poses only.
		var weight := smoothstep(0.42, 1.0, distance) * (1.0 - smoothstep(2.1, 2.96, distance))
		tick.visible = weight > 0.08
		if not tick.visible:
			continue
		tick.scale = Vector3.ONE * weight
		tick.position = Vector3(signf(offset) * (0.044 + 0.074 * distance), 0.053, 0.003)
		var plane: Node3D = _planes.get_child(index)
		plane.visible = true
		plane.scale = Vector3(1.0, 1.0, 1.0) * weight * exp(-0.19 * distance)
		plane.position.z = -offset * 0.099
		index += 1
	for i in range(index, _planes.get_child_count()):
		_planes.get_child(i).hide()
