extends RefCounted
## The Stage has its own eye-level frame. Move only the world under the
## tracked eyes. A forward focus keeps the subject in view during a pinch.
const Terrain = preload("res://Ecobox/Terrain.gd")
const MIN_ZOOM := 8.0
const HOME_ZOOM := 40.0
const MAX_ZOOM := 96.0
const MIN_HEIGHT := 0.55
const MAX_HEIGHT := 4.0
const LOOK_AHEAD := 1.45
const LIMIT := Terrain.WIDTH * 0.45

var active := false
var zoom := HOME_ZOOM
var height := 0.86
var focus := Vector2.ZERO
var yaw := 0.0
var _home := Vector2.ZERO
var _grid: Dictionary
var _tilt: Node3D
var _table: Node3D
var _sky: Node3D
var _controls: Node3D
var _to_zoom := HOME_ZOOM
var _to_height := 0.86
var _to_focus := Vector2.ZERO
var _to_yaw := 0.0
var _floor_y := 0.0
var _moving := false


func _init(tilt: Node3D, table: Node3D, sky: Node3D, controls: Node3D) -> void:
	_tilt = tilt
	_table = table
	_sky = sky
	_controls = controls


func enter(world: Dictionary) -> void:
	active = true
	_grid = world.navigation
	_home = Vector2.ZERO
	# Prefer an inhabited spot near the centre over a random apex or sea.
	var best := INF
	for animal: Node3D in _table.get_node("Fauna").get_children():
		if animal.visible:
			var p := Vector2(animal.position.x, animal.position.z)
			var score := p.length_squared() + (0.2 if animal.position.y <= Terrain.SEA else 0.0)
			if score < best:
				best = score
				_home = p.limit_length(LIMIT * 0.85)
	reset()


func leave() -> void:
	active = false
	_grid = {}


func reset() -> void:
	_to_zoom = HOME_ZOOM
	_to_height = 0.86
	_to_focus = _home
	_to_yaw = 0.0
	_update_limits()
	advance(0.0, true)


func drag(delta: Vector3) -> void:
	# A single ray pulls the ground like a map. Two hands can also lift it.
	transform_by(Vector3(delta.x, 0.0, delta.z - delta.y) * 2.0, 1.0, 0.0)


func transform_by(delta: Vector3, factor: float, angle: float) -> void:
	if not active or not delta.is_finite() or not is_finite(factor) or factor <= 0.0 or not is_finite(angle):
		return
	_to_zoom = clampf(_to_zoom * factor, MIN_ZOOM, MAX_ZOOM)
	_to_height = clampf(_to_height - delta.y, MIN_HEIGHT, MAX_HEIGHT)
	# Rotate around the viewer, not a distant point. Keep real head motion
	# one-to-one. Neither the application nor the sticks change head pitch.
	var back := Vector3.BACK * LOOK_AHEAD
	var before := back.rotated(Vector3.UP, -_to_yaw)
	_to_yaw = wrapf(_to_yaw + angle, -PI, PI)
	var move := before - (back + delta).rotated(Vector3.UP, -_to_yaw)
	_to_focus += Vector2(move.x, move.z) / _to_zoom
	_to_focus = _bounded(_to_focus, back.rotated(Vector3.UP, -_to_yaw) / _to_zoom)
	_update_limits()
	_moving = true


func _update_limits() -> void:
	_controls.get_node("In/Disabled").visible = _to_zoom >= MAX_ZOOM
	_controls.get_node("Out/Disabled").visible = _to_zoom <= MIN_ZOOM
	_controls.get_node("Lift/Disabled").visible = _to_height >= MAX_HEIGHT
	_controls.get_node("Lower/Disabled").visible = _to_height <= MIN_HEIGHT


static func _bounded(point: Vector2, back: Vector3) -> Vector2:
	# Keep both the subject and the eye on the landscape, even when
	# turning at a corner or pulling out to the widest view.
	var offset := Vector2(back.x, back.z)
	return (point.clampf(-LIMIT, LIMIT) + offset).clampf(-LIMIT, LIMIT) - offset


func surface(at: Vector2) -> float:
	var uv := at / Terrain.WIDTH + Vector2(0.5, 0.5)
	return Terrain.sample_grid(uv, _grid.samples, _grid.diagonal).x


func advance(seconds: float, snap := false) -> void:
	if not active or (not _moving and not snap):
		return
	var t := 1.0 if snap else 1.0 - exp(-22.0 * seconds)
	var turn := angle_difference(yaw, _to_yaw)
	yaw = wrapf(yaw + turn * t, -PI, PI)
	focus = focus.lerp(_to_focus, t)
	zoom = lerpf(zoom, _to_zoom, t)
	height = lerpf(height, _to_height, t)
	var heading := Basis(Vector3.UP, yaw)
	var back := heading.inverse() * Vector3.BACK * (LOOK_AHEAD / zoom)
	focus = _bounded(focus, back)
	# Keep near slopes out of the eyes and the controls. Descend softly
	# over a ridge, but never damp the upward correction through the ground.
	var floor_y := surface(focus)
	for i in range(1, 7):
		floor_y = maxf(floor_y, surface(focus + Vector2(back.x, back.z) * (i / 6.0)))
	_floor_y = maxf(floor_y, lerpf(_floor_y, floor_y, 1.0 if snap else 1.0 - exp(-9.0 * seconds)))
	var centre := Vector3(0, -height, -LOOK_AHEAD) - heading * Vector3(focus.x, _floor_y, focus.y) * zoom
	_tilt.transform = Transform3D(Basis.IDENTITY.scaled(Vector3.ONE * zoom), centre)
	_table.transform = Transform3D(heading, Vector3.ZERO)
	_sky.transform = Transform3D(heading.scaled(Vector3.ONE * zoom), centre + Vector3.UP * (0.09 * zoom))
	_moving = absf(turn) > 0.00001 or focus.distance_squared_to(_to_focus) > 1e-12 or (
			absf(zoom - _to_zoom) > 0.00003 or absf(height - _to_height) > 0.00001 or absf(_floor_y - floor_y) > 0.000003)
