extends RefCounted
## Bake the PC bed and water shaders into linear glTF vertex colours at reset.
## One instance per terrain worker. All positions and water depths are metres.

# Linear midtones of the sand, loam, scree and rock layers in TerrainDetail.cs.
const SAND := Vector3(0.77, 0.59, 0.34)
const LOAM := Vector3(0.265, 0.123, 0.061)
const SCREE := Vector3(0.32, 0.285, 0.25)
const ROCK := Vector3(0.32, 0.383, 0.408)
const SKY := Vector3(0.45, 0.70, 0.91)
const WHITE := Vector3(0.90, 0.99, 1.0)
const WAVE_A := Vector2(1.113, 0.0)
const WAVE_B := Vector2(1.125, 0.972)
const WAVE_C := Vector2(1.64, -2.214)

# Read immediately after surface() to use the same waves for normals and light.
var normal := Vector3.UP
var _size: float
var _stride: int
var _pitch: float
var _salinity: float
var _wave_scale: float
var _frame: Transform2D
var _air: float
var _slope_a: Vector2
var _slope_b: Vector2
var _slope_c: Vector2
var _wash_gain: float
var _shoal_gain: float
var _caustic_gain: float


func _init(meters: float, stride: int, salinity: float, wind: float, axis := Vector2.RIGHT) -> void:
	_size = meters
	_stride = stride
	_pitch = meters / (stride - 1)
	_salinity = salinity
	var scale := pow(meters / 256.0, 0.23)
	_wave_scale = 64.0 / meters * scale
	_air = smoothstep(0.0, 2.5, wind)
	var gain := (0.78 + 0.32 * _air) * scale
	# Local +X follows the strongest current, or the wind in sheltered
	# basins. Rotate the three gradients into tray space once before baking.
	_frame = Transform2D(axis, Vector2(-axis.y, axis.x), Vector2.ZERO)
	_slope_a = _slope_wave(_frame.basis_xform(WAVE_A), 0.074 * gain)
	_slope_b = _slope_wave(_frame.basis_xform(WAVE_B), 0.041 * gain)
	_slope_c = _slope_wave(_frame.basis_xform(WAVE_C), 0.018 * gain)
	_wash_gain = 1.0 - smoothstep(0.28, 0.89, _pitch * 0.176 * sqrt(2.0))
	_shoal_gain = 1.0 - smoothstep(0.28, 0.89, _pitch * Vector2(0.049, 0.088).length())
	_caustic_gain = 0.36 * (1.0 - smoothstep(0.55, 1.95, _pitch))


func _slope_wave(k: Vector2, amplitude: float) -> Vector2:
	var phase_width := (absf(k.x) + absf(k.y)) * _pitch * _wave_scale
	return k * (amplitude * (1.0 - smoothstep(0.45, 1.8, phase_width)))


# Sample the four compass points at a fixed metric radius. Interpolate the
# heights before classifying the shelf, including when the radius is subcell.
func _cross(h: PackedFloat32Array, i: int, radius: float) -> Vector4:
	var offset := radius / _pitch
	var n := floori(offset)
	var t := offset - n
	var row := i - i % _stride
	var end := row + _stride - 1
	var last := _stride * (_stride - 1) + i - row
	var first := i - row
	var step := n * _stride
	return Vector4(
		lerpf(h[maxi(row, i - n)], h[maxi(row, i - n - 1)], t),
		lerpf(h[mini(end, i + n)], h[mini(end, i + n + 1)], t),
		lerpf(h[maxi(first, i - step)], h[maxi(first, i - step - _stride)], t),
		lerpf(h[mini(last, i + step)], h[mini(last, i + step + _stride)], t))


func surface(h: PackedFloat32Array, i: int, p: Vector2, gradient: Vector2,
		hollow: float, shadow: float, marine: bool, relief: float) -> Color:
	var depth := maxf(0.0, -h[i])
	# Initial soil in sim_init_terrain is determined over an 18 m hollow.
	var outer := _cross(h, i, 18.0)
	var basin := (outer.x + outer.y + outer.z + outer.w) * 0.25 + depth
	var sediment := 0.46 + 1.25 * smoothstep(-1.2, 1.2, basin)
	var slope := gradient / (2.0 * _pitch)
	if _pitch < 3.0:
		var rise := _cross(h, i, 3.0)
		slope = Vector2(rise.y - rise.x, rise.w - rise.z) / 6.0
	var incline := rad_to_deg(atan(slope.length()))
	var bed := _bed(p, depth, incline, sediment)
	var sun := Vector3(-slope.x, 1.0, -slope.y).normalized().dot(Vector3(-0.51, 0.77, 0.38))
	bed *= 0.83 + 0.28 * sun - 0.18 * shadow - 0.09 * smoothstep(0.0, 0.6, hollow)

	# Keep the water plane flush with the cut faces and moving foam.
	# Bake the three cross-swells as normals, including the sharper lip.
	var q := _frame.basis_xform_inv(p) * _wave_scale
	var a := q.dot(WAVE_A)
	var b := q.dot(WAVE_B)
	var c := q.dot(WAVE_C)
	var w := Vector3(sin(a), sin(b), sin(c))
	var waves := _slope_a * cos(a) * (1.0 + 0.38 * w.x) + _slope_b * cos(b) + _slope_c * cos(c)
	waves *= minf(smoothstep(0.06, 0.72, depth), 3.0 * depth * relief)
	q += Vector2(0.36, -0.25) * w.y + Vector2(-0.14, 0.19) * w.z
	var drift := 0.5 + 0.5 * _sand_noise(q * 0.72)
	var surf := Vector3.ZERO
	if marine and depth < 1.16:
		surf = _breaker(h, i, depth, gradient, w, drift)
		waves += gradient.normalized() * surf.z
	normal = Vector3(-waves.x, 1.0, -waves.y).normalized()
	# glTF has no screen-space ray. Bake the path for a 45 degree view,
	# retaining the full continuous column even where the cut face is clipped.
	var water := _transmit(bed, depth, depth * sqrt(2.0), false)
	var polish := 0.052 * smoothstep(0.056, 0.135, waves.dot(Vector2(0.51, 0.86)))
	var ridge := 0.72 * w.x + 0.28 * w.y
	var sea := smoothstep(0.35, 1.35, depth)
	polish *= 1.0 - 0.36 * sea * smoothstep(0.18, 0.88, -ridge)
	# Finer wind facets fall below the mesh footprint. Integrate their
	# specular energy into the broad crest instead of aliasing the normals.
	polish += sea * (0.032 + 0.079 * drift + 0.021 * _air) * smoothstep(0.52, 0.96, ridge)
	water += SKY * (0.035 + polish + surf.y)
	var min_depth := lerpf(0.022, 0.14, smoothstep(18.0, 36.0, incline))
	var aa := minf(min_depth, gradient.length() * 0.25)
	var edge := smoothstep(-aa, 0.065 + aa, depth - min_depth)
	var rgb := bed.lerp(water.lerp(WHITE, surf.x), edge)
	return Color(rgb.x, rgb.y, rgb.z).clamp()


# Foam coverage, retreat film and shoreward slope from water_cutaway.gdshader.
func _breaker(h: PackedFloat32Array, i: int, depth: float, gradient: Vector2,
		w: Vector3, drift: float) -> Vector3:
	var incline := rad_to_deg(atan(gradient.length() / (2.0 * _pitch)))
	var coast := (1.0 - smoothstep(10.0, 23.0, incline)) * smoothstep(0.0, 0.045, depth)
	coast *= 1.0 - smoothstep(0.82, 1.16, depth)
	if coast <= 0.0:
		return Vector3.ZERO
	var shelf := -_cross(h, i, 5.0)
	var open := smoothstep(0.04, 0.32, shelf.x) + smoothstep(0.04, 0.32, shelf.y)
	open += smoothstep(0.04, 0.32, shelf.z) + smoothstep(0.04, 0.32, shelf.w)
	var grade := Vector2(shelf.x - shelf.y, shelf.z - shelf.w).length() * 0.1
	coast *= smoothstep(1.05, 2.0, open) * smoothstep(0.002, 0.018, grade) * (1.0 - smoothstep(0.27, 0.424, grade))
	if coast <= 0.0:
		return Vector3.ZERO
	# The square root bends successive fronts along the isobaths and
	# compresses their spacing towards land. Sub-cell lace averages to 21%.
	var shoal := sqrt(depth + 0.06)
	var phase := 3.1 * (shoal - 0.59) + 0.13 * w.y + 0.28 * (drift - 0.5)
	var footprint := 0.3875 * (absf(gradient.x) + absf(gradient.y)) / shoal
	var resolved := 1.0 - smoothstep(0.11, 0.38, footprint)
	var d := phase - roundf(phase)
	var crest := 1.0 - smoothstep(0.024, 0.123 + footprint, absf(d))
	var wash := smoothstep(-0.06, 0.10, d) * (1.0 - smoothstep(0.12, 0.47, d))
	var broken := smoothstep(0.10, 0.78, drift + 0.19 * w.z)
	var coverage := crest * (0.38 + 0.46 * broken) + wash * (0.045 + 1.12 * 0.21)
	var strength := coast * 0.88 * (0.78 + 0.28 * _air)
	var fade := 1.0 - smoothstep(0.32, 1.12, depth)
	var foam := minf(0.83, strength * lerpf(0.12, coverage, resolved) * (0.34 + 0.66 * fade))
	var retreat := -1.38 * depth + 0.12 * drift
	var sheen := 1.0 - smoothstep(0.03, 0.24 + footprint, absf(retreat - roundf(retreat)))
	return Vector3(foam, sheen * strength * fade * resolved * 0.0476, strength * resolved * 0.088 * sin(TAU * d))


func wall(depth: float, t: float, p: Vector2) -> Color:
	depth = maxf(0.0, depth)
	var bed := _bed(p, depth, 0.0, 1.0)
	var rgb := _transmit(bed, depth, depth * (1.0 + 0.64 * (1.0 - t)), true)
	var rim := smoothstep(0.97, 1.0, t)
	var side := (0.5 - minf(absf(p.x), absf(p.y)) / _size) * 64.0
	var bevel := 1.0 - smoothstep(0.0, 0.095, side)
	rgb += SKY * (0.035 + 0.13 * t + 0.60 * rim + 0.32 * bevel)
	return Color(rgb.x, rgb.y, rgb.z).clamp()


# water_cutaway.gdshader: dissolved colour, optical compression and the
# clear layer on the cross section. Suspended sediment starts at zero.
func _transmit(bed: Vector3, depth: float, path: float, side: bool) -> Vector3:
	var optical := 12.0 * (1.0 - exp(-path / 12.0))
	var deep := smoothstep(2.0, 9.5, optical)
	var salt := _salinity * (1.0 - smoothstep(-2.5, 0.3, -depth))
	var fresh := 1.0 - smoothstep(0.15, 0.72, salt)
	var trans := Vector3(lerpf(0.065, 1.0, exp(-(0.43 - fresh * 0.045) * optical)),
		exp(-(0.022 + 0.096 * deep) * optical), exp(-(0.012 + 0.034 * fresh) * optical))
	var dye := 1.0 - trans.x
	var luma := bed.dot(Vector3(0.299, 0.587, 0.114))
	var tint := Vector3(0.018, 0.31, 0.44).lerp(Vector3(0.038, 0.062, 0.79), deep)
	tint.z *= 1.0 - 0.32 * fresh
	var transmitted := bed * trans + tint * (luma * dye)
	if side:
		var window := bed * Vector3(0.26, 0.93, 1.0) + Vector3(0.0, 0.075, 0.43) * luma
		transmitted = transmitted.lerp(window, 0.60)
	return transmitted + Vector3(0.002, 0.024, 0.045) * dye


func _bed(p: Vector2, depth: float, incline: float, sediment: float) -> Vector3:
	# The old square value-noise lattice coupled colour, slope and gravel.
	# Keep these bands in world metres, and warp only the material lookup.
	var q := Vector2(0.8 * p.x - 0.6 * p.y, 0.6 * p.x + 0.8 * p.y)
	var bar := Vector2(_sand_noise(q * 0.031 + Vector2(4.7, 4.7)),
		_sand_noise(p * 0.043 - Vector2(8.2, 8.2)))
	var shoal := _sand_noise((p + 4.2 * bar) * Vector2(0.049, 0.088)) * _shoal_gain
	var wash := 0.0
	if _wash_gain > 0.0:
		wash = _sand_noise((q + Vector2(bar.y, bar.x) * 1.6) * 0.176) * _wash_gain
	var scour := smoothstep(4.0, 31.0, incline)
	var stones := 0.13 + 0.28 * scour + 0.23 * smoothstep(-0.55, 0.61, bar.x - 0.44 * shoal)
	var silt := (0.15 + 0.22 * smoothstep(0.26, 1.55, sediment)) * (1.0 - scour)
	var sand := SAND.lerp(ROCK, smoothstep(24.0, 49.0, incline))
	var bed := sand * (1.0 - stones - silt) + LOAM * silt + SCREE * stones
	bed = sand.lerp(bed, smoothstep(0.0, 0.32, depth))
	bed *= 1.0 + 0.28 * (0.29 * wash + 0.21 * shoal)
	if _caustic_gain > 0.0:
		var caustic := p * 0.25 + bar * 0.64 + Vector2(0.42, -0.34) * wash
		var web := absf(sin(2.7 * caustic.x + sin(2.3 * caustic.y))
			+ sin(3.1 * caustic.y + 0.8 * sin(caustic.x)))
		var light := 1.0 - smoothstep(0.0, 0.18 + 0.4 * _pitch, web)
		bed *= 1.0 + _caustic_gain * light * smoothstep(0.1, 1.0, depth) * exp(-depth * 0.24)
	return bed


# Same compact triangular gradient kernel and 32-bit corner hash as
# terrain_surface.gdshader and field_sampling.gdshaderinc.
static func _sand_noise(p: Vector2) -> float:
	var cell := (p + Vector2.ONE * ((p.x + p.y) * 0.366025404)).floor()
	var d := p - cell + Vector2.ONE * ((cell.x + cell.y) * 0.211324865)
	var step := Vector2.RIGHT if d.x > d.y else Vector2.DOWN
	var value := _kernel(cell, d) + _kernel(cell + step, d - step + Vector2.ONE * 0.211324865)
	return 48.0 * (value + _kernel(cell + Vector2.ONE, d - Vector2.ONE * 0.577350269))


static func _kernel(cell: Vector2, d: Vector2) -> float:
	var r := 0.5 - d.length_squared()
	if r <= 0.0:
		return 0.0
	var h := (int(cell.x) * 0x9e3779b9 ^ int(cell.y) * 0x85ebca6b) & 0xffffffff
	h = ((h ^ (h >> 16)) * 0x7feb352d) & 0xffffffff
	h = ((h ^ (h >> 15)) * 0x846ca68b) & 0xffffffff
	var a := (h ^ (h >> 16)) * (TAU / 4294967296.0)
	r *= r
	return r * r * d.dot(Vector2.from_angle(a))
