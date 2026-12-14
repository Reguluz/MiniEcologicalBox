@tool
extends EditorExportPlugin

const MAIN_SCENE := "application/run/main_scene"
const SCENE_ARGUMENT := "--pico-main-scene"

var _changed := false
var _original_main: Variant


func _get_name() -> String:
	return "PICO Spatial Runtime"


func _export_begin(_features: PackedStringArray, _debug: bool, _path: String, _flags: int) -> void:
	if DisplayServer.get_name() != "headless":
		return
	var arguments := OS.get_cmdline_user_args()
	var flag_index := arguments.find(SCENE_ARGUMENT)
	if flag_index < 0:
		return
	if flag_index + 1 >= arguments.size():
		push_error("PICO Spatial export requires a scene path after " + SCENE_ARGUMENT)
		return
	var scene := arguments[flag_index + 1]
	if not scene.begins_with("res://") or not ResourceLoader.exists(scene, "PackedScene"):
		push_error("PICO Spatial runtime scene is missing: " + scene)
		return
	_original_main = ProjectSettings.get_setting(MAIN_SCENE)
	_changed = true
	ProjectSettings.set_setting(MAIN_SCENE, scene)


func _export_end() -> void:
	if _changed:
		ProjectSettings.set_setting(MAIN_SCENE, _original_main)
		_changed = false
