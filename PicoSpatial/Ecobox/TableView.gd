extends RefCounted
## Move the diorama, never the viewer or the simulated land area. Only the two
## parent transforms and the cloud layer need to cross the spatial bridge.
# PICO locates the origin at the centre of the volume. Start level, with
# the bottom of the foot just above the lower boundary, including on reset.
const WINDOW := Vector3(1.22, 0.76, 1.44)
const MARGIN := 0.008
const FRONT := 0.45
const HOME_TILT := 0.0
const HOME_YAW := 0.0
const HOME_ZOOM := 1.18
const HALF_TRAY := 0.337
const FOOT := 0.036
const HOME := Vector3(0, -WINDOW.y * 0.5 + MARGIN + FOOT * HOME_ZOOM, -0.13)
const MIN_ZOOM := 0.5
const MAX_ZOOM := 1.6
const STEP := 1.15

var pan_mode := false
var zoom := HOME_ZOOM
var max_zoom := MAX_ZOOM
var _requested := HOME_ZOOM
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
	_requested = HOME_ZOOM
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
		pitch = clampf(pitch - delta.y * 2.0, 0.0, 0.46)
		transform_by(Vector3.ZERO, 1.0, delta.x * 5.0)


func transform_by(translation: Vector3, factor: float, angle: float) -> void:
	if not translation.is_finite() or not is_finite(factor) or factor <= 0.0 or not is_finite(angle):
		return
	if not is_equal_approx(factor, 1.0):
		_requested = clampf(zoom * factor, MIN_ZOOM, MAX_ZOOM)
	yaw = wrapf(yaw + angle, -PI, PI)
	offset += translation
	_apply()


func _apply() -> void:
	# Project the current square instead of reserving the full diagonal at
	# every angle. Turning the tray back restores the user's requested size.
	var radius := HALF_TRAY * (absf(cos(yaw)) + absf(sin(yaw)))
	var c := cos(pitch)
	var s := sin(pitch)
	var below := FOOT * c + radius * s
	var clouds_y := maxf(0.292, _height * c + radius * s + 0.04)
	var above := clouds_y + 0.10
	var back := radius * c + FOOT * s
	var front := radius * c + _height * s
	var half := WINDOW * 0.5 - Vector3.ONE * MARGIN
	var width_limit := half.x / radius
	var height_limit := 2.0 * half.y / (above + below)
	var depth_limit := (half.z + FRONT) / (back + front)
	max_zoom = minf(MAX_ZOOM, minf(width_limit, minf(height_limit, depth_limit)))
	zoom = minf(_requested, max_zoom)
	var low := -half + Vector3(radius, below, back) * zoom
	var high := Vector3(half.x, half.y, FRONT) - Vector3(radius, above, front) * zoom
	# Anchor scaling and pitch at the lowest point of the tray. Deliberate
	# upward translations remain independent of this ground clearance.
	var base := Vector3(0, low.y, clampf(HOME.z, low.z, high.z))
	offset = offset.clamp(low - base, high - base)
	var centre := base + offset
	_tilt.transform = Transform3D(Basis(Vector3.RIGHT, pitch).scaled(Vector3.ONE * zoom), centre)
	_table.transform = Transform3D(Basis(Vector3.UP, yaw), Vector3.ZERO)
	# Keep the cloud banks level. Their local centres sit around y=0.20.
	var size := minf(zoom * 0.82, half.x / 0.55)
	var sky_at := Vector3(clampf(centre.x, -half.x + 0.55 * size, half.x - 0.55 * size),
			centre.y + clouds_y * zoom - 0.20 * size,
			clampf(centre.z, -half.z + 0.40 * size, FRONT - 0.17 * size))
	_sky.transform = Transform3D(Basis.IDENTITY.scaled(Vector3.ONE * size), sky_at)
