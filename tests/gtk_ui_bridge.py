"""Optional native GTK4 signal and widget reconciliation test.

Run this with a GTK4/PyGObject Python interpreter on a graphical desktop or
under a virtual display. No consumer-side test hooks are added to the protocol.
"""

from copy import deepcopy
from pathlib import Path
import sys
import time

import gi

gi.require_version('Gtk', '4.0')
gi.require_version('Gdk', '4.0')
from gi.repository import Gdk, GLib, Gtk

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'src' / 'GeoBasic.Core'))
from GtkUiBridge import GtkBridge
from UiBridgeCommon import fit_image
import ui_responsive_fixture as responsive


def control(ident, kind, **properties):
    return dict(id=ident, kind=kind, name=f'control{ident}', text='', enabled=True,
                visible=True, checked=False, orientation='Vertical', width=0,
                height=0, children=[]) | properties


def make_snapshot():
    return dict(title='GTK form', width=420, height=260, root=control(
        1, 'StackPanel', children=[
            control(2, 'Label', text='Station'),
            control(3, 'TextBox', width=180),
            control(4, 'Panel', children=[
                control(5, 'Button', text='Save'),
                control(6, 'CheckBox', text='Express'),
            ]),
        ],
    ))


def wait_for_size(window, width, height):
    # A toplevel resize needs the native event loop to process its configure
    # and allocation. Inspect the actual allocation after it has been applied.
    loop = GLib.MainLoop()
    deadline = time.monotonic() + 2

    def check():
        if (window.get_width(), window.get_height()) == (width, height) or time.monotonic() >= deadline:
            loop.quit()
            return False
        return True

    GLib.timeout_add(15, check)
    loop.run()
    assert (window.get_width(), window.get_height()) == (width, height), (
        f'Expected window allocation {width}x{height}, '
        f'got {window.get_width()}x{window.get_height()}'
    )


def responsive_bounds(window, bridge, idents, width, height):
    # Resize the window itself, without a new snapshot from the program.
    window.set_default_size(width, height)
    layout = Gdk.ToplevelLayout.new()
    layout.set_resizable(True)
    window.get_surface().present(layout)
    wait_for_size(window, width, height)
    bounds = {}
    for ident in idents:
        found, area = bridge.nodes[ident]['widget'].compute_bounds(window)
        assert found
        bounds[ident] = tuple(round(value) for value in (area.get_x(), area.get_y(), area.get_width(), area.get_height()))
    return bounds


def test_responsive_containers():
    messages = []
    window = Gtk.Window()
    bridge = GtkBridge(Gtk, Gdk, window, GLib.MainLoop(), messages.append)
    snapshot = responsive.library()
    bridge.apply(snapshot, show=True)
    library = (responsive.CAPTION, responsive.QUERY, responsive.GO, responsive.SHELVES,
               responsive.BOOKS, responsive.REFRESH, responsive.STATUS)
    small = responsive_bounds(window, bridge, library, 700, 460)
    responsive.verify_library(small, responsive_bounds(window, bridge, library, 1000, 700), (300, 240))
    responsive.verify_fits(responsive_bounds(window, bridge, library, 480, 260), 480, 260)

    # Turning the property off and on again keeps the same native controls.
    entry = bridge.nodes[responsive.QUERY]['widget']
    entry.set_text('unsent draft')
    page = snapshot['root']['children'][0]
    for container in (snapshot['root'], page, *page['children'][:2]):
        container['responsiveLayout'] = False
    bridge.apply(snapshot)
    assert isinstance(bridge.nodes[1]['widget'].get_layout_manager(), Gtk.BoxLayout)
    bridge.apply(responsive.library(1000, 700))
    assert bridge.nodes[responsive.QUERY]['widget'] is entry and entry.get_text() == 'unsent draft'
    responsive.verify_library(small, responsive_bounds(window, bridge, library, 1000, 700), (300, 240))

    bridge.apply(responsive.form())
    form = (responsive.FORM_LABEL, responsive.FORM_ENTRY, responsive.FORM_BUTTON, responsive.FORM_TABLE)
    small = responsive_bounds(window, bridge, form, 700, 460)
    responsive.verify_form(small, responsive_bounds(window, bridge, form, 1000, 700), (300, 240))
    responsive.verify_fits(responsive_bounds(window, bridge, form, 420, 220), 420, 220)
    window.close()


def test_wrapping_preserves_widgets_and_reports_client_size():
    messages = []
    window = Gtk.Window()
    bridge = GtkBridge(Gtk, Gdk, window, GLib.MainLoop(), messages.append)
    snapshot = responsive.wrapping()
    bridge.apply(snapshot, show=True)
    ids = (responsive.WRAP_ENTRY, responsive.WRAP_BUTTON, responsive.WRAP_LAST, responsive.WRAP_FOOTER)
    wide = responsive_bounds(window, bridge, ids, 600, 350)
    assert not any(message['kind'] == 'Resize' for message in messages)
    entry = bridge.nodes[responsive.WRAP_ENTRY]['widget']
    entry.set_text('unsent draft')
    messages.clear()
    narrow = responsive_bounds(window, bridge, ids, 400, 350)
    responsive.verify_wrapping(wide, narrow)
    assert bridge.nodes[responsive.WRAP_ENTRY]['widget'] is entry and entry.get_text() == 'unsent draft'
    sizes = [item for item in messages if item['kind'] == 'Resize']
    assert sizes and sizes[-1] == dict(type='event', kind='Resize', clientWidth=400, clientHeight=350), sizes
    messages.clear()
    bridge.apply(snapshot | {'width': 500, 'height': 360})
    wait_for_size(window, 500, 360)
    sizes = [item for item in messages if item['kind'] == 'Resize']
    assert sizes and sizes[-1] == dict(type='event', kind='Resize', clientWidth=500, clientHeight=360), sizes
    window.close()


def test_fixed_width_wrapping_uses_its_own_width_in_grid():
    window = Gtk.Window()
    bridge = GtkBridge(Gtk, Gdk, window, GLib.MainLoop())
    bridge.apply(responsive.fixed_wrapping_grid(), show=True)
    ids = (responsive.FIXED_ROW, responsive.FIXED_FIRST, responsive.FIXED_SECOND, responsive.FIXED_THIRD,
           responsive.FIXED_TABLE)
    responsive.verify_fixed_wrapping(responsive_bounds(window, bridge, ids, 600, 350))
    bridge.close()


def test_extended_controls():
    messages = []
    window = Gtk.Window()
    bridge = GtkBridge(Gtk, Gdk, window, GLib.MainLoop(), messages.append)
    menu = control(10, 'MenuBar', children=[control(11, 'Menu', text='File', children=[
        control(12, 'MenuItem', text='Open'), control(13, 'Separator'),
        control(14, 'MenuItem', text='Close', enabled=False),
    ])])
    listing = control(21, 'ListBox', items=['Bath', 'Bristol'], selectedIndex=-1, row=0, column=0)
    combo = control(22, 'ComboBox', items=['Bath', 'Bristol'], selectedIndex=0, row=0, column=1)
    table = control(23, 'DataGrid', columns=['Station', 'Code'], rows=[['Bath', 'BTH'], ['Bristol', 'BRI']],
                    selectedIndex=-1, row=1, column=0, columnSpan=2)
    grid = control(20, 'Grid', spacing=9, children=[listing, combo, table])
    snapshot = dict(title='GTK extended controls', width=550, height=380,
                    root=control(1, 'Panel', children=[menu, grid]))
    bridge.apply(snapshot, show=True)
    native_grid = bridge.nodes[20]['widget']
    native_list = bridge.nodes[21]['input']
    native_combo = bridge.nodes[22]['widget']
    native_table = bridge.nodes[23]['input']
    assert isinstance(bridge.nodes[10]['widget'], Gtk.PopoverMenuBar)
    assert isinstance(native_grid, Gtk.Grid) and native_grid.get_column_spacing() == 9
    assert native_grid.query_child(bridge.nodes[23]['widget']) == (0, 1, 2, 1)
    assert isinstance(native_list, Gtk.ListView) and isinstance(native_combo, Gtk.DropDown)
    assert isinstance(native_table, Gtk.ColumnView) and native_table.get_columns().get_n_items() == 2
    rendering = GLib.MainLoop()

    def finish_rendering():
        rendering.quit()
        return False
    GLib.timeout_add(50, finish_rendering)
    rendering.run()

    def labels(widget):
        if isinstance(widget, Gtk.Label):
            yield widget.get_text()
        child = widget.get_first_child()
        while child is not None:
            yield from labels(child)
            child = child.get_next_sibling()

    assert 'BRI' in list(labels(native_table))
    assert native_combo.get_selected() == 0
    assert not messages
    native_list.get_model().set_selected(0)
    native_list.get_model().set_selected(1)
    native_combo.set_selected(1)
    native_table.get_model().set_selected(1)
    actions = bridge.nodes[10]['actions']
    assert not actions.lookup_action('item14').get_enabled()
    actions.lookup_action('item12').activate(None)
    assert messages == [
        dict(type='event', kind='Change', elementId=21, selectedIndex=0, selectionRevision=1),
        dict(type='event', kind='Change', elementId=21, selectedIndex=1, selectionRevision=2),
        dict(type='event', kind='Change', elementId=22, selectedIndex=1, selectionRevision=1),
        dict(type='event', kind='Change', elementId=23, selectedIndex=1, selectionRevision=1),
        dict(type='event', kind='Click', elementId=12),
    ], messages
    messages.clear()
    bridge.apply(snapshot)
    listing['selectedIndex'] = 0
    bridge.apply(snapshot)
    assert native_list.get_model().get_selected() == 1
    assert native_combo.get_selected() == 1 and native_table.get_model().get_selected() == 1
    listing['selectedIndex'] = combo['selectedIndex'] = table['selectedIndex'] = 1
    bridge.apply(snapshot)
    table['rows'] = [['Cardiff', 'CDF']]
    table['selectedIndex'] = -1
    listing['items'] = ['Bath']
    listing['selectedIndex'] = -1
    listing['selectionRevision'] = 2
    bridge.apply(snapshot)
    # GTK may report a deselection after the removed row is released and its
    # model update has already completed. That is not new user input.
    native_list.get_model().notify('selected')
    GLib.timeout_add(50, finish_rendering)
    rendering.run()
    assert native_table.get_model().get_model().get_n_items() == 1
    assert native_table.get_model().get_selected() == Gtk.INVALID_LIST_POSITION
    assert native_list.get_model().get_selected() == Gtk.INVALID_LIST_POSITION, messages
    table['column'] = 1
    table['columnSpan'] = 1
    menu['children'][0]['enabled'] = False
    bridge.apply(snapshot)
    assert native_grid.query_child(bridge.nodes[23]['widget']) == (1, 1, 1, 1)
    assert not bridge.nodes[10]['widget'].get_first_child().get_sensitive()
    assert not bridge.nodes[10]['actions'].lookup_action('item12').get_enabled()
    snapshot['root']['children'].remove(menu)
    bridge.apply(snapshot)
    assert window.get_child() is bridge.nodes[1]['widget']
    assert 10 not in bridge.nodes
    assert not messages

    combo['items'] = ['A', 'B', 'C']
    combo['selectedIndex'] = 0
    combo['selectionRevision'] = 7
    bridge.apply(snapshot)
    native_combo.set_selected(1)
    assert messages.pop() == dict(type='event', kind='Change', elementId=22,
                                  selectedIndex=1, selectionRevision=8)
    combo['selectionRevision'] = 8
    bridge.apply(snapshot)
    assert native_combo.get_selected() == 0
    native_combo.set_selected(1)
    native_combo.set_selected(2)
    assert [event['selectionRevision'] for event in messages] == [9, 10]
    messages.clear()
    combo['selectionRevision'] = 9
    bridge.apply(snapshot)
    assert native_combo.get_selected() == 2
    combo['selectionRevision'] = 10
    bridge.apply(snapshot)
    assert native_combo.get_selected() == 0
    combo['items'] = ['X', 'Y']
    bridge.apply(snapshot)
    assert not messages
    native_combo.set_selected(1)
    assert messages.pop()['selectionRevision'] == 11

    def respond():
        for dialog in Gtk.Window.list_toplevels():
            if isinstance(dialog, Gtk.MessageDialog):
                dialog.response(Gtk.ResponseType.YES)
                return False
        return True
    GLib.timeout_add(5, respond)
    bridge.commands.put(dict(command='dialog', id=9, dialog=dict(kind='Confirm', title='Proceed', message='Confirm?')))
    assert bridge.poll()
    assert messages == [dict(type='ack', id=9, value='Yes')]
    bridge.close()


def wait_for_hover(bridge, messages, point):
    messages.clear()
    bridge.canvas_move(21, *point, 0)
    context = GLib.MainContext.default()
    deadline = time.monotonic() + 3
    while time.monotonic() < deadline:
        context.iteration(False)
        for item in messages:
            if item['kind'] == 'Hover':
                return item
        time.sleep(0.01)
    raise AssertionError('The resting pointer did not produce a Hover event.')


def test_canvas_and_secret():
    messages = []
    window = Gtk.Window()
    bridge = GtkBridge(Gtk, Gdk, window, GLib.MainLoop(), messages.append)
    png = 'iVBORw0KGgoAAAANSUhEUgAAAAQAAAACCAIAAADwyuo0AAAAEklEQVR4nGP4z8AARwjWfwYGAG+qB/lC/d2tAAAAAElFTkSuQmCC'
    picture = control(21, 'Canvas', canvasPng=png, canvasRevision=8, canvasWidth=4, canvasHeight=2, width=80, height=80)
    model = dict(title='Canvas', width=300, height=200, root=control(1, 'StackPanel', children=[picture]))
    bridge.apply(model, show=True)
    widget = bridge.nodes[21]['input']
    assert isinstance(widget, Gtk.Picture)
    texture = widget.get_paintable()
    assert texture.get_width() == 4 and texture.get_height() == 2
    wait_for_size(window, 300, 200)
    left, top, width, height = fit_image(4, 2, widget.get_width(), widget.get_height())
    bridge.canvas_click(21, left + width * 0.875, top + height * 0.75)
    assert messages == [dict(type='event', kind='Click', elementId=21, x=3, y=1, canvasRevision=8)]
    messages.clear()
    picture['trackInput'] = True
    bridge.apply(model)
    start = left + width * 0.125, top + height * 0.25
    end = left + width * 0.875, top + height * 0.75
    bridge.canvas_click(21, *start)
    assert not messages
    bridge.canvas_move(21, *end, Gdk.ModifierType.SHIFT_MASK)
    bridge.canvas_release(21, *end)
    assert [(item['kind'], item['x'], item['y']) for item in messages] == [
        ('DragStart', 0, 0), ('DragMove', 3, 1), ('Drop', 3, 1)]
    messages.clear()
    assert bridge.canvas_scroll(21, *end, 20, -10, surface_units=True)
    assert [(item['kind'], item['x'], item['y'], item['deltaX'], item['deltaY']) for item in messages] == [
        ('Scroll', 3, 1, 0.5, 0.25)]
    first = wait_for_hover(bridge, messages, end)
    assert (first['x'], first['y'], first['canvasRevision']) == (3, 1, 8)
    hover = bridge.nodes[21]['hover']
    hover.tooltip(first['hoverId'], 'Station')
    assert hover.visible
    second = wait_for_hover(bridge, messages, start)
    assert not hover.visible and second['hoverId'] != first['hoverId']
    hover.tooltip(first['hoverId'], 'Stale')
    assert not hover.visible
    messages.clear()
    picture['trackInput'] = False
    bridge.apply(model)
    assert widget.get_paintable() is texture
    picture.update(canvasPng=None, canvasRevision=0, canvasWidth=0, canvasHeight=0)
    bridge.apply(model)
    assert widget.get_paintable() is None
    assert not messages

    picture.update(canvasRevision=9, canvasWebHtml='<title>Initial</title><script>document.title="Script executed"</script>')
    try:
        gi.require_version('WebKit', '6.0')
        from gi.repository import WebKit
    except (ImportError, ValueError):
        try:
            bridge.apply(model)
        except RuntimeError as error:
            assert 'WebKitGTK 6.0' in str(error)
        else:
            raise AssertionError('GTK must report the missing native web client')
    else:
        bridge.apply(model)
        browser = bridge.nodes[21]['browser']
        assert isinstance(browser, WebKit.WebView)
        deadline = time.monotonic() + 10
        context = GLib.MainContext.default()
        while browser.get_title() != 'Script executed' and time.monotonic() < deadline:
            while context.pending():
                context.iteration(False)
            time.sleep(0.01)
        assert browser.get_title() == 'Script executed'
        bridge.apply(model)
        assert bridge.nodes[21]['browser'] is browser
    picture.update(canvasPng=png, canvasRevision=10, canvasWidth=4, canvasHeight=2, canvasWebHtml=None)
    bridge.apply(model)
    assert bridge.nodes[21]['browser'] is None and widget.get_paintable() is not None
    assert not messages

    tokens = [dict(kind='Digit'), dict(kind='Literal', literal='/'), dict(kind='Letter')]
    errors = []

    def descendants(widget):
        child = widget.get_first_child()
        while child is not None:
            yield child
            yield from descendants(child)
            child = child.get_next_sibling()

    def exercise():
        dialog = next((item for item in Gtk.Window.list_toplevels()
                       if isinstance(item, Gtk.Dialog) and item.get_title() == 'Secret cells'), None)
        if dialog is None:
            return True
        try:
            entries = [child for child in descendants(dialog) if isinstance(child, Gtk.Entry)]
            assert len(entries) == 2 and not any(entry.get_visibility() for entry in entries)
            entries[0].set_text('x')
            entries[1].set_text('B')
            dialog.response(Gtk.ResponseType.OK)
            assert dialog.get_visible() and not messages
            entries[0].set_text('4')
            dialog.response(Gtk.ResponseType.OK)
        except Exception as error:
            errors.append(error)
            dialog.response(Gtk.ResponseType.CANCEL)
        return False

    GLib.timeout_add(25, exercise)
    result = bridge.show_secret(dict(title='Secret cells', message='Code', tokens=tokens,
                                     individualCells=True, conceal=True))
    if errors:
        raise errors[0]
    assert result == '4/B' and not messages
    bridge.close()


def main():
    if not Gtk.init_check():
        raise RuntimeError('GTK cannot connect to a graphical display.')

    messages = []
    window = Gtk.Window()
    bridge = GtkBridge(Gtk, Gdk, window, GLib.MainLoop(), messages.append)
    initial = make_snapshot()
    bridge.commands.put(dict(command='open', id=1, window=initial))
    assert bridge.poll()
    assert messages == [dict(type='ack', id=1)]
    root, label, entry, panel, button, checkbox = [
        bridge.nodes[ident]['widget'] for ident in range(1, 7)
    ]
    assert window.get_title() == 'GTK form'
    assert window.get_default_size() == (420, 260)
    assert window.get_child() is root
    assert isinstance(root, Gtk.Box)
    assert isinstance(label, Gtk.Label)
    assert isinstance(entry, Gtk.Entry)
    assert isinstance(panel, Gtk.Box)
    assert isinstance(button, Gtk.Button)
    assert isinstance(checkbox, Gtk.CheckButton)
    assert label.get_text() == 'Station'
    assert entry.get_size_request() == (180, -1)

    messages.clear()
    wait_for_size(window, 420, 260)
    entry.grab_focus()
    focused_widget = window.get_focus()
    assert focused_widget is not None
    larger = deepcopy(initial)
    larger.update(width=550, height=350)
    bridge.apply(larger)
    wait_for_size(window, 550, 350)
    bridge.apply(initial)
    wait_for_size(window, 420, 260)
    assert window.get_focus() is focused_widget
    assert window.get_resizable()
    assert not messages

    # Native GTK widget signals must reach the same protocol as other toolkits.
    entry.get_buffer().insert_text(0, 'A', -1)
    entry.get_buffer().insert_text(1, 'B', -1)
    checkbox.set_active(True)
    button.emit('clicked')
    assert messages == [
        dict(type='event', kind='Change', elementId=3, text='A'),
        dict(type='event', kind='Change', elementId=3, text='AB'),
        dict(type='event', kind='Change', elementId=6, checked=True),
        dict(type='event', kind='Click', elementId=5),
    ]

    messages.clear()
    bridge.apply(initial)  # stale snapshot while both native input events await delivery
    assert entry.get_text() == 'AB'
    assert checkbox.get_active()
    first = deepcopy(initial)
    first['root']['children'][1]['text'] = 'A'
    bridge.apply(first)
    assert entry.get_text() == 'AB'
    assert messages == []

    updated = deepcopy(initial)
    updated['root']['orientation'] = 'Horizontal'
    label_model, entry_model, panel_model = updated['root']['children']
    label_model['text'] = 'Updated'
    label_model['visible'] = False
    entry_model['text'] = 'AB'
    panel_model['enabled'] = False
    panel_model['children'][1]['checked'] = True
    updated['root']['children'] = [panel_model, entry_model, label_model]
    bridge.apply(updated)
    assert not messages
    assert root.get_orientation() == Gtk.Orientation.HORIZONTAL
    assert root.get_first_child() is panel and panel.get_next_sibling() is entry
    assert label.get_text() == 'Updated' and not label.get_visible()
    assert not button.is_sensitive()
    assert entry.get_text() == 'AB' and checkbox.get_active()
    assert all(bridge.nodes[ident]['widget'] is widget for ident, widget in enumerate(
        (root, label, entry, panel, button, checkbox), 1))

    # Binding updates following acknowledgement change the native control silently.
    entry_model['text'] = 'Programmatic value'
    panel_model['children'][1]['checked'] = False
    panel_model['enabled'] = True
    bridge.apply(updated)
    assert entry.get_text() == 'Programmatic value'
    assert not checkbox.get_active()
    assert button.is_sensitive()
    assert not messages
    assert not bridge.nodes[3]['pending'] and not bridge.nodes[6]['pending']

    # Dynamic reparenting preserves the native widget and removal detaches it.
    panel_model['children'].remove(panel_model['children'][0])
    updated['root']['children'].append(control(5, 'Button', text='Move'))
    bridge.apply(updated)
    assert bridge.nodes[5]['widget'] is button and button.get_parent() is root
    updated['root']['children'].pop()
    bridge.apply(updated)
    assert 5 not in bridge.nodes and button.get_parent() is None
    assert not messages

    window.close()
    assert messages == [dict(type='event', kind='Close')]
    assert bridge.closing

    messages.clear()
    bridge = GtkBridge(Gtk, Gdk, Gtk.Window(), GLib.MainLoop(), messages.append)
    bridge.commands.put(dict(command='close', id=2))
    assert not bridge.poll()
    assert messages == [dict(type='ack', id=2)]
    test_extended_controls()
    test_responsive_containers()
    test_wrapping_preserves_widgets_and_reports_client_size()
    test_fixed_width_wrapping_uses_its_own_width_in_grid()
    test_canvas_and_secret()
    print('PASS GTK native controls, visible window resizing, responsive containers, user signals, reconciliation, menus, grid, selections and dialogs')


if __name__ == '__main__':
    main()
