extends RefCounted
## One move handle for the toolbar and all its fold-out panels. Keep the
## published control IDs stable so scene events still address the same nodes.
const TableView = preload("res://Ecobox/TableView.gd")
const HOME := Vector3(0.0, -TableView.WINDOW.y * 0.5 + 0.049, 0.635)
const HALF := TableView.WINDOW * 0.5 - Vector3.ONE * TableView.MARGIN
const MINIMUM := Vector3(-HALF.x + 0.294, -HALF.y + 0.022, TableView.FRONT + 0.116)
const MAXIMUM := Vector3(HALF.x - 0.294, HALF.y - 0.446, HALF.z - 0.034)
const SCALE := 0.55
const TILT := -0.50
const HANDLE := Vector3(-0.129, 0, 0) * SCALE
const PANELS := ["Dock", "View", "Controls", "Header", "Book", "Mixer", "Latitude"]
const SETTINGS := "user://panel_position.cfg"
var _stage: Node3D
var _save_in := 0.0
var position := HOME


func _init(stage: Node3D) -> void:
	_stage = stage


func restore() -> void:
	var cfg := ConfigFile.new()
	if cfg.load(SETTINGS) == OK:
		var saved: Variant = cfg.get_value("dock", "position", HOME)
		if saved is Vector3 and saved.is_finite():
			position = saved.clamp(MINIMUM, MAXIMUM)
	apply_layout()


func move(delta: Vector3) -> void:
	if not delta.is_finite():
		return
	position = (position + delta).clamp(MINIMUM, MAXIMUM)
	apply_layout()
	_save_in = 0.5


func reset() -> void:
	position = HOME
	apply_layout()
	_save_in = 0.01


func advance(delta: float) -> void:
	if _save_in > 0.0:
		_save_in -= delta
		if _save_in <= 0.0:
			var cfg := ConfigFile.new()
			cfg.set_value("dock", "position", position)
			if cfg.save(SETTINGS) != OK:
				push_warning("Could not save the PICO interface position.")


func apply_layout() -> void:
	# The handle itself has an unscaled parent so its drag is in metres.
	_stage.get_node("Dock").position = position
	_stage.get_node("Dock/Handle").position = HANDLE
	var axes := Basis(Vector3.RIGHT, TILT).scaled(Vector3.ONE * SCALE)
	for key: String in ["View", "Controls", "Header"]:
		var y := 0.0 if key == "View" else (0.082 if key == "Controls" else 0.186)
		_stage.get_node(key).transform = Transform3D(axes, position + axes.y * y)
	# Reserve the largest open panel when clamping, so opening the book
	# or mixer never jumps the toolbar or moves it into the tray.
	var popup := Basis(Vector3.RIGHT, -0.15).scaled(Vector3.ONE * 0.76)
	for key: String in ["Book", "Mixer", "Latitude"]:
		var y := 0.211 if key == "Latitude" else 0.289
		_stage.get_node(key).transform = Transform3D(popup, position + Vector3(0, y, -0.067))
