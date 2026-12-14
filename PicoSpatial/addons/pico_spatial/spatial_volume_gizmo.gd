@tool
extends EditorNode3DGizmoPlugin

const SpatialTransform = preload("spatial_transform.gd")
const Exporter = preload("scene_exporter.gd")
const EDGES := [0, 1, 1, 3, 3, 2, 2, 0, 4, 5, 5, 7, 7, 6, 6, 4, 0, 4, 1, 5, 2, 6, 3, 7]


func _init() -> void:
	create_material("bounds", Color(0.21, 0.82, 0.95, 0.65))


func _get_gizmo_name() -> String:
	return "PICO Spatial Window"


func _has_gizmo(node: Node3D) -> bool:
	return node == EditorInterface.get_edited_scene_root()


func _redraw(gizmo: EditorNode3DGizmo) -> void:
	gizmo.clear()
	var node := gizmo.get_node_3d()
	var size: Variant = node.get_meta("pico_window_size_m", Exporter.DEFAULT_SIZE)
	if not size is Vector3 or not SpatialTransform.positive(size):
		return
	var transform := node.global_transform
	if not transform.is_finite() or is_zero_approx(transform.basis.determinant()):
		return
	# The window is centered at the exported scene origin even if the root is moved.
	var to_local := transform.affine_inverse()
	var lines := PackedVector3Array()
	var planar: bool = node.get_meta("pico_window_mode", "volumetric") == "planar"
	var outline := AABB(-size * 0.5, size)
	if planar:
		var corners := [Vector3(-size.x, -size.y, 0), Vector3(size.x, -size.y, 0),
			Vector3(size.x, size.y, 0), Vector3(-size.x, size.y, 0)]
		for index in [0, 1, 1, 2, 2, 3, 3, 0]:
			lines.append(to_local * (corners[index] * 0.5))
	else:
		for index in EDGES:
			lines.append(to_local * outline.get_endpoint(index))
	gizmo.add_lines(lines, get_material("bounds", gizmo))
