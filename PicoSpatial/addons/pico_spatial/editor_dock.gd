@tool
extends EditorDock

signal export_requested
signal preview_event(event: Dictionary)
signal status_summary_changed(text: String, color: String)

const Exporter = preload("scene_exporter.gd")
const SpatialInspector = preload("editor_inspector.gd")
const LivePreview = preload("editor_live_preview.gd")
const OUTPUT := "res://build/pico_spatial"
const HOST := "res://native"
const APK := HOST + "/app/build/outputs/apk/debug/app-debug.apk"
const RUNTIME_PRESET := "PICO Spatial Runtime"
const ACTIVITY := "com.inmodifiedyear.pico/dev.godot.picospatial.LaunchActivity"

var _include_runtime := CheckBox.new()
var _devices := OptionButton.new()
var _log := RichTextLabel.new()
var _buttons: Array[Button] = []
var _deploy: Button
var _play: Button
var _stop: Button
var _restart: Button
var _device_state := Label.new()
var _device_detail := Label.new()
var _preview_state := Label.new()
var _sync_state := Label.new()
var _detail := Label.new()
var _notice := Label.new()
var _interaction := Button.new()
var _interaction_id := ""
var _validation := FoldableContainer.new()
var _validation_items := RichTextLabel.new()
var _validate_button: Button
var _device_problem := ""
var _restart_requested := false
var _preview_failure := ""
var _live: LivePreview
var _preview_root: WeakRef
var _preview_serial := ""
var _preview_port := 0
var _reverse_owned := false
var _stopping := false
var _last_drag_log := -1000
var _steps: Array[Dictionary] = []
var _step := {}
var _process_info := {}
var _stdout := PackedByteArray()
var _stderr := PackedByteArray()
var _stdout_position := 0
var _stderr_position := 0
var _terminal_colors := RegEx.create_from_string("\\x1b\\[[0-9;]*m")
var _success_message := ""


func _init() -> void:
	title = "PICO Spatial"
	layout_key = "PICOSpatial"
	default_slot = EditorDock.DOCK_SLOT_RIGHT_UL
	var scale := EditorInterface.get_editor_scale()
	var scroll := ScrollContainer.new()
	scroll.horizontal_scroll_mode = ScrollContainer.SCROLL_MODE_DISABLED
	add_child(scroll)
	var pane := VBoxContainer.new()
	pane.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	pane.add_theme_constant_override("separation", int(9 * scale))
	scroll.add_child(pane)
	var target := HBoxContainer.new()
	pane.add_child(target)
	_devices.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	_devices.clip_text = true
	_devices.item_selected.connect(func(_index: int) -> void: _update_device_status())
	target.add_child(_devices)
	var editor_theme := EditorInterface.get_editor_theme()
	var refresh := _button(target, "", _refresh_devices)
	refresh.icon = editor_theme.get_icon("Reload", "EditorIcons")
	refresh.tooltip_text = "Refresh Devices"
	refresh.size_flags_horizontal = Control.SIZE_SHRINK_END
	_add_status(pane, "Device", _device_state)
	_add_detail(pane, _device_detail)

	var panel := PanelContainer.new()
	var panel_style := StyleBoxFlat.new()
	panel_style.bg_color = editor_theme.get_color("dark_color_2", "Editor")
	panel_style.set_corner_radius_all(int(5 * scale))
	for side in [SIDE_LEFT, SIDE_TOP, SIDE_RIGHT, SIDE_BOTTOM]:
		panel_style.set_content_margin(side, 10 * scale)
	panel.add_theme_stylebox_override("panel", panel_style)
	pane.add_child(panel)
	var session := VBoxContainer.new()
	session.add_theme_constant_override("separation", int(7 * scale))
	panel.add_child(session)
	_add_status(session, "Preview", _preview_state)
	_add_status(session, "Scene on device", _sync_state)
	_add_detail(session, _detail)
	_play = _button(session, "Play to PICO", _play_to_pico)
	_play.icon = editor_theme.get_icon("Play", "EditorIcons")
	_play.tooltip_text = "Preview scene edits. Test GDScript with a deployed build."
	_restart = _button(session, "Restart Preview", _restart_preview)
	_restart.icon = editor_theme.get_icon("Reload", "EditorIcons")
	_restart.hide()
	_stop = _button(session, "Stop Preview", _stop_preview)
	_stop.icon = editor_theme.get_icon("Stop", "EditorIcons")
	_interaction.alignment = HORIZONTAL_ALIGNMENT_LEFT
	_interaction.clip_text = true
	_interaction.flat = true
	_interaction.icon = editor_theme.get_icon("Node", "EditorIcons")
	_interaction.pressed.connect(_inspect_interaction)
	_interaction.hide()
	session.add_child(_interaction)

	_add_detail(pane, _notice)
	_validation.title = "Scene Checks"
	_validation.folded = true
	pane.add_child(_validation)
	var checks := VBoxContainer.new()
	_validation.add_child(checks)
	_validate_button = _button(checks, "Validate", _validate)
	_validation_items.fit_content = true
	_validation_items.selection_enabled = true
	_validation_items.meta_clicked.connect(_inspect_check)
	checks.add_child(_validation_items)
	_validation_items.hide()

	var build := _section(pane, "Build & Export")
	_include_runtime.text = "Include GDScript runtime"
	_include_runtime.tooltip_text = "Package the saved scene with the Android runtime export preset."
	_include_runtime.toggled.connect(func(_enabled: bool) -> void: clear_scene_check())
	build.add_child(_include_runtime)
	_deploy = _button(build, "Build, Deploy & Launch", _build.bind(true))
	_button(build, "Build Debug APK", _build.bind(false))
	_button(build, "Export Scene…", func() -> void: export_requested.emit())

	var output := _section(pane, "Output")
	_log.custom_minimum_size.y = 150 * scale
	_log.selection_enabled = true
	_log.scroll_following = true
	output.add_child(_log)
	_set_devices("")
	_set_busy(false)
	_idle_preview()


func _ready() -> void:
	_refresh_devices.call_deferred()


func _section(parent: Container, heading: String) -> VBoxContainer:
	var fold := FoldableContainer.new()
	fold.title = heading
	fold.folded = true
	parent.add_child(fold)
	var content := VBoxContainer.new()
	fold.add_child(content)
	return content


func _add_status(parent: Container, heading: String, value: Label) -> void:
	var row := HBoxContainer.new()
	var key := Label.new()
	key.text = heading
	key.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	key.modulate.a = 0.78
	row.add_child(key)
	row.add_child(value)
	parent.add_child(row)


func _add_detail(parent: Container, detail: Label) -> void:
	detail.autowrap_mode = TextServer.AUTOWRAP_WORD_SMART
	detail.hide()
	parent.add_child(detail)


func _set_label(label: Label, text: String, color := "") -> void:
	label.text = text
	label.visible = not text.is_empty()
	if color.is_empty():
		label.remove_theme_color_override("font_color")
	else:
		label.add_theme_color_override("font_color", EditorInterface.get_editor_theme().get_color(color, "Editor"))
	if label == _sync_state and text != "—":
		status_summary_changed.emit("PICO · " + text, color)
	elif label == _preview_state:
		var summary := "PICO" if text == "Stopped" else "PICO · " + text
		status_summary_changed.emit(summary, color)


func _idle_preview() -> void:
	_set_label(_preview_state, "Stopped")
	_set_label(_sync_state, "—")
	_set_label(_detail, "")


func _show_failure(reason: String) -> void:
	_set_label(_notice, reason, "error_color")
	_line(reason)


func _button(parent: Container, caption: String, action: Callable) -> Button:
	var button := Button.new()
	button.text = caption
	button.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	button.pressed.connect(action)
	parent.add_child(button)
	_buttons.append(button)
	return button


func show_export_result(message: String) -> void:
	_log.clear()
	_line(message)


func _line(message: String) -> void:
	_log.add_text(message + "\n")


func _report_scene(result: Dictionary) -> bool:
	for issue in result.warnings:
		_line("Warning: " + issue)
	for issue in result.errors:
		_line("Error: " + issue)
	if result.ok:
		_line("Validated %d spatial nodes." % result.scene.nodes.size())
	return result.ok


func _validate() -> void:
	var root := EditorInterface.get_edited_scene_root() as Node3D
	if root == null:
		_show_checks(0, ["Open a scene with a Node3D root."], [])
		return
	var result := Exporter.build_scene(root)
	var errors: PackedStringArray = result.errors
	var warnings: PackedStringArray = result.warnings
	var issue := _host_issue()
	if not issue.is_empty():
		errors.append(issue)
	var sdk := _android_sdk()
	if sdk.is_empty() or not FileAccess.file_exists(sdk.path_join("platforms/android-36/android.jar")):
		errors.append("Install Android SDK platform 36 and set its path in Editor Settings → Export → Android.")
	if _java_home().is_empty():
		warnings.append("Gradle will look for JDK 17 on PATH.")
	if _include_runtime.button_pressed:
		issue = _runtime_issue(root)
		if not issue.is_empty():
			errors.append(issue)
	_show_checks(result.scene.get("nodes", []).size(), errors, warnings)


func _show_checks(count: int, errors: PackedStringArray, warnings: PackedStringArray) -> void:
	var parts := PackedStringArray()
	if not errors.is_empty():
		parts.append("%d error" % errors.size() if errors.size() == 1 else "%d errors" % errors.size())
	if not warnings.is_empty():
		parts.append("%d warning" % warnings.size() if warnings.size() == 1 else "%d warnings" % warnings.size())
	var summary := "Passed" if parts.is_empty() else " · ".join(parts)
	_validation.title = "Scene Checks · " + summary
	_validation_items.clear()
	if errors.is_empty():
		_validation_items.add_text("%d spatial nodes ready to export.\n" % count)
	for issue in errors:
		_add_check("Error", issue, "error_color")
	for issue in warnings:
		_add_check("Warning", issue, "warning_color")
	_validation_items.show()
	_validation.folded = false


func _add_check(heading: String, issue: String, color: String) -> void:
	var root := EditorInterface.get_edited_scene_root()
	var path := issue.get_slice(": ", 0)
	_validation_items.push_color(EditorInterface.get_editor_theme().get_color(color, "Editor"))
	_validation_items.add_text(heading + " · ")
	_validation_items.pop()
	if root and path != issue and root.has_node(NodePath(path)):
		_validation_items.push_meta(path)
		_validation_items.add_text(path)
		_validation_items.pop()
		issue = issue.substr(path.length())
	_validation_items.add_text(issue + "\n")


func _inspect_check(path: Variant) -> void:
	var root := EditorInterface.get_edited_scene_root()
	if root:
		var node := root.get_node_or_null(NodePath(str(path)))
		if node:
			_focus_node(node)


func clear_scene_check() -> void:
	_validation.title = "Scene Checks"
	_validation_items.hide()


func _host_issue() -> String:
	for path in ["app/src/main/java/dev/godot/picospatial/SpatialApplication.kt", "app/build.gradle",
			"gradle/wrapper/gradle-wrapper.jar", "gradlew.bat" if OS.has_feature("windows") else "gradlew"]:
		if not FileAccess.file_exists(HOST.path_join(path)):
			return "Android build requires the PICO Spatial host at res://native. Missing %s." % path
	return ""


func _runtime_issue(root: Node3D) -> String:
	if not root.scene_file_path.begins_with("res://"):
		return "Save the scene inside this Godot project before building with the GDScript runtime."
	if SpatialInspector.find_bridge(root) == null:
		return "Select the scene root and click Add Runtime Bridge in the PICO Spatial Inspector."
	var presets := ConfigFile.new()
	if presets.load("res://export_presets.cfg") == OK:
		for section in presets.get_sections():
			if presets.get_value(section, "name", "") == RUNTIME_PRESET and presets.get_value(section, "platform", "") == "Android":
				return ""
	return "Add the Android export preset “%s” from the plugin's export_presets.cfg to this project." % RUNTIME_PRESET


func _play_to_pico() -> void:
	_build(true, true)


func _build(deploy: bool, preview := false) -> void:
	if not _process_info.is_empty() or not _preview_serial.is_empty():
		return
	_log.clear()
	_set_label(_notice, "")
	var root := EditorInterface.get_edited_scene_root() as Node3D
	if root == null:
		_show_failure("Open a scene with a Node3D root.")
		return
	var issue := _host_issue()
	if not issue.is_empty():
		_show_failure(issue)
		return
	var serial := _selected_device()
	if deploy and serial.is_empty():
		_show_failure("Refresh Devices and choose an authorized device.")
		return
	var runtime := _include_runtime.button_pressed and not preview
	if runtime:
		issue = _runtime_issue(root)
		if not issue.is_empty():
			_show_failure(issue)
			return
		var error := EditorInterface.save_scene()
		if error != OK:
			_show_failure("Could not save the active runtime scene (%s)." % error_string(error))
			return
	var scene_dir := ProjectSettings.globalize_path(OUTPUT)
	var seed := Exporter.export_scene(root, scene_dir.path_join("scene.json"))
	if not _report_scene(seed):
		_show_checks(seed.scene.get("nodes", []).size(), seed.errors, seed.warnings)
		_show_failure("Resolve the scene errors before starting.")
		return
	if preview and not _start_preview(root, seed.scene.window, serial):
		return
	_line("Exported to " + scene_dir)
	var host_dir := ProjectSettings.globalize_path(HOST)
	var gradle_args := PackedStringArray(["-p", host_dir, ":app:assembleDebug", "--console=plain",
			"-PspatialSceneDir=" + scene_dir])
	if runtime:
		var pack := scene_dir.path_join("runtime.pck")
		if FileAccess.file_exists(pack) and DirAccess.remove_absolute(pack) != OK:
			_show_failure("Could not replace the previous runtime pack: " + pack)
			return
		_enqueue("Exporting runtime pack", OS.get_executable_path(), ["--headless", "--path",
				ProjectSettings.globalize_path("res://"), "--export-pack", RUNTIME_PRESET, pack,
				"--", "--pico-main-scene", "res://Generated/Runtime.tscn"], pack)
		_steps.back()["check_export"] = true
		gradle_args.append("-PspatialRuntimePack=" + pack)
	_enqueue_gradle(host_dir, gradle_args)
	_success_message = "Built " + ProjectSettings.globalize_path(APK)
	if deploy:
		var adb := _adb()
		_enqueue("Installing on " + serial, adb, ["-s", serial, "install", "-r", ProjectSettings.globalize_path(APK)])
		var launch := PackedStringArray(["-s", serial, "shell", "am", "start", "-W"])
		if preview:
			_enqueue("Connecting the preview tunnel", adb, ["-s", serial, "reverse", "--no-rebind",
					"tcp:%d" % LivePreview.DEVICE_PORT, "tcp:%d" % _preview_port])
			_steps.back()["create_reverse"] = true
			launch.append("-S")
		launch.append_array(["-n", ACTIVITY])
		if preview:
			launch.append_array(["--es", "pico_live_preview_token", _live.token])
		_enqueue("Launching on " + serial, adb, launch)
		_steps.back()["check_launch"] = true
		_success_message = "" if preview else "App launched on " + serial
	_next_step()


func _start_preview(root: Node3D, window: Dictionary, serial: String) -> bool:
	_live = LivePreview.new()
	var error := _live.start(root, window)
	if error != OK:
		_show_failure("Could not start the preview connection (%s)." % error_string(error))
		_live = null
		return false
	_preview_failure = ""
	_preview_serial = serial
	_preview_port = _live.port
	_preview_root = weakref(root)
	_live.message.connect(_line)
	_live.status_changed.connect(_on_preview_status)
	_live.device_event.connect(_on_preview_event)
	_live.failed.connect(_on_preview_failure)
	return true


func _on_preview_status(state: LivePreview.State, detail: String) -> void:
	_set_label(_preview_state, "Connected", "success_color")
	_restart.visible = state == LivePreview.State.RESTART_REQUIRED
	_restart.disabled = _stopping or not _process_info.is_empty()
	match state:
		LivePreview.State.CONNECTED:
			_set_label(_sync_state, "Waiting for scene")
		LivePreview.State.SENDING:
			_set_label(_sync_state, "Syncing…", "accent_color")
		LivePreview.State.APPLIED:
			_set_label(_sync_state, "In sync", "success_color")
		LivePreview.State.BLOCKED, LivePreview.State.RESTART_REQUIRED:
			var status := "Previous scene" if _live.applied_revision > 0 else "Not synced"
			_set_label(_sync_state, status, "warning_color")
	_set_label(_detail, detail)
	if not _interaction_id.is_empty():
		_interaction.disabled = _live.get_applied_node(_interaction_id) == null


func _on_preview_event(event: Dictionary) -> void:
	var now := Time.get_ticks_msec()
	if event.kind != "drag" or now - _last_drag_log >= 200:
		var detail := " " + str(event.delta) if event.has("delta") else ""
		_line("Device %s · %s%s (revision %d)" % [event.kind, str(event.id), detail, int(event.revision)])
		if event.kind == "drag":
			_last_drag_log = now
		_show_interaction(event)
	preview_event.emit(event)


func _show_interaction(event: Dictionary) -> void:
	_interaction_id = event.id if event.id is String else ""
	var node := _live.get_applied_node(_interaction_id)
	var captions := {"tap": "Tapped", "drag": "Dragged", "selection": "Selected"}
	var target := String(node.name) if node else _interaction_id
	_interaction.text = "Selection cleared" if target.is_empty() else "%s · %s" % [captions[event.kind], target]
	_interaction.tooltip_text = "Locate %s in the scene tree" % _interaction_id if node else ""
	_interaction.disabled = node == null
	_interaction.show()


func _inspect_interaction() -> void:
	var node := _live.get_applied_node(_interaction_id) if _live else null
	if node == null:
		_interaction.disabled = true
		return
	_focus_node(node)


func _focus_node(node: Node) -> void:
	EditorInterface.get_selection().clear()
	EditorInterface.get_selection().add_node(node)
	EditorInterface.edit_node(node)


func _on_preview_failure(reason: String) -> void:
	_preview_failure = reason
	_show_failure(reason)
	_stop_preview()


func _restart_preview() -> void:
	if not _live or _stopping or not _restart.visible:
		return
	_restart_requested = true
	_stop_preview()


func _stop_preview() -> void:
	if _preview_serial.is_empty() or _stopping:
		return
	_stopping = true
	_stop.disabled = true
	_restart.hide()
	_interaction.hide()
	_interaction_id = ""
	_set_label(_preview_state, "Stopping…")
	_set_label(_sync_state, "—")
	_set_label(_detail, "")
	_live.stop()
	_live = null
	_steps.clear()
	_success_message = ""
	# Let an in-flight ADB command complete so ownership of its reverse is known.
	if _process_info.is_empty():
		_clean_preview_reverse()


func _clean_preview_reverse() -> void:
	if _reverse_owned:
		_enqueue("Checking preview tunnel", _adb(), ["-s", _preview_serial, "reverse", "--list"])
		_steps.back()["inspect_reverse"] = true
	_next_step()


func _owns_listed_reverse(listing: String) -> bool:
	var device_address := "tcp:%d" % LivePreview.DEVICE_PORT
	var host_address := "tcp:%d" % _preview_port
	for line in listing.split("\n", false):
		var parts := line.strip_edges().replace("\t", " ").split(" ", false)
		if parts.size() >= 2 and parts[-2] == device_address and parts[-1] == host_address:
			return true
	return false


func _clear_preview() -> void:
	_preview_root = null
	_preview_serial = ""
	_preview_port = 0
	_reverse_owned = false
	_stopping = false
	_restart_requested = false


func _enqueue_gradle(host_dir: String, args: PackedStringArray) -> void:
	var env := {}
	var sdk := _android_sdk()
	if not sdk.is_empty():
		env["ANDROID_HOME"] = sdk
	var jdk := _java_home()
	if not jdk.is_empty():
		env["JAVA_HOME"] = jdk
	if OS.has_feature("windows"):
		var command := ""
		for key in env:
			command += "$env:%s = %s\n" % [key, _ps_literal(env[key])]
		command += "& " + _ps_literal(host_dir.path_join("gradlew.bat"))
		for arg in args:
			command += " " + _ps_literal(arg)
		command += "\nexit $LASTEXITCODE"
		# Keep project paths and argument boundaries intact through Windows PowerShell.
		var encoded := Marshalls.raw_to_base64(command.to_utf16_buffer())
		_enqueue("Building debug APK", "powershell.exe", ["-NoProfile", "-NonInteractive", "-EncodedCommand", encoded], APK)
	else:
		var shell_args := PackedStringArray()
		for key in env:
			shell_args.append("%s=%s" % [key, env[key]])
		shell_args.append_array(["sh", host_dir.path_join("gradlew")])
		shell_args.append_array(args)
		_enqueue("Building debug APK", "/usr/bin/env", shell_args, APK)


func _ps_literal(value: String) -> String:
	return "'" + value.replace("'", "''") + "'"


func _android_sdk() -> String:
	for key in ["ANDROID_HOME", "ANDROID_SDK_ROOT"]:
		var path := OS.get_environment(key)
		if not path.is_empty():
			return path
	return _editor_path("export/android/android_sdk_path")


func _java_home() -> String:
	var path := OS.get_environment("JAVA_HOME")
	return _editor_path("export/android/java_sdk_path") if path.is_empty() else path


func _editor_path(key: String) -> String:
	var settings := EditorInterface.get_editor_settings()
	return str(settings.get_setting(key)) if settings.has_setting(key) else ""


func _adb() -> String:
	var name := "adb.exe" if OS.has_feature("windows") else "adb"
	var path := _android_sdk().path_join("platform-tools").path_join(name)
	return path if FileAccess.file_exists(path) else name


func _refresh_devices() -> void:
	if not _process_info.is_empty() or not _preview_serial.is_empty():
		return
	_log.clear()
	_success_message = ""
	_set_label(_device_state, "Checking…", "accent_color")
	_set_label(_device_detail, "")
	_enqueue("Refreshing ADB devices", _adb(), ["devices", "-l"])
	_steps.back()["discover"] = true
	_next_step()


func _set_devices(output: String) -> void:
	var previous := _selected_device()
	var unauthorized := false
	var offline := false
	_devices.clear()
	for line in output.split("\n", false):
		var fields := line.strip_edges().replace("\t", " ").split(" ", false)
		if fields.size() < 2:
			continue
		unauthorized = unauthorized or fields[1] == "unauthorized"
		offline = offline or fields[1] == "offline"
		if fields[1] != "device":
			continue
		var model := ""
		for field in fields:
			if field.begins_with("model:"):
				model = field.trim_prefix("model:").replace("_", " ")
		var caption := fields[0] if model.is_empty() else "%s (%s)" % [model, fields[0]]
		if fields[0].begins_with("emulator-"):
			caption = "PICO Emulator (%s)" % fields[0].trim_prefix("emulator-")
		_devices.add_item(caption)
		var index := _devices.item_count - 1
		_devices.set_item_metadata(index, fields[0])
		if fields[0] == previous:
			_devices.select(index)
	_device_problem = ""
	if _devices.item_count == 0:
		_devices.add_item("No device selected")
		if unauthorized:
			_device_problem = "Unauthorized"
		elif offline:
			_device_problem = "Device offline"
		else:
			_device_problem = "No device"
	_update_device_status()


func _update_device_status() -> void:
	if not _selected_device().is_empty():
		_set_label(_device_state, "ADB detected", "success_color")
		_set_label(_device_detail, "")
		_devices.tooltip_text = _selected_device()
	else:
		_set_label(_device_state, _device_problem, "warning_color")
		var hint := "Connect a headset or start PICO Emulator, then refresh."
		if _device_problem == "Unauthorized":
			hint = "Allow USB debugging in the headset, then refresh."
		elif _device_problem == "Device offline":
			hint = "Check the connection or wait for the device to boot, then refresh."
		_set_label(_device_detail, hint)
		_devices.tooltip_text = hint


func _selected_device() -> String:
	if _devices.selected < 0:
		return ""
	var serial: Variant = _devices.get_selected_metadata()
	return serial if serial is String else ""


func _enqueue(label: String, executable: String, args: PackedStringArray, artifact: String = "") -> void:
	_steps.append({"label": label, "executable": executable, "args": args, "artifact": artifact})


func _next_step() -> void:
	if _steps.is_empty():
		if _stopping:
			var scene := _preview_root.get_ref() as Node
			var restart := _restart_requested and scene == EditorInterface.get_edited_scene_root()
			_clear_preview()
			_show_preview_stopped()
			_set_busy(false)
			if restart:
				_play_to_pico.call_deferred()
			return
		if not _success_message.is_empty():
			_line(_success_message)
			_set_label(_notice, _success_message, "success_color")
		_set_busy(false)
		return
	_step = _steps.pop_front()
	_line(_step.label + "…")
	if not _preview_serial.is_empty() and not _stopping:
		_set_label(_preview_state, "Starting…", "accent_color")
		_set_label(_sync_state, "—")
		_set_label(_detail, _step.label + "…")
	elif not _step.get("discover", false) and not _stopping:
		_set_label(_notice, _step.label + "…")
	_stdout.clear()
	_stderr.clear()
	_stdout_position = 0
	_stderr_position = 0
	# Windows nonblocking pipes can discard a quick child's stdout even at exit.
	# Use normal pipes and read only bytes reported ready while the child runs.
	_process_info = OS.execute_with_pipe(_step.executable, _step.args, true)
	if _process_info.is_empty():
		_failed("Could not start %s. Check its installation and PATH." % _step.executable)
		return
	_set_busy(true)


func _process(_delta: float) -> void:
	if _live:
		if _preview_root.get_ref() != EditorInterface.get_edited_scene_root():
			_on_preview_failure("Active scene changed. Start a new preview for this scene.")
		else:
			_live.poll()
	if _process_info.is_empty():
		return
	if OS.is_process_running(_process_info.pid):
		_read_pipes(false)
		return
	var exit_code := OS.get_process_exit_code(_process_info.pid)
	# A process may finish between the first read and the status check.
	while _read_pipes(true):
		pass
	_process_info.clear()
	_print_output(_stdout, _stdout_position, true)
	_print_output(_stderr, _stderr_position, true)
	if _step.get("create_reverse", false) and exit_code == 0:
		_reverse_owned = true
	if _stopping and not (_step.has("inspect_reverse") or _step.has("remove_reverse")):
		_clean_preview_reverse()
		return
	if exit_code != 0:
		_failed("%s failed (exit %d)." % [_step.label, exit_code])
		return
	if _step.get("check_export", false):
		var output := _stdout.get_string_from_utf8() + _stderr.get_string_from_utf8()
		if output.contains("SCRIPT ERROR:") or output.contains("ERROR:"):
			_failed("Godot reported a runtime export error. See the process output above.")
			return
	if not _step.artifact.is_empty() and not FileAccess.file_exists(_step.artifact):
		_failed("Expected output is missing: " + _step.artifact)
		return
	if _step.get("check_launch", false) and not _stdout.get_string_from_utf8().contains("Status: ok"):
		_failed("Android did not confirm the activity launch.")
		return
	if _step.get("check_launch", false) and _live:
		if not _live.is_device_connected():
			_set_label(_detail, "Waiting for the preview app to connect…")
		_live.wait_for_device()
	if _step.get("inspect_reverse", false) and _owns_listed_reverse(_stdout.get_string_from_utf8()):
		_enqueue("Removing preview tunnel", _adb(), ["-s", _preview_serial, "reverse", "--remove",
				"tcp:%d" % LivePreview.DEVICE_PORT])
		_steps.back()["remove_reverse"] = true
	if _step.get("discover", false):
		_set_devices(_stdout.get_string_from_utf8())
		if _selected_device().is_empty():
			_line("Connect a device, authorize USB debugging, then refresh.")
	_next_step()


func _read_pipes(finished: bool) -> bool:
	var out := _read_output(_process_info.stdio, finished)
	var err := _read_output(_process_info.stderr, finished)
	if not out.is_empty():
		_stdout.append_array(out)
		_stdout_position = _print_output(_stdout, _stdout_position)
	if not err.is_empty():
		_stderr.append_array(err)
		_stderr_position = _print_output(_stderr, _stderr_position)
	return not out.is_empty() or not err.is_empty()


static func _read_output(pipe: FileAccess, finished: bool) -> PackedByteArray:
	var count := 32768 if finished else mini(pipe.get_length(), 32768)
	return pipe.get_buffer(count) if count > 0 else PackedByteArray()


func _print_output(bytes: PackedByteArray, position: int, finished := false) -> int:
	# Print complete lines so a UTF-8 character may span two pipe reads.
	var end := bytes.size() if finished else bytes.rfind(10) + 1
	if end > position:
		var chunk := bytes.slice(position, end).get_string_from_utf8().replace("\r", "")
		_log.add_text(_terminal_colors.sub(chunk, "", true))
		if finished and not chunk.ends_with("\n"):
			_log.add_text("\n")
	return maxi(position, end)


func _failed(reason: String) -> void:
	_show_failure(reason)
	if _step.get("discover", false):
		_set_devices("")
		_set_label(_device_state, "ADB unavailable", "error_color")
		_set_label(_device_detail, "Check Android SDK Platform-Tools in Editor Settings.")
	_steps.clear()
	if _stopping:
		_clear_preview()
		_show_preview_stopped()
	elif _live:
		_preview_failure = reason
		_stop_preview()
		return
	_set_busy(false)


func _show_preview_stopped() -> void:
	_idle_preview()
	if _preview_failure.is_empty():
		_line("Preview stopped.")
	else:
		_set_label(_preview_state, "Ended with error", "error_color")


func _set_busy(busy: bool) -> void:
	var preview_active := not _preview_serial.is_empty()
	var locked := busy or preview_active
	for button in _buttons:
		button.disabled = locked
	_validate_button.disabled = false
	_include_runtime.disabled = locked
	_devices.disabled = locked or _selected_device().is_empty()
	_deploy.disabled = _devices.disabled
	_play.disabled = _devices.disabled
	_play.visible = not preview_active
	_stop.disabled = not preview_active or _stopping
	_stop.visible = preview_active
	_restart.disabled = busy or _stopping
	set_process(locked)


func stop_workflow() -> void:
	_steps.clear()
	if _live:
		_live.stop()
		_live = null
	var creating_reverse := _step.has("create_reverse") and not _process_info.is_empty()
	if not _process_info.is_empty() and OS.is_process_running(_process_info.pid):
		OS.kill(_process_info.pid)
	_process_info.clear()
	if (_reverse_owned or creating_reverse) and not _preview_serial.is_empty():
		# The dock can no longer process frames. Bound teardown even if ADB hangs.
		var listing := _adb_on_exit(["-s", _preview_serial, "reverse", "--list"])
		if _owns_listed_reverse(listing):
			_adb_on_exit(["-s", _preview_serial, "reverse", "--remove", "tcp:%d" % LivePreview.DEVICE_PORT])
	_clear_preview()
	set_process(false)


func _adb_on_exit(args: PackedStringArray) -> String:
	var command := OS.execute_with_pipe(_adb(), args, true)
	if command.is_empty():
		return ""
	var output := PackedByteArray()
	var deadline := Time.get_ticks_msec() + 1500
	while OS.is_process_running(command.pid) and Time.get_ticks_msec() < deadline:
		output.append_array(_read_output(command.stdio, false))
		_read_output(command.stderr, false)
		OS.delay_msec(5)
	if OS.is_process_running(command.pid):
		OS.kill(command.pid)
		return ""
	output.append_array(command.stdio.get_buffer(65536))
	return output.get_string_from_utf8() if OS.get_process_exit_code(command.pid) == 0 else ""
