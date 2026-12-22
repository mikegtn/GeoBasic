"""GeoBasic's abstract controls backed by real Qt widgets (PySide6)."""

import json
import queue
import sys
import threading

from PySide6.QtCore import Qt, QTimer
from PySide6.QtWidgets import QApplication, QBoxLayout, QCheckBox, QLabel, QLineEdit, QPushButton, QWidget


def emit(message):
    print(json.dumps(message, ensure_ascii=True), flush=True)


class Window(QWidget):
    def __init__(self):
        super().__init__()
        self.bridge = None

    def closeEvent(self, event):
        if self.bridge is not None:
            self.bridge.user_close()
        event.accept()


class QtBridge:
    def __init__(self, root, output=emit):
        self.root = root
        self.root.bridge = self
        self.output = output
        self.nodes = {}
        self.size = None
        self.updating = False
        self.closing = False
        self.commands = queue.Queue()
        self.layout = QBoxLayout(QBoxLayout.Direction.TopToBottom, root)
        self.layout.setContentsMargins(8, 8, 8, 8)
        self.timer = QTimer(root)
        self.timer.setInterval(15)
        self.timer.timeout.connect(self.poll)

    def event(self, kind, ident, **values):
        if not self.updating and not self.closing:
            self.output(dict(type='event', kind=kind, elementId=ident, **values))

    def input_change(self, ident, field, value):
        if not self.updating and not self.closing and ident in self.nodes:
            self.nodes[ident]['pending'].append(value)
            self.event('Change', ident, **{field: value})

    def create_node(self, control, parent):
        ident, kind = control['id'], control['kind']
        layout = None
        if kind in ('StackPanel', 'Panel'):
            widget = QWidget(parent)
            layout = QBoxLayout(QBoxLayout.Direction.TopToBottom, widget)
            layout.setContentsMargins(0, 0, 0, 0)
            layout.setSpacing(6)
        elif kind == 'Label':
            widget = QLabel(parent)
            widget.setTextFormat(Qt.TextFormat.PlainText)
        elif kind == 'Button':
            widget = QPushButton(parent)
            widget.clicked.connect(lambda _checked=False: self.event('Click', ident))
        elif kind == 'TextBox':
            widget = QLineEdit(parent)
            widget.setMaxLength(1_000_000)
            widget.textEdited.connect(lambda value: self.input_change(ident, 'text', value))
        elif kind == 'CheckBox':
            widget = QCheckBox(parent)
            widget.clicked.connect(lambda value: self.input_change(ident, 'checked', bool(value)))
        else:
            raise ValueError('Unknown Qt control kind: ' + kind)
        node = dict(widget=widget, layout=layout, kind=kind, pending=[], model=None)
        self.nodes[ident] = node
        return node

    def set_input(self, node, value, getter, setter):
        # A model refresh acknowledges a delivered edit. Keep newer queued edits
        # visible until their own events have been delivered to the BASIC thread.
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
        if getter() != value:
            setter(value)

    @staticmethod
    def arrange(layout, widgets):
        # Re-order existing widgets without recreating them or losing input focus.
        for index, widget in enumerate(widgets):
            previous = layout.indexOf(widget)
            if previous == index:
                continue
            if previous >= 0:
                layout.takeAt(previous)
            layout.insertWidget(index, widget)
        while layout.count() > len(widgets):
            layout.takeAt(len(widgets))

    def reconcile(self, control, parent, enabled, seen):
        ident, kind = control['id'], control['kind']
        seen.add(ident)
        node = self.nodes.get(ident)
        if node is not None and node['kind'] != kind:
            self.destroy_node(ident)
            node = None
        if node is None:
            node = self.create_node(control, parent)

        widget, layout = node['widget'], node['layout']
        if widget.parentWidget() is not parent:
            widget.setParent(parent)
        widget.setObjectName(control['name'])
        widget.setMinimumSize(control['width'], control['height'])
        enabled = enabled and control['enabled']
        widget.setEnabled(enabled)

        if kind in ('Label', 'Button', 'CheckBox') and widget.text() != control['text']:
            widget.setText(control['text'])
        if kind == 'TextBox':
            self.set_input(node, control['text'], widget.text, widget.setText)
        elif kind == 'CheckBox':
            self.set_input(node, control['checked'], widget.isChecked, widget.setChecked)
        elif layout is not None:
            vertical = control['orientation'] == 'Vertical'
            direction = QBoxLayout.Direction.TopToBottom if vertical else QBoxLayout.Direction.LeftToRight
            if layout.direction() != direction:
                layout.setDirection(direction)
            layout.setAlignment(Qt.AlignmentFlag.AlignTop if vertical else Qt.AlignmentFlag.AlignLeft)
            children = [self.reconcile(child, widget, enabled, seen) for child in control['children']]
            self.arrange(layout, children)

        visible = control['visible']
        # Compare explicit hidden state, not effective visibility through ancestors.
        if widget.isHidden() == visible:
            widget.setVisible(visible)
        return widget

    def destroy_node(self, ident):
        node = self.nodes.pop(ident, None)
        if node is None:
            return
        widget = node['widget']
        for child_id, child in list(self.nodes.items()):
            if child['widget'].parentWidget() is widget:
                self.destroy_node(child_id)
        widget.hide()
        widget.setParent(None)
        widget.deleteLater()

    def apply(self, snapshot, show=False):
        self.updating = True
        try:
            self.root.setWindowTitle(snapshot['title'])
            size = (snapshot['width'], snapshot['height'])
            if size != self.size:
                self.root.resize(*size)
                self.size = size
            seen = set()
            widget = self.reconcile(snapshot['root'], self.root, True, seen)
            self.arrange(self.layout, [widget])
            for ident in list(self.nodes):
                if ident not in seen:
                    self.destroy_node(ident)
            if show:
                self.root.show()
        finally:
            self.updating = False

    def user_close(self):
        if not self.closing:
            self.closing = True
            self.timer.stop()
            self.output(dict(type='event', kind='Close'))
            QApplication.instance().quit()

    def close(self):
        if not self.closing:
            self.closing = True
            self.timer.stop()
            self.root.close()
            QApplication.instance().quit()

    def read_commands(self):
        try:
            for line in sys.stdin:
                self.commands.put(json.loads(line))
        finally:
            self.commands.put(None)

    def poll(self):
        # Bound each pass so requests cannot starve the toolkit's event loop.
        for unused in range(64):
            try:
                message = self.commands.get_nowait()
            except queue.Empty:
                break
            if message is None:
                self.close()
                return
            try:
                command = message['command']
                if command == 'open':
                    self.apply(message['window'], show=True)
                elif command == 'update':
                    self.apply(message['window'])
                elif command == 'close':
                    self.output(dict(type='ack', id=message['id']))
                    self.close()
                    return
                else:
                    raise ValueError('Unknown Qt bridge command')
                self.output(dict(type='ack', id=message['id']))
            except Exception as error:
                self.output(dict(type='error', id=message['id'], message=str(error)))


def main():
    try:
        app = QApplication([sys.argv[0]])
        app.setApplicationName('GeoBasic')
        root = Window()
        bridge = QtBridge(root)
        threading.Thread(target=bridge.read_commands, daemon=True).start()
        bridge.timer.start()
        app.exec()
    except Exception as error:
        emit(dict(type='error', message=str(error)))


if __name__ == '__main__':
    main()
