"""Exercise the native GTK and Qt DataGrid cell editors with their Python runtimes."""

import argparse
import importlib
import json
from pathlib import Path
import sys
import time


sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'src' / 'GeoBasic.Core'))


def control(ident, kind, **values):
    return dict(id=ident, kind=kind, name='', text='', enabled=True, visible=True,
                checked=False, orientation='Vertical', width=0, height=0, children=[], **values)


def snapshot(rows, editable=(1, 2), revision=8, present=True):
    grid = control(2, 'DataGrid', columns=['Id', 'Name', 'Platforms'], rows=rows, selectedIndex=0,
                   editableColumns=list(editable), gridRevision=revision)
    root = control(1, 'StackPanel')
    root['children'] = [grid] if present else []
    return dict(title='GeoBasic DataGrid editor test', width=440, height=240, root=root)


def changes(events):
    return [event for event in events if event['kind'] == 'CellEdit']


def form_revision_checks(bridge, events, pump, edit_text, read_text):
    field = control(3, 'TextBox', gridRevision=201)
    field['text'] = 'Committed'
    form = control(1, 'StackPanel')
    form['children'] = [field]
    window = dict(title='GeoBasic record form', width=440, height=240, root=form)
    bridge.apply(window, show=True)
    pump()
    events.clear()
    edit_text('stale draft')
    assert events[-1] == dict(type='event', kind='Change', elementId=3, text='stale draft', gridRevision=201)
    field['gridRevision'] = 202
    bridge.apply(window)
    pump()
    assert read_text() == 'Committed'
    edit_text('new draft')
    assert events[-1] == dict(type='event', kind='Change', elementId=3, text='new draft', gridRevision=202)


def common_checks(bridge, events, pump, start_keyboard, start_click, select_column, submit, read_cell, row_key):
    rows = [['1', 'Bath', '2'], ['2', 'Bristol', '13']]
    bridge.apply(snapshot(rows), show=True)
    pump()
    # A read-only cell cannot open an editor on double-click. F2 uses the
    # first editable column when selection is currently on a key column.
    start_click(0, 0)
    assert bridge.nodes[2]['editor'] is None
    start_keyboard()
    assert bridge.nodes[2]['editor'] is not None
    submit('Cancelled', False)
    assert bridge.nodes[2]['editor'] is None
    assert changes(events) == []
    assert read_cell(0, 1) == 'Bath'

    start_keyboard()
    select_column(1)
    submit('3', True)
    assert changes(events) == [dict(type='event', kind='CellEdit', elementId=2,
                                    rowIndex=0, columnIndex=2, gridRevision=8, text='3')]
    assert read_cell(0, 2) == '2'
    events.clear()

    start_click(0, 1)
    assert bridge.nodes[2]['editor'] is not None
    submit('Bath Spa', True)
    assert changes(events) == [dict(type='event', kind='CellEdit', elementId=2,
                                    rowIndex=0, columnIndex=1, gridRevision=8, text='Bath Spa')]
    # The native widget still displays its committed snapshot until the
    # interpreter decides whether the proposed edit is valid and commits it.
    assert read_cell(0, 1) == 'Bath'
    events.clear()

    start_click(0, 1)
    fresh_rows = [['1', 'External', '2'], ['2', 'Bristol', '13']]
    bridge.apply(snapshot(fresh_rows, revision=9))
    pump()
    assert read_cell(0, 1) == 'External'
    submit('Conflicting edit', True)
    assert changes(events) == [dict(type='event', kind='CellEdit', elementId=2,
                                    rowIndex=0, columnIndex=1, gridRevision=8, text='Conflicting edit')]
    assert read_cell(0, 1) == 'External'
    events.clear()

    # Accepting unchanged text creates a proposal so a handler can supply a
    # typed override, such as distinguishing SQL NULL from an empty String.
    start_click(0, 1)
    submit('External', True)
    assert changes(events) == [dict(type='event', kind='CellEdit', elementId=2,
                                    rowIndex=0, columnIndex=1, gridRevision=9, text='External')]
    events.clear()

    # A refresh with the same values can revoke editability.
    bridge.apply(snapshot(fresh_rows, editable=(), revision=10))
    pump()
    start_click(0, 1)
    start_keyboard()
    assert bridge.nodes[2]['editor'] is None
    assert changes(events) == []

    bridge.apply(snapshot(fresh_rows, revision=11))
    pump()
    events.clear()
    row_key('RowInsert')
    row_key('RowDelete')
    actions = [event for event in events if event['kind'] in ('RowInsert', 'RowDelete')]
    assert actions == [dict(type='event', kind='RowInsert', elementId=2, gridRevision=11),
                       dict(type='event', kind='RowDelete', elementId=2, rowIndex=0, gridRevision=11)]
    assert read_cell(0, 1) == 'External'
    events.clear()
    start_click(0, 1)
    assert bridge.nodes[2]['editor'] is not None
    bridge.apply(snapshot(rows, present=False))
    pump()
    assert 2 not in bridge.nodes
    assert changes(events) == []


def check_qt():
    qt = importlib.import_module('QtUiBridge')
    from PySide6.QtCore import Qt
    from PySide6.QtTest import QTest
    from PySide6.QtWidgets import QComboBox, QLineEdit

    app = qt.QApplication([])
    window = qt.Window()
    events = []
    bridge = qt.QtBridge(window, output=events.append)

    def pump():
        app.processEvents()

    def widget():
        return bridge.nodes[2]['widget']

    def start_keyboard():
        widget().setCurrentCell(0, 0)
        QTest.keyClick(widget(), Qt.Key.Key_F2)
        pump()

    def start_click(row, column):
        target = widget()
        position = target.visualItemRect(target.item(row, column)).center()
        QTest.mouseClick(target.viewport(), Qt.MouseButton.LeftButton, pos=position)
        QTest.mouseDClick(target.viewport(), Qt.MouseButton.LeftButton, pos=position)
        pump()

    def submit(text, accepted):
        dialog = bridge.nodes[2]['editor']
        dialog.findChild(QLineEdit).setText(text)
        if accepted:
            dialog.accept()
        else:
            dialog.reject()
        pump()

    def select_column(index):
        bridge.nodes[2]['editor'].findChild(QComboBox).setCurrentIndex(index)
        pump()

    def row_key(action):
        widget().setCurrentCell(0, 0)
        QTest.keyClick(widget(), Qt.Key.Key_Insert if action == 'RowInsert' else Qt.Key.Key_Delete)
        pump()

    try:
        common_checks(bridge, events, pump, start_keyboard, start_click, select_column, submit,
                      lambda row, column: widget().item(row, column).text(), row_key)
        def edit_text(value):
            field = bridge.nodes[3]['widget']
            field.setText(value)
            field.textEdited.emit(value)
            pump()
        form_revision_checks(bridge, events, pump, edit_text, lambda: bridge.nodes[3]['widget'].text())
    finally:
        bridge.close()
        pump()


def check_gtk():
    import gi
    gi.require_version('Gtk', '4.0')
    gi.require_version('Gdk', '4.0')
    from gi.repository import Gdk, GLib, Gtk
    gtk = importlib.import_module('GtkUiBridge')

    Gtk.init()
    window = Gtk.Window()
    events = []
    bridge = gtk.GtkBridge(Gtk, Gdk, window, GLib.MainLoop(), output=events.append)

    def pump():
        # GTK allocates the native list-item cells on a subsequent frame.
        context = GLib.MainContext.default()
        until = time.monotonic() + 0.10
        while time.monotonic() < until:
            while context.pending():
                context.iteration(False)
            time.sleep(0.002)

    def view():
        return bridge.nodes[2]['input']

    def descendants(widget):
        yield widget
        child = widget.get_first_child()
        while child is not None:
            yield from descendants(child)
            child = child.get_next_sibling()

    def controllers(widget, kind):
        model = widget.observe_controllers()
        return [model.get_item(i) for i in range(model.get_n_items()) if isinstance(model.get_item(i), kind)]

    def read_cell(row, column):
        return json.loads(view().get_model().get_model().get_item(row).get_string())[column]

    def start_keyboard():
        view().get_model().set_selected(0)
        bridge.nodes[2]['focus_column'] = 0
        keys = next(key for key in controllers(view(), Gtk.EventControllerKey)
                    if key.get_propagation_phase() == Gtk.PropagationPhase.CAPTURE)
        keys.emit('key-pressed', Gdk.KEY_F2, 0, Gdk.ModifierType(0))
        pump()

    def start_click(row, column):
        value = read_cell(row, column)
        for label in descendants(view()):
            if isinstance(label, Gtk.Label) and label.get_text() == value:
                gestures = controllers(label, Gtk.GestureClick)
                if gestures:
                    gestures[0].emit('pressed', 2, 1.0, 1.0)
                    pump()
                    return
        raise AssertionError('GTK DataGrid cell or click controller not realised')

    def submit(text, accepted):
        dialog = bridge.nodes[2]['editor']
        entry = next(widget for widget in descendants(dialog.get_content_area()) if isinstance(widget, Gtk.Entry))
        entry.set_text(text)
        dialog.response(Gtk.ResponseType.OK if accepted else Gtk.ResponseType.CANCEL)
        pump()

    def select_column(index):
        dialog = bridge.nodes[2]['editor']
        choice = next(widget for widget in descendants(dialog.get_content_area()) if isinstance(widget, Gtk.DropDown))
        choice.set_selected(index)
        pump()

    def row_key(action):
        view().get_model().set_selected(0)
        keys = next(key for key in controllers(view(), Gtk.EventControllerKey)
                    if key.get_propagation_phase() == Gtk.PropagationPhase.CAPTURE)
        keys.emit('key-pressed', Gdk.KEY_Insert if action == 'RowInsert' else Gdk.KEY_Delete, 0, Gdk.ModifierType(0))
        pump()

    try:
        common_checks(bridge, events, pump, start_keyboard, start_click, select_column, submit, read_cell, row_key)
        def edit_text(value):
            bridge.nodes[3]['widget'].set_text(value)
            pump()
        form_revision_checks(bridge, events, pump, edit_text, lambda: bridge.nodes[3]['widget'].get_text())
    finally:
        bridge.close()
        pump()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--backend', required=True, choices=('GTK', 'Qt'))
    args = parser.parse_args()
    (check_gtk if args.backend == 'GTK' else check_qt)()
    print(f'PASS {args.backend} native DataGrid cell editing')


if __name__ == '__main__':
    main()
