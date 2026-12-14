extends RefCounted

const ORTHOGONAL_TOLERANCE := 0.00001


static func encode(pose: Transform3D) -> Dictionary:
	var basis := pose.basis
	var scale := Vector3(basis.x.length(), basis.y.length(), basis.z.length())
	if not pose.is_finite() or not positive(scale) or basis.determinant() <= 0.0:
		return {"error": "the transform has nonfinite, zero-length or mirrored axes."}
	var orientation := Basis(basis.x / scale.x, basis.y / scale.y, basis.z / scale.z)
	var shear := maxf(absf(orientation.x.dot(orientation.y)), maxf(absf(orientation.x.dot(orientation.z)), absf(orientation.y.dot(orientation.z))))
	if shear > ORTHOGONAL_TOLERANCE:
		return {"error": "the transform contains shear. Use orthogonal local axes."}
	var rotation := orientation.orthonormalized().get_rotation_quaternion().normalized()
	return {"position": array3(pose.origin), "rotation": [rotation.x, rotation.y, rotation.z, rotation.w], "scale": array3(scale)}


static func positive(value: Vector3) -> bool:
	return value.is_finite() and value.x > 0.0 and value.y > 0.0 and value.z > 0.0


static func array3(value: Vector3) -> Array:
	return [value.x, value.y, value.z]
