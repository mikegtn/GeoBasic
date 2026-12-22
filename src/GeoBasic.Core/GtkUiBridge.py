"""GTK 4 adapter for the GeoBasic UI snapshot and event protocol."""

import json
import queue
import sys
import threading


def emit(message):
    print(json.dumps(message, ensure_ascii=True), flush=True)


class GtkBridge:
    def __init__(self, gtk, gdk, window, loop, output=emit):
        self.gtk = gtk
        self.gdk = gdk
        self.window = window
        self.loop = loop
        self.output = output
        self.nodes = {}
        self.size = None
        self.updating = False
        self.closing = False
        self.commands = queue.Queue()
        window.connect('close-request', self.user_close)

    def event(self, kind, ident, **values):
        if not self.updating and not self.closing:
            self.output(dict(type='event', kind=kind, elementId=ident, **values))

    def input_change(self, ident, value, field):
        if not self.updating and not self.closing and ident in self.nodes:
            self.nodes[ident]['pending'].append(value)
            self.event('Change', ident, **{field: value})

    def create_node(self, control):
        ident, kind = control['id'], control['kind']
        gtk = self.gtk
        if kind in ('Panel', 'StackPanel'):
            widget = gtk.Box(orientation=gtk.Orientation.VERTICAL, spacing=6)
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
        else:
            raise ValueError('Unknown GTK control kind: ' + kind)

        node = dict(widget=widget, kind=kind, pending=[], model=None)
        self.nodes[ident] = node
        return node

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

    def detach(self, widget):
        parent = widget.get_parent()
        if parent is self.window:
            self.window.set_child(None)
        elif parent is not None:
            parent.remove(widget)

    def destroy_node(self, ident):
        node = self.nodes.pop(ident, None)
        if node is not None:
            self.detach(node['widget'])

    def reconcile(self, control, parent, seen):
        ident, kind = control['id'], control['kind']
        seen.add(ident)
        node = self.nodes.get(ident)
        if node is not None and node['kind'] != kind:
            self.destroy_node(ident)
            node = None
        if node is None:
            node = self.create_node(control)

        widget = node['widget']
        if widget.get_parent() is not parent:
            self.detach(widget)
            if parent is self.window:
                parent.set_child(widget)
            else:
                parent.append(widget)

        # GTK's sensitivity and visibility inherit through the native widget tree.
        widget.set_sensitive(control['enabled'])
        widget.set_visible(control['visible'])
        widget.set_name(control['name'] or kind)
        width, height = control['width'], control['height']
        widget.set_size_request(width if width > 0 else -1, height if height > 0 else -1)
        margin = 8 if parent is self.window else 0
        widget.set_margin_top(margin)
        widget.set_margin_bottom(margin)
        widget.set_margin_start(margin)
        widget.set_margin_end(margin)

        if kind in ('Panel', 'StackPanel'):
            orientation = self.gtk.Orientation
            widget.set_orientation(orientation.VERTICAL if control['orientation'] == 'Vertical'
                                   else orientation.HORIZONTAL)
            previous = None
            for child in control['children']:
                child_widget = self.reconcile(child, widget, seen)
                if child_widget.get_prev_sibling() is not previous:
                    widget.reorder_child_after(child_widget, previous)
                previous = child_widget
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
        return widget

    def apply(self, snapshot, show=False):
        self.updating = True
        try:
            self.window.set_title(snapshot['title'])
            seen = set()
            self.reconcile(snapshot['root'], self.window, seen)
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
