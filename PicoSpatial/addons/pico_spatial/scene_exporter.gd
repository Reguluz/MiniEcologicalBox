@tool
extends RefCounted
## Portable PICO Spatial scene schema v1. Units are meters; axes match Godot.
## build_scene() returns {ok, errors, warnings, scene, assets}; assets maps each
## relative GLB path to its PackedByteArray. node_instances maps IDs to editor nodes.
## export_scene() also writes the files.
## Set the window using options.title, options.size_m (Vector3) and options.mode,
## or the corresponding pico_window_* root metadata. Node metadata: pico_id,
## pico_selectable, pico_draggable, and pico_ignore (skips the subtree).

const DEFAULT_SIZE := Vector3(1.2, 0.8, 0.6)
const SpatialTransform = preload("spatial_transform.gd")

var _nodes: Array[Dictionary] = []
var _node_instances := {}
var _assets := {}
var _glb_by_resources := {}
var _errors := PackedStringArray()
var _warnings := PackedStringArray()
var _default_material := StandardMaterial3D.new()


static func build_scene(root: Node3D, options: Dictionary = {}) -> Dictionary:
	var builder = new()
	return builder._build(root, options)


static func export_scene(root: Node3D, output_path: String, options: Dictionary = {}) -> Dictionary:
	var result := build_scene(root, options)
	if not result.ok:
		return result
	var path := ProjectSettings.globalize_path(output_path)
	if output_path.strip_edges().is_empty() or output_path.get_extension().to_lower() != "json":
		result.errors.append("Choose an output file ending in .json.")
		result.ok = false
		return result
	# Resolve relative filesystem paths against the process working directory.
	if not path.is_absolute_path():
		var cwd := DirAccess.open(".")
		path = cwd.get_current_dir().path_join(path)
	for relative_path: String in result.assets:
		var asset_path := path.get_base_dir().path_join(relative_path)
		var bytes: PackedByteArray = result.assets[relative_path]
		if FileAccess.file_exists(asset_path) and FileAccess.get_sha256(asset_path) == asset_path.get_file().get_basename():
			continue
		var issue := _write_file(asset_path, bytes)
		if not issue.is_empty():
			result.errors.append(issue)
			result.ok = false
			return result
	# Publish the manifest last. A failed export leaves the previous scene usable.
	var manifest := JSON.stringify(result.scene, "\t", false, true) + "\n"
	var issue := _write_file(path, manifest.to_utf8_buffer())
	if not issue.is_empty():
		result.errors.append(issue)
		result.ok = false
	return result


static func _write_file(path: String, bytes: PackedByteArray) -> String:
	var err := DirAccess.make_dir_recursive_absolute(path.get_base_dir())
	if err != OK:
		return "Cannot create directory for %s (%s)." % [path, error_string(err)]
	var temp_path := path + "." + ResourceUID.id_to_text(ResourceUID.create_id()).trim_prefix("uid://") + ".tmp"
	var file := FileAccess.open(temp_path, FileAccess.WRITE)
	if file == null:
		return "Cannot open %s (%s)." % [temp_path, error_string(FileAccess.get_open_error())]
	var written := file.store_buffer(bytes)
	file.flush()
	err = file.get_error()
	file.close()
	if not written or err != OK:
		DirAccess.remove_absolute(temp_path)
		return "Failed to write %s." % path
	err = DirAccess.rename_absolute(temp_path, path)
	if err != OK:
		DirAccess.remove_absolute(temp_path)
		return "Cannot replace %s (%s)." % [path, error_string(err)]
	return ""


func _build(root: Node3D, options: Dictionary) -> Dictionary:
	var scene := {}
	if root == null:
		_errors.append("A Node3D scene root is required.")
	else:
		var title: Variant = options.get("title", root.get_meta("pico_window_title", String(root.name)))
		var size_m: Variant = options.get("size_m", root.get_meta("pico_window_size_m", DEFAULT_SIZE))
		var mode: Variant = options.get("mode", root.get_meta("pico_window_mode", "volumetric"))
		if not title is String or title.strip_edges().is_empty():
			_errors.append("Window title must be a nonempty String.")
		if not size_m is Vector3 or not SpatialTransform.positive(size_m):
			_errors.append("Window size_m must be a finite, positive Vector3 in meters.")
		if mode not in ["volumetric", "planar"]:
			_errors.append("Window mode must be 'volumetric' or 'planar'.")
		if _errors.is_empty():
			_visit(root, root, null, true)
			if _nodes.is_empty():
				_errors.append("The scene contains no exported Node3D nodes.")
			scene = {"schema_version": 1, "window": {"title": title, "mode": mode,
				"size_m": SpatialTransform.array3(size_m)}, "nodes": _nodes}
			if root.scene_file_path.begins_with("res://"):
				scene["runtime_scene"] = root.scene_file_path
	return {"ok": _errors.is_empty(), "errors": _errors, "warnings": _warnings,
			"scene": scene, "assets": _assets, "node_instances": _node_instances}


func _visit(node: Node, root: Node3D, parent_id: Variant, parent_visible: bool) -> void:
	var path := String(root.get_path_to(node))
	var ignore: Variant = node.get_meta("pico_ignore", false)
	if not ignore is bool:
		_errors.append("%s: pico_ignore must be a bool." % path)
		return
	if ignore:
		return

	if node.get_script() != null:
		_warnings.append("%s: Godot scripts require a runtime PCK." % path)
	var child_parent: Variant = null
	var child_visible := true
	if node is Node3D:
		var spatial := node as Node3D
		child_visible = parent_visible and spatial.visible
		var id: Variant = node.get_meta("pico_id", path)
		if not id is String or id.strip_edges().is_empty() or _node_instances.has(id):
			_errors.append("%s: pico_id must be a unique, nonempty String (got %s)." % [path, str(id)])
			return
		_node_instances[id] = node.get_instance_id()
		child_parent = id
		var record := {"id": id, "parent_id": null if spatial.top_level else parent_id,
			"transform": _transform(spatial.transform, path)}
		if not child_visible:
			record["visible"] = false
		_add_flag(node, path, "selectable", record)
		_add_flag(node, path, "draggable", record)
		if node.has_meta("pico_hit_size"):
			var size: Vector3 = node.get_meta("pico_hit_size")
			var centre: Vector3 = node.get_meta("pico_hit_center", Vector3.ZERO)
			if size.is_finite() and SpatialTransform.positive(size) and centre.is_finite():
				record["hit_box"] = {"size_m": SpatialTransform.array3(size), "center_m": SpatialTransform.array3(centre)}
			else:
				_errors.append("%s: invalid spatial hit box." % path)
		if node is MeshInstance3D:
			var geometry := _geometry(node, path)
			if not geometry.is_empty():
				record["mesh"] = geometry
		elif node.get_class() not in ["Node3D", "Marker3D"]:
			_warnings.append("%s: %s exports its transform only." % [path, node.get_class()])
		_nodes.append(record)
	else:
		# Godot breaks 3D transform and visibility inheritance at a plain Node.
		_warnings.append("%s: %s is omitted. Its direct 3D children start new transform roots." % [path, node.get_class()])
	for child in node.get_children():
		_visit(child, root, child_parent, child_visible)


func _add_flag(node: Node, path: String, key: String, record: Dictionary) -> void:
	var meta := "pico_" + key
	if not node.has_meta(meta):
		return
	var value: Variant = node.get_meta(meta)
	if value is bool:
		record[key] = value
	else:
		_errors.append("%s: %s must be a bool." % [path, meta])


func _transform(pose: Transform3D, path: String) -> Dictionary:
	var result := SpatialTransform.encode(pose)
	if result.has("error"):
		_errors.append("%s: %s" % [path, result.error])
		return {}
	return result


func _geometry(instance: MeshInstance3D, path: String) -> Dictionary:
	var mesh := instance.mesh
	if mesh == null:
		_warnings.append("%s: mesh is empty." % path)
		return {}
	if instance.material_overlay != null:
		_warnings.append("%s: the material overlay is omitted." % path)
	if instance.skin != null or instance.get_blend_shape_count() > 0:
		_errors.append("%s: skinned and blend-shape meshes require deformation support." % path)
		return {}
	if mesh is BoxMesh and not mesh.flip_faces:
		var material := instance.get_active_material(0)
		if material == null or (material is StandardMaterial3D and _simple_material(material)):
			var color: Color = material.albedo_color if material != null else Color.WHITE
			if not SpatialTransform.positive(mesh.size):
				_errors.append("%s: box dimensions must be finite and positive." % path)
				return {}
			if not Vector4(color.r, color.g, color.b, color.a).is_finite() or color != color.clamp():
				_errors.append("%s: box color channels must be finite and between 0 and 1." % path)
				return {}
			if material != null and material.transparency == BaseMaterial3D.TRANSPARENCY_DISABLED:
				color.a = 1.0
			return {"kind": "box", "size_m": SpatialTransform.array3(mesh.size), "color": [color.r, color.g, color.b, color.a]}
	return _glb(instance, path)


func _simple_material(material: StandardMaterial3D) -> bool:
	if material.transparency not in [BaseMaterial3D.TRANSPARENCY_DISABLED, BaseMaterial3D.TRANSPARENCY_ALPHA]:
		return false
	# Any additional material settings should go through the glTF conversion.
	for info: Dictionary in material.get_property_list():
		if not (int(info.usage) & PROPERTY_USAGE_STORAGE):
			continue
		var property: String = info.name
		if property in ["albedo_color", "transparency", "script"] or property.begins_with("resource_") or property.begins_with("metadata/"):
			continue
		if material.get(property) != _default_material.get(property):
			return false
	return true


func _glb(instance: MeshInstance3D, path: String) -> Dictionary:
	var mesh := instance.mesh
	if mesh.get_surface_count() == 0:
		_errors.append("%s: mesh has no surfaces." % path)
		return {}
	var materials: Array[Material] = []
	for index in mesh.get_surface_count():
		if mesh is ArrayMesh and mesh.surface_get_format(index) & (Mesh.ARRAY_FORMAT_BONES | Mesh.ARRAY_FORMAT_WEIGHTS):
			_errors.append("%s: surface %d uses skeletal weights." % [path, index])
			return {}
		var material := instance.get_active_material(index)
		if material != null and not material is BaseMaterial3D:
			_errors.append("%s: surface %d uses %s. Assign a StandardMaterial3D to export." % [path, index, material.get_class()])
			return {}
		if material != null and material.next_pass != null:
			_warnings.append("%s: surface %d additional material passes are omitted." % [path, index])
		materials.append(material)
	# Repeated instances of the same resources can reuse the encoded GLB.
	var resource_key := [mesh, materials]
	if _glb_by_resources.has(resource_key):
		return _glb_by_resources[resource_key]
	var proxy := MeshInstance3D.new()
	proxy.name = "Mesh"
	proxy.mesh = mesh
	for index in materials.size():
		proxy.set_surface_override_material(index, materials[index])
	var document := GLTFDocument.new()
	document.root_node_mode = GLTFDocument.ROOT_NODE_MODE_KEEP_ROOT
	var state := GLTFState.new()
	var err := document.append_from_scene(proxy, state)
	var bytes := PackedByteArray()
	if err == OK:
		bytes = document.generate_buffer(state)
	proxy.free()
	if bytes.size() < 20 or bytes.slice(0, 4).get_string_from_ascii() != "glTF" or state.json.get("meshes", []).is_empty():
		_errors.append("%s: Godot could not produce a glTF mesh (%s)." % [path, error_string(err)])
		return {}
	var hash_context := HashingContext.new()
	hash_context.start(HashingContext.HASH_SHA256)
	hash_context.update(bytes)
	var relative_path := "assets/%s.glb" % hash_context.finish().hex_encode()
	_assets[relative_path] = bytes
	var reference := {"kind": "glb", "path": relative_path}
	_glb_by_resources[resource_key] = reference
	return reference
