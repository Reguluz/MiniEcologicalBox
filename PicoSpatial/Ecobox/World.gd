extends RefCounted
## One generator per box. Only the worker accesses the cached, unshaded ground.
const LandscapeGlb = preload("res://Ecobox/LandscapeGlb.gd")
const Terrain = preload("res://Ecobox/Terrain.gd")
const Soundscape = preload("res://Ecobox/Soundscape.gd")
const Habitat = preload("res://Ecobox/Habitat.gd")
const FieldGuide = preload("res://Ecobox/FieldGuide.gd")
const FORMS := Terrain.FORMS
const BIOMES := ["rainforest", "temperate", "arid", "alpine", "tundra"]
const SPANS := Terrain.SPANS
const START_SEED := 7

var _seed := -1
var _atlas := Terrain.MasterHeight.new()
var _span := 0
var _land: Terrain
var _ground: Array


static func starter_seed(random: RandomNumberGenerator) -> int:
	var starters := Terrain.MasterHeight.STARTERS
	return starters[random.randi_range(0, starters.size() - 1)]


func prepare(world_seed: int, meters: int, age: int, native: bool, latitude_override := 999) -> Dictionary:
	meters = Terrain.valid_span(meters)
	if world_seed != _seed and not _atlas.generate(world_seed):
		# Recover a failed GPU job before deriving climate, biota, audio or
		# the displayed seed. Never substitute for an authored or baked box.
		var starters := Terrain.MasterHeight.STARTERS
		if world_seed == 0 or world_seed in starters:
			return {}
		world_seed = starters[world_seed % starters.size()]
		if world_seed != _seed and not _atlas.generate(world_seed):
			return {}
	var latitude: int = Terrain.Climate.roll(world_seed).latitude if latitude_override == 999 else latitude_override
	if world_seed != _seed or meters != _span:
		_land = Terrain.new()
		_ground = _land.generate(world_seed, meters, _atlas, latitude)
		_seed = world_seed
		_span = meters
	elif _land.latitude != latitude:
		_land.change_latitude(world_seed, latitude, _ground)
	var species := {}
	var fauna := {}
	var surfaces := Habitat.populate(_land, _ground, world_seed, meters, age, species, fauna)
	var summit := Terrain.SEA
	for route: Dictionary in fauna.values():
		for point: Vector3 in route.points:
			summit = maxf(summit, point.y + route.size * 1.1)
	for surface: Array in surfaces:
		for point: Vector3 in surface[Mesh.ARRAY_VERTEX]:
			summit = maxf(summit, point.y)
	var result := {
		"fauna": fauna, "navigation": _land.navigation_grid(),
		"sightings": FieldGuide.sightings(species),
		"acoustics": Soundscape.scan(_land, species, world_seed),
		"surf": _land.surf_zones(), "swells": _land.swells,
		"wave_axis": _land.wave_axis, "dominant_current": _land.dominant_current,
		"world_seed": world_seed, "meters": meters, "age": age, "landform": _land.landform,
		"biome": _land.biome, "latitude": _land.latitude, "temperature": _land.temperature,
		"rainfall": _land.rainfall, "wind": _land.wind, "salinity": _land.salinity, "summit": summit,
	}
	if native:
		result["model"] = LandscapeGlb.encode(surfaces)
	else:
		result["surfaces"] = surfaces
	return result


# Only the desktop preview and initial plugin export need a Godot mesh.
static func mesh_from(surfaces: Array) -> ArrayMesh:
	var mesh := ArrayMesh.new()
	var ground := StandardMaterial3D.new()
	ground.vertex_color_use_as_albedo = true
	ground.roughness = 0.83
	for surface: Array in surfaces:
		mesh.add_surface_from_arrays(Mesh.PRIMITIVE_TRIANGLES, surface)
		var material := ground
		if mesh.get_surface_count() == 3:
			material = ground.duplicate()
			material.roughness = 0.89
		mesh.surface_set_material(mesh.get_surface_count() - 1, material)
	return mesh
