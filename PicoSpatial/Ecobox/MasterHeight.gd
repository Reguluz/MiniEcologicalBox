extends RefCounted
## CPU port of Shaders/Compute/sim_master.glsl, TerrainPresetCode 7.
## A field belongs to one seed and one generation worker. Inputs are in
## metres from the centre of the atlas, independent of the displayed window.

const RANGE_STEP := Transform2D(Vector2(1.67, 1.21), Vector2(-1.21, 1.67), Vector2.ZERO)
const FOOTHILL_STEP := Transform2D(Vector2(1.54, 1.37), Vector2(-1.37, 1.54), Vector2.ZERO)
const HALF := Vector2(0.5, 0.5)
const MASK := 0xffffffff
const CACHE_SIZE := 8192

var _seed: int
var _shape: int
var _rotation: Transform2D
var _keys := PackedInt64Array()
var _corners := PackedVector4Array()


func _init(seed_value: int) -> void:
	_seed = (seed_value ^ (7 * 7127 + 47)) & MASK
	_shape = (seed_value & MASK) % 6
	var angle := 6.2831853 * _lattice(7 * 0x9e3779b9 ^ 7 * 0x85ebca6b ^ _seed)
	_rotation = Transform2D(angle, Vector2.ZERO)
	_keys.resize(CACHE_SIZE)
	_keys.fill(-1)
	_corners.resize(CACHE_SIZE)


func elevation(m: Vector2) -> float:
	var q := _rotation * m
	var distance_m := q.length()
	var local := _foothills(q)
	var region := 0.0
	# Where the landmark blend is exactly zero, skip the nine regional
	# octaves. This covers most of the default 256 m observation window.
	if distance_m > 126.0:
		var shelf := _ranges(q)
		var coast := _noise(q / 460.0 + Vector2(2.5, 2.5), 19) - 0.5
		region = shelf + local * (0.55 + 0.55 * smoothstep(-4.0, 8.0, shelf)) + 13.0 * coast
	if distance_m >= 410.0:
		return region
	var warp := Vector2(_noise(q / 49.0, 101), _noise(q / 57.0, 102)) - HALF
	var blend := smoothstep(126.0, 342.0 + 64.0 * warp.x, distance_m)
	if blend == 1.0:
		return region
	var p := q + 23.0 * warp + 4.0 * Vector2(sin(q.y / 11.0), cos(q.x / 13.0))
	return lerpf(clampf(_landmark(p, local), -17.0, 65.0), region, blend)


func _landmark(p: Vector2, detail: float) -> float:
	var ridge := 1.0 - absf(2.0 * _noise(p / 32.0, 103) - 1.0)
	var grit := _noise(p / 11.0, 104) - 0.5
	var fold := 1.6 * detail + 3.8 * (ridge * ridge - 0.32) + 2.1 * grit
	var stream := p.y - 18.0 * sin(p.x / 39.0) - 6.0 * sin(p.x / 16.0)
	match _shape:
		0:
			var a := ((p - Vector2(36, 68)) * Vector2(0.8, 1.1)).length()
			var b := ((p + Vector2(52, 62)) * Vector2(0.92, 1.0)).length()
			var peak := maxf(47.0 - 0.61 * a, 39.0 - 0.50 * b)
			return lerpf(-4.0 + 0.18 * fold, 7.0 + maxf(0.0, peak) + fold, smoothstep(5.0, 33.0, absf(stream)))
		1:
			var spur := sin(p.y / 10.0 + 0.8 * sin(p.x / 32.0) + 0.006 * p.x)
			var h := 5.0 - 0.112 * p.x + 12.5 * spur + 1.3 * fold
			return h - 20.0 * (1.0 - smoothstep(4.0, 23.0, absf(stream + 34.0)))
		2:
			var bench := (19.0 - 0.18 * p.x + 0.84 * fold + 3.0 * sin(p.y / 24.0)) / 7.0
			var step_h := 7.0 * (floorf(bench) + smoothstep(0.28, 0.76, bench - floorf(bench)))
			return step_h + 0.32 * fold - 6.0 - 10.0 * (1.0 - smoothstep(3.0, 16.0, absf(stream)))
		3:
			var shelf := absf(p.length() - 84.0 + 6.0 * sin(p.x / 17.0))
			var h := -8.0 + 19.0 * (1.0 - smoothstep(4.0, 35.0, shelf)) + 0.92 * fold
			return h - 14.0 * smoothstep(0.1, 0.8, p.x / 90.0) * (1.0 - smoothstep(4.0, 24.0, absf(stream)))
		4:
			var r := p.length()
			var rim := 1.0 - smoothstep(3.0, 58.0, absf(r - 68.0))
			return lerpf(-9.0, 3.5, smoothstep(28.0, 70.0, r)) + rim * (29.0 + 7.0 * sin(p.y / 14.0)) + fold
		_:
			var fan := smoothstep(-90.0, 115.0, p.x)
			var branch := minf(absf(stream), minf(absf(stream - 88.0 * fan), absf(stream + 68.0 * fan)))
			var h := 8.0 - 0.091 * p.x + 0.82 * fold - 16.0 * (1.0 - smoothstep(3.0, 16.0, branch))
			return h + 6.0 * fan * ridge


func _ranges(m: Vector2) -> float:
	var q := m / 16000.0
	var p := q * 4.2 + Vector2(3.7, 9.1)
	var bend := Vector2(_noise(p * 1.7, 0), _noise(p * 1.7, 1)) - HALF
	p += 0.68 * bend
	var radius := m.length()
	# At <= 220 m the inlet completely replaces the regional river.
	var land := 0.0
	if radius > 220.0:
		land = 0.52 - q.x - 0.26 * q.y + 0.67 * (_noise(p, 3) - 0.5)
	var spine := 0.0
	var rough := 0.0
	var gain := 0.56
	var shift := 0.35 * bend
	for i in 9:
		p = RANGE_STEP * p + shift
		var n := _noise(p, 5 + i)
		var ridge := 1.0 - absf(n * 2.0 - 1.0)
		spine += gain * ridge * ridge
		rough += gain * (n - 0.5)
		gain *= 0.465
	var bay := m.x / 720.0 + 0.24 * sin(m.y / 120.0) + rough * 1.2
	var inlet := lerpf(4.0 + 23.0 * spine + 10.0 * rough, -7.0, smoothstep(-0.22, 0.48, bay))
	if radius <= 220.0:
		return inlet
	var shelf := land + 0.36 * rough
	var rock := smoothstep(0.47, 0.91, shelf)
	var river := q.y - 0.075 * sin(q.x * 11.0) - 0.046 * sin(q.x * 29.0) + 0.14 * rough
	var gorge := smoothstep(0.002, 0.062, absf(river))
	var hill := 2.0 + 17.0 * (shelf - 0.50) + rock * (52.0 * spine + 8.0 * rough)
	var h := lerpf(-12.0, hill, smoothstep(0.22, 0.49, shelf))
	h = lerpf(minf(h, -2.4 - 5.0 * q.x), h, gorge)
	return lerpf(inlet, h, smoothstep(220.0, 1850.0, radius))


func _foothills(m: Vector2) -> float:
	var p := m / 185.0
	p += 0.64 * (Vector2(_noise(p * 1.4, 37), _noise(p * 1.4, 43)) - HALF)
	var h := 0.0
	var gain := 8.4
	for i in 5:
		var f := _noise(p, 53 + i) - 0.5
		h += gain * (f + 0.30 * (0.18 - absf(f)))
		gain *= 0.44
		p = FOOTHILL_STEP * p
	return h


func _lattice(h: int) -> float:
	# Logical shifts operate on positive uint32 values. The signed multiplier
	# is congruent to 0x846ca68b modulo 2^32 and cannot overflow int64.
	h &= MASK
	h = ((h ^ (h >> 16)) * 0x7feb352d) & MASK
	h = ((h ^ (h >> 15)) * -0x7b935975) & MASK
	return float(h ^ (h >> 16)) / 4294967296.0


func _noise(p: Vector2, offset: int) -> float:
	var x := floori(p.x)
	var y := floori(p.y)
	# Cache the four lattice values as one unit. The full cell key is
	# checked on every hit, so collisions only change the work required.
	var key := (offset << 32) | ((x & 0xffff) << 16) | (y & 0xffff)
	var slot := (x * 1151 ^ y * 811 ^ offset * 173) & (CACHE_SIZE - 1)
	var v: Vector4
	if _keys[slot] == key:
		v = _corners[slot]
	else:
		var salt := _seed + offset
		var left := x * 0x9e3779b9 ^ salt
		var right := (x + 1) * 0x9e3779b9 ^ salt
		var top := y * 0x85ebca6b
		var bottom := (y + 1) * 0x85ebca6b
		v = Vector4(_lattice(left ^ top), _lattice(right ^ top),
				_lattice(left ^ bottom), _lattice(right ^ bottom))
		_keys[slot] = key
		_corners[slot] = v
	var u := smoothstep(0.0, 1.0, p.x - x)
	var t := smoothstep(0.0, 1.0, p.y - y)
	return lerpf(lerpf(v.x, v.y, u), lerpf(v.z, v.w, u), t)
