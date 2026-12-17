extends RefCounted
## A small fixed pool of PC animal models. The worker has already checked every
## path against the terrain and reserved it before planting. Only local poses
## change here, at the same cadence and on the same clock as the birds.

const CAPACITY := {"sika_deer": 3, "blue_sheep": 3, "corsac_fox": 3, "egret": 2, "sea_otter": 2}
const SPEED := {"sika_deer": 0.59, "blue_sheep": 0.68, "corsac_fox": 0.88, "egret": 0.33, "sea_otter": 0.76}
const LEG_SWING := [1.0, -1.0, -1.0, 1.0]


static func animate(group: Node3D, routes: Dictionary, time: float) -> void:
	for body: Node3D in group.get_children():
		var id := String(body.name)
		body.visible = routes.has(id)
		if body.visible:
			_pose(body, routes[id], time)


static func _pose(body: Node3D, route: Dictionary, time: float) -> void:
	var points: PackedVector3Array = route.points
	var normals: PackedVector3Array = route.normals
	var size: float = route.size
	var kind: String = route.kind
	var swimming := kind == "sea_otter"
	var wading := kind == "egret"
	var distance: float = route.length / size
	var phase: float = route.phase
	# Walk, slow down, look around and turn before returning. A very short
	# stretch of usable bank still supports foraging without a rapid U-turn.
	var travel := maxf(1.2, distance / float(SPEED[kind]))
	var rest := (0.95 if swimming else 1.65) + 0.35 * sin(phase)
	var half := travel + rest
	var clock := fposmod(time + phase, 2.0 * half)
	var returning := clock >= half
	var t := fmod(clock, half)
	var u := minf(1.0, t / travel)
	var progress := smoothstep(0.0, 1.0, u)
	var turn := smoothstep(travel + 0.18 * rest, half, t)
	var weight := 4.0 * u * (1.0 - u) * minf(1.0, distance * 3.0)
	var index := (1.0 - progress if returning else progress) * (points.size() - 1)
	var a := floori(index)
	var b := mini(a + 1, points.size() - 1)
	var origin := points[a].lerp(points[b], index - a)
	var up := normals[a].lerp(normals[b], index - a).normalized()
	var yaw: float = route.yaw + PI * (turn + float(returning))
	var beat := time * 2.6 + phase
	if distance < 0.05:
		yaw = route.yaw + 0.24 * sin(beat * 0.47)
	var frame := Basis(Quaternion(Vector3.UP, up)) * Basis(Vector3.UP, yaw)
	if swimming:
		origin.y += size * 0.026 * sin(beat)
		frame *= Basis(Vector3.UP, 0.11 * sin(beat * 1.7)) * Basis(Vector3.RIGHT, 0.16 * sin(beat))
	else:
		# Leg angles follow distance travelled. Lift only the advancing feet.
		var gait := progress * distance * TAU / (0.44 if wading else 0.32)
		var swing := (0.23 if wading else 0.29) * weight * sin(gait)
		origin.y += size * 0.013 * weight * absf(sin(gait))
		var look := 0.15 * sin(beat * 0.61)
		var dip := smoothstep(0.4, 1.0, sin(beat * 0.7)) * (1.0 - weight)
		var reach := 1.54 if wading else (0.29 if kind == "corsac_fox" else 0.69)
		var nod := -reach * dip + 0.05 * sin(beat) + swing * 0.21
		var head: Node3D = body.get_child(0)
		head.basis = Basis(Vector3.UP, look) * Basis(Vector3.BACK, nod)
		for i in body.get_child_count() - 1:
			var leg: Node3D = body.get_child(i + 1)
			var side: float = LEG_SWING[i]
			leg.basis = Basis(Vector3.BACK, swing * side)
			var pivot: Vector3 = leg.get_meta("joint")
			leg.position = pivot + Vector3.UP * (0.057 * weight * maxf(0, side * cos(gait)))
	body.transform = Transform3D(frame.scaled(Vector3.ONE * size), origin)
