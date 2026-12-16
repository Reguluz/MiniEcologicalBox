extends RefCounted
## Baked models and lettering. Turning pages changes visibility only.
const Book = preload("res://Ecobox/Book.gd")
const Guide = preload("res://Ecobox/FieldGuide.gd")
const Habitat = preload("res://Ecobox/Habitat.gd")


static func compose(builder) -> void:
	var panel: Node3D = builder._group(builder.stage, "Book", Vector3(-0.267, 0.04, 0.645))
	panel.rotation.x = -0.20
	panel.hide()
	builder._frame(panel, Book.SIZE, Color("96613b"))
	builder._face(panel, "BookLeaf", Vector2(0.488, 0.36))
	var pages: Node3D = builder._group(panel, "Pages", Vector3(0.088, 0.022, 0.002))
	var specimens: Node3D = builder._group(panel, "Specimens", Vector3(-0.134, 0.028, 0.003))
	var models: Dictionary = Habitat.LIBRARY.get_meta("models")
	for i in Guide.COUNT:
		var key: String = Guide.KEYS[i]
		builder._face(pages, "Page%d" % i, Vector2(0.276, 0.16)).hide()
		var mesh := _specimen(models[key], key in ["seagull", "sky_eagle"])
		var item: MeshInstance3D = builder._mesh(specimens, "Model%d" % i, mesh)
		item.cast_shadow = GeometryInstance3D.SHADOW_CASTING_SETTING_OFF
		item.hide()
	builder._face(panel, "Mystery", Vector2(0.078, 0.078), specimens.position)
	var state: Node3D = builder._group(panel, "State", Vector3(-0.134, -0.077, 0.002))
	for label in ["Now", "Seen", "Missing"]:
		builder._face(state, label, Vector2(0.15, 0.037)).hide()
	var region: Node3D = builder._group(panel, "Region", Vector3(0.088, -0.079, 0.002))
	for i in 11:
		builder._face(region, "Place%d" % i if i < 10 else "Unknown", Vector2(0.25, 0.036)).hide()
	var progress: Node3D = builder._group(panel, "Progress")
	for i in 2:
		var slot: Node3D = builder._group(progress, "Digit%d" % i, Vector3(0.128 + i * 0.021, 0.144, 0.002))
		for digit in 10:
			var face: Node3D = builder._face(slot, "N%d" % digit, Vector2(0.01533, 0.025))
			face.scale = Vector3.ONE * 1.36
			face.hide()
	for key: String in Book.BUTTONS:
		var button: Vector2 = Book.BUTTONS[key]
		builder._button(panel, key, Vector3(button.x, Book.ROW, 0.004), Vector2(button.y, Book.HEIGHT))


static func _specimen(model: Dictionary, flying: bool) -> ArrayMesh:
	# Show the side of a quadruped and the spread of a bird's wings. Fit
	# the rotated mesh uniformly, keeping the back above the printed page.
	var pose := Basis(Vector3.RIGHT, 0.85 if flying else 0.25) * Basis(Vector3.UP, -1.22 if flying else -0.43)
	var vertices: PackedVector3Array = Transform3D(pose, Vector3.ZERO) * model.points
	var bounds := AABB(vertices[0], Vector3.ZERO)
	for vertex in vertices:
		bounds = bounds.expand(vertex)
	var scale := Vector3(0.108, 0.097, 0.061) / bounds.size
	var factor := scale[scale.min_axis_index()]
	var offset := -bounds.get_center() * factor
	offset.z = -bounds.position.z * factor
	var fitted := Transform3D(Basis.IDENTITY.scaled(Vector3.ONE * factor), offset) * vertices
	var normals: PackedVector3Array = Transform3D(pose, Vector3.ZERO) * model.normals
	var mesh := ArrayMesh.new()
	mesh.add_surface_from_arrays(Mesh.PRIMITIVE_TRIANGLES, Habitat._surface(fitted, normals, model.colors, model.indices))
	var material := StandardMaterial3D.new()
	material.vertex_color_use_as_albedo = true
	material.roughness = 0.85
	mesh.surface_set_material(0, material)
	return mesh
