"""Replay the active City Bikes JSONL journal and its three retained segments."""
import json
import os

if os.name == "nt":
    import ctypes
    from ctypes import wintypes
    import msvcrt

    _kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    _create_file = _kernel.CreateFileW
    _create_file.argtypes = (wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD, wintypes.LPVOID,
                             wintypes.DWORD, wintypes.DWORD, wintypes.HANDLE)
    _create_file.restype = wintypes.HANDLE
    _close_handle = _kernel.CloseHandle
    _close_handle.argtypes = (wintypes.HANDLE,)
    _close_handle.restype = wintypes.BOOL
    _invalid_handle = wintypes.HANDLE(-1).value


def _open_segment(path):
    if os.name != "nt":
        return path.open("rb")

    generic_read, open_existing = 0x80000000, 3
    share_read_write_delete = 1 | 2 | 4
    handle = _create_file(str(path), generic_read, share_read_write_delete,
                          None, open_existing, 0, None)
    if handle == _invalid_handle:
        raise ctypes.WinError(ctypes.get_last_error())
    try:
        descriptor = msvcrt.open_osfhandle(handle, os.O_RDONLY | os.O_BINARY)
    except OSError:
        _close_handle(handle)
        raise
    return os.fdopen(descriptor, "rb")


def _snapshot(path):
    segments = []
    for suffix in (".3", ".2", ".1", ""):
        segment = path.with_name(path.name + suffix)
        try:
            info = segment.stat()
            signature = (info.st_dev, info.st_ino, info.st_size, info.st_mtime_ns)
        except FileNotFoundError:
            signature = None
        segments.append((suffix, segment, signature))
    return segments


def _read_stably(path, read):
    for _ in range(4):
        before = _snapshot(path)
        try:
            result = read(before)
        except (FileNotFoundError, ValueError):
            if _snapshot(path) == before:
                raise
            continue
        if _snapshot(path) == before:
            return result
    raise ValueError("Journal changed repeatedly during replay. Retry once recording is idle.")


class _MalformedRecord(ValueError):
    def __init__(self, message, line):
        super().__init__(message)
        self.line = line

    def identity(self, field):
        # The recorder puts the identity near the start of each JSON object.
        # Decode complete properties from the prefix without accepting the row.
        rest = self.line.decode("utf-8-sig", errors="replace").lstrip()
        if not rest.startswith("{"):
            return None
        rest = rest[1:].lstrip()
        decoder = json.JSONDecoder()
        try:
            while rest:
                name, end = decoder.raw_decode(rest)
                rest = rest[end:].lstrip()
                if not isinstance(name, str) or not rest.startswith(":"):
                    break
                rest = rest[1:].lstrip()
                value, end = decoder.raw_decode(rest)
                if name == field:
                    return value if isinstance(value, str) and value else None
                rest = rest[end:].lstrip()
                if not rest.startswith(","):
                    break
                rest = rest[1:].lstrip()
        except ValueError:
            pass
        return None


def _entries(segments):
    if all(signature is None for _, _, signature in segments):
        raise FileNotFoundError(f"No journal segments found for {segments[-1][1].name}")
    for suffix, segment, signature in segments:
        if signature is None:
            continue
        with _open_segment(segment) as stream:
            for number, line in enumerate(stream, 1):
                if not line.strip():
                    continue
                try:
                    row = json.loads(line.decode("utf-8-sig"))
                    if not isinstance(row, dict):
                        raise ValueError("Expected a journal object")
                except ValueError as error:
                    row = _MalformedRecord(f"{segment.name} line {number}: {error}", line)
                yield suffix, row


def read_rows(path):
    entries = _read_stably(path, lambda segments: list(_entries(segments)))
    for _, row in entries:
        if isinstance(row, ValueError):
            raise row
        yield row


def read_capture(path, identity_field, requested=None, *, include=None, legacy_close=None):
    """Keep the requested or latest capture, failing on errors within it."""
    return _read_stably(path, lambda segments: _select_capture(
        segments, identity_field, requested, include, legacy_close))


def _select_capture(segments, identity_field, requested, include, legacy_close):
    selected = last_identity = last_segment = pending_error = closed_at = None
    errors = {}
    rows = []
    for offset, (segment, row) in enumerate(_entries(segments)):
        if isinstance(row, _MalformedRecord):
            identity = row.identity(identity_field)
            if identity:
                errors[identity] = (offset, row)
                pending_error = None
                last_identity, last_segment = identity, segment
                if (requested is None or identity == requested) and identity != selected:
                    selected, closed_at = identity, None
                    rows.clear()
                if identity == selected and legacy_close is not None and row.identity("eventName") == legacy_close:
                    closed_at = offset
                continue
            error = row
        else:
            identity = row.get(identity_field)
            error = None if isinstance(identity, str) and identity else ValueError(
                f"Journal record has no {identity_field} identity")
        if error:
            if last_identity is not None and last_segment == segment:
                errors[last_identity] = (offset, error)
            pending_error = (segment, offset, error)
            continue
        event = row.get("eventName")
        opening_marker = event in ("capture_started", "city_loaded")
        eligible = (requested is None or identity == requested) and (not include or include(row))
        later_capture = (
            eligible and identity == selected and legacy_close is not None
            and ((opening_marker and bool(rows)) or (closed_at is not None and event != legacy_close))
        )
        if later_capture:
            rows.clear()
            # An explicit marker opens a capture at this row. A legacy close
            # opens the next capture after the last closing row.
            earlier_error = errors.get(identity)
            if earlier_error is not None and (opening_marker or earlier_error[0] <= closed_at):
                del errors[identity]
        if pending_error is not None:
            broken_segment, broken_at, broken_row = pending_error
            if opening_marker and (identity != last_identity or later_capture):
                if last_identity is not None and last_identity != identity:
                    errors[last_identity] = (broken_at, broken_row)
            elif broken_segment == segment or identity == last_identity:
                errors[identity] = (broken_at, broken_row)
            pending_error = None
        last_identity, last_segment = identity, segment
        if not eligible:
            continue
        if identity != selected:
            selected = identity
            rows.clear()
        rows.append(row)
        closed_at = offset if legacy_close is not None and event == legacy_close else None
    if pending_error is not None:
        _, broken_at, broken_row = pending_error
        if last_identity is None:
            raise broken_row
        errors[last_identity] = (broken_at, broken_row)
    if selected in errors:
        raise errors[selected][1]
    return selected, rows
