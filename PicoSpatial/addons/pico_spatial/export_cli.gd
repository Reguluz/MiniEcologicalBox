extends SceneTree
## godot --headless --path <project> --script res://addons/pico_spatial/export_cli.gd
##   -- res://path/to/scene.tscn <destination>/scene.json

const Exporter = preload("scene_exporter.gd")


func _initialize() -> void:
	var args := OS.get_cmdline_user_args()
	if args.size() != 2:
		printerr("Usage: --script res://addons/pico_spatial/export_cli.gd -- <scene.tscn> <scene.json>")
		quit(2)
		return
	var packed := ResourceLoader.load(args[0], "PackedScene") as PackedScene
	if packed == null:
		printerr("Could not load scene: ", args[0])
		quit(1)
		return
	var scene := packed.instantiate()
	if not scene is Node3D:
		printerr("Expected a scene with a Node3D root: ", args[0])
		if scene != null:
			scene.free()
		quit(1)
		return
	# Keep the scene detached so gameplay _ready() methods never run.
	var result := Exporter.export_scene(scene, args[1])
	scene.free()
	for issue in result.warnings:
		printerr("Warning: ", issue)
	for issue in result.errors:
		printerr("Error: ", issue)
	if result.ok:
		print("Exported %d nodes to %s" % [result.scene.nodes.size(), args[1]])
	quit(0 if result.ok else 1)
