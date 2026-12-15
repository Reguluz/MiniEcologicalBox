extends RefCounted
## Reproduce the eight seeded System.Random draws in GameBootstrap.Roll.
## Keeping the stream in sync makes the seed on the card portable to PC.
const MODULUS := 2147483647


static func _single(value: float) -> float:
	# Match rounding between the C# float operations feeding the GPU.
	return Vector2(value, 0).x


static func roll(world_seed: int) -> Dictionary:
	if world_seed == 0:
		# Scenario06_CreativeTerrarium is the closed starter basin. Keep its
		# boundary salinity distinct from the initial lake water in preset 4.
		return {
			"latitude": 38, "current_angle": PI, "current_strength": 0.0,
			"wind_angle": Vector2(0.85, 0.52).angle(), "wind": 0.95,
			"rainfall": 0.55, "salinity": 1.0, "open_sea": false,
		}
	var state := PackedInt32Array()
	state.resize(56)
	var prev := 161803398 - absi(world_seed)
	state[55] = prev
	var next := 1
	for i in range(1, 55):
		var slot := (21 * i) % 55
		state[slot] = next
		next = posmod(prev - next, MODULUS)
		prev = state[slot]
	for pass_index in 4:
		for i in range(1, 56):
			state[i] = posmod(state[i] - state[1 + (i + 30) % 55], MODULUS)
	var draws := PackedFloat64Array()
	for i in range(1, 9):
		draws.append(posmod(state[i] - state[i + 21], MODULUS) / float(MODULUS))
	# Current heading, strength and sign occupy draws 1 to 3.
	var rain := _single(draws[6])
	var precipitation := _single(_single(0.00006) + _single(_single(0.0018) * _single(rain * rain)))
	return {
		"latitude": floori(draws[0] * 161.0) - 80,
		"current_angle": _single(_single(draws[1]) * _single(TAU)),
		"current_strength": lerpf(0.35, 1.0, draws[2]) * (-1.0 if draws[3] < 0.5 else 1.0),
		"wind_angle": _single(_single(draws[4]) * _single(TAU)),
		"wind": lerpf(0.15, 2.4, draws[5]),
		"rainfall": precipitation * 1000.0,
		"salinity": lerpf(0.24, 1.0, draws[7]),
		"open_sea": true,
	}
