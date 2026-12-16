extends RefCounted
## One page at a time. Only the accepted world in FieldGuide grants credit.
const FieldGuide = preload("res://Ecobox/FieldGuide.gd")
const SIZE := Vector2(0.506, 0.376)
const ROW := -0.137
const HEIGHT := 0.041
# Centre and label width, in metres. A 4 mm frame surrounds each button.
const BUTTONS := {
	"Back": Vector2(-0.172, 0.090), "Forward": Vector2(-0.066, 0.090),
	"Here": Vector2(0.064, 0.142), "Close": Vector2(0.187, 0.080)
}
var index := -1
var _panel: Node3D
var _guide: FieldGuide


func _init(panel: Node3D, guide: FieldGuide) -> void:
	_panel = panel
	_guide = guide


func open() -> void:
	if index < 0:
		index = maxi(0, _guide.next_present(-1))
	_panel.show()
	refresh()


func close() -> void:
	_panel.hide()


func _show_only(group: String, active: String) -> void:
	for child: Node3D in _panel.get_node(group).get_children():
		child.visible = child.name == active


func refresh() -> void:
	if not _panel.visible:
		return
	var known := _guide.seen(index)
	_show_only("Pages", "Page%d" % index)
	_show_only("Specimens", "Model%d" % index if known else "")
	_panel.get_node("Mystery").visible = not known
	_show_only("State", "Now" if _guide.present(index) else ("Seen" if known else "Missing"))
	_show_only("Region", "Place%d" % _guide.first_region(index) if known else "Unknown")
	var digits := "%02d" % _guide.count()
	for i in 2:
		_show_only("Progress/Digit%d" % i, "N" + digits[i])


func tap(target: Node3D) -> void:
	if not _panel.visible or target.get_parent() != _panel:
		return
	match target.name:
		&"Back": index = wrapi(index - 1, 0, FieldGuide.COUNT)
		&"Forward": index = wrapi(index + 1, 0, FieldGuide.COUNT)
		&"Here":
			var next := _guide.next_present(index)
			if next >= 0:
				index = next
		&"Close":
			close()
			return
		_: return
	refresh()


func hit(local: Vector3) -> bool:
	if not _panel.visible or absf(local.x) > SIZE.x * 0.5 or absf(local.y) > SIZE.y * 0.5:
		return false
	if absf(local.y - ROW) <= HEIGHT * 0.5 + 0.004:
		for key: String in BUTTONS:
			var slot: Vector2 = BUTTONS[key]
			if absf(local.x - slot.x) <= slot.y * 0.5 + 0.004:
				tap(_panel.get_node(key))
				break
	return true
