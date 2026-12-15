class_name PicoSpatialRuntime
extends Node
## Add one child with this script to the root Node3D of a packaged spatial scene.

signal entity_tapped(node: Node3D)
signal entity_dragged(node: Node3D, delta: Vector3)

const SpatialTransform = preload("res://addons/pico_spatial/spatial_transform.gd")
const BRIDGE := "PicoSpatialBridge"
const MAX_BATCH_SIZE := 128

var _bridge: Object
var _nodes: Dictionary[String, Node3D] = {}
var _synced: Dictionary[String, Transform3D] = {}
var _visibility: Dictionary[String, bool] = {}
var _invalid: Dictionary[String, bool] = {}
var _animated: Array[String] = []
var _dirty := {}
var _track_changes := false


func _ready() -> void:
	set_process(false)
	if Engine.has_singleton(BRIDGE):
		_connect_bridge.call_deferred()


func _connect_bridge() -> void:
	var root := get_parent() as Node3D
	if root == null:
		push_error("PicoSpatialRuntime must be a child of the exported Node3D root.")
		return
	_bridge = Engine.get_singleton(BRIDGE)
	_track_changes = root.get_meta("pico_track_changes", false)
	_index(root, root)
	_bridge.connect("entity_tapped", _on_entity_tapped)
	_bridge.connect("entity_dragged", _on_entity_dragged)
	_bridge.call("runtime_ready")
	set_process(true)


func _index(root: Node3D, node: Node) -> void:
	if node.get_meta("pico_ignore", false):
		return
	if node is Node3D:
		var id := String(node.get_meta("pico_id", String(root.get_path_to(node))))
		_nodes[id] = node
		if _track_changes:
			_dirty[id] = true
			node.visibility_changed.connect(_mark_dirty.bind(id))
			if node.get_meta("pico_animated", false):
				_animated.append(id)
	for child in node.get_children():
		_index(root, child)


func _mark_dirty(id: String) -> void:
	_dirty[id] = true


func _process(_delta: float) -> void:
	# Static scenes can opt in to polling only animated transforms after the
	# initial sync. Visibility signals still propagate through hidden parents.
	var tracked: Dictionary = _nodes
	if _track_changes:
		for id in _animated:
			# Visibility signals queue the initial pose and the next reveal.
			# Hidden sliders and inactive surf strips need no transform polls.
			if _visibility.get(id, false):
				_dirty[id] = true
		tracked = _dirty
	var updates: Array[Dictionary] = []
	for id in tracked:
		var node := _nodes[id]
		if not is_instance_valid(node) or node.is_queued_for_deletion():
			continue
		var pose := node.transform
		var visible := node.is_visible_in_tree()
		if _synced.has(id) and pose.is_equal_approx(_synced[id]) and _visibility[id] == visible:
			continue
		var encoded := SpatialTransform.encode(pose)
		if encoded.has("error"):
			if not _invalid.has(id):
				push_warning("PICO Spatial '%s': %s" % [id, encoded.error])
				_invalid[id] = true
			continue
		_invalid.erase(id)
		encoded["id"] = id
		encoded["visible"] = visible
		updates.append(encoded)
		_synced[id] = pose
		_visibility[id] = visible
		if updates.size() == MAX_BATCH_SIZE:
			_bridge.call("submit_transforms", JSON.stringify(updates))
			updates.clear()
	if not updates.is_empty():
		_bridge.call("submit_transforms", JSON.stringify(updates))
	_dirty.clear()


func _on_entity_tapped(id: String) -> void:
	var node := _nodes.get(id) as Node3D
	if is_instance_valid(node) and not node.is_queued_for_deletion():
		entity_tapped.emit(node)


func _on_entity_dragged(id: String, components: PackedFloat32Array) -> void:
	var node := _nodes.get(id) as Node3D
	if is_instance_valid(node) and not node.is_queued_for_deletion() and components.size() == 3:
		var delta := Vector3(components[0], components[1], components[2])
		node.position += delta
		entity_dragged.emit(node, delta)
