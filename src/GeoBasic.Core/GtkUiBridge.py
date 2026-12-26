"""GTK 4 adapter for the GeoBasic UI snapshot and event protocol."""

import json
import base64
import os
import queue
import sys
import threading
from functools import lru_cache
from UiBridgeCommon import (CanvasGesture, CanvasHover, PIXELS_PER_SCROLL_NOTCH, ResponsivePlan, WindowResize, assemble_secret,
                            canvas_key_name, fit_image, logical_point, secret_paste, token_matches, valid_secret)


def emit(message):
    print(json.dumps(message, ensure_ascii=True), flush=True)


@lru_cache(maxsize=None)
def responsive_layout(gtk, gdk):
    """Declare the layout manager once a caller has supplied GTK."""
    class ResponsiveLayout(gtk.LayoutManager):
        plan, widgets = None, ()

        def measure_child(self, index, axis, width=None):
            orientation = gtk.Orientation.VERTICAL if axis else gtk.Orientation.HORIZONTAL
            return self.widgets[index].measure(orientation, width if axis and width is not None else -1)[:2]

        def do_get_request_mode(self, _widget):
            if self.plan is not None and self.plan.height_depends_on_width:
                return gtk.SizeRequestMode.HEIGHT_FOR_WIDTH
            return gtk.SizeRequestMode.CONSTANT_SIZE

        def do_measure(self, _widget, orientation, for_size):
            axis = 1 if orientation == gtk.Orientation.VERTICAL else 0
            width = for_size if axis and for_size >= 0 else None
            minimum, natural = self.plan.extent(axis, self.measure_child, width) if self.plan else (0, 0)
            return minimum, natural, -1, -1

        def do_allocate(self, _widget, width, height, _baseline):
            area = gdk.Rectangle()
            for index, *bounds in self.plan.place(width, height, self.measure_child) if self.plan else ():
                area.x, area.y, area.width, area.height = bounds
                self.widgets[index].size_allocate(area, -1)

    return ResponsiveLayout


class GtkBridge:
    def __init__(self, gtk, gdk, window, loop, output=emit):
        import gi
        gi.require_version('Graphene', '1.0')
        from gi.repository import Gio, GLib, Graphene
        self.gtk = gtk
        self.gdk = gdk
        self.gio = Gio
        self.glib = GLib
        self.graphene = Graphene
        self.window = window
        self.loop = loop
        self.output = output
        self.nodes = {}
        self.size = None
        self.resize = WindowResize(output)
        self.pending_resize = False
        self.updating = False
        self.closing = False
        self.commands = queue.Queue()
        self.menu_host = None
        window.connect('close-request', self.user_close)
        window.connect('realize', self.observe_surface)
        window.connect('map', self.queue_window_observation)

    def observe_surface(self, window):
        window.get_surface().connect('layout', self.queue_window_observation)

    def queue_window_observation(self, *_):
        if not self.closing and not self.pending_resize:
            self.pending_resize = True
            self.glib.idle_add(self.observe_window_size)

    def observe_window_size(self):
        self.pending_resize = False
        if not self.closing and self.window.get_mapped():
            surface = self.window.get_surface()
            if not surface.get_state() & self.gdk.ToplevelState.MINIMIZED:
                self.resize.observe(self.window.get_width(), self.window.get_height())
        return False

    def event(self, kind, ident, **values):
        if not self.updating and not self.closing:
            self.output(dict(type='event', kind=kind, elementId=ident, **values))

    def input_change(self, ident, value, field):
        if not self.updating and not self.closing and ident in self.nodes:
            node = self.nodes[ident]
            if field == 'selectedIndex':
                pending = node['pending']
                current = pending[-1][1] if pending else node['model']
                if value == current:
                    return
                node['selection_revision'] += 1
                revision = node['selection_revision']
                pending.append((revision, value))
                self.event('Change', ident, selectedIndex=value, selectionRevision=revision)
            else:
                node['pending'].append(value)
                revision = node.get('grid_revision', 0)
                values = {field: value}
                if revision:
                    values['gridRevision'] = revision
                self.event('Change', ident, **values)

    def create_node(self, control):
        ident, kind = control['id'], control['kind']
        gtk = self.gtk
        native_input = None
        responsive = bool(control.get('responsiveLayout'))
        if responsive:
            widget = gtk.Box()
            widget.set_layout_manager(responsive_layout(gtk, self.gdk)())
        elif kind in ('Panel', 'StackPanel'):
            widget = gtk.Box(orientation=gtk.Orientation.VERTICAL, spacing=6)
        elif kind == 'Grid':
            widget = gtk.Grid()
        elif kind == 'Label':
            widget = gtk.Label(xalign=0)
        elif kind == 'Button':
            widget = gtk.Button()
            widget.connect('clicked', lambda _: self.event('Click', ident))
        elif kind == 'TextBox':
            widget = gtk.Entry()
            widget.connect('changed', lambda entry: self.input_change(ident, entry.get_text(), 'text'))
        elif kind == 'CheckBox':
            widget = gtk.CheckButton()
            widget.connect('toggled', lambda box: self.input_change(ident, box.get_active(), 'checked'))
        elif kind == 'ListBox':
            model = gtk.StringList.new([])
            selection = gtk.SingleSelection.new(model)
            selection.set_autoselect(False)
            selection.set_can_unselect(True)
            selection.connect('notify::selected', lambda selection, _: self.input_change(
                ident, self.selection_index(selection.get_selected()), 'selectedIndex'))
            factory = gtk.SignalListItemFactory()
            factory.connect('setup', lambda _, item: item.set_child(gtk.Label(xalign=0)))
            factory.connect('bind', lambda _, item: item.get_child().set_text(item.get_item().get_string()))
            native_input = gtk.ListView.new(selection, factory)
            native_input.add_css_class('view')
            widget = self.scrollable(native_input)
        elif kind == 'ComboBox':
            widget = gtk.DropDown.new_from_strings([])
            widget.connect('notify::selected', lambda dropdown, _: self.input_change(
                ident, self.selection_index(dropdown.get_selected()), 'selectedIndex'))
        elif kind == 'DataGrid':
            model = gtk.StringList.new([])
            selection = gtk.SingleSelection.new(model)
            selection.set_autoselect(False)
            selection.set_can_unselect(True)
            selection.connect('notify::selected', lambda selection, _: self.input_change(
                ident, self.selection_index(selection.get_selected()), 'selectedIndex'))
            native_input = gtk.ColumnView.new(selection)
            native_input.set_show_row_separators(True)
            native_input.set_show_column_separators(True)
            keys = gtk.EventControllerKey()
            keys.set_propagation_phase(gtk.PropagationPhase.CAPTURE)
            keys.connect('key-pressed', lambda _, keyval, keycode, state: self.grid_key(ident, keyval))
            native_input.add_controller(keys)
            widget = self.scrollable(native_input)
        elif kind == 'MenuBar':
            widget = gtk.PopoverMenuBar.new_from_model(self.gio.Menu.new())
        elif kind == 'Canvas':
            widget = gtk.Stack()
            native_input = gtk.Picture()
            native_input.set_can_shrink(True)
            if hasattr(gtk, 'ContentFit'):
                native_input.set_content_fit(gtk.ContentFit.CONTAIN)
            else:
                native_input.set_keep_aspect_ratio(True)
            gesture = gtk.GestureClick()
            gesture.set_button(0)
            gesture.connect('pressed', lambda controller, count, x, y: self.canvas_click(
                ident, x, y, controller.get_current_button(), count, controller.get_current_event_state()))
            gesture.connect('released', lambda controller, count, x, y: self.canvas_release(
                ident, x, y, controller.get_current_button(), controller.get_current_event_state()))
            gesture.connect('cancel', lambda *_: self.canvas_cancel(ident))
            gesture.connect('unpaired-release', lambda _, x, y, button, sequence: self.canvas_cancel(ident) if button == 1 else None)
            native_input.add_controller(gesture)
            motion = gtk.EventControllerMotion()
            motion.connect('motion', lambda controller, x, y: self.canvas_move(
                ident, x, y, controller.get_current_event_state()))
            motion.connect('enter', lambda controller, x, y: self.canvas_move(
                ident, x, y, controller.get_current_event_state(), entering=True))
            motion.connect('leave', lambda _: self.canvas_leave(ident))
            native_input.add_controller(motion)
            scroll = gtk.EventControllerScroll.new(gtk.EventControllerScrollFlags.BOTH_AXES)
            scroll.connect('scroll', lambda controller, dx, dy: self.canvas_wheel(ident, controller, dx, dy))
            native_input.add_controller(scroll)
            keys = gtk.EventControllerKey()
            keys.connect('key-pressed', lambda _, keyval, keycode, state: self.canvas_key(ident, keyval, state))
            native_input.add_controller(keys)
            widget.add_named(native_input, 'raster')
            widget.set_hexpand(True)
            widget.set_vexpand(True)
        else:
            raise ValueError('Unknown GTK control kind: ' + kind)

        node = dict(widget=widget, input=native_input, kind=kind, responsive=responsive, pending=[], model=None, data=None,
                    selection_revision=0, selection_ack=0)
        if kind == 'DataGrid':
            node.update(editable_columns=(), grid_revision=0, focus_column=-1, editor=None)
        elif kind == 'Canvas':
            emit_input = lambda kind, **values: self.event(kind, ident, **values)
            node.update(browser=None, track_input=False, last_motion=None, pointer=None,
                        gesture=CanvasGesture(emit_input),
                        hover=CanvasHover(emit_input, self.glib.timeout_add, self.glib.source_remove,
                                          lambda x, y, text: native_input.set_tooltip_text(text),
                                          lambda: native_input.set_tooltip_text(None)))
            native_input.connect('unmap', lambda _: self.canvas_leave(ident))
        self.nodes[ident] = node
        return node

    def canvas_modifiers(self, state):
        modifier = self.gdk.ModifierType
        return dict(shift=bool(state & modifier.SHIFT_MASK), control=bool(state & modifier.CONTROL_MASK),
                    alt=bool(state & modifier.ALT_MASK))

    def canvas_position(self, node, x, y):
        if not node['model'] or not node['model'][1] or node['model'][4:] != (None, None):
            return None
        width, height = node['model'][2:4]
        widget = node['input']
        rect = fit_image(width, height, widget.get_width(), widget.get_height())
        point = logical_point(rect, width, height, x, y)
        if point is not None:
            return dict(x=point[0], y=point[1], canvasRevision=node['model'][0])
        return None

    def canvas_click(self, ident, x, y, number=1, count=1, state=0):
        node = self.nodes.get(ident)
        button = {1: 'Left', 2: 'Middle', 3: 'Right'}.get(number)
        if node is None or not node['widget'].is_sensitive():
            return
        node['hover'].clear()
        if button is None:
            return
        position = self.canvas_position(node, x, y)
        if node['track_input'] and button == 'Left':
            if position is not None:
                node['input'].grab_focus()
            # GTK's implicit grab pairs the primary press with its release.
            node['gesture'].begin(x, y, position, self.canvas_modifiers(state), count == 2)
            return
        if position is None:
            return
        if not node['track_input']:
            if button == 'Left':
                self.event('Click', ident, **position)
            return
        node['input'].grab_focus()
        kind = 'DoubleClick' if count == 2 else button + 'Click'
        self.event(kind, ident, button=button, **position, **self.canvas_modifiers(state))

    def canvas_move(self, ident, x, y, state, entering=False):
        node = self.nodes.get(ident)
        if node is None or not node['track_input'] or not node['widget'].is_sensitive() or self.updating or self.closing:
            return
        node['pointer'] = (x, y)
        position = self.canvas_position(node, x, y)
        modifiers = self.canvas_modifiers(state)
        mask = self.gdk.ModifierType
        held = node['gesture'].pressed or state & (mask.BUTTON1_MASK | mask.BUTTON2_MASK | mask.BUTTON3_MASK)
        node['hover'].move(x, y, None if held else position, modifiers)
        if entering:
            return
        if node['gesture'].pressed:
            threshold = node['input'].get_settings().get_property('gtk-dnd-drag-threshold')
            if node['gesture'].move(x, y, position, modifiers, threshold):
                node['last_motion'] = None
                return
        if position is not None:
            position.update(modifiers)
        if position != node['last_motion']:
            node['last_motion'] = position
            if position is not None:
                self.event('PointerMove', ident, **position)

    def canvas_release(self, ident, x, y, number=1, state=0):
        node = self.nodes.get(ident)
        if node is None or not node['track_input']:
            return
        node['hover'].clear()
        if not node['gesture'].pressed or number != 1:
            return
        threshold = node['input'].get_settings().get_property('gtk-dnd-drag-threshold')
        node['gesture'].end(x, y, self.canvas_position(node, x, y), self.canvas_modifiers(state), threshold)

    def canvas_cancel(self, ident):
        node = self.nodes.get(ident)
        if node is not None:
            node['gesture'].cancel()
            node['hover'].clear()

    def canvas_leave(self, ident):
        node = self.nodes.get(ident)
        if node is not None:
            node.update(last_motion=None, pointer=None)
            node['hover'].clear()

    def canvas_wheel(self, ident, controller, dx, dy):
        node = self.nodes.get(ident)
        if node is None or not node['track_input'] or not node['widget'].is_sensitive():
            return False
        node['hover'].clear()
        try:
            event = controller.get_current_event()
        except TypeError:
            # Older PyGObject builds cannot expose the GdkScrollEvent instance.
            event = None
        pointer = node['pointer']
        if event is not None:
            positioned, x, y = event.get_position()
            native = node['input'].get_native()
            if positioned and native is not None and event.get_surface() == native.get_surface():
                offset_x, offset_y = native.get_surface_transform()
                point = self.graphene.Point().init(x + offset_x, y + offset_y)
                translated, local = native.compute_point(node['input'], point)
                if translated:
                    pointer = (local.x, local.y)
        if pointer is None:
            return False
        surface_units = hasattr(controller, 'get_unit') and controller.get_unit() == self.gdk.ScrollUnit.SURFACE
        return self.canvas_scroll(ident, *pointer, dx, dy, controller.get_current_event_state(), surface_units)

    def canvas_scroll(self, ident, x, y, dx, dy, state=0, surface_units=False):
        node = self.nodes.get(ident)
        if node is None or not node['track_input'] or not node['widget'].is_sensitive() or (not dx and not dy):
            return False
        node['hover'].clear()
        position = self.canvas_position(node, x, y)
        if position is None:
            return False
        unit = PIXELS_PER_SCROLL_NOTCH if surface_units else 1.0
        self.event('Scroll', ident, deltaX=dx / unit, deltaY=-dy / unit, **position, **self.canvas_modifiers(state))
        return True

    def canvas_key(self, ident, keyval, state):
        node = self.nodes.get(ident)
        if node is None or not node['track_input'] or not node['widget'].is_sensitive():
            return False
        node['hover'].clear()
        key = canvas_key_name(self.gdk.keyval_name(keyval) or '')
        if not key or key == 'Tab':
            return False
        char = chr(self.gdk.keyval_to_unicode(keyval))
        self.event('KeyDown', ident, key=key, text=char if char.isprintable() else '',
                   **self.canvas_modifiers(state))
        return True

    def update_canvas(self, node, control):
        model = (control.get('canvasRevision', 0), control.get('canvasPng'),
                 control.get('canvasWidth', 0), control.get('canvasHeight', 0),
                 control.get('canvasWebUrl'), control.get('canvasWebHtml'))
        track_input = bool(control.get('trackInput') and control['enabled'] and model[1] and model[4:] == (None, None))
        if node['track_input'] != track_input:
            node['gesture'].cancel()
            node['hover'].clear()
            node.update(track_input=track_input, last_motion=None, pointer=None)
            node['input'].set_focusable(track_input)
        if node['model'] == model:
            return
        node['hover'].clear()
        url, html = model[4:]
        if url is not None or html is not None:
            if node['browser'] is None:
                import gi
                try:
                    gi.require_version('WebKit', '6.0')
                    from gi.repository import WebKit
                except (ImportError, ValueError) as error:
                    raise RuntimeError('GTK canvas web pages require the WebKitGTK 6.0 typelib (GTK 4).') from error
                node['browser'] = WebKit.WebView()
                node['widget'].add_named(node['browser'], 'browser')
            browser = node['browser']
            browser.load_uri(url) if url is not None else browser.load_html(html, None)
            node['widget'].set_visible_child(browser)
            node['input'].set_paintable(None)
        else:
            if node['browser'] is not None:
                node['browser'].stop_loading()
                node['widget'].remove(node['browser'])
                node['browser'] = None
            texture = self.gdk.Texture.new_from_bytes(self.glib.Bytes.new(base64.b64decode(model[1]))) if model[1] else None
            node['input'].set_paintable(texture)
            node['widget'].set_visible_child(node['input'])
        node['model'] = model

    def scrollable(self, native_input):
        widget = self.gtk.ScrolledWindow()
        widget.set_policy(self.gtk.PolicyType.AUTOMATIC, self.gtk.PolicyType.AUTOMATIC)
        widget.set_has_frame(True)
        widget.set_min_content_height(90)
        widget.set_child(native_input)
        widget.set_vexpand(True)
        return widget

    def selection_index(self, native_index):
        return -1 if native_index == self.gtk.INVALID_LIST_POSITION else native_index

    def set_input(self, node, value, read, write):
        # Snapshots can arrive after newer native edits have already been queued.
        # An unchanged model or an acknowledged prefix must retain those edits.
        if value == node['model']:
            return
        node['model'] = value
        try:
            index = node['pending'].index(value)
            del node['pending'][:index + 1]
            if node['pending']:
                return
        except ValueError:
            node['pending'].clear()
        if read() != value:
            write(value)

    def set_selection(self, node, control, getter, setter):
        value = control.get('selectedIndex', -1)
        revision = control.get('selectionRevision', 0) or 0
        node['selection_revision'] = max(node['selection_revision'], revision)
        if revision > node['selection_ack']:
            # An explicit acknowledgement also covers a rejected change whose
            # binding setter leaves the model at its previous value.
            node['selection_ack'] = revision
            node['pending'] = [(number, index) for number, index in node['pending'] if number > revision]
            node['model'] = value
        else:
            if value == node['model']:
                return
            node['model'] = value
            try:
                acknowledged = next(i for i, (_, index) in enumerate(node['pending']) if index == value)
                del node['pending'][:acknowledged + 1]
            except StopIteration:
                node['pending'].clear()
        if not node['pending'] and getter() != value:
            setter(value)

    def grid_key(self, ident, key):
        node = self.nodes.get(ident)
        if node is None:
            return False
        row = self.selection_index(node['input'].get_model().get_selected())
        if key in (self.gdk.KEY_Insert, self.gdk.KEY_Delete):
            if self.updating or self.closing or node['editor'] is not None or not node.get('record_actions'):
                return False
            view = node['input']
            if not view.is_sensitive() or not view.get_mapped():
                return False
            if key == self.gdk.KEY_Insert:
                self.event('RowInsert', ident, gridRevision=node['grid_revision'])
                return True
            if row >= 0:
                self.event('RowDelete', ident, rowIndex=row, gridRevision=node['grid_revision'])
                return True
            return False
        if key not in (self.gdk.KEY_F2, self.gdk.KEY_Return, self.gdk.KEY_KP_Enter):
            return False
        return self.edit_grid_cell(ident, row, node['focus_column'], keyboard=True)

    def edit_grid_cell(self, ident, row, column, keyboard=False):
        if self.updating or self.closing:
            return False
        node = self.nodes.get(ident)
        if node is None or node['kind'] != 'DataGrid' or node['editor'] is not None:
            return False
        view = node['input']
        editable = node['editable_columns']
        if not editable or not view.is_sensitive() or not view.get_mapped():
            return False
        if keyboard and column not in editable:
            column = editable[0]
        headings, rows = node['data']
        if column not in editable or not 0 <= row < len(rows) or not 0 <= column < len(rows[row]):
            return False
        revision = node['grid_revision']
        values = rows[row]
        gtk = self.gtk
        dialog = gtk.Dialog(title='Edit cell', transient_for=self.window, modal=True)
        dialog.add_button('_Cancel', gtk.ResponseType.CANCEL)
        dialog.add_button('_OK', gtk.ResponseType.OK)
        dialog.set_default_response(gtk.ResponseType.OK)
        content = dialog.get_content_area()
        content.set_spacing(6)
        content.set_margin_top(12)
        content.set_margin_bottom(12)
        content.set_margin_start(12)
        content.set_margin_end(12)
        choice = gtk.DropDown.new_from_strings([headings[index] for index in editable])
        choice.set_selected(editable.index(column))
        heading = gtk.Label(label='Column', xalign=0)
        heading.set_mnemonic_widget(choice)
        content.append(heading)
        content.append(choice)
        caption = gtk.Label(label='Value', xalign=0)
        entry = gtk.Entry(activates_default=True)
        caption.set_mnemonic_widget(entry)
        content.append(caption)
        content.append(entry)
        node['editor'] = dialog

        def load_value():
            entry.set_text(values[editable[choice.get_selected()]])
            entry.select_region(0, -1)

        choice.connect('notify::selected', lambda *_: load_value())
        load_value()

        def finish(_, response):
            if self.nodes.get(ident) is node and node['editor'] is dialog:
                node['editor'] = None
                if response == gtk.ResponseType.OK:
                    self.event('CellEdit', ident, rowIndex=row, columnIndex=editable[choice.get_selected()],
                               gridRevision=revision, text=entry.get_text())
            dialog.destroy()

        dialog.connect('response', finish)
        dialog.present()
        entry.grab_focus()
        entry.select_region(0, -1)
        return True

    def grid_column(self, ident, title, index):
        gtk = self.gtk
        factory = gtk.SignalListItemFactory()

        def setup(_, item):
            label = gtk.Label(xalign=0, hexpand=True)
            clicks = gtk.GestureClick.new()
            clicks.set_button(1)

            def pressed(_, count, x, y):
                node = self.nodes.get(ident)
                if node is None:
                    return
                node['focus_column'] = index
                if count == 2:
                    self.edit_grid_cell(ident, self.selection_index(item.get_position()), index)

            clicks.connect('pressed', pressed)
            label.add_controller(clicks)
            item.set_child(label)

        factory.connect('setup', setup)

        def teardown(_, item):
            label = item.get_child()
            if label is not None:
                controllers = label.observe_controllers()
                for controller in [controllers.get_item(i) for i in range(controllers.get_n_items())]:
                    if isinstance(controller, gtk.GestureClick):
                        label.remove_controller(controller)
                item.set_child(None)

        factory.connect('teardown', teardown)

        def bind(_, item):
            cells = json.loads(item.get_item().get_string())
            label = item.get_child()
            label.set_text(cells[index] if index < len(cells) else '')
            editable = self.nodes.get(ident, {}).get('editable_columns', ())
            label.set_tooltip_text('Double-click or press F2 to edit' if index in editable else None)
        factory.connect('bind', bind)
        column = gtk.ColumnViewColumn.new(title, factory)
        column.set_resizable(True)
        column.set_expand(True)
        return column

    def update_selection(self, node, control):
        kind, widget = node['kind'], node['widget']
        if kind == 'DataGrid':
            view = node['input']
            columns = tuple(control.get('columns') or [])
            rows = tuple(tuple(row) for row in control.get('rows') or [])
            editable = tuple(index for index in (control.get('editableColumns') or []) if 0 <= index < len(columns))
            data = (columns, rows)
            selection = view.get_model()
            if node['data'] is None or columns != node['data'][0] or editable != node['editable_columns']:
                node['editable_columns'] = editable
                native_columns = view.get_columns()
                while native_columns.get_n_items():
                    view.remove_column(native_columns.get_item(0))
                for i, title in enumerate(columns):
                    view.append_column(self.grid_column(control['id'], title, i))
            node['grid_revision'] = control.get('gridRevision', 0) or 0
            node['record_actions'] = control.get('editableColumns') is not None
            if data != node['data']:
                model = selection.get_model()
                model.splice(0, model.get_n_items(), [json.dumps(row, ensure_ascii=False) for row in rows])
                node['pending'].clear()
                node['model'] = None
                node['data'] = data
            getter = lambda: self.selection_index(selection.get_selected())
            setter = lambda index: selection.set_selected(index if index >= 0 else self.gtk.INVALID_LIST_POSITION)
        elif kind == 'ListBox':
            selection = node['input'].get_model()
            items = tuple(control.get('items') or [])
            if items != node['data']:
                model = selection.get_model()
                model.splice(0, model.get_n_items(), list(items))
                node['pending'].clear()
                node['model'] = None
                node['data'] = items
            getter = lambda: self.selection_index(selection.get_selected())
            setter = lambda index: selection.set_selected(index if index >= 0 else self.gtk.INVALID_LIST_POSITION)
        else:
            items = tuple(control.get('items') or [])
            if items != node['data']:
                widget.set_model(self.gtk.StringList.new(list(items)))
                node['pending'].clear()
                node['model'] = None
                node['data'] = items
            getter = lambda: self.selection_index(widget.get_selected())
            setter = lambda index: widget.set_selected(index if index >= 0 else self.gtk.INVALID_LIST_POSITION)
        self.set_selection(node, control, getter, setter)

    def update_menu(self, node, control, enabled):
        gio = self.gio
        signature = (json.dumps(control, sort_keys=True), enabled)
        if signature == node['data']:
            return
        actions = gio.SimpleActionGroup.new()

        def add_items(items, parent_enabled, top_level=False):
            model = gio.Menu.new()
            group = gio.Menu.new()
            separated = any(item['kind'] == 'Separator' and item['visible'] for item in items)
            for item in items:
                if not item['visible']:
                    continue
                active = parent_enabled and item['enabled']
                if item['kind'] == 'Menu':
                    if active or top_level:
                        submenu = add_items(item['children'], active)
                        entry = gio.MenuItem.new_submenu(item['text'], submenu)
                    else:
                        name = 'item' + str(item['id'])
                        action = gio.SimpleAction.new(name, None)
                        action.set_enabled(False)
                        actions.add_action(action)
                        entry = gio.MenuItem.new(item['text'], 'geobasic.' + name)
                    (group if separated else model).append_item(entry)
                elif item['kind'] == 'MenuItem':
                    name = 'item' + str(item['id'])
                    action = gio.SimpleAction.new(name, None)
                    action.set_enabled(active)
                    action.connect('activate', lambda _, parameter, ident=item['id']: self.event('Click', ident))
                    actions.add_action(action)
                    (group if separated else model).append(item['text'], 'geobasic.' + name)
                elif item['kind'] == 'Separator' and group.get_n_items():
                    model.append_section(None, group)
                    group = gio.Menu.new()
            if separated and group.get_n_items():
                model.append_section(None, group)
            return model

        menu = add_items(control['children'], enabled, top_level=True)
        node['widget'].insert_action_group('geobasic', actions)
        node['widget'].set_menu_model(menu)
        # PopoverMenuBar requires a submenu model for top-level headings. Its
        # native heading widgets can be made insensitive, while action groups
        # enforce the disabled state for the contents of those menus.
        heading = node['widget'].get_first_child()
        for item in control['children']:
            if item['visible'] and heading is not None:
                heading.set_sensitive(enabled and item['enabled'])
                heading = heading.get_next_sibling()
        node['actions'] = actions
        node['data'] = signature

    def detach(self, widget):
        parent = widget.get_parent()
        if parent is self.window:
            self.window.set_child(None)
        elif parent is not None:
            parent.remove(widget)

    def destroy_node(self, ident):
        node = self.nodes.pop(ident, None)
        if node is not None:
            if node['kind'] == 'DataGrid' and node['editor'] is not None:
                node['editor'].destroy()
            if node['kind'] == 'Canvas':
                node['hover'].clear()
                if node['browser'] is not None:
                    node['browser'].stop_loading()
            self.detach(node['widget'])

    def reconcile(self, control, parent, seen, enabled=True, arranged=False):
        ident, kind = control['id'], control['kind']
        seen.add(ident)
        node = self.nodes.get(ident)
        if node is not None and (node['kind'] != kind or node['responsive'] != bool(control.get('responsiveLayout'))):
            # Children move to the replacement container with their native state intact.
            self.destroy_node(ident)
            node = None
        if node is None:
            node = self.create_node(control)

        widget = node['widget']
        grid_position = (control.get('column', 0), control.get('row', 0),
                         control.get('columnSpan', 1), control.get('rowSpan', 1))
        if widget.get_parent() is not parent or isinstance(parent, self.gtk.Grid) and parent.query_child(widget) != grid_position:
            self.detach(widget)
            if parent is self.window:
                parent.set_child(widget)
            elif isinstance(parent, self.gtk.Grid):
                parent.attach(widget, *grid_position)
            else:
                parent.append(widget)

        # GTK's sensitivity and visibility inherit through the native widget tree.
        widget.set_sensitive(enabled and control['enabled'])
        widget.set_visible(control['visible'])
        widget.set_name(control['name'] or kind)
        width, height = control['width'], control['height']
        if arranged:
            # The enclosing responsive layout applies the explicit sizes itself.
            width = height = 0
        widget.set_size_request(width if width > 0 else -1, height if height > 0 else -1)
        margin = 8 if (parent is self.window or parent is self.menu_host) and kind != 'MenuBar' else 0
        widget.set_margin_top(margin)
        widget.set_margin_bottom(margin)
        widget.set_margin_start(margin)
        widget.set_margin_end(margin)

        if kind in ('TextBox', 'CheckBox') and node.get('grid_revision', 0) != control.get('gridRevision', 0):
            node['grid_revision'] = control.get('gridRevision', 0)
            node['pending'].clear()
            node['model'] = None

        if node['responsive']:
            widgets, previous = [], None
            for child in control['children']:
                if child['kind'] == 'MenuBar':
                    continue
                child_widget = self.reconcile(child, widget, seen, arranged=True)
                if child_widget.get_prev_sibling() is not previous:
                    widget.reorder_child_after(child_widget, previous)
                previous = child_widget
                if child['visible']:
                    widgets.append(child_widget)
            layout = widget.get_layout_manager()
            layout.plan, layout.widgets = ResponsivePlan(control), widgets
            layout.layout_changed()
        elif kind in ('Panel', 'StackPanel'):
            orientation = self.gtk.Orientation
            widget.set_orientation(orientation.VERTICAL if control['orientation'] == 'Vertical'
                                   else orientation.HORIZONTAL)
            widget.set_spacing(control.get('spacing', 6))
            previous = None
            for child in control['children']:
                if child['kind'] == 'MenuBar':
                    continue
                child_widget = self.reconcile(child, widget, seen)
                if child_widget.get_prev_sibling() is not previous:
                    widget.reorder_child_after(child_widget, previous)
                previous = child_widget
        elif kind == 'Grid':
            spacing = control.get('spacing', 6)
            widget.set_row_spacing(spacing)
            widget.set_column_spacing(spacing)
            for child in control['children']:
                if child['kind'] != 'MenuBar':
                    self.reconcile(child, widget, seen)
        elif kind == 'Label':
            if widget.get_text() != control['text']:
                widget.set_text(control['text'])
        elif kind == 'Button':
            if widget.get_label() != control['text']:
                widget.set_label(control['text'])
        elif kind == 'CheckBox':
            if widget.get_label() != control['text']:
                widget.set_label(control['text'])
            self.set_input(node, control['checked'], widget.get_active, widget.set_active)
        elif kind == 'TextBox':
            self.set_input(node, control['text'], widget.get_text, widget.set_text)
        elif kind in ('ListBox', 'ComboBox', 'DataGrid'):
            self.update_selection(node, control)
        elif kind == 'MenuBar':
            self.update_menu(node, control, enabled and control['enabled'])
        elif kind == 'Canvas':
            self.update_canvas(node, control)
            if not arranged:
                widget.set_size_request(width if width > 0 else node['model'][2] or -1,
                                        height if height > 0 else node['model'][3] or -1)
        return widget

    def apply(self, snapshot, show=False):
        self.resize.enabled = snapshot.get('trackResize', False)
        self.updating = True
        try:
            self.window.set_title(snapshot['title'])
            seen = set()
            root = snapshot['root']
            menu = next((child for child in root['children'] if child['kind'] == 'MenuBar'), None)
            if menu is not None:
                if self.menu_host is None:
                    self.menu_host = self.gtk.Box(orientation=self.gtk.Orientation.VERTICAL)
                    self.window.set_child(self.menu_host)
                bar = self.reconcile(menu, self.menu_host, seen, root['enabled'])
                bar.set_visible(menu['visible'] and root['visible'])
                self.menu_host.reorder_child_after(bar, None)
                content = self.reconcile(root, self.menu_host, seen)
                content.set_vexpand(True)
            else:
                if self.menu_host is not None:
                    self.window.set_child(None)
                    self.menu_host = None
                self.reconcile(root, self.window, seen)
            for ident in list(self.nodes):
                if ident not in seen:
                    self.destroy_node(ident)
            size = (snapshot['width'], snapshot['height'])
            if size != self.size:
                self.window.set_default_size(*size)
                self.size = size
                # GTK4 can leave a mapped native window at its previous size
                # after changing its default size. Present its GDK toplevel to
                # request a fresh layout without remapping it or locking its size.
                if not show and self.window.get_mapped():
                    layout = self.gdk.ToplevelLayout.new()
                    layout.set_resizable(self.window.get_resizable())
                    self.window.get_surface().present(layout)
            if show:
                self.window.present()
        finally:
            self.updating = False

    def user_close(self, _window):
        if not self.closing:
            self.output(dict(type='event', kind='Close'))
            self.close()
        return True

    def close(self):
        if not self.closing:
            self.closing = True
            self.window.destroy()
            self.loop.quit()

    def read_commands(self):
        try:
            for line in sys.stdin:
                self.commands.put(json.loads(line))
        finally:
            self.commands.put(None)

    def show_dialog(self, request):
        kind, title, message = request['kind'], request['title'], request['message']
        gtk = self.gtk
        loop = self.glib.MainLoop()
        result = []
        if kind in ('Message', 'Confirm'):
            confirm = kind == 'Confirm'
            dialog = gtk.MessageDialog(transient_for=self.window, modal=True, text=message,
                                       message_type=gtk.MessageType.QUESTION if confirm else gtk.MessageType.INFO)
            dialog.set_title(title)
            if confirm:
                dialog.add_button('_Yes', gtk.ResponseType.YES)
                dialog.add_button('_No', gtk.ResponseType.NO)
                dialog.add_button('_Cancel', gtk.ResponseType.CANCEL)
            else:
                dialog.add_button('_OK', gtk.ResponseType.OK)

            def respond(_, response):
                result.append({gtk.ResponseType.YES: 'Yes', gtk.ResponseType.NO: 'No'}.get(response, 'Cancel')
                              if confirm else 'OK')
                loop.quit()
            dialog.connect('response', respond)
            dialog.present()
            if not result:
                loop.run()
            dialog.destroy()
        elif kind in ('OpenFile', 'SaveFile'):
            saving = kind == 'SaveFile'
            mode = gtk.FileChooserAction.SAVE if saving else gtk.FileChooserAction.OPEN
            dialog = gtk.FileChooserNative.new(title, self.window, mode, '_Save' if saving else '_Open', '_Cancel')
            dialog.set_modal(True)
            if message:
                path = os.path.abspath(message)
                if os.path.isdir(path):
                    dialog.set_current_folder(self.gio.File.new_for_path(path))
                elif saving:
                    if os.path.isdir(os.path.dirname(path)):
                        dialog.set_current_folder(self.gio.File.new_for_path(os.path.dirname(path)))
                    dialog.set_current_name(os.path.basename(path))
                elif os.path.isfile(path):
                    dialog.set_file(self.gio.File.new_for_path(path))
                elif os.path.isdir(os.path.dirname(path)):
                    dialog.set_current_folder(self.gio.File.new_for_path(os.path.dirname(path)))

            def respond(_, response):
                selected = dialog.get_file() if response == gtk.ResponseType.ACCEPT else None
                result.append((selected.get_path() or '') if selected is not None else '')
                loop.quit()
            dialog.connect('response', respond)
            dialog.show()
            if not result:
                loop.run()
            dialog.destroy()
        else:
            raise ValueError('Unknown dialog kind: ' + kind)
        return result[0]

    def show_secret(self, request):
        gtk = self.gtk
        tokens = request.get('tokens') or []
        individual = request.get('individualCells', False)
        dialog = gtk.Dialog(title=request['title'], transient_for=self.window, modal=True)
        dialog.add_button('_Cancel', gtk.ResponseType.CANCEL)
        dialog.add_button('_OK', gtk.ResponseType.OK)
        dialog.set_default_response(gtk.ResponseType.OK)
        dialog.set_resizable(False)
        panel = gtk.Box(orientation=gtk.Orientation.VERTICAL, spacing=8)
        for side in ('top', 'bottom', 'start', 'end'):
            getattr(panel, 'set_margin_' + side)(12)
        dialog.get_content_area().append(panel)
        description = gtk.Label(label=request.get('message') or '', xalign=0)
        description.set_wrap(True)
        description.set_max_width_chars(65)
        panel.append(description)
        fields = gtk.Box(orientation=gtk.Orientation.HORIZONTAL, spacing=4)
        panel.append(fields)
        entries = []
        editable = [token for token in tokens if token['kind'] != 'Literal']
        conceal = request.get('conceal', True)
        setting = False
        finished = False
        result = None
        loop = self.glib.MainLoop()
        warning = gtk.Label(xalign=0)

        def make_entry():
            entry = gtk.Entry()
            entry.set_visibility(not conceal)
            if conceal:
                entry.set_input_purpose(gtk.InputPurpose.PASSWORD)
            entry.set_activates_default(True)
            return entry

        def changed(entry, index):
            if not setting and token_matches(editable[index], entry.get_text()) and index + 1 < len(entries):
                entries[index + 1].grab_focus()
                entries[index + 1].select_region(0, -1)

        def paste_ready(clipboard, operation, index):
            nonlocal setting
            if finished:
                return
            try:
                value = clipboard.read_text_finish(operation)
            except self.glib.Error:
                return
            if value is None:
                return
            values = secret_paste(tokens, value)
            start = 0
            if values is None:
                start, values = index, list(value)
                remaining = editable[index:]
                if len(values) > len(remaining) or not all(token_matches(token, char)
                                                          for token, char in zip(remaining, values)):
                    return
            setting = True
            try:
                for target, value in enumerate(values, start):
                    entries[target].set_text(value)
            finally:
                setting = False
            if entries:
                entries[min(start + len(values), len(entries) - 1)].grab_focus()

        def key_pressed(_, keyval, _keycode, state, index):
            if keyval in (self.gdk.KEY_v, self.gdk.KEY_V) and state & self.gdk.ModifierType.CONTROL_MASK:
                clipboard = dialog.get_clipboard()
                clipboard.read_text_async(None, paste_ready, index)
                return True
            if keyval == self.gdk.KEY_BackSpace and index and not entries[index].get_text():
                entries[index - 1].grab_focus()
                return True
            return False

        if individual:
            for token in tokens:
                if token['kind'] == 'Literal':
                    fields.append(gtk.Label(label=token['literal']))
                    continue
                index = len(entries)
                entry = make_entry()
                entry.set_width_chars(2)
                entry.set_max_width_chars(2)
                entry.set_alignment(0.5)
                entry.set_max_length(1)
                entry.connect('changed', changed, index)
                keys = gtk.EventControllerKey()
                keys.set_propagation_phase(gtk.PropagationPhase.CAPTURE)
                keys.connect('key-pressed', key_pressed, index)
                entry.add_controller(keys)
                entries.append(entry)
                fields.append(entry)
        else:
            entry = make_entry()
            entry.set_width_chars(36)
            entry.set_hexpand(True)
            entries.append(entry)
            fields.append(entry)
            if tokens:
                mask = {'Digit': '#', 'Letter': '@', 'Alphanumeric': '?', 'Any': '*'}
                panel.append(gtk.Label(label='Format: ' + ''.join(token.get('literal') or mask[token['kind']]
                                                                  for token in tokens), xalign=0, wrap=True))
        panel.append(warning)

        def respond(_, response):
            nonlocal result, finished
            if response == gtk.ResponseType.OK:
                values = [entry.get_text() for entry in entries]
                value = assemble_secret(tokens, values) if individual else values[0]
                if not valid_secret(tokens, value):
                    warning.set_text('Enter a value matching the requested format.')
                    return
                result = value
            finished = True
            loop.quit()

        dialog.connect('response', respond)
        try:
            dialog.present()
            if entries:
                entries[0].grab_focus()
            if not finished:
                loop.run()
        finally:
            finished = True
            dialog.destroy()
        return result

    def poll(self):
        # A bounded poll leaves time for keyboard, pointer and paint events.
        for _ in range(64):
            try:
                message = self.commands.get_nowait()
            except queue.Empty:
                break
            if message is None:
                self.close()
                return False
            try:
                command = message['command']
                if command == 'open':
                    self.apply(message['window'], show=True)
                elif command == 'update':
                    self.apply(message['window'])
                elif command == 'tooltip':
                    request = message['tooltip']
                    node = self.nodes.get(request['elementId'])
                    if node is not None and node['kind'] == 'Canvas':
                        node['hover'].tooltip(request['hoverId'], request['text'])
                elif command == 'dialog':
                    self.output(dict(type='ack', id=message['id'], value=self.show_dialog(message['dialog'])))
                    continue
                elif command == 'secret':
                    try:
                        value = self.show_secret(message['secret'])
                        self.output(dict(type='ack', id=message['id'], value=value))
                    except Exception:
                        self.output(dict(type='error', id=message['id'], message='Secret dialog failed.'))
                    continue
                elif command == 'close':
                    self.output(dict(type='ack', id=message['id']))
                    self.close()
                    return False
                else:
                    raise ValueError('Unknown GTK bridge command: ' + command)
                self.output(dict(type='ack', id=message['id']))
            except Exception as error:
                self.output(dict(type='error', id=message['id'], message=str(error)))
        return not self.closing


def main():
    try:
        import gi
        gi.require_version('Gtk', '4.0')
        gi.require_version('Gdk', '4.0')
        from gi.repository import Gdk, GLib, Gtk

        if not Gtk.init_check():
            raise RuntimeError('GTK cannot connect to a graphical display.')
        loop = GLib.MainLoop()
        bridge = GtkBridge(Gtk, Gdk, Gtk.Window(), loop)
        threading.Thread(target=bridge.read_commands, daemon=True).start()
        GLib.timeout_add(15, bridge.poll)
        loop.run()
    except Exception as error:
        emit(dict(type='error', message=str(error)))


if __name__ == '__main__':
    main()
