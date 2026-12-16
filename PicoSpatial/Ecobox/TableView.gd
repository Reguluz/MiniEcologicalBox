extends RefCounted
## Move the diorama, never the viewer or the simulated land area. Only the two
## parent transforms and the cloud layer need to cross the spatial bridge.
const WINDOW := Vector3(1.96, 1.56, 2.24)
const HOME := Vector3(0, -0.087, -0.035)
const HOME_TILT := 0.17
const HOME_YAW := -PI * 0.25
const MIN_ZOOM := 0.5
const MAX_ZOOM := 1.6
const STEP := 1.15
const MARGIN := 0.015
const FRONT := 0.56
const RADIUS := 0.48 # Half the diagonal of the wooden tray, rounded up.

var pan_mode := false
var zoom := 1.0
var pitch := HOME_TILT
var yaw := HOME_YAW
var offset := Vector3.ZERO
var _height := 0.28
var _tilt: Node3D
var _table: Node3D
var _sky: Node3D


func _init(tilt: Node3D, table: Node3D, sky: Node3D) -> void:
	_tilt = tilt
	_table = table
	_sky = sky


func reset() -> void:
	pan_mode = false
	zoom = 1.0
	pitch = HOME_TILT
	yaw = HOME_YAW
	offset = Vector3.ZERO
	_apply()


func set_summit(summit: float) -> void:
	# Include the birds' flight path over the highest treetop.
	_height = maxf(0.20, summit + 0.07)
	_apply()


func drag(delta: Vector3) -> void:
	if not delta.is_finite():
		return
	if pan_mode:
		transform_by(delta, 1.0, 0.0)
	else:
		pitch = clampf(pitch - delta.y * 2.0, 0.08, 0.46)
		transform_by(Vector3.ZERO, 1.0, delta.x * 5.0)


func transform_by(translation: Vector3, factor: float, angle: float) -> void:
	if not translation.is_finite() or not is_finite(factor) or factor <= 0.0 or not is_finite(angle):
		return
	zoom = clampf(zoom * factor, MIN_ZOOM, MAX_ZOOM)
	yaw = wrapf(yaw + angle, -PI, PI)
	offset += translation
	_apply()


func _apply() -> void:
	# Bound all yaw angles, including during a turn. Keep the foreground clear
	# for the stationary control strips and the three mutually exclusive panels.
	var c := cos(pitch)
	var s := sin(pitch)
	var below := 0.038 * c + RADIUS * s
	var above := maxf(0.44, _height * c + RADIUS * s)
	var back := RADIUS * c + 0.038 * s
	var front := RADIUS * c + _height * s
	var half := WINDOW * 0.5 - Vector3.ONE * MARGIN
	zoom = minf(zoom, minf(2.0 * half.y / (above + below), (half.z + FRONT) / (back + front)))
	var low := -half + Vector3(0.55, below, back) * zoom
	var high := Vector3(half.x, half.y, FRONT) - Vector3(0.55, above, front) * zoom
	# Releasing a zoom constraint must not leave the table pushed backwards.
	var base := HOME.clamp(low, high)
	offset = offset.clamp(low - base, high - base)
	var centre := base + offset
	_tilt.transform = Transform3D(Basis(Vector3.RIGHT, pitch).scaled(Vector3.ONE * zoom), centre)
	_table.transform = Transform3D(Basis(Vector3.UP, yaw), Vector3.ZERO)
	# Clouds occupy clear corridors in the viewer's frame. Follow the table
	# translation and size while leaving their horizon level.
	_sky.transform = Transform3D(Basis.IDENTITY.scaled(Vector3.ONE * zoom), centre - HOME * zoom)
