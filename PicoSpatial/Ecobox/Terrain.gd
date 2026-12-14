extends RefCounted
## All distances in the generator are world metres. Only the final projection
## compresses the relief to fit the physical PICO display volume.

const MasterHeight = preload("res://Ecobox/MasterHeight.gd")
const Climate = preload("res://Ecobox/Climate.gd")
const CELLS := 192
const SPANS := [250, 500, 1000]
const STRIDE := CELLS + 1
const WIDTH := 0.64
const SEA := 0.060
const PITCH := WIDTH / CELLS
const FORMS := ["canyon", "fjord", "terraces", "atoll", "caldera", "delta"]
const SUN := Vector3(-0.51, 0.77, 0.38)

var latitude: int
var temperature: float
var rainfall: float
var wind: float
var salinity: float
var biome: String
var landform: String

var _noise := FastNoiseLite.new()
var _size: float
var _relief: float
var _extent: float
var _dry: Color
var _meadow: Color
var _canopy: Color
var _stone: Color
var _samples := PackedVector4Array()
var _main_diagonal := PackedByteArray()
var _height := PackedFloat32Array()
var _top := PackedVector3Array()
var _normal := PackedVector3Array()
var _paint := PackedColorArray()
var _coast: Dictionary[int, int] = {}


static func valid_span(meters: int) -> int:
	# Migrate the old 2 km and 4 km settings to the largest supported box.
	meters = clampi(meters, SPANS[0], SPANS[-1])
	return meters if meters in SPANS else SPANS[0]


func generate(seed_value: int, meters: int) -> Array:
	_size = valid_span(meters)
	# Same 64-unit tray, 6-unit base and 0.25 vertical scale as the PC scene.
	_extent = 256.0 / _size
	_relief = 0.0025 * pow(_extent, 0.13)
	_climate(seed_value)
	_height.resize(STRIDE * STRIDE)
	_top.resize(_height.size())
	_samples.resize(_height.size())
	_paint.resize(_height.size())
	_normal.resize(_height.size())
	_main_diagonal.resize(_height.size())
	var field := MasterHeight.new(seed_value)
	for z in STRIDE:
		for x in STRIDE:
			var i := z * STRIDE + x
			var uv := Vector2(x, z) / CELLS - Vector2(0.5, 0.5)
			var h := field.elevation(uv * _size)
			_height[i] = h
			_top[i] = Vector3(uv.x * WIDTH, SEA + maxf(0, h) * _height_scale(uv), uv.y * WIDTH)
	var mesh := []
	_surface(mesh)
	_walls(mesh)
	# The returned surfaces own the vertex buffers. Drop only scratch data.
	_height.clear()
	_coast.clear()
	return mesh


## Barycentric sampling uses the same diagonal as the visible triangle, so
## small feet and roots touch steep slopes even along the edge of the map.
func sample(uv: Vector2) -> Vector4:
	var p := uv.clamp(Vector2.ZERO, Vector2.ONE) * CELLS
	var x := mini(int(p.x), CELLS - 1)
	var z := mini(int(p.y), CELLS - 1)
	var i := z * STRIDE + x
	var u := p.x - x
	var v := p.y - z
	var a := _samples[i]
	var b := _samples[i + 1]
	var c := _samples[i + STRIDE + 1]
	var d := _samples[i + STRIDE]
	var point: Vector4
	if _main_diagonal[i]:
		if u > v:
			point = a * (1 - u) + b * (u - v) + c * v
		else:
			point = a * (1 - v) + c * u + d * (v - u)
	elif u + v < 1:
		point = a * (1 - u - v) + b * u + d * v
	else:
		point = c * (u + v - 1) + d * (1 - u) + b * (1 - v)
	point.x = maxf(SEA, point.x)
	point.y = maxf(0.0, point.y)
	return point


func _height_scale(centered: Vector2) -> float:
	var factor := minf(1.0, sqrt(_extent * _extent + 3.0 * centered.length_squared()))
	return _relief * pow(factor, 0.56)


func local_temperature(surface_y: float, uv: Vector2) -> float:
	return temperature - 0.65 * (surface_y - SEA) / _height_scale(uv - Vector2(0.5, 0.5))


func _climate(seed_value: int) -> void:
	var climate := Climate.roll(seed_value)
	latitude = climate.latitude
	temperature = 29.0 - 52.0 * (1.0 - cos(deg_to_rad(latitude)))
	wind = climate.wind
	rainfall = climate.rainfall
	salinity = climate.salinity
	landform = FORMS[posmod(seed_value, FORMS.size())]
	_noise.seed = seed_value & 0x7fffffff
	_noise.frequency = 1.0
	_noise.noise_type = FastNoiseLite.TYPE_SIMPLEX_SMOOTH
	_noise.fractal_type = FastNoiseLite.FRACTAL_NONE
	if temperature < -3.0:
		biome = "tundra"
		_palette("c3b59e", "a6b6a0", "779884", "a1a5a9")
	elif temperature < 6.0:
		biome = "alpine"
		_palette("cfb997", "a3b77e", "73977a", "a1a4a5")
	elif rainfall < 0.24:
		biome = "arid"
		_palette("d7c39e", "c4b882", "9ea16a", "aca99e")
	elif temperature > 21.0 and rainfall > 0.63:
		biome = "rainforest"
		_palette("cdba95", "a1be78", "669260", "a2a5a1")
	else:
		biome = "temperate"
		_palette("d4c09c", "acbf7b", "7a9e61", "a6a6a0")


func _palette(dry: String, meadow: String, canopy: String, stone: String) -> void:
	_dry = Color(dry)
	_meadow = Color(meadow)
	_canopy = Color(canopy)
	_stone = Color(stone)


func _surface(mesh: Array) -> void:
	var indices := PackedInt32Array()
	for z in STRIDE:
		for x in STRIDE:
			_shade(x, z, z * STRIDE + x)
	for z in CELLS:
		for x in CELLS:
			var a := z * STRIDE + x
			var b := a + 1
			var c := a + 1 + STRIDE
			var d := a + STRIDE
			var main := absf(_samples[a].x - _samples[c].x) < absf(_samples[b].x - _samples[d].x)
			_main_diagonal[a] = int(main)
			_triangle(a, b, c if main else d, indices)
			_triangle(a if main else b, c, d, indices)
	_commit(mesh, _top, _normal, _paint, indices)


# Split crossing triangles at sea level. Sharing normals or colors between
# rock and water would cause bright sawtooth streaks on steep coastlines.
func _triangle(a: int, b: int, c: int, indices: PackedInt32Array) -> void:
	var wa := _height[a] <= 0.0
	var wb := _height[b] <= 0.0
	var wc := _height[c] <= 0.0
	if wa == wb and wa == wc:
		indices.append(a)
		indices.append(b)
		indices.append(c)
		return
	# Rotate the lone dry/wet corner to the front without reversing the face.
	if wa == wb:
		var old_c := c
		c = b
		b = a
		a = old_c
	elif wa == wc:
		var old_a := a
		a = b
		b = c
		c = old_a
	var ab := _shore(a, b)
	var ac := _shore(a, c)
	var side := int(_height[a] <= 0.0)
	indices.append_array(PackedInt32Array([a, ab + side, ac + side,
		ab + 1 - side, b, c, ab + 1 - side, c, ac + 1 - side]))


func _shore(a: int, b: int) -> int:
	var key := (mini(a, b) << 16) | maxi(a, b)
	if _coast.has(key):
		return _coast[key]
	var dry := a if _height[a] > 0.0 else b
	var wet := b if dry == a else a
	var k := _top.size()
	_coast[key] = k
	# Keep the crossing at least 0.05% of a cell from either endpoint so
	# nearly level vertices cannot collapse a shoreline triangle in float32.
	var t := clampf(_samples[dry].y / (_samples[dry].y - _samples[wet].y), 0.0005, 0.9995)
	var point := _top[dry].lerp(_top[wet], t)
	point.y = SEA
	for i in 2:
		_top.append(point)
		_height.append(0.0)
	_normal.append(_normal[dry])
	_normal.append(Vector3.UP)
	var beach := 1.0 - smoothstep(0.22, 0.60, _samples[dry].w)
	_paint.append(_paint[dry].lerp(_linear(Color("deceb0")), beach * 0.69))
	_paint.append(_linear(Color("6fbbc0").lerp(Color("d8e8df"), beach)))
	return k


func _shade(x: int, z: int, i: int) -> void:
	var west := i - int(x > 0)
	var east := i + int(x < CELLS)
	var north := i - STRIDE * int(z > 0)
	var south := i + STRIDE * int(z < CELLS)
	var h := _height[i]
	var y := _top[i].y
	var dx := (_top[east].y - _top[west].y) / ((east - west) * PITCH)
	var dz := (_top[south].y - _top[north].y) / ((south - north) * (PITCH / STRIDE))
	var n := Vector3(-dx, 1.0, -dz).normalized()
	var gradient := Vector2(_height[east] - _height[west], _height[south] - _height[north])
	var slope := atan(gradient.length() * CELLS / (2.0 * _size)) / (PI * 0.5)
	var p := Vector2(_top[i].x, _top[i].z) * (_size / WIDTH)
	var patch := _noise.get_noise_2dv(p / 33.0 + Vector2(27, 13))
	var grain := _noise.get_noise_2dv(p / 5.2)
	var hollow := (_height[west] + _height[east] + _height[north] + _height[south]) * 0.25 - h
	var wet := 0.14 + rainfall * 0.40 + 0.17 * patch + 0.065 * grain + clampf(hollow * 0.21, -0.13, 0.20)
	wet = lerpf(1.0, clampf(wet, 0.04, 1.0), smoothstep(0.0, 4.5, h))
	# Signed depth is clipped only after interpolation by sample().
	_samples[i] = Vector4(SEA + h * _height_scale(p / _size), -h, wet, slope)
	var occlusion := 0.0
	const RAYS := [3, 8, 19]
	for reach: int in RAYS:
		var target := maxi(0, x - reach) + mini(CELLS, z + ((reach * 3) >> 2)) * STRIDE
		occlusion = maxf(occlusion, (_top[target].y - y) / (reach * PITCH))
	var shadow := smoothstep(0.78, 2.7, occlusion)
	var tint: Color
	var lighting: float
	if h <= 0.0:
		var waves := p * (0.13 * pow(256.0 / _size, 0.86))
		var ripple := _noise.get_noise_2d(waves.x * 0.49, waves.y * 1.57 + 0.34 * patch)
		var glitter := _noise.get_noise_2d(waves.x * 0.33 + 21.0, waves.y * 2.33 + 0.15 * ripple)
		var shallow := Color("a9d5bb").lerp(Color("86cfc8"), salinity)
		var blue := Color("33779d").lerp(Color("224e9b"), salinity)
		var reef := _noise.get_noise_2dv(waves * 0.22)
		tint = shallow.lerp(blue, 1.0 - exp(minf(0.0, h - reef * 2.2 - patch * 0.9) / 3.8))
		var shoal := smoothstep(0.19, 0.85, reef + grain * 0.55) * (1.0 - smoothstep(2.0, 12.0, -h))
		tint = tint.lerp(Color("57bbb1"), 0.38 * shoal)
		var wash := maxf(0.0, 0.42 * gradient.length() + 0.43 * patch)
		var foam := (1 - smoothstep(0.06, 0.63 + wash * 0.45, -h)) * (0.54 + 0.22 * grain)
		tint = tint.lerp(Color("eaffef"), maxf(foam, smoothstep(0.60, 0.88, glitter) * 0.21))
		n = Vector3(0.032 * grain, 1.0, 0.055 * ripple).normalized()
		lighting = 1.0 + 0.11 * ripple + 0.16 * reef + 0.20 * grain - 0.12 * shadow
	else:
		var warmth := temperature - 0.65 * h
		var turf := _dry.lerp(_meadow, smoothstep(0.045, 0.32, wet))
		turf = turf.lerp(_canopy, smoothstep(0.32, 0.85, wet))
		var stripe := sin(2.65 * h + 0.75 * patch) * 0.12
		var rock := _stone.lerp(Color("d6ccb6"), clampf(0.27 + patch * 0.33 + stripe, 0.0, 0.77))
		rock = rock.lerp(Color("909ea5"), smoothstep(0.35, 0.57, slope) * 0.61)
		tint = turf.lerp(rock, smoothstep(0.205, 0.49, slope + 0.065 * grain))
		var beach := (1 - smoothstep(0.08, 1.9 + patch, h)) * (1 - smoothstep(0.23, 0.55, slope))
		tint = tint.lerp(Color("e4d5b3"), beach)
		var frost := 1.0 - smoothstep(-5.5, 2.7, warmth + 2.0 * patch + 0.74 * grain)
		frost *= 1.0 - smoothstep(0.36, 0.70, slope)
		tint = tint.lerp(Color("dbeafa").lerp(Color("eef6f9"), smoothstep(-0.1, 0.7, n.dot(SUN))), frost)
		lighting = 0.93 + 0.09 * n.dot(SUN) + 0.22 * grain - 0.105 * shadow
		lighting += stripe * smoothstep(0.24, 0.46, slope)
		lighting -= 0.085 * smoothstep(0.0, 0.5, hollow)
	_normal[i] = n
	# glTF COLOR_0 is linear. Applying the shadow to sRGB first crushes midtones.
	_paint[i] = (_linear(tint) * Color(lighting, lighting, lighting)).clamp()


func _linear(color: Color) -> Color:
	color.a = 1.0
	return color.clamp().srgb_to_linear()


func _commit(mesh: Array, points: PackedVector3Array, normals: PackedVector3Array, colors: PackedColorArray, indices: PackedInt32Array) -> void:
	var arrays := []
	arrays.resize(Mesh.ARRAY_MAX)
	arrays[Mesh.ARRAY_VERTEX] = points
	arrays[Mesh.ARRAY_NORMAL] = normals
	arrays[Mesh.ARRAY_COLOR] = colors
	arrays[Mesh.ARRAY_INDEX] = indices
	mesh.append(arrays)


func _walls(mesh: Array) -> void:
	# The bedding planes run horizontally through the whole block. Clip each
	# one at the bed, then add a thin soil cap and the water column above it.
	const HORIZONS := [0.0, 0.007, 0.008, 0.016, 0.017, 0.020, 0.021, 0.032,
		0.033, 0.043, 0.044, 0.046, 0.047, 0.060, 0.061, 0.080, 0.081, 0.11, 0.112, 0.27]
	const BANDS := ["645e5c", "78706d", "817873", "77706d", "817873", "78716f", "817873",
		"79716f", "827a76", "79716f", "817974", "79716f", "827a75", "78706c", "817973",
		"79716f", "837a75", "78716e", "827975", "78716e"]
	var colors: Array[Color] = []
	for band in BANDS:
		colors.append(Color(band))
	var corners := [0, CELLS, STRIDE * STRIDE - 1, STRIDE * CELLS, 0]
	var points := PackedVector3Array()
	var normals := PackedVector3Array()
	var paint := PackedColorArray()
	var indices := PackedInt32Array()
	var rows := HORIZONS.size() + 6
	for side in 4:
		var first: int = corners[side]
		var step := int((corners[side + 1] - first) / CELLS)
		var normal := Vector3.UP.cross(_top[first + step] - _top[first]).normalized()
		var boundary := PackedInt32Array()
		for j in STRIDE:
			var index := first + j * step
			if j > 0:
				var previous := index - step
				var key := (mini(index, previous) << 16) | maxi(index, previous)
				if _coast.has(key):
					boundary.append(_coast[key])
			boundary.append(index)
		for column in boundary.size():
			var i := boundary[column]
			var point := _top[i]
			var bed := maxf(0.005, point.y + minf(0.0, _height[i]) * _height_scale(Vector2(point.x, point.z) / WIDTH))
			# At the last 30 micrometres of the cutaway, close the soil cap
			# directly against the surface instead of squeezing in four bands.
			if point.y - bed < 0.00003:
				bed = point.y
			var offset := points.size()
			var fault := 0.0041 * _noise.get_noise_2d(point.x * 7.3, point.z * 7.3)
			var grain := _noise.get_noise_2d(point.x * 86.0, point.z * 86.0)
			for j in HORIZONS.size():
				var level: float = HORIZONS[j]
				level += fault * smoothstep(0.0, 0.032, level)
				point.y = minf(bed - 0.003, level)
				points.append(point)
				paint.append(_linear(colors[j] * (0.98 + grain * 0.055)))
			# Sharp contact between sediment and the cyan cut face.
			point.y = bed
			points.append(point)
			paint.append(_linear(Color("d8c297")))
			var water := _top[i].y - bed
			for t: float in [0.0, 0.35, 0.85, 0.972, 1.0]:
				point.y = bed + water * t
				points.append(point)
				var shade := Color("235097").lerp(Color("66bbd3"), t)
				if t == 1.0:
					shade = Color("baf5e6")
				paint.append(_linear(shade * (0.98 + 0.035 * grain)))
			for row in rows:
				normals.append(normal)
				if column == 0 or row == 0:
					continue
				var c := offset + row
				var d := c - rows
				if points[c].y > points[c - 1].y:
					indices.append(c - rows - 1)
					indices.append(c - 1)
					indices.append(c)
				if points[d].y > points[d - 1].y:
					indices.append(d - 1)
					indices.append(c)
					indices.append(d)
	var base := points.size()
	for i in 4:
		var point := _top[corners[i]]
		point.y = 0.0
		points.append(point)
		normals.append(Vector3.DOWN)
		paint.append(_linear(Color("635c59")))
	indices.append_array(PackedInt32Array([base, base + 3, base + 2, base, base + 2, base + 1]))
	_commit(mesh, points, normals, paint, indices)
