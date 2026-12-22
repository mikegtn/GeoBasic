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
    print('PASS GTK native controls, visible window resizing, user signals, reconciliation and close protocol')


if __name__ == '__main__':
    main()
