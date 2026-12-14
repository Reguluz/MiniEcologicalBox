@tool
extends EditorInspectorPlugin

const Exporter = preload("scene_exporter.gd")
const Runtime = preload("pico_spatial_runtime.gd")

var _history: EditorUndoRedoManager


func _init(history: EditorUndoRedoManager) -> void:
	_history = history


func _can_handle(object: Object) -> bool:
	var root := EditorInterface.get_edited_scene_root()
	return root is Node3D and object is Node and (object == root or root.is_ancestor_of(object))


func _parse_begin(object: Object) -> void:
	var node := object as Node
	var root := EditorInterface.get_edited_scene_root()
	var section := FoldableContainer.new()
	section.title = "PICO Spatial"
	var fields := VBoxContainer.new()
	section.add_child(fields)
	add_custom_control(section)
	var readers := {}
	if node == root:
		readers.pico_window_title = _text_field(fields, "Window Title", node, &"pico_window_title", root.name)
		readers.pico_window_mode = _choice(fields, "Window Mode", ["Volumetric", "Planar"], [null, "planar"],
				node.get_meta("pico_window_mode", "volumetric"))
		var current: Variant = node.get_meta("pico_window_size_m", Exporter.DEFAULT_SIZE)
		var size: Vector3 = current if current is Vector3 else Exporter.DEFAULT_SIZE
		_label(fields, "Window Size (meters)")
		var axes := HBoxContainer.new()
		fields.add_child(axes)
		var dimensions: Array[SpinBox] = []
		for i in 3:
			var axis := SpinBox.new()
			axis.prefix = ["X", "Y", "Z"][i]
			axis.min_value = 0.000001
			axis.allow_greater = true
			axis.step = 0.000001
			axis.custom_arrow_step = 0.05
			axis.value = size[i]
			axis.size_flags_horizontal = Control.SIZE_EXPAND_FILL
			axes.add_child(axis)
			dimensions.append(axis)
		readers.pico_window_size_m = func() -> Vector3:
			return Vector3(dimensions[0].value, dimensions[1].value, dimensions[2].value)
	if node is Node3D:
		readers.pico_id = _text_field(fields, "Entity ID", node, &"pico_id", String(root.get_path_to(node)))
		readers.pico_selectable = _interaction_field(fields, "Selectable", node, &"pico_selectable")
		readers.pico_draggable = _interaction_field(fields, "Draggable", node, &"pico_draggable")
	readers.pico_ignore = _toggle(fields, "Exclude Subtree", node, &"pico_ignore")
	var initial := {}
	for key in readers:
		initial[key] = readers[key].call()
	var apply := Button.new()
	apply.text = "Apply Spatial Settings"
	apply.pressed.connect(_apply.bind(node, readers, initial))
	fields.add_child(apply)
	if node == root:
		var bridge := Button.new()
		bridge.text = "Add Runtime Bridge" if find_bridge(root) == null else "Select Runtime Bridge"
		bridge.pressed.connect(_add_bridge.bind(root))
		fields.add_child(bridge)


func _label(parent: Container, caption: String) -> void:
	var label := Label.new()
	label.text = caption
	parent.add_child(label)


func _text_field(parent: Container, caption: String, node: Node, key: StringName, hint: String) -> Callable:
	_label(parent, caption)
	var field := LineEdit.new()
	field.placeholder_text = hint
	field.text = str(node.get_meta(key, ""))
	parent.add_child(field)
	return func() -> Variant:
		return null if field.text.strip_edges().is_empty() else field.text


func _choice(parent: Container, caption: String, labels: Array, values: Array, current: Variant) -> Callable:
	var row := HBoxContainer.new()
	parent.add_child(row)
	_label(row, caption)
	var field := OptionButton.new()
	for item in labels:
		field.add_item(item)
	field.select(maxi(0, values.find(current)))
	field.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	row.add_child(field)
	return func() -> Variant: return values[field.selected]


func _interaction_field(parent: Container, caption: String, node: Node, key: StringName) -> Callable:
	var value: Variant = node.get_meta(key) if node.has_meta(key) else null
	return _choice(parent, caption, ["Inherit", "On", "Off"], [null, true, false], value)


func _toggle(parent: Container, caption: String, node: Node, key: StringName) -> Callable:
	var field := CheckBox.new()
	field.text = caption
	field.button_pressed = node.get_meta(key, false) == true
	parent.add_child(field)
	return func() -> bool: return field.button_pressed


func _apply(node: Node, readers: Dictionary, initial: Dictionary) -> void:
	var changes := {}
	for key in readers:
		var value: Variant = readers[key].call()
		if value != initial[key]:
			changes[key] = value
	if changes.is_empty():
		return
	_history.create_action("Edit PICO Spatial Settings", UndoRedo.MERGE_DISABLE, node)
	for key in changes:
		var old: Variant = node.get_meta(key) if node.has_meta(key) else null
		_history.add_do_method(node, "set_meta", key, changes[key])
		_history.add_undo_method(node, "set_meta", key, old)
	_history.add_do_method(node, "notify_property_list_changed")
	_history.add_undo_method(node, "notify_property_list_changed")
	if changes.has("pico_window_size_m") or changes.has("pico_window_mode"):
		_history.add_do_method(node, "update_gizmos")
		_history.add_undo_method(node, "update_gizmos")
	_history.commit_action()


static func find_bridge(root: Node) -> Node:
	for child in root.get_children():
		var script := child.get_script() as Script
		while script != null:
			if script == Runtime:
				return child
			script = script.get_base_script()
	return null


func _add_bridge(root: Node) -> void:
	var bridge := find_bridge(root)
	if bridge == null:
		bridge = Node.new()
		bridge.name = "PicoSpatialRuntime"
		bridge.set_script(Runtime)
		bridge.set_meta("pico_ignore", true)
		_history.create_action("Add PICO Spatial Runtime Bridge", UndoRedo.MERGE_DISABLE, root)
		_history.add_do_method(root, "add_child", bridge, true)
		_history.add_do_method(bridge, "set_owner", root)
		_history.add_do_reference(bridge)
		_history.add_undo_method(root, "remove_child", bridge)
		_history.commit_action()
	EditorInterface.get_selection().clear()
	EditorInterface.get_selection().add_node(bridge)
