extends SceneTree
## Runs against the exported Android PCK and scene.json, with a desktop stand-in
## for the plugin's native singleton. No test code goes in the APK.

class Bridge extends Object:
	signal entity_tapped(id: String)
	signal entity_dragged(id: String, delta: PackedFloat32Array)
	var ready := false
	var states := {}

	func runtime_ready() -> void:
		ready = true

	func submit_transforms(payload: String) -> void:
		for update in JSON.parse_string(payload):
			states[update.id] = update


var bridge := Bridge.new()
var failed := false
const GRIP := "Tilt/Turntable/Grip"


func _initialize() -> void:
	Engine.register_singleton("PicoSpatialBridge", bridge)
	_run.call_deferred()


func _check(ok: bool, message: String) -> void:
	if not ok:
		failed = true
		push_error(message)


func _run() -> void:
	var manifest: Dictionary = JSON.parse_string(FileAccess.get_file_as_string(OS.get_cmdline_user_args()[0]))
	var entry: String = ProjectSettings.get_setting("application/run/main_scene")
	_check(entry == manifest.runtime_scene, "Runtime entry does not match spatial scene")
	var scene = load(entry).instantiate()
	root.add_child(scene)
	await process_frame
	await process_frame
	_check(bridge.ready, "Missing runtime_ready()")
	_check(bridge.states.size() == manifest.nodes.size(), "Wrong entity count")
	for entity in manifest.nodes:
		_check(bridge.states.has(entity.id), "Missing entity " + entity.id)
		_check(bridge.states[entity.id].visible == entity.get("visible", true), "Wrong visibility " + entity.id)
	bridge.entity_dragged.emit("Tilt/Turntable", PackedFloat32Array([0.11, 0.01, 0]))
	_check(scene.table.position.is_zero_approx() and scene.table.rotation.y > 0.1, "Drag should rotate in place")
	bridge.entity_tapped.emit(GRIP)
	bridge.entity_tapped.emit("Reset")
	await create_timer(0.6).timeout
	_check(scene.step == 0 and is_zero_approx(scene.table.rotation.y), "Reset must cancel the active stroke")
	bridge.entity_tapped.emit("Previous")
	_check(scene.scenario == 6, "Previous should wrap")
	bridge.entity_tapped.emit("Next")
	var visited := 0
	for i in 7:
		var count: int = [2, 2, 3, 2, 3, 0, 0][i]
		for j in count + 1:
			await process_frame
			var key := "Stage%02d_%02d" % [i + 1, j]
			_check(scene.scenario == i and scene.step == j, "Did not reach " + key)
			var visible := 0
			for id: String in bridge.states:
				if "/Stage" in id and bridge.states[id].visible:
					_check(id.get_file() == key, "Unexpected visible entity " + id)
					visible += 1
			_check(visible == 2, "Need one map and one matching label at " + key)
			_check(bridge.states[GRIP].visible == (j < count), "Wrong tool visibility at " + key)
			visited += 1
			if j == count:
				break
			if scene.guide.visible and j == 0:
				var delta: Vector3 = scene.destination.position - scene.grip.position
				var half := PackedFloat32Array([delta.x / 2, delta.y / 2, delta.z / 2])
				bridge.entity_dragged.emit(GRIP, half)
				_check(scene.step == j and not scene._motion, "Partial stroke completed too early")
				bridge.entity_dragged.emit(GRIP, half)
			else:
				bridge.entity_tapped.emit(GRIP)
			await create_timer(0.6).timeout
		bridge.entity_tapped.emit("Next")
	_check(scene.scenario == 0, "Next should wrap")
	if not failed:
		print("PICO_RUNTIME_PASS states=", visited, " entities=", bridge.states.size())
	scene.free()
	Engine.unregister_singleton("PicoSpatialBridge")
	bridge.free()
	quit(1 if failed else 0)
