extends RefCounted
## All distances in the generator are world metres. Only the final projection
## compresses the relief to fit the physical PICO display volume.

const MasterHeight = preload("res://Ecobox/MasterHeight.gd")
const Water = preload("res://Ecobox/Water.gd")
const Climate = preload("res://Ecobox/Climate.gd")
const CELLS := 192
const SPANS := [250, 500, 1000]
const STRIDE := CELLS + 1
const WIDTH := 0.64
const SEA := 0.060
const MAX_SURF := 12
const MAX_SWELLS := 5
const PITCH := WIDTH / CELLS
const FORMS := ["valley", "fault", "uplifts", "shoals", "caldera", "cape", "plateau", "blocks"]
const SUN := Vector3(-0.51, 0.77, 0.38)

var latitude: int
var temperature: float
var rainfall: float
var wind: float
var salinity: float
var dominant_current := Vector2.ZERO
var wave_axis := Vector2.RIGHT
var biome: String
var landform: String

var _water: Water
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
var _ocean := PackedByteArray()
var _surf: Array[Transform3D] = []
var swells := PackedVector3Array()


static func valid_span(meters: int) -> int:
	# Migrate the old 2 km and 4 km settings to the largest supported box.
	meters = clampi(meters, SPANS[0], SPANS[-1])
	return meters if meters in SPANS else SPANS[0]


func generate(seed_value: int, meters: int, field: MasterHeight, latitude_override: int = 999) -> Array:
	_size = valid_span(meters)
	# Same 64-unit tray, 6-unit base and 0.25 vertical scale as the PC scene.
	_extent = 256.0 / _size
	_relief = 0.0025 * pow(_extent, 0.13)
	var climate := Climate.roll(seed_value)
	_climate(seed_value, climate, latitude_override)
	_height.resize(STRIDE * STRIDE)
	_top.resize(_height.size())
	_samples.resize(_height.size())
	_paint.resize(_height.size())
	_normal.resize(_height.size())
	_main_diagonal.resize(_height.size())
	for z in STRIDE:
		for x in STRIDE:
			var i := z * STRIDE + x
			var uv := Vector2(x, z) / CELLS - Vector2(0.5, 0.5)
			var h := field.elevation(uv * _size)
			_height[i] = h
			_top[i] = Vector3(uv.x * WIDTH, SEA + maxf(0, h) * _height_scale(uv), uv.y * WIDTH)
	var mesh := []
	_trace_sea(climate)
	swells.clear()
	if climate.open_sea:
		_find_swells(seed_value)
	_water = Water.new(_size, STRIDE, salinity if climate.open_sea else 0.06, wind, wave_axis)
	_surface(mesh)
	if climate.open_sea:
		_find_surf()
	else:
		_surf.clear()
	_walls(mesh)
	# Retain the heights and shoreline lookup for live latitude changes.
	return mesh


func change_latitude(seed_value: int, degrees: int, ground: Array) -> void:
	# Latitude changes temperature and land colour, never the landform,
	# bathymetry, water, wall stratigraphy, runoff or triangle topology.
	_climate(seed_value, Climate.roll(seed_value), degrees)
	for z in STRIDE:
		for x in STRIDE:
			var i := z * STRIDE + x
			if _height[i] > 0.0:
				_shade(x, z, i)
	for edge: int in _coast:
		var a := edge >> 16
		var dry := a if _height[a] > 0.0 else edge & 0xffff
		var k := _coast[edge]
		_paint[k] = _beach_color(dry)
		_paint[k + 1] = _paint[k]
	ground[0][Mesh.ARRAY_COLOR] = _paint


# Trace only submerged neighbours from the open edges. Inland hollows and
# disconnected pools retain their optical depth without coastal breakers.
func _trace_sea(climate: Dictionary) -> void:
	_ocean.resize(STRIDE * STRIDE)
	_ocean.fill(0)
	dominant_current = Vector2.ZERO
	wave_axis = Vector2.from_angle(climate.wind_angle) if is_finite(climate.wind_angle) else Vector2.RIGHT
	if not climate.open_sea:
		return
	# sim_current has only boundary inlets in this brush-free runtime.
	# Every inlet has reach 1 and the source tangent, while every interior
	# path loses strength. Find the global maximum during the edge scan.
	# The sign of current_strength encodes temperature, never direction.
	var direction := Vector2.from_angle(climate.current_angle)
	var active := absf(climate.current_strength) > 0.001 and direction.is_finite()
	var queue := PackedInt32Array()
	for k in STRIDE:
		if active and ((direction.x > 0.05 and _height[k * STRIDE] <= -0.08)
				or (direction.x < -0.05 and _height[k * STRIDE + CELLS] <= -0.08)
				or (direction.y > 0.05 and _height[k] <= -0.08)
				or (direction.y < -0.05 and _height[CELLS * STRIDE + k] <= -0.08)):
			dominant_current = direction
			wave_axis = direction
			active = false
		for i: int in [k, CELLS * STRIDE + k, k * STRIDE, k * STRIDE + CELLS]:
			if not _ocean[i] and _height[i] < -0.06:
				_ocean[i] = 1
				queue.append(i)
	var head := 0
	const STEPS := [-STRIDE, -1, 1, STRIDE]
	while head < queue.size():
		var i := queue[head]
		head += 1
		var x := i % STRIDE
		for step: int in STEPS:
			if (x == 0 and step == -1) or (x == CELLS and step == 1):
				continue
			var j := i + step
			if j >= 0 and j < _ocean.size() and not _ocean[j] and _height[j] < -0.06:
				_ocean[j] = 1
				queue.append(j)


func open_sea(uv: Vector2) -> bool:
	var cell := (uv.clamp(Vector2.ZERO, Vector2.ONE) * CELLS).round()
	return _ocean[int(cell.y) * STRIDE + int(cell.x)] != 0


# Each cached transform maps a unit rectangle centred on the water surface
# to an unobstructed strip. Local X follows the coast, +Z travels shoreward.
func surf_zones() -> Array[Transform3D]:
	return _surf


func _find_swells(seed_value: int) -> void:
	# A crest travels at most 29 mm from its centre, with a 20 x 9 mm
	# half-footprint. Certify the swept area once, never in the frame loop.
	const PAD := 14
	var rng := RandomNumberGenerator.new()
	rng.seed = seed_value ^ 0x71a3
	for attempt in 64:
		var x := rng.randi_range(PAD, CELLS - PAD)
		var z := rng.randi_range(PAD, CELLS - PAD)
		var i := z * STRIDE + x
		if not _ocean[i] or _height[i] > -1.5:
			continue
		var point := _top[i]
		var clear := true
		for other: Vector3 in swells:
			if other.distance_squared_to(point) < 0.0121:
				clear = false
				break
		if not clear:
			continue
		for row in range(z - PAD, z + PAD + 1):
			var first := row * STRIDE + x - PAD
			for j in range(first, first + PAD * 2 + 1):
				if _height[j] > -1.16:
					clear = false
					break
			if not clear:
				break
		if clear:
			swells.append(point)
			if swells.size() == MAX_SWELLS:
				return


func _find_surf() -> void:
	_surf.clear()
	var keys := _coast.keys()
	# Sample crossings in an interleaved order to cover the whole tray.
	# A fixed budget bounds work on fragmented island chains.
	for n in 512:
		var slot := (n * 173) % 512
		if slot >= keys.size():
			continue
		var key: int = keys[slot * maxi(512, keys.size()) / 512]
		var a := key >> 16
		var b := key & 0xffff
		var i := a if _height[a] < 0.0 else b
		if i < STRIDE or i >= CELLS * STRIDE or i % STRIDE in [0, CELLS]:
			continue
		var point := _top[_coast[key]]
		var shore := Vector2(point.x, point.z) / PITCH + Vector2.ONE * (CELLS * 0.5)
		var grad := Vector2(_height[i+1] - _height[i-1], _height[i+STRIDE] - _height[i-STRIDE]) * 0.5
		var grade := grad.length() * CELLS / _size
		if grade < 0.008 or grade > 0.32:
			continue
		var front := grad.normalized()
		var along := Vector2(front.y, -front.x)
		var run := clampf(0.80 / grad.length(), 1.8, 5.5)
		var lip := shore - front * 1.65
		var center := lip - front * (0.5 * run)
		if not open_sea(center / CELLS):
			continue
		var origin := Vector3((center.x - CELLS * 0.5) * PITCH, SEA, (center.y - CELLS * 0.5) * PITCH)
		if _surf.any(func(zone: Transform3D): return zone.origin.distance_squared_to(origin) < 0.0036):
			continue
		# Only the breaking lip needs the shallow foaming depth. The
		# incoming swell starts farther offshore, in deeper water.
		var shallow := sample(lip / CELLS).y
		var deep := sample((lip - front * run) / CELLS).y
		if shallow <= 0.045 or shallow > 1.16 or deep < shallow + 0.05:
			continue
		var width := 13.0 if _clear_shelf(center, front, along, 13.0, run) else 7.0
		if width == 7.0 and not _clear_shelf(center, front, along, width, run):
			continue
		var x := Vector3(along.x, 0.0, along.y) * (width * PITCH)
		var z := Vector3(front.x, 0.0, front.y) * (run * PITCH)
		_surf.append(Transform3D(Basis(x, Vector3.UP, z), origin))
		if _surf.size() == MAX_SURF:
			break


func _clear_shelf(center: Vector2, front: Vector2, along: Vector2, width: float, run: float) -> bool:
	var extent := (front.abs() * run + along.abs() * width) * 0.5
	var start := (center - extent).floor()
	var end := (center + extent).ceil()
	if minf(start.x, start.y) < 1 or maxf(end.x, end.y) >= CELLS:
		return false
	# Include every vertex of every cell touching the rectangle, even at
	# diagonal corners. Both triangle choices then remain entirely wet.
	var pad := absf(front.x) + absf(front.y)
	for z in range(int(start.y), int(end.y) + 1):
		for x in range(int(start.x), int(end.x) + 1):
			var delta := Vector2(x, z) - center
			if absf(delta.dot(along)) > width * 0.5 + pad or absf(delta.dot(front)) > run * 0.5 + pad:
				continue
			var i := z * STRIDE + x
			if _height[i] >= -0.01 or _samples[i].w >= 23.0 / 90.0:
				return false
	return true


## Barycentric sampling uses the same diagonal as the visible triangle, so
## small feet and roots touch steep slopes even along the edge of the map.
func sample(uv: Vector2) -> Vector4:
	return sample_grid(uv, _samples, _main_diagonal)


# Share immutable packed arrays with the viewer. Sampling follows the same
# triangle split as the mesh, including the clipped waterline.
func navigation_grid() -> Dictionary:
	return {"samples": _samples, "diagonal": _main_diagonal}


static func sample_grid(uv: Vector2, samples: PackedVector4Array, diagonal: PackedByteArray) -> Vector4:
	var p := uv.clamp(Vector2.ZERO, Vector2.ONE) * CELLS
	var x := mini(int(p.x), CELLS - 1)
	var z := mini(int(p.y), CELLS - 1)
	var i := z * STRIDE + x
	var u := p.x - x
	var v := p.y - z
	var a := samples[i]
	var b := samples[i + 1]
	var c := samples[i + STRIDE + 1]
	var d := samples[i + STRIDE]
	var point: Vector4
	if diagonal[i]:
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


static func temperature_at(degrees: int) -> float:
	return 29.0 - 52.0 * (1.0 - cos(deg_to_rad(degrees)))


static func biome_at(degrees: int, rain: float) -> String:
	var temp := temperature_at(degrees)
	if temp < -3.0:
		return "tundra"
	if temp < 6.0:
		return "alpine"
	if rain < 0.24:
		return "arid"
	return "rainforest" if temp > 21.0 and rain > 0.63 else "temperate"


func _climate(seed_value: int, climate: Dictionary, latitude_override: int) -> void:
	latitude = climate.latitude if latitude_override == 999 else clampi(latitude_override, -80, 80)
	temperature = temperature_at(latitude)
	wind = climate.wind
	rainfall = climate.rainfall
	salinity = climate.salinity
	landform = "basin" if seed_value == 0 else FORMS[posmod(seed_value, FORMS.size())]
	_noise.seed = seed_value & 0x7fffffff
	_noise.frequency = 1.0
	_noise.noise_type = FastNoiseLite.TYPE_SIMPLEX_SMOOTH
	_noise.fractal_type = FastNoiseLite.FRACTAL_NONE
	biome = biome_at(latitude, rainfall)
	match biome:
		"tundra": _palette("c3b59e", "a6b6a0", "779884", "a1a5a9")
		"alpine": _palette("cfb997", "a3b77e", "73977a", "a1a4a5")
		"arid": _palette("d7c39e", "c4b882", "9ea16a", "aca99e")
		"rainforest": _palette("cdba95", "a1be78", "669260", "a2a5a1")
		_: _palette("d4c09c", "acbf7b", "7a9e61", "a6a6a0")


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
	# Keep 8 neighbouring rows hot in the vertex cache. Height samples and
	# cell diagonals still use the stable row-major indices.
	const TILE := 8
	for row in range(0, CELLS, TILE):
		for column in range(0, CELLS, TILE):
			for z in range(row, mini(CELLS, row + TILE)):
				for x in range(column, mini(CELLS, column + TILE)):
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
	_paint.append(_beach_color(dry))
	_paint.append(_paint[k])
	return k


func _beach_color(dry: int) -> Color:
	var beach := 1.0 - smoothstep(0.22, 0.60, _samples[dry].w)
	return _paint[dry].lerp(_linear(Color("deceb0")), beach * 0.69)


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
	if h <= 0.0:
		_paint[i] = _water.surface(_height, i, p, gradient, hollow, shadow, _ocean[i] != 0, _height_scale(p / _size) * 100.0)
		_normal[i] = _water.normal
		return
	var tint: Color
	var lighting: float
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
				point.y = _top[i].y if t == 1.0 else bed + water * t
				points.append(point)
				paint.append(_water.wall(-_height[i], t, Vector2(point.x, point.z) * (_size / WIDTH)))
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
