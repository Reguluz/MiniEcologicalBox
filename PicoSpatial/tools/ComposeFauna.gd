extends RefCounted
## The authored PC meshes have no skin or UV pose weights. Split complete
## connected shells only, retaining every hard edge, colour and triangle.
const Habitat = preload("res://Ecobox/Habitat.gd")
const Fauna = Habitat.Fauna
# Local +X is forward. Joint anchors in the normalized Biota.res coordinates.
const JOINTS := {
	"sika_deer": [Vector3(0.20, 0.48, 0), Vector3(0.20, 0.42, 0), Vector3(-0.23, 0.42, 0)],
	"blue_sheep": [Vector3(0.21, 0.41, 0), Vector3(0.21, 0.37, 0), Vector3(-0.24, 0.37, 0)],
	"corsac_fox": [Vector3(0.17, 0.21, 0), Vector3(0.14, 0.18, 0), Vector3(-0.16, 0.18, 0)],
	"egret": [Vector3(0.11, 0.56, 0), Vector3(0.0, 0.49, 0)],
	"sea_otter": []
}
const PARTS := ["Body", "Head", "ForeR", "ForeL", "HindR", "HindL"]


static func compose(builder, table: Node3D, routes: Dictionary) -> void:
	var group: Node3D = builder._group(table, "Fauna")
	group.set_meta("pico_selectable", false)
	group.set_meta("pico_draggable", false)
	var models: Dictionary = Habitat.LIBRARY.get_meta("models")
	for kind: String in Fauna.CAPACITY:
		var parts := _parts(kind, models[kind])
		for slot in Fauna.CAPACITY[kind]:
			var body: MeshInstance3D = builder._mesh(group, kind + str(slot), parts[0])
			body.set_meta("pico_animated", true)
			for i in range(1, parts.size()):
				var joint := _pivot(kind, i)
				var part: MeshInstance3D = builder._mesh(body, PARTS[i], parts[i], joint)
				part.set_meta("joint", joint)
				part.set_meta("pico_animated", true)
	Fauna.animate(group, routes, 0.0)


static func _pivot(kind: String, part: int) -> Vector3:
	if part == 0:
		return Vector3.ZERO
	return JOINTS[kind][0 if part == 1 else (1 if part < 4 else 2)]


static func _part(kind: String, box: AABB) -> int:
	if kind == "sea_otter":
		return 0
	var center := box.get_center()
	var side := int(center.z < 0.0)
	if kind == "egret":
		if box.position.y < 0.40:
			return 2 + side
		return 1 if box.position.x > 0.0 else 0
	# Keep the fox's low, trailing tail on the body. Hooves and ankles
	# belong to the same limb as the upper leg on that side.
	if box.position.y < 0.08 and box.position.x > -0.38:
		return (2 if center.x > 0.0 else 4) + side
	# A deer's last pair of white shoulder spots stays on its trunk.
	var threshold := 0.60 if kind == "sika_deer" else _pivot(kind, 1).y
	return 1 if box.position.x > 0.10 and box.end.y > threshold else 0


static func _root(parents: PackedInt32Array, i: int) -> int:
	while parents[i] != i:
		parents[i] = parents[parents[i]]
		i = parents[i]
	return i


static func _parts(kind: String, model: Dictionary) -> Array[ArrayMesh]:
	var p: PackedVector3Array = model.points
	var source: PackedInt32Array = model.indices
	var parents := PackedInt32Array()
	var weld := {}
	var bounds := {}
	# Index connectivity by position, ignoring duplicated facet normals.
	for i in range(0, source.size(), 3):
		var id := parents.size()
		parents.append(id)
		for j in 3:
			var key := Vector3i((p[source[i + j]] * 100000.0).round())
			if weld.has(key):
				parents[_root(parents, weld[key])] = id
			weld[key] = id
	for i in parents.size():
		var id := _root(parents, i)
		var box: AABB = bounds.get(id, AABB(p[source[3 * i]], Vector3.ZERO))
		for j in 3:
			box = box.expand(p[source[3 * i + j]])
		bounds[id] = box
	var split := []
	for i in JOINTS[kind].size() * 2:
		split.append(PackedInt32Array())
	if split.is_empty():
		split.append(PackedInt32Array())
	for i in parents.size():
		var part := _part(kind, bounds[_root(parents, i)])
		for j in 3:
			split[part].append(source[3 * i + j])
	var meshes: Array[ArrayMesh] = []
	for indices: PackedInt32Array in split:
		assert(not indices.is_empty(), "Missing %s body part for %s" % [PARTS[meshes.size()], kind])
		var pivot := _pivot(kind, meshes.size())
		var st := SurfaceTool.new()
		st.begin(Mesh.PRIMITIVE_TRIANGLES)
		var material := StandardMaterial3D.new()
		material.vertex_color_use_as_albedo = true
		material.roughness = 0.89
		st.set_material(material)
		for i in indices:
			st.set_color(model.colors[i])
			st.set_normal(model.normals[i])
			st.add_vertex(p[i] - pivot)
		st.index()
		meshes.append(st.commit())
	return meshes
