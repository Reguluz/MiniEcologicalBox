extends RefCounted
## Populate a seeded terrain without creating per-plant scene nodes. The desktop
## species archive contains plain arrays; each worker owns its own placement data.

const LIBRARY = preload("res://Generated/Biota.res")
const Terrain = preload("res://Ecobox/Terrain.gd")
const Fauna = preload("res://Ecobox/Fauna.gd")
const WIDTH := Terrain.WIDTH
# Budget triangle corners rather than unique points, keeping the same
# visibility and density as the original unindexed geometry.
const MAX_CORNERS := 99000
const BIN := 0.04
const SEA := Terrain.SEA

var _models: Dictionary = LIBRARY.get_meta("models")
var _points := PackedVector3Array()
var _normals := PackedVector3Array()
var _colors := PackedColorArray()
var _indices := PackedInt32Array()
var _occupied := {}
var _species := {}
var _animals := {}
var _moving_corners := 0
var _shadow := PackedFloat32Array()
var _grid: int
var _land
var _growth: int
var _scale: float
var _noise := FastNoiseLite.new()
var _rng := RandomNumberGenerator.new()


static func bird_mesh(eagle: bool) -> ArrayMesh:
	var models: Dictionary = LIBRARY.get_meta("models")
	var bird: Dictionary = models["sky_eagle" if eagle else "seagull"]
	var mesh := ArrayMesh.new()
	var size := Vector3.ONE * 0.039
	mesh.add_surface_from_arrays(Mesh.PRIMITIVE_TRIANGLES,
			_surface(Transform3D.IDENTITY.scaled(size) * bird.points, bird.normals, bird.colors, bird.indices))
	var material := StandardMaterial3D.new()
	material.vertex_color_use_as_albedo = true
	material.roughness = 0.89
	mesh.surface_set_material(0, material)
	return mesh


static func populate(land, terrain: Array, seed_value: int, meters: int, age: int, species: Dictionary, animals: Dictionary) -> Array:
	var habitat = new()
	habitat._species = species
	habitat._animals = animals
	return habitat._build(land, terrain, seed_value, meters, clampi(age, 0, 2))


static func _surface(points: PackedVector3Array, normals: PackedVector3Array, colors: PackedColorArray, indices: PackedInt32Array) -> Array:
	var arrays := []
	arrays.resize(Mesh.ARRAY_MAX)
	arrays[Mesh.ARRAY_VERTEX] = points
	arrays[Mesh.ARRAY_NORMAL] = normals
	arrays[Mesh.ARRAY_COLOR] = colors
	arrays[Mesh.ARRAY_INDEX] = indices
	return arrays


func _build(land, terrain: Array, seed_value: int, meters: int, age: int) -> Array:
	_land = land
	_growth = age
	_scale = pow(250.0 / meters, 0.19)
	_noise.seed = seed_value
	_noise.frequency = 4.6 / _scale
	_noise.fractal_octaves = 3
	_rng.seed = seed_value
	# The first terrain surface starts with the regular square grid. Extra
	# shoreline vertices, if present, do not belong to its row-major layout.
	# Only the soil colors change during succession. Share all other buffers.
	var top: Array = terrain[0].duplicate()
	_grid = land.STRIDE
	_shadow.resize(_grid * _grid)
	_fauna()
	_outcrops()
	_woodland()
	_ground_cover()

	# Ink contact shadows directly into the ground, avoiding floating shadow
	# quads on hills and alpha sorting in the native shared space renderer.
	var soil: PackedColorArray = top[Mesh.ARRAY_COLOR].duplicate()
	for i in _shadow.size():
		if _shadow[i] > 0:
			soil[i] = soil[i].darkened(_shadow[i])
	top[Mesh.ARRAY_COLOR] = soil
	var result := [top, terrain[1]]
	if not _points.is_empty():
		result.append(_surface(_points, _normals, _colors, _indices))
	return result


func _shade(uv: Vector2, radius: float, strength: float) -> void:
	var pixel := uv * (_grid - 1)
	var span := maxf(1.25, radius * (_grid - 1) / WIDTH)
	var extent := ceili(span)
	for z in range(maxi(0, roundi(pixel.y) - extent), mini(_grid, roundi(pixel.y) + extent + 1)):
		for x in range(maxi(0, roundi(pixel.x) - extent), mini(_grid, roundi(pixel.x) + extent + 1)):
			var dist := Vector2(x, z).distance_squared_to(pixel) / (span * span)
			if dist < 1:
				var i := z * _grid + x
				_shadow[i] = maxf(_shadow[i], strength * (1.0 - dist) * (1.0 - dist))


func _reserve(uv: Vector2, radius: float, commit := true) -> bool:
	var pos := uv * WIDTH
	var cell := Vector2i(pos / BIN)
	for dz in range(-1, 2):
		for dx in range(-1, 2):
			var key := cell + Vector2i(dx, dz)
			if not _occupied.has(key):
				continue
			for item: Vector3 in _occupied[key]:
				if pos.distance_squared_to(Vector2(item.x, item.y)) < (radius + item.z) ** 2:
					return false
	if commit:
		_occupy(pos, radius)
	return true


func _occupy(pos: Vector2, radius: float) -> void:
	var cell := Vector2i(pos / BIN)
	if not _occupied.has(cell):
		_occupied[cell] = []
	_occupied[cell].append(Vector3(pos.x, pos.y, radius))


func _random_uv(margin: float) -> Vector2:
	return Vector2(_rng.randf_range(margin, 1.0 - margin), _rng.randf_range(margin, 1.0 - margin))


func _at(uv: Vector2, y: float) -> Vector3:
	return Vector3((uv.x - 0.5) * WIDTH, y, (uv.y - 0.5) * WIDTH)


func _place(key: String, uv: Vector2, y: float, size: float, turn: Basis, tint := Color.WHITE) -> bool:
	var model: Dictionary = _models[key]
	var points: PackedVector3Array = model.points
	var indices: PackedInt32Array = model.indices
	if _indices.size() + _moving_corners + indices.size() > MAX_CORNERS:
		return false
	var start := _points.size()
	for index in indices:
		_indices.append(start + index)
	var pose := Transform3D(turn.scaled(Vector3.ONE * size), _at(uv, y))
	_points.append_array(pose * points)
	_normals.append_array(Transform3D(turn, Vector3.ZERO) * model.normals)
	var colors: PackedColorArray = model.colors
	if tint != Color.WHITE:
		colors = colors.duplicate()
		for i in colors.size():
			colors[i] = (colors[i] * tint).clamp()
	_colors.append_array(colors)
	if not _species.has(key):
		_species[key] = PackedVector3Array()
	_species[key].append(pose.origin)
	return true


func _footing(uv: Vector2, span: float) -> Vector3:
	# Match the physical tabletop gradient across an animal's stance. The
	# ecological slope in the source world has a different vertical scale.
	var step := span / WIDTH
	var dx: float = _land.sample(uv + Vector2.RIGHT * step).x - _land.sample(uv - Vector2.RIGHT * step).x
	var dz: float = _land.sample(uv + Vector2.DOWN * step).x - _land.sample(uv - Vector2.DOWN * step).x
	return Vector3(-dx, 2.0 * span, -dz).normalized()


func _passable(site: Vector4, kind: String, shore: bool) -> bool:
	if shore:
		var depth: Vector4 = _models[kind].depth
		return site.y >= depth.x and site.y <= depth.w
	return site.y <= 0.0 and site.w <= 0.19 and site.x <= 0.23


# Worker-only. Certify a short local path at sub-cell spacing, then reserve
# the swept footprint before placing rocks, plants or the rest of the herd.
# Never retain a Terrain reference in a published world.
func _route(kind: String, shore: bool, uv: Vector2, yaw: float, size: float) -> Dictionary:
	var radius := 0.019 * _scale
	var sink := size * (0.14 if kind == "sea_otter" else (0.065 if shore else 0.018))
	var stride := Terrain.PITCH * 0.45
	var steps := ceili(size * (2.2 if kind == "sea_otter" else 1.6) / stride)
	var best := PackedVector3Array()
	var normals := PackedVector3Array()
	var heading := yaw
	for turn: float in [0.0, 1.26, -1.26, 2.51, -2.51]:
		var direction := Vector2.from_angle(-yaw - turn) * (stride / WIDTH)
		var path := PackedVector3Array()
		var footing := PackedVector3Array()
		for i in steps + 1:
			var p := uv + direction * i
			var site: Vector4 = _land.sample(p)
			if i > 0 and (p.x < 0.05 or p.x > 0.95 or p.y < 0.05 or p.y > 0.95 or
					not _passable(site, kind, shore) or not _reserve(p, radius, false)):
				break
			var normal := Vector3.UP if shore else _footing(p, 0.006 * _scale)
			if normal.y < 0.85:
				break
			path.append(_at(p, site.x - sink))
			footing.append(normal)
		if path.size() > best.size():
			best = path
			normals = footing
			heading = yaw + turn
		if best.size() == steps + 1:
			break
	for point: Vector3 in best:
		_occupy(Vector2(point.x, point.z) + Vector2.ONE * (WIDTH * 0.5), radius)
	return {"kind": kind, "points": best, "normals": normals, "size": size, "yaw": heading,
			"length": (best.size() - 1) * stride, "phase": fposmod(uv.dot(Vector2(17.3, 29.7)), TAU)}


func _fauna() -> void:
	var species := "sika_deer"
	if _land.biome == "arid":
		species = "corsac_fox"
	elif _land.biome in ["alpine", "tundra"]:
		species = "blue_sheep"
	# Place a small herd in one clearing and a second group at the shore.
	# Reserve the later arrivals' space as well so a reset reproduces the site.
	for kind: String in [species, "egret" if _land.temperature > 10 else "sea_otter"]:
		var family := Vector2.ZERO
		var count := 0
		var heading := _rng.randf_range(-0.56, 0.56) + (PI if _rng.randf() < 0.5 else 0.0)
		var shore := kind != species
		for attempt in 270:
			var uv := _random_uv(0.065)
			if count > 0 and attempt % 4 != 0:
				uv = family + Vector2.from_angle(_rng.randf() * TAU) * _rng.randf_range(0.056, 0.14)
			if uv.x < 0.06 or uv.x > 0.94 or uv.y < 0.06 or uv.y > 0.94:
				continue
			var site: Vector4 = _land.sample(uv)
			if not _passable(site, kind, shore):
				continue
			if not shore and _footing(uv, 0.006 * _scale).y < 0.85:
				continue
			if not _reserve(uv, 0.019 * _scale, false):
				continue
			if count == 0:
				family = uv
			var size := (0.023 if shore else 0.027) * _scale * (0.75 if count == 1 else 1.0)
			var yaw := heading + _rng.randf_range(-0.5, 0.5)
			var route := _route(kind, shore, uv, yaw, size)
			if count <= _growth or (count == 1 and not shore):
				_animals[kind + str(count)] = route
				_moving_corners += _models[kind].indices.size()
				if not _species.has(kind):
					_species[kind] = PackedVector3Array()
				_species[kind].append(route.points[0])
				# Soft ground occlusion along the path, without a dark, stationary
				# silhouette left behind when the animal walks away.
				if not shore:
					for point: Vector3 in route.points:
						_shade(Vector2(point.x, point.z) / WIDTH + Vector2.ONE * 0.5, size * 0.43, 0.15)
			count += 1
			if count == (2 if shore else 3):
				break


func _woodland() -> void:
	var lush: bool = _land.biome == "rainforest"
	var dry: bool = _land.biome == "arid"
	var density := 1.3 if lush else (0.52 if dry else 1.0)
	var budget := roundi(285 * density / _scale)
	var planted := 0
	for attempt in 1450:
		var uv := _random_uv(0.055)
		var site: Vector4 = _land.sample(uv)
		if site.w > 0.45 or site.y > _models.mangrove.depth.z or site.x > 0.232:
			continue
		var temp: float = _land.local_temperature(site.x, uv)
		var patch := _noise.get_noise_2dv(uv)
		if temp < -9 or patch + site.z * 0.25 < 0.025 or _rng.randf() > density:
			continue
		var kind := "beech"
		if site.y > 0:
			if temp < _models.mangrove.temperature.x: continue
			kind = "mangrove"
		elif dry:
			if temp < 1: continue
			kind = "populus" if site.z > _models.populus.moisture.y or site.x < SEA + 0.009 else "saxoul"
		elif temp < 9:
			kind = "spruce"
		elif site.x < SEA + 0.014 and temp >= 19:
			kind = "mangrove"
		elif not lush and _noise.get_noise_2dv(uv + Vector2(1, 4)) > 0.3:
			kind = "populus"
		elif temp < 13 and patch > 0.28:
			kind = "spruce"
		# Use PC companion silhouettes within their actual climate ranges.
		var chance := _rng.randf()
		if temp >= _models.palm.temperature.x and site.x - SEA < 0.005 and site.y < 0.16 and chance < 0.52:
			kind = "palm"
		elif dry and temp >= _models.date_palm.temperature.x and site.z > 0.21 and chance < 0.26:
			kind = "date_palm"
		elif dry and temp >= _models.saguaro.temperature.x and site.z < 0.22 and chance < 0.4:
			kind = "saguaro"
		elif lush and temp >= _models.emergent.temperature.x and site.z > 0.42 and chance < 0.58:
			kind = "emergent"
		elif temp >= _models.acacia.temperature.x and site.z > 0.17 and site.z < 0.42 and chance < 0.28:
			kind = "acacia"
		var size := _rng.randf_range(0.019, 0.037) * _scale
		if kind == "saxoul": size *= 0.46
		if temp < 0: size *= 0.76
		if not _reserve(uv, size * (0.175 if kind == "spruce" else 0.26)):
			continue
		var birth := _rng.randf()
		var yaw := _rng.randf() * TAU
		var variation := _rng.randf_range(0.82, 1.16)
		var tint := Color(variation, variation, variation)
		if kind == "spruce" and temp < 0:
			tint *= Color(1.4, 1.32, 1.48)
		var full := planted < (10 if lush else 15) and size > 0.023
		planted += 1
		if birth <= 0.60 + _growth * 0.20:
			size *= 0.77 + _growth * 0.115
			if not _place(kind if full else kind + "_small", uv, site.x - 0.001, size, Basis(Vector3.UP, yaw), tint):
				break
			_shade(uv, size * 0.48, 0.43)
			_shade(uv + Vector2(0.23, -0.16) * size / WIDTH, size * 0.64, 0.26)
		if planted >= budget:
			break


func _ground_cover() -> void:
	var detailed := 0
	for attempt in 1150:
		var uv := _random_uv(0.022)
		var site: Vector4 = _land.sample(uv)
		if site.w > 0.38 or site.y > 0.35 or site.x > 0.23:
			continue
		var temp: float = _land.local_temperature(site.x, uv)
		var patch := _noise.get_noise_2dv(uv + Vector2(2.2, 0.17))
		if temp < -15 or patch < -0.22:
			continue
		var kind := "meadow_grass"
		if site.y > 0:
			if temp < 1: continue
			kind = "reed"
		elif temp < 5:
			kind = "edelweiss" if patch > 0.38 else "kobresia"
		elif _land.biome == "arid" or site.z < 0.18:
			kind = "desert_grass"
		elif patch > 0.31:
			kind = "sea_buckthorn"
		var size := _rng.randf_range(0.008, 0.015) * _scale
		if kind == "reed" or kind == "sea_buckthorn": size *= 1.34
		if not _reserve(uv, size * 0.27):
			continue
		var yaw := _rng.randf() * TAU
		var full := detailed < 10 and size > 0.01 and kind != "kobresia"
		if full: detailed += 1
		if _rng.randf() > 0.66 + 0.17 * _growth:
			continue
		if not _place(kind if full else kind + "_small", uv, site.x - size * 0.066, size, Basis(Vector3.UP, yaw)):
			continue
		_shade(uv, size * 0.41, 0.32)


func _outcrops() -> void:
	var warm: bool = _land.biome == "arid"
	var base := Color("bf805c" if warm else "7f8485").srgb_to_linear()
	for attempt in 94:
		var anchor := _random_uv(0.05)
		var site: Vector4 = _land.sample(anchor)
		if site.y > 0.6 or (site.w < 0.16 and _rng.randf() > 0.34):
			continue
		var direction := Vector2.from_angle(_rng.randf() * TAU)
		var radius := _rng.randf_range(0.003, 0.009) * _scale
		var color := base.lerp(Color("d8c8af").srgb_to_linear(), _rng.randf() * 0.56)
		for i in 3:
			var uv := anchor + direction * radius * i / WIDTH
			var data: Vector4 = _land.sample(uv)
			if data.y < 0.75 and _reserve(uv, radius * 0.54):
				_stone(_at(uv, data.x), radius, color)
				_shade(uv, radius * 1.66, 0.52)
			radius *= 0.69


func _stone(center: Vector3, radius: float, color: Color) -> void:
	var height := radius * _rng.randf_range(0.59, 1.42)
	var top := center + Vector3.UP * height
	var waist := center + Vector3.UP * height * 0.16
	var phase := _rng.randf() * TAU
	var ring := PackedVector3Array()
	for i in 6:
		var direction := Vector2.from_angle(phase + i * TAU / 6)
		var offset := Vector3(direction.x, _rng.randf_range(-0.1, 0.24), direction.y)
		ring.append(waist + offset * radius * _rng.randf_range(0.72, 1.0))
	for i in 6:
		var a := ring[i]
		var b := ring[(i + 1) % 6]
		_face(a, b, top, color)
		_face(b, a, center - Vector3.UP * radius, color.darkened(0.3))


func _face(a: Vector3, b: Vector3, c: Vector3, color: Color) -> void:
	var normal := (c - a).cross(b - a).normalized()
	var start := _points.size()
	_points.append_array(PackedVector3Array([a, b, c]))
	for i in 3:
		_indices.append(start + i)
		_normals.append(normal)
		_colors.append(color)
