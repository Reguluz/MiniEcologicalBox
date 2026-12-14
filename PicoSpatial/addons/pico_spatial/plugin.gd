@tool
extends EditorPlugin

const Exporter = preload("scene_exporter.gd")
const WorkflowDock = preload("editor_dock.gd")
const SpatialInspector = preload("editor_inspector.gd")
const MENU_ITEM := "Export PICO Spatial Scene…"

var _dock: WorkflowDock
var _status_button: Button
var _inspector: SpatialInspector
var _volume_gizmo: EditorNode3DGizmoPlugin
var _runtime_export: EditorExportPlugin
var _picker: FileDialog
var _report: AcceptDialog
var _report_text: TextEdit
var _scene: WeakRef


func _enter_tree() -> void:
	_dock = WorkflowDock.new()
	_dock.export_requested.connect(_choose_output)
	scene_changed.connect(_dock.clear_scene_check.unbind(1))
	add_dock(_dock)
	_status_button = Button.new()
	_status_button.text = "PICO"
	_status_button.flat = true
	_status_button.tooltip_text = "Show PICO Spatial"
	_status_button.pressed.connect(_dock.make_visible)
	_dock.status_summary_changed.connect(_show_status)
	add_control_to_container(CONTAINER_TOOLBAR, _status_button)
	_inspector = SpatialInspector.new(get_undo_redo())
	add_inspector_plugin(_inspector)
	_volume_gizmo = preload("spatial_volume_gizmo.gd").new()
	add_node_3d_gizmo_plugin(_volume_gizmo)
	_runtime_export = preload("editor_runtime_export.gd").new()
	add_export_plugin(_runtime_export)

	_picker = FileDialog.new()
	_picker.title = "Export PICO Spatial Scene"
	_picker.access = FileDialog.ACCESS_FILESYSTEM
	_picker.file_mode = FileDialog.FILE_MODE_SAVE_FILE
	_picker.add_filter("*.json", "Spatial scene")
	_picker.current_file = "scene.json"
	_picker.file_selected.connect(_export)
	add_child(_picker)

	_report = AcceptDialog.new()
	_report_text = TextEdit.new()
	_report_text.editable = false
	_report_text.wrap_mode = TextEdit.LINE_WRAPPING_BOUNDARY
	_report_text.custom_minimum_size = Vector2(520, 230) * EditorInterface.get_editor_scale()
	_report.add_child(_report_text)
	add_child(_report)
	add_tool_menu_item(MENU_ITEM, _choose_output)


func _exit_tree() -> void:
	remove_tool_menu_item(MENU_ITEM)
	remove_export_plugin(_runtime_export)
	_runtime_export = null
	remove_node_3d_gizmo_plugin(_volume_gizmo)
	_volume_gizmo = null
	remove_inspector_plugin(_inspector)
	_inspector = null
	_dock.stop_workflow()
	remove_dock(_dock)
	_dock.queue_free()
	remove_control_from_container(CONTAINER_TOOLBAR, _status_button)
	_status_button.queue_free()
	_picker.queue_free()
	_report.queue_free()


func _show_status(text: String, color: String) -> void:
	_status_button.text = text
	if color.is_empty():
		_status_button.remove_theme_color_override("font_color")
	else:
		_status_button.add_theme_color_override("font_color", EditorInterface.get_editor_theme().get_color(color, "Editor"))


func _choose_output() -> void:
	var scene := EditorInterface.get_edited_scene_root()
	if not scene is Node3D:
		_show_report("PICO Spatial", "Open a scene with a Node3D root to export it.")
		return
	_scene = weakref(scene)
	_picker.popup_centered_clamped(Vector2i(820, 540))


func _export(path: String) -> void:
	var scene := _scene.get_ref() as Node3D
	if scene == null or scene != EditorInterface.get_edited_scene_root():
		_show_report("PICO Spatial", "The active scene changed. Open the export dialog again.")
		return
	var result := Exporter.export_scene(scene, path)
	var lines := PackedStringArray()
	if result.ok:
		lines.append("Exported %d nodes to %s" % [result.scene.nodes.size(), path])
	for issue in result.errors:
		lines.append("Error: " + issue)
	for issue in result.warnings:
		lines.append("Warning: " + issue)
	_dock.show_export_result("\n".join(lines))
	_show_report("PICO Spatial export" if result.ok else "Export failed", "\n".join(lines))


func _show_report(heading: String, message: String) -> void:
	_report.title = heading
	_report_text.text = message
	_report.popup_centered()
