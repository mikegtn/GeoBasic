"""GeoBasic's abstract controls backed by real Qt widgets (PySide6)."""

import base64
import json
import queue
import sys
import threading
from html import escape

from PySide6.QtCore import QCoreApplication, QEvent, QPoint, QRect, QSize, Qt, QTimer, QUrl
from PySide6.QtGui import QPainter, QPixmap, QKeySequence
from PySide6.QtWidgets import (QAbstractItemView, QApplication, QBoxLayout, QCheckBox, QComboBox,
                              QDialog, QDialogButtonBox, QFileDialog, QFormLayout, QGridLayout, QHBoxLayout, QLabel, QLayout,
                              QLineEdit, QListWidget, QMenuBar, QSizePolicy, QVBoxLayout,
                              QMessageBox, QPushButton, QTableWidget, QTableWidgetItem, QToolTip, QWidget)
from UiBridgeCommon import (CanvasGesture, CanvasHover, PIXELS_PER_SCROLL_NOTCH, ResponsivePlan, WindowResize, assemble_secret,
                            canvas_key_name, fit_image, logical_point, secret_paste, token_matches, valid_secret)


def emit(message):
    print(json.dumps(message, ensure_ascii=True), flush=True)


class Window(QWidget):
    def __init__(self):
        super().__init__()
        self.bridge = None

    def resizeEvent(self, event):
        super().resizeEvent(event)
        if self.bridge is not None and not self.bridge.updating:
            self.bridge.observe_window_size()

    def closeEvent(self, event):
        if self.bridge is not None:
            self.bridge.user_close()
        event.accept()


class CanvasWidget(QWidget):
    def __init__(self, parent, input_event):
        super().__init__(parent)
        self.input_event = input_event
        self.gesture = CanvasGesture(input_event)
        self.hover = CanvasHover(input_event, self.schedule_hover, self.cancel_hover,
                                 self.show_tooltip, QToolTip.hideText)
        self.image = QPixmap()
        self.image_model = None
        self.track_input = False
        self.last_motion = None
        self.browser = None
        self.browser_layout = QVBoxLayout(self)
        self.browser_layout.setContentsMargins(0, 0, 0, 0)
        self.setSizePolicy(QSizePolicy.Policy.Expanding, QSizePolicy.Policy.Expanding)

    def schedule_hover(self, delay, callback):
        timer = QTimer(self)
        timer.setSingleShot(True)
        timer.timeout.connect(callback)
        timer.timeout.connect(timer.deleteLater)
        timer.start(delay)
        return timer

    @staticmethod
    def cancel_hover(timer):
        timer.stop()
        timer.deleteLater()

    def show_tooltip(self, x, y, text):
        point = self.mapToGlobal(QPoint(round(x), round(y)))
        # A Qt tooltip detects rich text, so quote the caller's literal text.
        contents = escape(text).replace('\n', '<br>')
        QToolTip.showText(point, '<span>' + contents + '</span>', self)

    def set_image(self, control):
        model = (control.get('canvasRevision', 0), control.get('canvasPng'),
                 control.get('canvasWidth', 0), control.get('canvasHeight', 0),
                 control.get('canvasWebUrl'), control.get('canvasWebHtml'))
        track_input = bool(control.get('trackInput') and control['enabled'] and model[1] and model[4:] == (None, None))
        if track_input != self.track_input:
            self.gesture.cancel()
            self.hover.clear()
            self.track_input = track_input
            self.last_motion = None
            self.setFocusPolicy(Qt.FocusPolicy.StrongFocus if track_input else Qt.FocusPolicy.NoFocus)
            self.setMouseTracking(track_input)
        if model == self.image_model:
            return
        self.hover.clear()
        image = QPixmap()
        url, html = model[4:]
        if url is not None or html is not None:
            if self.browser is None:
                try:
                    from PySide6.QtWebEngineWidgets import QWebEngineView
                except ImportError as error:
                    raise RuntimeError('Qt canvas web pages require PySide6 QtWebEngineWidgets (PySide6-WebEngine or PySide6-Addons, depending on the PySide6 version).') from error
                self.browser = QWebEngineView(self)
                self.browser_layout.addWidget(self.browser)
                self.browser.show()
            if url is not None:
                self.browser.load(QUrl(url))
            else:
                self.browser.setHtml(html)
        else:
            if model[1] and not image.loadFromData(base64.b64decode(model[1]), 'PNG'):
                raise ValueError('Invalid Canvas PNG')
            self.release_browser()
        self.image, self.image_model = image, model
        self.updateGeometry()
        self.update()

    def sizeHint(self):
        return QSize(*(self.image_model[2:4] if self.image_model else (1, 1)))

    def minimumSizeHint(self):
        return QSize(1, 1)

    def release_browser(self):
        if self.browser is None:
            return
        self.browser.stop()
        self.browser.hide()
        self.browser_layout.removeWidget(self.browser)
        self.browser.deleteLater()
        self.browser = None

    def canvas_rect(self):
        if self.image.isNull():
            return None
        return fit_image(*self.image_model[2:4], self.width(), self.height())

    def paintEvent(self, event):
        rect = self.canvas_rect()
        if rect is not None:
            painter = QPainter(self)
            painter.setRenderHint(QPainter.RenderHint.SmoothPixmapTransform)
            painter.drawPixmap(QRect(*rect), self.image, self.image.rect())
            painter.end()

    @staticmethod
    def modifiers(event):
        state = event.modifiers()
        modifier = Qt.KeyboardModifier
        return dict(shift=bool(state & modifier.ShiftModifier), control=bool(state & modifier.ControlModifier),
                    alt=bool(state & modifier.AltModifier))

    def position(self, event):
        if self.image_model is None:
            return None
        point = logical_point(self.canvas_rect(), *self.image_model[2:4], event.position().x(), event.position().y())
        if point is not None:
            return dict(x=point[0], y=point[1], canvasRevision=self.image_model[0])
        return None

    def mouse_click(self, event, double=False):
        self.hover.clear()
        button = {Qt.MouseButton.LeftButton: 'Left', Qt.MouseButton.MiddleButton: 'Middle',
                  Qt.MouseButton.RightButton: 'Right'}.get(event.button())
        if not self.isEnabled() or button is None or (not self.track_input and button != 'Left'):
            return False
        position = self.position(event)
        if self.track_input and button == 'Left':
            # QWidget delivers mouse events through release via its automatic grab.
            if position is not None:
                self.setFocus(Qt.FocusReason.MouseFocusReason)
            self.gesture.begin(event.position().x(), event.position().y(), position, self.modifiers(event), double)
            if position is not None:
                event.accept()
                return True
            return False
        if position is None:
            return False
        if self.track_input:
            self.setFocus(Qt.FocusReason.MouseFocusReason)
            kind = 'DoubleClick' if double else button + 'Click'
            self.input_event(kind, button=button, **position, **self.modifiers(event))
        else:
            self.input_event('Click', **position)
        event.accept()
        return True

    def mousePressEvent(self, event):
        if not self.mouse_click(event):
            super().mousePressEvent(event)

    def mouseDoubleClickEvent(self, event):
        if not self.mouse_click(event, double=True):
            super().mouseDoubleClickEvent(event)

    def mouseMoveEvent(self, event):
        if self.track_input and self.isEnabled():
            position = self.position(event)
            modifiers = self.modifiers(event)
            self.hover.move(event.position().x(), event.position().y(),
                            None if self.gesture.pressed or event.buttons() else position, modifiers)
            if self.gesture.move(event.position().x(), event.position().y(), position, modifiers,
                                 QApplication.startDragDistance()):
                self.last_motion = None
                event.accept()
                return
            if position is not None:
                position.update(modifiers)
            if position != self.last_motion:
                self.last_motion = position
                if position is not None:
                    self.input_event('PointerMove', **position)
        super().mouseMoveEvent(event)

    def mouseReleaseEvent(self, event):
        self.hover.clear()
        if event.button() == Qt.MouseButton.LeftButton and self.gesture.end(
                event.position().x(), event.position().y(), self.position(event), self.modifiers(event),
                QApplication.startDragDistance()):
            event.accept()
            return
        super().mouseReleaseEvent(event)

    def event(self, event):
        if event.type() in (QEvent.Type.UngrabMouse, QEvent.Type.WindowDeactivate):
            gesture = getattr(self, 'gesture', None)
            if gesture is not None:
                gesture.cancel()
        if event.type() in (QEvent.Type.UngrabMouse, QEvent.Type.WindowDeactivate, QEvent.Type.Hide,
                            QEvent.Type.Resize, QEvent.Type.EnabledChange):
            hover = getattr(self, 'hover', None)
            if hover is not None:
                hover.clear()
        return super().event(event)

    def leaveEvent(self, event):
        self.hover.clear()
        self.last_motion = None
        super().leaveEvent(event)

    def wheelEvent(self, event):
        self.hover.clear()
        if self.track_input and self.isEnabled():
            position = self.position(event)
            if position is not None:
                angles, pixels = event.angleDelta(), event.pixelDelta()
                # Qt uses negative horizontal values for rightward scrolling.
                delta_x = -angles.x() / 120.0 if angles.x() else -pixels.x() / PIXELS_PER_SCROLL_NOTCH
                delta_y = angles.y() / 120.0 if angles.y() else pixels.y() / PIXELS_PER_SCROLL_NOTCH
                if delta_x or delta_y:
                    self.input_event('Scroll', deltaX=delta_x, deltaY=delta_y, **position, **self.modifiers(event))
                    event.accept()
                    return
        super().wheelEvent(event)

    def keyPressEvent(self, event):
        self.hover.clear()
        if self.track_input and self.isEnabled():
            text = event.text()
            try:
                key = canvas_key_name(Qt.Key(event.key()).name[4:])
            except (ValueError, AttributeError, TypeError):
                key = canvas_key_name(text) if text.isprintable() else ''
            if key and key != 'Tab':
                self.input_event('KeyDown', key=key, text=text if text.isprintable() else '',
                                 **self.modifiers(event))
                event.accept()
                return
        super().keyPressEvent(event)


class SecretCell(QLineEdit):
    def __init__(self, parent, paste, previous):
        super().__init__(parent)
        self.paste_value = paste
        self.previous = previous

    def keyPressEvent(self, event):
        if event.matches(QKeySequence.StandardKey.Paste):
            self.paste_value(QApplication.clipboard().text())
            event.accept()
            return
        if event.key() == Qt.Key.Key_Backspace and not self.text() and self.previous():
            event.accept()
            return
        super().keyPressEvent(event)


class DataGrid(QTableWidget):
    def __init__(self, parent, edit_cell, record_action):
        super().__init__(parent)
        self.edit_cell = edit_cell
        self.record_action = record_action
        self.fit_columns = False
        self.fitted = None
        self.cellDoubleClicked.connect(lambda row, column: self.edit_cell(row, column))

    def share_width(self):
        # In a responsive container the columns divide the table's width. A width
        # chosen by dragging a heading remains until the table's own width changes.
        state = (self.fit_columns, self.viewport().width(), self.columnCount())
        if state == self.fitted:
            return
        self.fitted = state
        if self.fit_columns and state[2]:
            for column in range(state[2] - 1):
                self.setColumnWidth(column, max(40, state[1] // state[2]))

    def resizeEvent(self, event):
        super().resizeEvent(event)
        self.share_width()

    def keyPressEvent(self, event):
        if event.key() in (Qt.Key.Key_Insert, Qt.Key.Key_Delete):
            if self.record_action('RowInsert' if event.key() == Qt.Key.Key_Insert else 'RowDelete'):
                event.accept()
                return
        if event.key() in (Qt.Key.Key_F2, Qt.Key.Key_Return, Qt.Key.Key_Enter):
            if self.edit_cell(self.currentRow(), self.currentColumn(), keyboard=True):
                event.accept()
                return
        super().keyPressEvent(event)


class ResponsiveLayout(QLayout):
    """Places a responsive container's children as its resolved snapshot describes."""

    def __init__(self):
        super().__init__()
        self.items = []
        self.plan = None
        self.measured_height = None
        self.setContentsMargins(0, 0, 0, 0)

    def update_plan(self, control, widgets):
        shown = [widget for child, widget in zip(
            (child for child in control['children'] if child['kind'] != 'MenuBar'), widgets) if child['visible']]
        if [item.widget() for item in self.items] != shown:
            while self.items:
                self.takeAt(0)
            for widget in shown:
                self.addWidget(widget)
        self.plan = ResponsivePlan(control)
        self.invalidate()

    def measure_child(self, index, axis, width=None):
        item = self.items[index]
        minimum, natural = item.minimumSize(), item.sizeHint()
        if not axis:
            return minimum.width(), natural.width()
        if width is not None and item.hasHeightForWidth():
            child_layout = item.widget().layout()
            measured = child_layout if isinstance(child_layout, ResponsiveLayout) else item
            return max(0, measured.minimumHeightForWidth(width)), max(0, measured.heightForWidth(width))
        return minimum.height(), natural.height()

    def hasHeightForWidth(self):
        return self.plan is not None and self.plan.height_depends_on_width

    def invalidate(self):
        self.measured_height = None
        super().invalidate()

    def height_at_width(self, width):
        if not self.hasHeightForWidth() or len(self.plan.children) != len(self.items):
            return -1, -1
        if self.measured_height is None or self.measured_height[0] != width:
            self.measured_height = (width, self.plan.extent(1, self.measure_child, width))
        return self.measured_height[1]

    def heightForWidth(self, width):
        return self.height_at_width(width)[1]

    def minimumHeightForWidth(self, width):
        return self.height_at_width(width)[0]

    def extent(self, part):
        if self.plan is None or len(self.plan.children) != len(self.items):
            return QSize()
        return QSize(*(self.plan.extent(axis, self.measure_child)[part] for axis in (0, 1)))

    def sizeHint(self):
        return self.extent(1)

    def minimumSize(self):
        return self.extent(0)

    def expandingDirections(self):
        return Qt.Orientation.Horizontal | Qt.Orientation.Vertical

    def setGeometry(self, area):
        super().setGeometry(area)
        # A removed widget leaves the layout before the snapshot describing its absence arrives.
        if self.plan is None or len(self.plan.children) != len(self.items):
            return
        for index, x, y, width, height in self.plan.place(area.width(), area.height(), self.measure_child):
            self.items[index].widget().setGeometry(area.x() + x, area.y() + y, width, height)

    def addItem(self, item):
        self.items.append(item)

    def count(self):
        return len(self.items)

    def itemAt(self, index):
        return self.items[index] if 0 <= index < len(self.items) else None

    def takeAt(self, index):
        return self.items.pop(index) if 0 <= index < len(self.items) else None


class QtBridge:
    def __init__(self, root, output=emit):
        self.root = root
        self.root.bridge = self
        self.output = output
        self.nodes = {}
        self.size = None
        self.resize = WindowResize(output)
        self.updating = False
        self.closing = False
        self.commands = queue.Queue()
        self.layout = QBoxLayout(QBoxLayout.Direction.TopToBottom, root)
        self.timer = QTimer(root)
        self.timer.setInterval(15)
        self.timer.timeout.connect(self.poll)

    def event(self, kind, ident, **values):
        if not self.updating and not self.closing:
            self.output(dict(type='event', kind=kind, elementId=ident, **values))

    def observe_window_size(self):
        if not self.closing and self.root.isVisible() and not self.root.isMinimized():
            self.resize.observe(self.root.width(), self.root.height())

    def input_change(self, ident, field, value):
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

    def create_node(self, control, parent):
        ident, kind = control['id'], control['kind']
        layout = None
        if kind in ('StackPanel', 'Panel', 'Grid'):
            widget = QWidget(parent)
            layout = self.create_layout(widget, kind, bool(control.get('responsiveLayout')))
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
        elif kind == 'ListBox':
            widget = QListWidget(parent)
            widget.setAlternatingRowColors(True)
            widget.itemSelectionChanged.connect(lambda: self.input_change(ident, 'selectedIndex', self.list_selection(widget)))
        elif kind == 'ComboBox':
            widget = QComboBox(parent)
            widget.currentIndexChanged.connect(lambda index: self.input_change(ident, 'selectedIndex', index))
        elif kind == 'DataGrid':
            widget = DataGrid(parent, lambda row, column, keyboard=False:
                              self.edit_grid_cell(ident, row, column, keyboard),
                              lambda action: self.grid_record_action(ident, action))
            widget.setEditTriggers(QAbstractItemView.EditTrigger.NoEditTriggers)
            widget.setSelectionMode(QAbstractItemView.SelectionMode.SingleSelection)
            widget.setSelectionBehavior(QAbstractItemView.SelectionBehavior.SelectRows)
            widget.setAlternatingRowColors(True)
            widget.verticalHeader().hide()
            widget.horizontalHeader().setStretchLastSection(True)
            widget.itemSelectionChanged.connect(lambda: self.input_change(ident, 'selectedIndex', self.table_selection(widget)))
        elif kind == 'MenuBar':
            widget = QMenuBar(parent)
        elif kind == 'Canvas':
            widget = CanvasWidget(parent, lambda event_kind, **values: self.event(event_kind, ident, **values))
        else:
            raise ValueError('Unknown Qt control kind: ' + kind)
        node = dict(widget=widget, layout=layout, kind=kind, pending=[], model=None, data=None,
                    arrangement=None, selection_revision=0, selection_ack=0)
        if kind == 'DataGrid':
            node.update(editable_columns=(), grid_revision=0, editor=None)
        self.nodes[ident] = node
        return node

    @staticmethod
    def create_layout(widget, kind, responsive):
        layout = (ResponsiveLayout() if responsive else QGridLayout() if kind == 'Grid' else
                  QBoxLayout(QBoxLayout.Direction.TopToBottom))
        layout.setContentsMargins(0, 0, 0, 0)
        layout.setSpacing(6)
        previous = widget.layout()
        if previous is not None:
            # A widget accepts a new layout only once its old one belongs elsewhere.
            while previous.count():
                previous.takeAt(0)
            QWidget().setLayout(previous)
        widget.setLayout(layout)
        return layout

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

    @staticmethod
    def list_selection(widget):
        selected = widget.selectedItems()
        return widget.row(selected[0]) if selected else -1

    @staticmethod
    def select_list_row(widget, row):
        if row < 0:
            widget.clearSelection()
        widget.setCurrentRow(row)

    @staticmethod
    def table_selection(widget):
        indexes = widget.selectedIndexes()
        return indexes[0].row() if indexes else -1

    @staticmethod
    def select_table_row(widget, row):
        if row < 0:
            widget.clearSelection()
            widget.setCurrentCell(-1, -1)
        else:
            widget.selectRow(row)

    def grid_record_action(self, ident, action):
        node = self.nodes.get(ident)
        if self.updating or self.closing or node is None or node['editor'] is not None or not node.get('record_actions'):
            return False
        widget = node['widget']
        if not widget.isEnabled() or not widget.isVisible():
            return False
        if action == 'RowInsert':
            self.event(action, ident, gridRevision=node['grid_revision'])
            return True
        row = self.table_selection(widget)
        if row >= 0:
            self.event(action, ident, rowIndex=row, gridRevision=node['grid_revision'])
            return True
        return False

    def edit_grid_cell(self, ident, row, column, keyboard=False):
        if self.updating or self.closing:
            return False
        node = self.nodes.get(ident)
        if node is None or node['kind'] != 'DataGrid' or node['editor'] is not None:
            return False
        widget = node['widget']
        editable = node['editable_columns']
        if not editable or not widget.isEnabled() or not widget.isVisible():
            return False
        if keyboard and column not in editable:
            column = editable[0]
        headings, rows = node['data']
        if column not in editable or not 0 <= row < len(rows) or not 0 <= column < len(rows[row]):
            return False
        revision = node['grid_revision']
        values = rows[row]
        dialog = QDialog(self.root)
        dialog.setWindowTitle('Edit cell')
        layout = QFormLayout(dialog)
        choice = QComboBox(dialog)
        choice.addItems([headings[index] for index in editable])
        choice.setCurrentIndex(editable.index(column))
        layout.addRow('&Column', choice)
        entry = QLineEdit(dialog)
        entry.setMaxLength(1_000_000)
        layout.addRow('&Value', entry)
        buttons = QDialogButtonBox(QDialogButtonBox.StandardButton.Ok | QDialogButtonBox.StandardButton.Cancel, dialog)
        buttons.accepted.connect(dialog.accept)
        buttons.rejected.connect(dialog.reject)
        layout.addRow(buttons)
        dialog.setModal(True)
        node['editor'] = dialog

        def load_value():
            entry.setText(values[editable[choice.currentIndex()]])
            entry.selectAll()

        choice.currentIndexChanged.connect(lambda _: load_value())
        load_value()

        def finish(result):
            if self.nodes.get(ident) is node and node['editor'] is dialog:
                node['editor'] = None
                if result == QDialog.DialogCode.Accepted:
                    self.event('CellEdit', ident, rowIndex=row, columnIndex=editable[choice.currentIndex()],
                               gridRevision=revision, text=entry.text())
            dialog.deleteLater()

        dialog.finished.connect(finish)
        dialog.open()
        entry.setFocus()
        return True

    def update_selection(self, node, control):
        widget, kind = node['widget'], node['kind']
        if kind == 'DataGrid':
            columns = tuple(control.get('columns') or [])
            rows = tuple(tuple(row) for row in control.get('rows') or [])
            editable = tuple(index for index in (control.get('editableColumns') or []) if 0 <= index < len(columns))
            data = (columns, rows)
            rebuilt = data != node['data']
            if rebuilt:
                widget.clear()
                widget.setColumnCount(len(columns))
                widget.setHorizontalHeaderLabels(list(columns))
                widget.setRowCount(len(rows))
                for r, row in enumerate(rows):
                    for c, cell in enumerate(row[:len(columns)]):
                        widget.setItem(r, c, QTableWidgetItem(cell))
                node['pending'].clear()
                node['model'] = None
                node['data'] = data
            if rebuilt or editable != node['editable_columns']:
                for r in range(widget.rowCount()):
                    for c in range(widget.columnCount()):
                        item = widget.item(r, c)
                        if item is not None:
                            flag = Qt.ItemFlag.ItemIsEditable
                            item.setFlags(item.flags() | flag if c in editable else item.flags() & ~flag)
                            item.setToolTip('Double-click or press F2 to edit' if c in editable else '')
                node['editable_columns'] = editable
            widget.fit_columns = bool(control.get('flexible'))
            widget.share_width()
            node['grid_revision'] = control.get('gridRevision', 0) or 0
            node['record_actions'] = control.get('editableColumns') is not None
            getter = lambda: self.table_selection(widget)
            setter = lambda index: self.select_table_row(widget, index)
        else:
            items = tuple(control.get('items') or [])
            if items != node['data']:
                widget.clear()
                widget.addItems(list(items))
                node['pending'].clear()
                node['model'] = None
                node['data'] = items
            if kind == 'ListBox':
                getter = lambda: self.list_selection(widget)
                setter = lambda index: self.select_list_row(widget, index)
            else:
                getter, setter = widget.currentIndex, widget.setCurrentIndex
        self.set_selection(node, control, getter, setter)

    def update_menu(self, node, control, enabled):
        # Rebuild only on changes to the menu model. Regular UI refreshes leave
        # a visible popup and its keyboard navigation untouched.
        signature = (json.dumps(control, sort_keys=True), enabled)
        if signature == node['data']:
            return
        bar = node['widget']
        menus = [action.menu() for action in bar.actions() if action.menu() is not None]
        bar.clear()
        for menu in menus:
            menu.deleteLater()

        def add_items(parent, entries, parent_enabled):
            for item in entries:
                if not item['visible']:
                    continue
                active = parent_enabled and item['enabled']
                kind = item['kind']
                if kind == 'Menu':
                    menu = parent.addMenu(item['text'])
                    menu.setEnabled(active)
                    add_items(menu, item['children'], active)
                elif kind == 'MenuItem':
                    action = parent.addAction(item['text'])
                    action.setEnabled(active)
                    action.triggered.connect(lambda _=False, ident=item['id']: self.event('Click', ident))
                elif kind == 'Separator':
                    parent.addSeparator()
        add_items(bar, control['children'], enabled)
        node['data'] = signature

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

    def reconcile(self, control, parent, enabled, seen, arranged=False):
        ident, kind = control['id'], control['kind']
        seen.add(ident)
        node = self.nodes.get(ident)
        if node is not None and node['kind'] != kind:
            self.destroy_node(ident)
            node = None
        if node is None:
            node = self.create_node(control, parent)

        widget, layout = node['widget'], node['layout']
        responsive = bool(control.get('responsiveLayout'))
        if layout is not None and responsive != isinstance(layout, ResponsiveLayout):
            layout = node['layout'] = self.create_layout(widget, kind, responsive)
            node['arrangement'] = None
        if widget.parentWidget() is not parent:
            widget.setParent(parent)
        widget.setObjectName(control['name'])
        # A responsive layout applies the explicit sizes of its children itself.
        widget.setMinimumSize(*((0, 0) if arranged else (control['width'], control['height'])))
        enabled = enabled and control['enabled']
        widget.setEnabled(enabled)

        if kind in ('TextBox', 'CheckBox') and node.get('grid_revision', 0) != control.get('gridRevision', 0):
            node['grid_revision'] = control.get('gridRevision', 0)
            node['pending'].clear()
            node['model'] = None

        if kind in ('Label', 'Button', 'CheckBox') and widget.text() != control['text']:
            widget.setText(control['text'])
        if kind == 'TextBox':
            self.set_input(node, control['text'], widget.text, widget.setText)
        elif kind == 'CheckBox':
            self.set_input(node, control['checked'], widget.isChecked, widget.setChecked)
        elif kind in ('ListBox', 'ComboBox', 'DataGrid'):
            self.update_selection(node, control)
        elif kind == 'MenuBar':
            self.update_menu(node, control, enabled)
        elif kind == 'Canvas':
            widget.set_image(control)
        elif responsive:
            layout.update_plan(control, [self.reconcile(child, widget, enabled, seen, arranged=True)
                                         for child in control['children'] if child['kind'] != 'MenuBar'])
            policy = widget.sizePolicy()
            if policy.hasHeightForWidth() != layout.hasHeightForWidth():
                policy.setHeightForWidth(layout.hasHeightForWidth())
                widget.setSizePolicy(policy)
        elif layout is not None:
            layout.setSpacing(control.get('spacing', 6))
            descriptions = [child for child in control['children'] if child['kind'] != 'MenuBar']
            children = [self.reconcile(child, widget, enabled, seen) for child in descriptions]
            if kind == 'Grid':
                arrangement = [
                    (child['id'], child.get('row', 0), child.get('column', 0),
                     child.get('rowSpan', 1), child.get('columnSpan', 1)) for child in descriptions
                ]
                if arrangement != node['arrangement']:
                    while layout.count():
                        layout.takeAt(0)
                    for child, (_, row, column, row_span, column_span) in zip(children, arrangement):
                        layout.addWidget(child, row, column, row_span, column_span)
                    node['arrangement'] = arrangement
            else:
                vertical = control['orientation'] == 'Vertical'
                direction = QBoxLayout.Direction.TopToBottom if vertical else QBoxLayout.Direction.LeftToRight
                if layout.direction() != direction:
                    layout.setDirection(direction)
                layout.setAlignment(Qt.AlignmentFlag.AlignTop if vertical else Qt.AlignmentFlag.AlignLeft)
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
        if node['kind'] == 'DataGrid' and node['editor'] is not None:
            node['editor'].reject()
        widget = node['widget']
        if node['kind'] == 'Canvas' and widget.browser is not None:
            widget.release_browser()
        for child_id, child in list(self.nodes.items()):
            if child['widget'].parentWidget() is widget:
                self.destroy_node(child_id)
        widget.hide()
        widget.setParent(None)
        widget.deleteLater()

    def apply(self, snapshot, show=False):
        self.resize.enabled = snapshot.get('trackResize', False)
        self.updating = True
        try:
            self.root.setWindowTitle(snapshot['title'])
            size = (snapshot['width'], snapshot['height'])
            if size != self.size:
                self.root.resize(*size)
                self.size = size
            seen = set()
            widget = self.reconcile(snapshot['root'], self.root, True, seen)
            menu = next((child for child in snapshot['root']['children'] if child['kind'] == 'MenuBar'), None)
            if menu is not None:
                menu_bar = self.reconcile(menu, self.root, snapshot['root']['enabled'], seen)
                menu_bar.setVisible(menu['visible'] and snapshot['root']['visible'])
                self.arrange(self.layout, [menu_bar, widget])
            else:
                self.arrange(self.layout, [widget])
            for ident in list(self.nodes):
                if ident not in seen:
                    self.destroy_node(ident)
            if show:
                self.root.show()
        finally:
            self.updating = False
        self.observe_window_size()

    def user_close(self):
        if not self.closing:
            self.closing = True
            self.timer.stop()
            self.release_browsers()
            self.output(dict(type='event', kind='Close'))
            QApplication.instance().quit()

    def close(self):
        if not self.closing:
            self.closing = True
            self.timer.stop()
            self.release_browsers()
            self.root.close()
            QApplication.instance().quit()

    def release_browsers(self):
        for node in self.nodes.values():
            if node['kind'] == 'Canvas':
                node['widget'].release_browser()
        QCoreApplication.sendPostedEvents(None, QEvent.Type.DeferredDelete)

    def read_commands(self):
        try:
            for line in sys.stdin:
                self.commands.put(json.loads(line))
        finally:
            self.commands.put(None)

    def show_dialog(self, request):
        kind, title, message = request['kind'], request['title'], request['message']
        buttons = QMessageBox.StandardButton
        if kind in ('Message', 'Confirm'):
            confirm = kind == 'Confirm'
            dialog = QMessageBox(self.root)
            dialog.setWindowTitle(title)
            dialog.setTextFormat(Qt.TextFormat.PlainText)
            dialog.setText(message)
            dialog.setIcon(QMessageBox.Icon.Question if confirm else QMessageBox.Icon.Information)
            dialog.setStandardButtons(buttons.Yes | buttons.No | buttons.Cancel if confirm else buttons.Ok)
            result = dialog.exec()
            dialog.deleteLater()
            return {buttons.Yes: 'Yes', buttons.No: 'No'}.get(result, 'Cancel') if confirm else 'OK'
        if kind == 'OpenFile':
            return QFileDialog.getOpenFileName(self.root, title, message)[0]
        if kind == 'SaveFile':
            return QFileDialog.getSaveFileName(self.root, title, message)[0]
        raise ValueError('Unknown dialog kind: ' + kind)

    def show_secret(self, request):
        tokens = request.get('tokens') or []
        individual = request.get('individualCells', False)
        dialog = QDialog(self.root)
        dialog.setWindowTitle(request['title'])
        dialog.setModal(True)
        layout = QVBoxLayout(dialog)
        description = QLabel(request.get('message') or '', dialog)
        description.setTextFormat(Qt.TextFormat.PlainText)
        description.setWordWrap(True)
        layout.addWidget(description)
        fields = QHBoxLayout()
        layout.addLayout(fields)
        entries = []
        editable = [token for token in tokens if token['kind'] != 'Literal']
        conceal = request.get('conceal', True)
        setting = False
        result = None
        warning = QLabel('', dialog)
        warning.setTextFormat(Qt.TextFormat.PlainText)

        def advance(value, index):
            if not setting and token_matches(editable[index], value) and index + 1 < len(entries):
                entries[index + 1].setFocus()
                entries[index + 1].selectAll()

        def paste(value, index):
            nonlocal setting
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
                    entries[target].setText(value)
            finally:
                setting = False
            if entries:
                entries[min(start + len(values), len(entries) - 1)].setFocus()

        def previous(index):
            if not index:
                return False
            entries[index - 1].setFocus()
            return True

        if individual:
            for token in tokens:
                if token['kind'] == 'Literal':
                    label = QLabel(token['literal'], dialog)
                    label.setTextFormat(Qt.TextFormat.PlainText)
                    fields.addWidget(label)
                    continue
                index = len(entries)
                entry = SecretCell(dialog, lambda value, index=index: paste(value, index),
                                   lambda index=index: previous(index))
                entry.setMaxLength(1)
                entry.setFixedWidth(32)
                entry.setAlignment(Qt.AlignmentFlag.AlignCenter)
                entry.textEdited.connect(lambda value, index=index: advance(value, index))
                entries.append(entry)
                fields.addWidget(entry)
        else:
            entry = QLineEdit(dialog)
            entry.setMinimumWidth(280)
            entries.append(entry)
            fields.addWidget(entry)
            if tokens:
                mask = {'Digit': '#', 'Letter': '@', 'Alphanumeric': '?', 'Any': '*'}
                label = QLabel('Format: ' + ''.join(token.get('literal') or mask[token['kind']]
                                                    for token in tokens), dialog)
                label.setTextFormat(Qt.TextFormat.PlainText)
                label.setWordWrap(True)
                layout.addWidget(label)
        for entry in entries:
            entry.setEchoMode(QLineEdit.EchoMode.Password if conceal else QLineEdit.EchoMode.Normal)
        layout.addWidget(warning)

        def submit():
            nonlocal result
            values = [entry.text() for entry in entries]
            value = assemble_secret(tokens, values) if individual else values[0]
            if not valid_secret(tokens, value):
                warning.setText('Enter a value matching the requested format.')
                return
            result = value
            dialog.accept()

        buttons = QDialogButtonBox(QDialogButtonBox.StandardButton.Ok | QDialogButtonBox.StandardButton.Cancel, dialog)
        buttons.accepted.connect(submit)
        buttons.rejected.connect(dialog.reject)
        layout.addWidget(buttons)
        if entries:
            entries[0].setFocus()
        dialog.exec()
        dialog.deleteLater()
        return result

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
                elif command == 'tooltip':
                    request = message['tooltip']
                    node = self.nodes.get(request['elementId'])
                    if node is not None and node['kind'] == 'Canvas':
                        node['widget'].hover.tooltip(request['hoverId'], request['text'])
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
                    return
                else:
                    raise ValueError('Unknown Qt bridge command')
                self.output(dict(type='ack', id=message['id']))
            except Exception as error:
                self.output(dict(type='error', id=message['id'], message=str(error)))


def main():
    try:
        # Qt WebEngine can be loaded after the application starts when OpenGL
        # contexts are shared. Raster-only programs need no WebEngine dependency.
        QApplication.setAttribute(Qt.ApplicationAttribute.AA_ShareOpenGLContexts)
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
