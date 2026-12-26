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


SMALLEST_GROWING_SIZE = 48


def share_space(natural, minimum, weights, available):
    """Divide space as UiResponsiveLayout.Distribute does: weighted elements share what the others leave."""
    sizes = list(natural)
    growing = [index for index, weight in enumerate(weights) if weight > 0]
    space = available - sum(size for size, weight in zip(sizes, weights) if weight <= 0)
    while growing:
        total = sum(weights[index] for index in growing)
        held = [index for index in growing if space * weights[index] < minimum[index] * total]
        if not held:
            passed = 0
            for index in growing:
                start = space * passed // total
                passed += weights[index]
                sizes[index] = space * passed // total - start
            break
        for index in held:
            sizes[index] = minimum[index]
            space -= minimum[index]
            growing.remove(index)
    excess = sum(sizes) - available
    for index, size in enumerate(sizes):
        if excess <= 0:
            break
        remaining = sum(max(0, sizes[item] - minimum[item]) for item in range(index, len(sizes)))
        room = max(0, size - minimum[index])
        if room:
            reduction = min(room, -(-excess * room // remaining))
            sizes[index] -= reduction
            excess -= reduction
    return sizes


def fixed_wrap_width(control):
    return control['width'] if control.get('wrap') and not control.get('flexible') else 0


class ResponsivePlan:
    """Measure and place the visible children of one container for toolkits with custom layouts.

    A measure callback receives a child's position in ``children``, an axis (0 across,
    1 down) and the available width for height measurements, or None if unknown.
    """

    def __init__(self, control):
        self.children = [child for child in control['children'] if child['kind'] != 'MenuBar' and child['visible']]
        self.spacing = control.get('spacing', 6)
        self.grid = control['kind'] == 'Grid'
        self.main = 0 if control['orientation'] == 'Horizontal' else 1
        self.weights = (control.get('columnWeights') or (), control.get('rowWeights') or ())
        self.wrap = self.main == 0 and control['kind'] in ('Panel', 'StackPanel') and control.get('wrap', False)
        self.height_depends_on_width = self.wrap or control.get('heightDependsOnWidth', False)
        self.responsive = control.get('responsive', False)

    def child_extent(self, index, axis, measure, width=None):
        child = self.children[index]
        if width is not None:
            width = self.child_width(index, width)
        minimum, natural = measure(index, axis, width)
        if not axis and (fixed := fixed_wrap_width(child)):
            return max(minimum, fixed), max(minimum, fixed)
        explicit = child['height' if axis else 'width']
        if explicit and not child.get('flexible'):
            # An ordinary element is never smaller than its explicit size.
            minimum = max(minimum, explicit)
        elif explicit:
            natural = explicit
        if child.get('flexible'):
            # An image has no minimum of its own, but should not vanish in a small window.
            minimum = max(minimum, min(natural, SMALLEST_GROWING_SIZE))
        return minimum, max(minimum, natural)

    def child_width(self, index, available):
        fixed = fixed_wrap_width(self.children[index])
        return min(fixed, available) if fixed else available

    def spans(self, axis):
        first, span = ('row', 'rowSpan') if axis else ('column', 'columnSpan')
        return [(child.get(first, 0), child.get(span, 1)) for child in self.children]

    def tracks(self, axis, sizes):
        spans = self.spans(axis)
        tracks = [0] * max((first + span for first, span in spans), default=0)
        for (first, span), size in sorted(zip(spans, sizes), key=lambda item: item[0][1]):
            covered = range(first, first + span)
            missing = size - self.spacing * (span - 1) - sum(tracks[track] for track in covered)
            if missing <= 0:
                continue
            weights = [self.track_weight(axis, track) for track in covered]
            share = share_space([0] * span, [0] * span, weights if any(weights) else [1] * span, missing)
            for track, extra in zip(covered, share):
                tracks[track] += extra
        return tracks

    def track_weight(self, axis, track):
        return self.weights[axis][track] if track < len(self.weights[axis]) else 0

    def extent(self, axis, measure, width=None):
        """Return the container's own minimum and natural size."""
        if not self.children:
            return 0, 0
        if self.wrap and not axis:
            extents = [self.child_extent(index, 0, measure) for index in range(len(self.children))]
            return max(sizes[0] for sizes in extents), sum(sizes[1] for sizes in extents) + self.spacing * (len(extents) - 1)
        if self.wrap:
            width = self.extent(0, measure)[1] if width is None else width
            rows = list(self.wrapped_rows(width, measure))
            gaps = self.spacing * max(0, len(rows) - 1)
            return sum(row[3] for row in rows) + gaps, sum(row[4] for row in rows) + gaps
        extents = self.extents(axis, measure, width)
        minimum, natural = ([item[part] for item in extents] for part in (0, 1))
        if self.grid:
            minimum, natural = self.tracks(axis, minimum), self.tracks(axis, natural)
        elif axis != self.main:
            return max(minimum), max(natural)
        gaps = self.spacing * (len(natural) - 1)
        return sum(minimum) + gaps, max(sum(minimum), sum(natural)) + gaps

    def extents(self, axis, measure, width):
        across = self.positions(0, width, measure) if axis and width is not None and self.height_depends_on_width else None
        return [self.child_extent(index, axis, measure, across[index][1] if across else None)
                for index in range(len(self.children))]

    def lengths(self, axis, available, measure, width=None):
        extents = self.extents(axis, measure, width)
        minimum, natural = ([item[part] for item in extents] for part in (0, 1))
        if self.grid:
            minimum, natural = self.tracks(axis, minimum), self.tracks(axis, natural)
            natural = [max(sizes) for sizes in zip(minimum, natural)]
            weights = [self.track_weight(axis, track) for track in range(len(natural))]
        else:
            weights = [child.get('grow', 0) for child in self.children]
        return share_space(natural, minimum, weights, available - self.spacing * max(0, len(natural) - 1))

    def positions(self, axis, available, measure, width=None):
        """Return each child's offset and length along one axis."""
        if not self.children:
            return []
        if not self.grid and axis != self.main:
            return [(0, available)] * len(self.children)
        lengths = self.lengths(axis, available, measure, width)
        starts = [sum(lengths[:index]) + self.spacing * index for index in range(len(lengths))]
        if not self.grid:
            return list(zip(starts, lengths))
        return [(starts[first], sum(lengths[first:first + span]) + self.spacing * (span - 1))
                for first, span in self.spans(axis)]

    def place(self, width, height, measure):
        """Yield (position in children, x, y, width, height) within the container."""
        if self.wrap:
            yield from self.place_wrapped(width, height, measure)
            return
        across, down = self.positions(0, width, measure), self.positions(1, height, measure, width)
        for index, ((x, cell_width), (y, cell_height)) in enumerate(zip(across, down)):
            cell_width = self.child_width(index, cell_width)
            fit = self.children[index].get('verticalFit')
            if fit in ('Center', 'Top'):
                own = min(cell_height, self.child_extent(index, 1, measure, cell_width)[1])
                y += (cell_height - own) // 2 if fit == 'Center' else 0
                cell_height = own
            yield index, x, y, cell_width, cell_height

    def wrapped_rows(self, width, measure):
        extents = [self.child_extent(index, 0, measure) for index in range(len(self.children))]
        start, used = 0, 0
        for index, (_, natural) in enumerate(extents):
            if index > start and used + self.spacing + natural > width:
                yield self.measure_row(start, extents[start:index], width, measure)
                start, used = index, 0
            used += natural + (self.spacing if index > start else 0)
        if start < len(extents):
            yield self.measure_row(start, extents[start:], width, measure)

    def measure_row(self, start, extents, width, measure):
        minimum, natural = zip(*extents)
        children = self.children[start:start + len(extents)]
        weights = [child.get('grow', 0) for child in children]
        available = width - self.spacing * (len(extents) - 1)
        lengths = [max(0, min(width, length)) for length in share_space(natural, minimum, weights, available)]
        heights = [self.child_extent(start + index, 1, measure, length) for index, length in enumerate(lengths)]
        grows = [self.responsive and self.grows_tall(child) for child in children]
        return start, lengths, heights, max(size[0] for size in heights), max(size[1] for size in heights), grows

    @staticmethod
    def grows_tall(child):
        return child['kind'] in ('ListBox', 'DataGrid', 'Canvas') or (child.get('responsive', False)
               and any(ResponsivePlan.grows_tall(item) for item in child['children'] if item['visible']))

    def place_wrapped(self, width, height, measure):
        rows = list(self.wrapped_rows(width, measure))
        natural = [row[4] for row in rows]
        minimum = [row[3] for row in rows]
        weights = [max(1, row[4]) if any(row[5]) else 0 for row in rows]
        heights = share_space(natural, minimum, weights, height - self.spacing * max(0, len(rows) - 1))
        y = 0
        for (start, lengths, own_heights, _, _, grows), row_height in zip(rows, heights):
            x = 0
            row_height = max(0, min(row_height, height - y))
            for index, (length, (_, own), fills) in enumerate(zip(lengths, own_heights, grows)):
                child = start + index
                yield child, x, y, self.child_width(child, length), row_height if fills else min(own, row_height)
                x += length + self.spacing
            y += row_height + self.spacing


class WindowResize:
    """Track positive client allocations and report changes after a first real size."""

    def __init__(self, output):
        self.output = output
        self.enabled = False
        self.size = None

    def observe(self, width, height):
        if width <= 0 or height <= 0:
            return
        size = (width, height)
        previous, self.size = self.size, size
        if self.enabled and previous is not None and previous != size:
            self.output(dict(type='event', kind='Resize', clientWidth=width, clientHeight=height))
