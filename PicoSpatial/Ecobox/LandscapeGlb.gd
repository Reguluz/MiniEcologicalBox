extends RefCounted
## Minimal glTF 2.0 writer for the three opaque, vertex-painted triangle lists.
## The Android worker needs no RenderingServer, temporary scene or GPU readback.
const FLOAT32 := 5126
const UINT32 := 5125
const JSON_CHUNK := 0x4e4f534a
const BIN_CHUNK := 0x004e4942

var _views := []
var _accessors := []
var _binary := PackedByteArray()


static func encode(surfaces: Array) -> PackedByteArray:
	var writer = new()
	return writer._build(surfaces)


func _attribute(bytes: PackedByteArray, format: String, component: int, count: int) -> int:
	# Every stream consists of 32-bit components, already four-byte aligned.
	var index := _views.size()
	_views.append({"buffer": 0, "byteOffset": _binary.size(), "byteLength": bytes.size()})
	_accessors.append({"bufferView": index, "componentType": component, "count": count, "type": format})
	_binary.append_array(bytes)
	return index


func _build(surfaces: Array) -> PackedByteArray:
	var primitives := []
	# Ground and cutaway share identical shading. Reuse the same material
	# so glTF importers also keep COLOR_0 active on the first surface.
	var materials := [
		{"pbrMetallicRoughness": {"metallicFactor": 0.0, "roughnessFactor": 0.83}},
		{"pbrMetallicRoughness": {"metallicFactor": 0.0, "roughnessFactor": 0.89}},
	]
	for surface: Array in surfaces:
		var points: PackedVector3Array = surface[Mesh.ARRAY_VERTEX]
		var normals: PackedVector3Array = surface[Mesh.ARRAY_NORMAL]
		var colors: PackedColorArray = surface[Mesh.ARRAY_COLOR]
		var indices: PackedInt32Array = surface[Mesh.ARRAY_INDEX].duplicate()
		var count := points.size()
		if count == 0 or count != normals.size() or count != colors.size() or indices.is_empty():
			return PackedByteArray()
		var low := points[0]
		var high := low
		for point in points:
			low = low.min(point)
			high = high.max(point)
		var pos := _attribute(points.to_byte_array(), "VEC3", FLOAT32, count)
		_accessors[pos]["min"] = [low.x, low.y, low.z]
		_accessors[pos]["max"] = [high.x, high.y, high.z]
		var normal := _attribute(normals.to_byte_array(), "VEC3", FLOAT32, count)
		var color := _attribute(colors.to_byte_array(), "VEC4", FLOAT32, count)
		# Godot uses clockwise faces. Reversing the opaque list flips each
		# triangle for glTF without touching the cached Godot index buffer.
		indices.reverse()
		var triangles := _attribute(indices.to_byte_array(), "SCALAR", UINT32, indices.size())
		primitives.append({"attributes": {"POSITION": pos, "NORMAL": normal, "COLOR_0": color},
				"indices": triangles, "material": 1 if primitives.size() == 2 else 0, "mode": 4})
	var document := {
		"asset": {"version": "2.0"}, "scene": 0, "scenes": [{"nodes": [0]}],
		"nodes": [{"name": "Landscape", "mesh": 0}], "meshes": [{"primitives": primitives}],
		"materials": materials, "buffers": [{"byteLength": _binary.size()}],
		"bufferViews": _views, "accessors": _accessors,
	}
	var json := JSON.stringify(document, "", true, true).to_utf8_buffer()
	while json.size() % 4:
		json.append(32)
	var bytes := PackedInt32Array([0x46546c67, 2, 28 + json.size() + _binary.size(),
			json.size(), JSON_CHUNK]).to_byte_array()
	bytes.append_array(json)
	bytes.append_array(PackedInt32Array([_binary.size(), BIN_CHUNK]).to_byte_array())
	bytes.append_array(_binary)
	return bytes
