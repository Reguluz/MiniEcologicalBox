extends "res://Ecobox/MasterHeight.gd"
## Only used by the command-line composer and APK test. The Android runtime
## uses MasterHeight directly and has no dependency on the probe data.
const TEST_SEED := 20261215


static func probes() -> Array:
	var seeds := [7, 40, 41, 42, 43, 44, 45, 46, 47]
	var rng := RandomNumberGenerator.new()
	rng.seed = TEST_SEED
	for i in 6:
		seeds.append(rng.randi_range(100000, 999999))
	return seeds


func generate(world_seed: int) -> bool:
	if world_seed == 0 or world_seed in STARTERS:
		return super.generate(world_seed)
	var path := OS.get_cmdline_user_args()[-1].path_join(str(world_seed))
	if FileAccess.get_file_as_bytes(path + ".params") != parameters(world_seed):
		push_error("Missing or stale watershed parameters for seed %d" % world_seed)
		return false
	return decode_atlas(FileAccess.get_file_as_bytes(path + ".bin"))
