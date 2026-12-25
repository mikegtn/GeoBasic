"""Toolkit-independent helpers used by GeoBasic's three Python UI adapters."""

import unicodedata
from itertools import count


def token_matches(token, char):
    if len(char) != 1:
        return False
    kind = token['kind']
    digit = '0' <= char <= '9'
    letter = 'A' <= char <= 'Z' or 'a' <= char <= 'z'
    if kind == 'Digit':
        return digit
    if kind == 'Letter':
        return letter
    if kind == 'Alphanumeric':
        return digit or letter
    if kind == 'Any':
        return ord(char) <= 0xffff and unicodedata.category(char) not in ('Cc', 'Cs')
    if kind == 'Literal':
        return char == token.get('literal')
    return False


def valid_secret(tokens, value):
    if tokens:
        return len(value) == len(tokens) and all(token_matches(token, char)
                                                for token, char in zip(tokens, value))
    try:
        return len(value.encode('utf-16-le')) <= 8192 and all(
            unicodedata.category(char) != 'Cc' for char in value)
    except UnicodeError:
        return False


def assemble_secret(tokens, values):
    """Insert mask literals alongside the editable cells, preserving exact text."""
    next_value = iter(values).__next__
    return ''.join(token['literal'] if token['kind'] == 'Literal' else next_value()
                   for token in tokens)


def secret_paste(tokens, value):
    """Accept a full masked value or a compact string of editable cells."""
    editable = [token for token in tokens if token['kind'] != 'Literal']
    if valid_secret(tokens, value):
        return [char for token, char in zip(tokens, value) if token['kind'] != 'Literal']
    if len(value) == len(editable) and all(token_matches(token, char)
                                         for token, char in zip(editable, value)):
        return list(value)
    return None


def fit_image(width, height, area_width, area_height):
    """Centred integer-pixel aspect fit, used for rendering and logical hit testing."""
    if min(width, height, area_width, area_height) <= 0:
        return None
    if area_width * height <= area_height * width:
        fitted_width = area_width
        fitted_height = max(1, round(height * area_width / width))
    else:
        fitted_height = area_height
        fitted_width = max(1, round(width * area_height / height))
    return ((area_width - fitted_width) // 2, (area_height - fitted_height) // 2,
            fitted_width, fitted_height)


def logical_point(rect, width, height, x, y):
    if rect is None:
        return None
    left, top, drawn_width, drawn_height = rect
    if not (left <= x < left + drawn_width and top <= y < top + drawn_height):
        return None
    return (min(width - 1, int((x - left) * width / drawn_width)),
            min(height - 1, int((y - top) * height / drawn_height)))


PIXELS_PER_SCROLL_NOTCH = 40.0

_hover_ids = count(1)


class CanvasHover:
    """Emit a hover at a stationary raster point and authorise its tooltip."""

    def __init__(self, emit, schedule, cancel_timer, show, hide):
        self.emit = emit
        self.schedule = schedule
        self.cancel_timer = cancel_timer
        self.show = show
        self.hide = hide
        self.pending = None
        self.point = None
        self.hover_id = None
        self.visible = False

    def move(self, x, y, position, modifiers):
        if position is None:
            self.clear()
            return
        point = (x, y, {**position, **modifiers})
        if self.point is not None and point[:2] == self.point[:2]:
            return
        self.clear()
        self.point = point

        def hovered():
            if point is not self.point:
                return
            self.pending = None
            self.hover_id = next(_hover_ids)
            self.emit('Hover', hoverId=self.hover_id, **point[2])

        self.pending = self.schedule(500, hovered)

    def clear(self):
        self.point = None
        self.hover_id = None
        if self.pending is not None:
            self.cancel_timer(self.pending)
            self.pending = None
        self.dismiss()

    def dismiss(self):
        if self.visible:
            self.visible = False
            self.hide()

    def tooltip(self, hover_id, text):
        if self.hover_id is None or self.hover_id != hover_id:
            return
        self.dismiss()
        if text:
            x, y, _ = self.point
            self.show(x, y, text)
            self.visible = True


class CanvasGesture:
    """Track a primary-button gesture using widget pixels and raster positions."""

    def __init__(self, emit):
        self.emit = emit
        self.origin = None
        self.last_click = False

    @property
    def pressed(self):
        return self.origin is not None

    def begin(self, x, y, position, modifiers, double=False):
        self.cancel()
        if position is None:
            self.last_click = False
            return
        self.origin = (x, y, position, modifiers)
        self.dragging = False
        self.last_move = None
        self.double = double and self.last_click
        self.last_click = False

    def move(self, x, y, position, modifiers, threshold=4, report=True):
        if not self.pressed:
            return False
        start_x, start_y, start_position, start_modifiers = self.origin
        if not self.dragging and max(abs(x - start_x), abs(y - start_y)) >= threshold:
            self.dragging = True
            self.emit('DragStart', button='Left', **start_position, **start_modifiers)
        if self.dragging and report:
            motion = None if position is None else {**position, **modifiers}
            if motion != self.last_move:
                self.last_move = motion
                if motion is not None:
                    self.emit('DragMove', button='Left', **motion)
        return self.dragging

    def end(self, x, y, position, modifiers, threshold=4):
        if not self.pressed:
            return False
        dragging = self.move(x, y, position, modifiers, threshold, report=False)
        self.origin = None
        if dragging:
            kind = 'DragCancel' if position is None else 'Drop'
            self.emit(kind, button='Left', **(position or {}), **modifiers)
        elif position is not None:
            self.last_click = True
            self.emit('DoubleClick' if self.double else 'Click', button='Left', **position, **modifiers)
        return True

    def cancel(self):
        if not self.pressed:
            return
        _, _, _, modifiers = self.origin
        self.origin = None
        if self.dragging:
            self.emit('DragCancel', button='Left', **modifiers)


def canvas_key_name(name):
    """Normalise common Tk, GDK and Qt key names for Canvas input events."""
    aliases = {
        'return': 'Enter', 'kp_enter': 'Enter', 'enter': 'Enter',
        'escape': 'Escape', 'esc': 'Escape', 'space': 'Space', ' ': 'Space',
        'left': 'Left', 'right': 'Right', 'up': 'Up', 'down': 'Down',
        'tab': 'Tab', 'iso_left_tab': 'Tab', 'backtab': 'Tab',
        'backspace': 'Backspace', 'delete': 'Delete', 'insert': 'Insert',
        'home': 'Home', 'end': 'End', 'prior': 'PageUp', 'page_up': 'PageUp',
        'pageup': 'PageUp', 'next': 'PageDown', 'page_down': 'PageDown', 'pagedown': 'PageDown',
        'shift_l': 'Shift', 'shift_r': 'Shift', 'control_l': 'Control', 'control_r': 'Control',
        'alt_l': 'Alt', 'alt_r': 'Alt',
    }
    if len(name) == 1 and 'a' <= name <= 'z':
        return name.upper()
    return aliases.get(name.lower(), name)
