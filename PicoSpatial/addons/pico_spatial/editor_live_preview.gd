@tool
extends RefCounted

signal message(text: String)
signal device_event(event: Dictionary)
signal failed(reason: String)
signal status_changed(state: State, detail: String)

enum State { CONNECTED, SENDING, APPLIED, BLOCKED, RESTART_REQUIRED }

const Exporter = preload("scene_exporter.gd")
const DEVICE_PORT := 38671
const MAX_FRAME := 32 * 1024 * 1024
const CHUNK := 64 * 1024
const SNAPSHOT_INTERVAL_MS := 400
const TIMEOUT_MS := 45000

var port := 0
var token := ""
var applied_revision := 0
var _root: WeakRef
var _window: Dictionary
var _server := TCPServer.new()
var _peer: StreamPeerTCP
var _authenticated := false
var _connect_deadline := 0
var _hello_deadline := 0
var _ack_deadline := 0
var _next_scan := 0
var _revision := 0
var _pending := 0
var _pending_fingerprint := ""
var _applied_fingerprint := ""
var _rejected_fingerprint := ""
var _rejected_reason := ""
var _pending_nodes := {}
var _applied_nodes := {}
var _state := State.CONNECTED
var _detail := ""
var _incoming := PackedByteArray()
var _outgoing := PackedByteArray()
var _sent := 0


func start(root: Node3D, window: Dictionary) -> Error:
	var error := _server.listen(0, "127.0.0.1")
	if error != OK:
		return error
	token = Crypto.new().generate_random_bytes(32).hex_encode()
	if token.length() != 64:
		stop()
		return ERR_CANT_CREATE
	port = _server.get_local_port()
	_root = weakref(root)
	_window = window.duplicate(true)
	return OK


func wait_for_device() -> void:
	if not _authenticated:
		_connect_deadline = Time.get_ticks_msec() + TIMEOUT_MS


func is_device_connected() -> bool:
	return _authenticated


func get_applied_node(id: String) -> Node3D:
	var root := _root.get_ref() as Node3D if _root else null
	if root == null or not _applied_nodes.has(id):
		return null
	var node := instance_from_id(_applied_nodes[id]) as Node3D
	return node if is_instance_valid(node) and (node == root or root.is_ancestor_of(node)) else null


func stop() -> void:
	_server.stop()
	_drop_peer()
	_root = null
	token = ""


func _drop_peer() -> void:
	if _peer:
		_peer.disconnect_from_host()
	_peer = null
	_authenticated = false
	_incoming.clear()
	_outgoing.clear()


func poll() -> void:
	if not _server.is_listening():
		return
	var now := Time.get_ticks_msec()
	if _connect_deadline > 0 and now > _connect_deadline:
		_abort("Device did not connect to the preview. Check ADB and restart Play to PICO.")
		return
	if not _peer and _server.is_connection_available():
		_peer = _server.take_connection()
		_peer.big_endian = true
		_hello_deadline = now + 3000
	if not _peer:
		return
	_peer.poll()
	if _peer.get_status() != StreamPeerTCP.STATUS_CONNECTED:
		_peer_failed("Preview device disconnected.")
		return
	if not _authenticated and now > _hello_deadline:
		_drop_peer()
		return
	if not _receive():
		return
	if not _authenticated:
		return
	if _pending and now > _ack_deadline:
		_abort("The device timed out applying scene revision %d." % _pending)
		return
	if not _pending and now >= _next_scan:
		_scan()
		_next_scan = Time.get_ticks_msec() + SNAPSHOT_INTERVAL_MS
	if not _outgoing.is_empty():
		_send_chunk()


func _receive() -> bool:
	var available := mini(_peer.get_available_bytes(), MAX_FRAME + 4 - _incoming.size())
	if available > 0:
		var read := _peer.get_partial_data(mini(available, CHUNK))
		if read[0] != OK:
			_peer_failed("Could not read from the preview device.")
			return false
		_incoming.append_array(read[1])
	# Bound work per editor frame across both queued and fragmented frames.
	for i in 64:
		if _incoming.size() < 4:
			break
		var length := (_incoming[0] << 24) | (_incoming[1] << 16) | (_incoming[2] << 8) | _incoming[3]
		if length <= 0 or length > MAX_FRAME or (not _authenticated and length > 1024):
			_peer_failed("Invalid preview frame length.")
			return false
		if _incoming.size() < length + 4:
			break
		var json := JSON.new()
		var parsed := json.parse(_incoming.slice(4, 4 + length).get_string_from_utf8())
		_incoming = _incoming.slice(4 + length)
		if parsed != OK or not json.data is Dictionary:
			_peer_failed("Invalid preview message.")
			return false
		_handle(json.data)
		if not _peer:
			return false
	return true


func _handle(data: Dictionary) -> void:
	var kind: Variant = data.get("type")
	if not kind is String:
		_peer_failed("Invalid preview message type.")
		return
	if not _authenticated:
		var version: Variant = data.get("version")
		var is_v1 := _is_integer(version) and int(version) == 1
		var supplied_token: Variant = data.get("token")
		if kind != "hello" or not is_v1 or not supplied_token is String or supplied_token != token:
			_drop_peer()
			return
		_authenticated = true
		_connect_deadline = 0
		message.emit("Preview device connected.")
		_set_status(State.CONNECTED, "Waiting for the first scene update.")
		return
	var revision: Variant = data.get("revision")
	if not _is_integer(revision) or revision <= 0:
		_abort("Device sent an invalid scene revision.")
		return
	match kind:
		"ack", "error":
			if revision != _pending:
				_abort("Device replied to an unexpected scene revision.")
				return
			_pending = 0
			if kind == "ack":
				applied_revision = int(revision)
				_applied_fingerprint = _pending_fingerprint
				_applied_nodes = _pending_nodes
				_rejected_fingerprint = ""
				_rejected_reason = ""
				message.emit("Device applied scene revision %d." % applied_revision)
				_set_status(State.APPLIED, "")
			else:
				_rejected_fingerprint = _pending_fingerprint
				_rejected_reason = "Device rejected revision %d: %s" % [int(revision), data.get("message", "Unknown error")]
				_issue(_rejected_reason)
			_pending_nodes = {}
		"event":
			if revision == applied_revision and _valid_event(data):
				device_event.emit(data)
		_:
			_abort("Unrecognized preview message type.")


func _is_integer(value: Variant) -> bool:
	return value is int or (value is float and is_finite(value) and value == int(value))


func _valid_event(data: Dictionary) -> bool:
	var kind: Variant = data.get("kind")
	var id: Variant = data.get("id")
	if kind not in ["tap", "drag", "selection"] or not data.has("id"):
		return false
	if not (id is String and not id.is_empty()) and not (id == null and kind == "selection"):
		return false
	if kind == "drag":
		var delta: Variant = data.get("delta")
		if not delta is Array or delta.size() != 3:
			return false
		for axis: Variant in delta:
			if not (axis is float or axis is int) or not is_finite(axis):
				return false
	return true


func _scan() -> void:
	var root := _root.get_ref() as Node3D
	if root == null:
		_abort("The preview scene was closed.")
		return
	var result := Exporter.build_scene(root)
	if not result.ok:
		_issue("Preview validation: " + "; ".join(result.errors))
		return
	if result.scene.window != _window:
		_issue("Window settings changed. Restart preview to apply them.", State.RESTART_REQUIRED)
		return
	# Mesh paths include their byte digest, so the manifest captures asset changes too.
	var fingerprint := JSON.stringify(result.scene, "", true, true).sha256_text()
	if fingerprint == _applied_fingerprint:
		_applied_nodes = result.node_instances
		_set_status(State.APPLIED, "")
		return
	if fingerprint == _rejected_fingerprint:
		_issue(_rejected_reason)
		return
	var assets := {}
	var encoded_size := 0
	for path: String in result.assets:
		var bytes: PackedByteArray = result.assets[path]
		encoded_size += 4 * ceili(bytes.size() / 3.0)
		if encoded_size > MAX_FRAME:
			_issue("Scene exceeds the 32 MiB preview frame limit.")
			return
		assets[path] = Marshalls.raw_to_base64(bytes)
	var payload := JSON.stringify({"type": "scene", "revision": _revision + 1,
			"scene": result.scene, "assets": assets}, "", false, true).to_utf8_buffer()
	if payload.size() > MAX_FRAME:
		_issue("Scene exceeds the 32 MiB preview frame limit.")
		return
	var size := payload.size()
	_outgoing = PackedByteArray([size >> 24, (size >> 16) & 255, (size >> 8) & 255, size & 255])
	_outgoing.append_array(payload)
	_sent = 0
	_revision += 1
	_pending = _revision
	_pending_fingerprint = fingerprint
	_pending_nodes = result.node_instances
	_ack_deadline = Time.get_ticks_msec() + TIMEOUT_MS
	_set_status(State.SENDING, "Sending scene revision %d." % _pending)


func _send_chunk() -> void:
	for i in 4:
		var written := _peer.put_partial_data(_outgoing.slice(_sent, _sent + CHUNK))
		if written[0] != OK:
			_abort("Could not send the scene to the preview device.")
			return
		if written[1] == 0:
			return
		_sent += int(written[1])
		_ack_deadline = Time.get_ticks_msec() + TIMEOUT_MS
		if _sent == _outgoing.size():
			_outgoing.clear()
			return


func _issue(text: String, state := State.BLOCKED) -> void:
	if state != _state or text != _detail:
		message.emit(text)
		_set_status(state, text)


func _set_status(state: State, detail: String) -> void:
	if state != _state or detail != _detail:
		_state = state
		_detail = detail
		status_changed.emit(state, detail)


func _peer_failed(reason: String) -> void:
	if _authenticated:
		_abort(reason)
	else:
		_drop_peer()


func _abort(reason: String) -> void:
	stop()
	failed.emit(reason)
