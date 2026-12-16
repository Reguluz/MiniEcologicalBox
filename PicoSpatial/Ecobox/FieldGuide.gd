extends RefCounted
## Model keys in card order. BakeFieldGuide.ps1 joins the same list to the PC
## species and form resources. Coastal fish have no visible model on PICO.
const KEYS := [
	"beech", "desert_grass", "edelweiss", "kobresia", "mangrove", "meadow_grass",
	"populus", "reed", "saxoul", "sea_buckthorn", "spruce",
	"blue_sheep", "corsac_fox", "egret", "sea_otter", "seagull", "sika_deer", "sky_eagle",
	"acacia", "date_palm", "emergent", "palm", "saguaro"
]
const COUNT := len(KEYS)
const WIDTH := preload("res://Ecobox/Terrain.gd").WIDTH
const MISSING := Vector3i(-1, -1, -1)
const SKY := 9

var _path: String
var _first := {}
var _here := {}


func _init(path := "user://field_guide.cfg") -> void:
	_path = path
	var config := ConfigFile.new()
	if config.load(_path) != OK:
		return
	for key: String in KEYS:
		var record: Variant = config.get_value("first", key, MISSING)
		if record is Vector3i and record.x >= 0 and record.y in [0, 1, 2] and record.z >= 0 and record.z <= SKY:
			_first[key] = record


static func sightings(species: Dictionary) -> Dictionary:
	# Bird0 and Bird1 in Diorama are always visible, even over bare terrain.
	var regions := {"sky_eagle": SKY, "seagull": SKY}
	for model: String in species:
		var key := model.trim_suffix("_small")
		if regions.has(key) or key not in KEYS or species[model].is_empty():
			continue
		# Match SpeciesJournal.Region in tray coordinates, before view rotation.
		var point: Vector3 = species[model][0]
		var uv := Vector2(point.x, point.z) / WIDTH + Vector2.ONE * 0.5
		var column := 0 if uv.x < 0.33 else (2 if uv.x > 0.67 else 1)
		var row := 0 if uv.y < 0.33 else (2 if uv.y > 0.67 else 1)
		regions[key] = row * 3 + column
	return regions


# Only the publisher calls this after the displayed model was accepted.
func observe(world: Dictionary) -> int:
	_here = world.sightings
	var before := count()
	for key: String in _here:
		if key in KEYS and not _first.has(key):
			_first[key] = Vector3i(world.world_seed, world.age, _here[key])
	if count() > before:
		_save()
	return count() - before


func _save() -> void:
	var config := ConfigFile.new()
	# Persist by model key so a changed page order cannot move discoveries.
	for key: String in _first:
		config.set_value("first", key, _first[key])
	var temp := _path + ".tmp"
	if config.save(temp) != OK or DirAccess.rename_absolute(temp, _path) != OK:
		push_warning("Could not save PICO field guide discoveries.")


func count() -> int:
	return _first.size()


func seen(index: int) -> bool:
	return _first.has(KEYS[index])


func present(index: int) -> bool:
	return _here.has(KEYS[index])


func first_seed(index: int) -> int:
	return _first.get(KEYS[index], MISSING).x


func first_age(index: int) -> int:
	return _first.get(KEYS[index], MISSING).y


func first_region(index: int) -> int:
	return _first.get(KEYS[index], MISSING).z


func next_present(index: int, direction := 1) -> int:
	var step := -1 if direction < 0 else 1
	if index < 0 or index >= COUNT:
		index = 0 if step < 0 else -1
	for i in COUNT:
		index = wrapi(index + step, 0, COUNT)
		if present(index):
			return index
	return -1
