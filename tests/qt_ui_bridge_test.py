"""Test the real Qt widgets without displaying application windows.

Requires Python with PySide6 or PySide6-Essentials installed.
Run with python tests/qt_ui_bridge_test.py.
"""

import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

os.environ['QT_QPA_PLATFORM'] = 'offscreen'
BRIDGE = Path(__file__).resolve().parents[1] / 'src' / 'GeoBasic.Core' / 'QtUiBridge.py'
sys.path.insert(0, str(BRIDGE.parent))

from PySide6.QtCore import QCoreApplication, QEvent, QPoint, QPointF, Qt, QTimer
from PySide6.QtGui import QWheelEvent
from PySide6.QtTest import QTest
from PySide6.QtWidgets import QApplication, QBoxLayout, QCheckBox, QDialogButtonBox, QLabel, QLineEdit, QPushButton, QGridLayout, QListWidget, QComboBox, QTableWidget, QMenuBar, QMessageBox, QToolTip

import ui_responsive_fixture as responsive
from QtUiBridge import QtBridge, Window


def control(ident, kind, **properties):
    return dict(
        dict(id=ident, kind=kind, name='control' + str(ident), text='', enabled=True,
             visible=True, checked=False, orientation='Vertical', width=0, height=0, children=[]),
        **properties,
    )


def window(**properties):
    children = [
        control(2, 'Label', text='<b>Plain & literal</b>'),
        control(3, 'TextBox', text='A'),
        control(4, 'CheckBox', text='Selected'),
        control(5, 'Button', text='Apply'),
    ]
    root = control(1, 'StackPanel', children=children)
    return dict(dict(title='GeoBasic Qt', width=420, height=260, root=root), **properties)


class QtBridgeTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        QApplication.setAttribute(Qt.ApplicationAttribute.AA_ShareOpenGLContexts)
        cls.app = QApplication([])
        cls.app.setQuitOnLastWindowClosed(False)

    def setUp(self):
        self.messages = []
        self.root = Window()
        self.bridge = QtBridge(self.root, self.messages.append)
        self.snapshot = window()
        self.bridge.apply(self.snapshot, show=True)
        self.app.processEvents()

    def tearDown(self):
        self.bridge.close()
        self.root.deleteLater()
        QCoreApplication.sendPostedEvents(None, QEvent.Type.DeferredDelete)
        self.app.processEvents()

    @classmethod
    def tearDownClass(cls):
        cls.app.shutdown()

    def widget(self, ident):
        return self.bridge.nodes[ident]['widget']

    def update(self):
        self.bridge.apply(self.snapshot)
        self.app.processEvents()

    def test_canvas_rendering_revision_and_logical_click(self):
        png = 'iVBORw0KGgoAAAANSUhEUgAAAAQAAAACCAIAAADwyuo0AAAAEklEQVR4nGP4z8AARwjWfwYGAG+qB/lC/d2tAAAAAElFTkSuQmCC'
        description = control(21, 'Canvas', canvasPng=png, canvasRevision=8, canvasWidth=4, canvasHeight=2,
                              width=80, height=80)
        self.snapshot['root']['children'] = [description]
        self.update()
        widget = self.widget(21)
        self.assertEqual(widget.image.toImage().pixelColor(0, 0).red(), 255)
        left, top, width, height = widget.canvas_rect()
        QTest.mouseClick(widget, Qt.MouseButton.LeftButton, pos=QPoint(left + 7 * width // 8, top + 3 * height // 4))
        self.assertEqual(self.messages, [dict(type='event', kind='Click', elementId=21, x=3, y=1, canvasRevision=8)])
        self.messages.clear()
        picture = widget.image
        self.update()
        self.assertIs(widget.image, picture)
        description.update(canvasPng=None, canvasRevision=0, canvasWidth=0, canvasHeight=0)
        self.update()
        self.assertTrue(widget.image.isNull())
        self.assertIsNone(widget.canvas_rect())
        self.assertEqual(self.messages, [])

    def test_tracked_canvas_drag_and_scroll(self):
        png = 'iVBORw0KGgoAAAANSUhEUgAAAAQAAAACCAIAAADwyuo0AAAAEklEQVR4nGP4z8AARwjWfwYGAG+qB/lC/d2tAAAAAElFTkSuQmCC'
        self.snapshot['root']['children'] = [
            control(21, 'Canvas', canvasPng=png, canvasRevision=8, canvasWidth=4, canvasHeight=2,
                    width=80, height=80, trackInput=True)]
        self.update()
        widget = self.widget(21)
        left, top, width, height = widget.canvas_rect()
        start = QPoint(left + width // 8, top + height // 4)
        end = QPoint(left + 7 * width // 8, top + 3 * height // 4)
        QTest.mousePress(widget, Qt.MouseButton.LeftButton, pos=start)
        self.assertFalse(any(item['kind'] == 'Click' for item in self.messages))
        self.messages.clear()
        QTest.mouseMove(widget, end)
        QTest.mouseRelease(widget, Qt.MouseButton.LeftButton, pos=end)
        gestures = [item for item in self.messages if item['kind'] != 'PointerMove']
        self.assertEqual([(item['kind'], item['x'], item['y']) for item in gestures],
                         [('DragStart', 0, 0), ('DragMove', 3, 1), ('Drop', 3, 1)])
        self.messages.clear()
        wheel = QWheelEvent(QPointF(end), QPointF(widget.mapToGlobal(end)), QPoint(), QPoint(30, 60),
                            Qt.MouseButton.NoButton, Qt.KeyboardModifier.ControlModifier, Qt.ScrollPhase.NoScrollPhase, False)
        QCoreApplication.sendEvent(widget, wheel)
        self.assertEqual([(item['kind'], item['x'], item['y'], item['deltaX'], item['deltaY'], item['control'])
                          for item in self.messages], [('Scroll', 3, 1, -0.25, 0.5, True)])

    def test_tracked_canvas_hover_and_tooltip(self):
        png = 'iVBORw0KGgoAAAANSUhEUgAAAAQAAAACCAIAAADwyuo0AAAAEklEQVR4nGP4z8AARwjWfwYGAG+qB/lC/d2tAAAAAElFTkSuQmCC'
        self.snapshot['root']['children'] = [
            control(21, 'Canvas', canvasPng=png, canvasRevision=8, canvasWidth=4, canvasHeight=2,
                    width=80, height=80, trackInput=True)]
        self.update()
        widget = self.widget(21)
        left, top, width, height = widget.canvas_rect()

        def hover(x, y):
            self.messages.clear()
            QTest.mouseMove(widget, QPoint(round(left + width * x), round(top + height * y)))
            for _ in range(300):
                QTest.qWait(10)
                found = [item for item in self.messages if item['kind'] == 'Hover']
                if found:
                    return found[0]
            self.fail('The resting pointer did not produce a Hover event.')

        first = hover(0.875, 0.75)
        self.assertEqual((first['x'], first['y'], first['canvasRevision']), (3, 1, 8))
        widget.hover.tooltip(first['hoverId'], 'Station')
        self.assertTrue(widget.hover.visible)
        self.assertIn('Station', QToolTip.text())
        second = hover(0.125, 0.25)
        self.assertFalse(widget.hover.visible)
        self.assertNotEqual(first['hoverId'], second['hoverId'])
        widget.hover.tooltip(first['hoverId'], 'Stale')
        self.assertFalse(widget.hover.visible)

    def test_web_canvas_switches_between_native_browser_and_raster(self):
        png = 'iVBORw0KGgoAAAANSUhEUgAAAAQAAAACCAIAAADwyuo0AAAAEklEQVR4nGP4z8AARwjWfwYGAG+qB/lC/d2tAAAAAElFTkSuQmCC'
        description = control(21, 'Canvas', canvasPng=png, canvasRevision=8, canvasWidth=4, canvasHeight=2)
        self.snapshot['root']['children'] = [description]
        self.update()
        widget = self.widget(21)
        description.update(canvasPng=None, canvasRevision=9,
                           canvasWebHtml='<title>Initial</title><script>document.title="Script executed"</script>')
        try:
            from PySide6.QtWebEngineWidgets import QWebEngineView
        except ImportError:
            with self.assertRaisesRegex(RuntimeError, 'PySide6 QtWebEngineWidgets'):
                self.update()
            self.assertFalse(widget.image.isNull())
        else:
            self.update()
            browser = widget.browser
            self.assertIsInstance(browser, QWebEngineView)
            self.assertTrue(widget.image.isNull())
            for _ in range(100):
                if browser.title() == 'Script executed':
                    break
                QTest.qWait(50)
            self.assertEqual(browser.title(), 'Script executed')
            self.update()
            self.assertIs(widget.browser, browser)
            with tempfile.TemporaryDirectory() as folder:
                page = Path(folder) / 'page.html'
                page.write_text('<title>Local file</title>', encoding='utf-8')
                description.update(canvasRevision=10, canvasWebHtml=None, canvasWebUrl=page.as_uri())
                self.update()
                for _ in range(100):
                    if browser.title() == 'Local file':
                        break
                    QTest.qWait(50)
                self.assertEqual(browser.title(), 'Local file')
        description.update(canvasRevision=11, canvasWebHtml=None, canvasWebUrl=None, canvasPng=png)
        self.update()
        self.assertIsNone(widget.browser)
        self.assertFalse(widget.image.isNull())
        self.assertEqual(self.messages, [])

    def test_masked_secret_dialog_keeps_invalid_cells_private(self):
        tokens = [dict(kind='Digit'), dict(kind='Literal', literal='/'), dict(kind='Letter')]
        errors = []

        def exercise():
            dialog = self.app.activeModalWidget()
            try:
                entries = dialog.findChildren(QLineEdit)
                button = dialog.findChild(QDialogButtonBox).button(QDialogButtonBox.StandardButton.Ok)
                self.assertEqual(len(entries), 2)
                self.assertTrue(all(entry.echoMode() == QLineEdit.EchoMode.Password for entry in entries))
                entries[0].setText('x')
                entries[1].setText('B')
                button.click()
                self.assertTrue(dialog.isVisible())
                self.assertEqual(self.messages, [])
                entries[0].setText('4')
                button.click()
            except Exception as error:
                errors.append(error)
                if dialog is not None:
                    dialog.reject()

        QTimer.singleShot(50, exercise)
        result = self.bridge.show_secret(dict(title='Secret cells', message='Code', tokens=tokens,
                                               individualCells=True, conceal=True))
        if errors:
            raise errors[0]
        self.assertEqual(result, '4/B')
        self.assertEqual(self.messages, [])

    def test_real_widgets_and_user_events(self):
        self.assertEqual(self.root.windowTitle(), 'GeoBasic Qt')
        self.assertEqual((self.root.width(), self.root.height()), (420, 260))
        self.assertIsInstance(self.widget(2), QLabel)
        self.assertEqual(self.widget(2).textFormat(), Qt.TextFormat.PlainText)
        self.assertEqual(self.widget(2).text(), '<b>Plain & literal</b>')
        self.assertIsInstance(self.widget(3), QLineEdit)
        self.assertIsInstance(self.widget(4), QCheckBox)
        self.assertIsInstance(self.widget(5), QPushButton)
        self.assertTrue(all(self.widget(ident).isVisible() for ident in range(1, 6)))
        self.assertEqual(self.messages, [])

        entry = self.widget(3)
        entry.setFocus()
        entry.setCursorPosition(1)
        QTest.keyClicks(entry, 'BC')
        self.widget(4).setFocus()
        QTest.keyClick(self.widget(4), Qt.Key.Key_Space)
        QTest.mouseClick(self.widget(5), Qt.MouseButton.LeftButton)
        self.assertEqual(self.messages, [
            dict(type='event', kind='Change', elementId=3, text='AB'),
            dict(type='event', kind='Change', elementId=3, text='ABC'),
            dict(type='event', kind='Change', elementId=4, checked=True),
            dict(type='event', kind='Click', elementId=5),
        ])

        # An old snapshot and an intermediate acknowledgement preserve later edits.
        self.update()
        self.assertEqual(entry.text(), 'ABC')
        model = self.snapshot['root']['children']
        model[1]['text'] = 'AB'
        self.update()
        self.assertEqual(entry.text(), 'ABC')
        model[1]['text'] = 'ABC'
        model[2]['checked'] = True
        self.update()

        # Binding updates modify widgets without producing further user events.
        self.messages.clear()
        model[1]['text'] = 'Station ß'
        model[2]['checked'] = False
        self.update()
        self.assertEqual(entry.text(), 'Station ß')
        self.assertFalse(self.widget(4).isChecked())
        self.assertEqual(self.messages, [])

    def test_layout_reconciliation(self):
        root = self.snapshot['root']
        entry, button = self.widget(3), self.widget(5)
        children = root['children']
        root['orientation'] = 'Horizontal'
        children[1]['width'] = 180
        children[1]['height'] = 35
        children[3]['enabled'] = False
        children[0]['visible'] = False
        root['children'] = [children[3], children[1], children[0], children[2]]
        self.update()
        panel = self.widget(1)
        self.assertEqual(panel.layout().direction(), QBoxLayout.Direction.LeftToRight)
        self.assertEqual(panel.layout().itemAt(0).widget(), button)
        self.assertIs(self.widget(3), entry)
        self.assertIs(self.widget(5), button)
        self.assertGreaterEqual(entry.width(), 180)
        self.assertGreaterEqual(entry.height(), 35)
        self.assertFalse(self.widget(2).isVisible())
        self.assertFalse(button.isEnabled())
        QTest.mouseClick(button, Qt.MouseButton.LeftButton)
        self.assertEqual(self.messages, [])
        root['enabled'] = False
        root['visible'] = False
        self.update()
        self.assertFalse(entry.isEnabled())
        self.assertFalse(entry.isVisible())
        root['enabled'] = True
        root['visible'] = True
        self.update()
        self.assertTrue(entry.isEnabled())
        self.assertTrue(entry.isVisible())
        self.assertFalse(self.widget(2).isVisible())

        nested = control(6, 'Panel', children=[children[1]])
        root['children'] = [nested, children[3]]
        self.update()
        self.assertEqual(set(self.bridge.nodes), {1, 3, 5, 6})
        self.assertIs(self.widget(3), entry)
        self.assertIs(entry.parentWidget(), self.widget(6))
        self.assertTrue(entry.isVisible())
        self.assertEqual(self.messages, [])

    def test_user_close_emits_once(self):
        self.root.close()
        self.bridge.close()
        self.assertEqual(self.messages, [dict(type='event', kind='Close')])

    def test_selection_grid_and_menus(self):
        menu = control(10, 'MenuBar', children=[control(11, 'Menu', text='File', children=[
            control(12, 'MenuItem', text='Open'), control(13, 'Separator'),
            control(14, 'MenuItem', text='Close', enabled=False),
        ])])
        listing = control(21, 'ListBox', items=['Bath', 'Bristol'], selectedIndex=-1, row=0, column=0)
        combo = control(22, 'ComboBox', items=['Bath', 'Bristol'], selectedIndex=0, row=0, column=1)
        table = control(23, 'DataGrid', columns=['Station', 'Code'], rows=[['Bath', 'BTH'], ['Bristol', 'BRI']],
                        selectedIndex=-1, row=1, column=0, columnSpan=2)
        grid = control(20, 'Grid', spacing=9, children=[listing, combo, table])
        self.snapshot['root']['children'] = [menu, grid]
        self.update()
        widgets = [self.widget(i) for i in [10, 20, 21, 22, 23]]
        self.assertIsInstance(widgets[0], QMenuBar)
        self.assertIsInstance(widgets[1].layout(), QGridLayout)
        self.assertEqual(widgets[1].layout().spacing(), 9)
        self.assertEqual(widgets[1].layout().getItemPosition(2), (1, 0, 1, 2))
        self.assertIsInstance(widgets[2], QListWidget)
        self.assertIsInstance(widgets[3], QComboBox)
        self.assertIsInstance(widgets[4], QTableWidget)
        self.assertEqual(widgets[4].item(1, 1).text(), 'BRI')
        self.assertEqual(self.messages, [])
        widgets[2].setCurrentRow(0)
        widgets[2].setCurrentRow(1)
        widgets[3].setCurrentIndex(1)
        widgets[4].selectRow(1)
        actions = widgets[0].actions()[0].menu().actions()
        self.assertFalse(actions[2].isEnabled())
        actions[0].trigger()
        self.assertEqual(self.messages, [
            dict(type='event', kind='Change', elementId=21, selectedIndex=0, selectionRevision=1),
            dict(type='event', kind='Change', elementId=21, selectedIndex=1, selectionRevision=2),
            dict(type='event', kind='Change', elementId=22, selectedIndex=1, selectionRevision=1),
            dict(type='event', kind='Change', elementId=23, selectedIndex=1, selectionRevision=1),
            dict(type='event', kind='Click', elementId=12),
        ])
        self.messages.clear()
        self.update()
        listing['selectedIndex'] = 0
        self.update()
        self.assertEqual(widgets[2].currentRow(), 1)
        self.assertEqual(widgets[3].currentIndex(), 1)
        self.assertEqual(widgets[4].selectedIndexes()[0].row(), 1)
        listing['selectedIndex'] = 1
        combo['selectedIndex'] = 1
        table['selectedIndex'] = 1
        self.update()
        table['rows'] = [['Cardiff', 'CDF']]
        table['selectedIndex'] = -1
        table['column'] = 1
        table['columnSpan'] = 1
        self.update()
        self.assertEqual(widgets[4].item(0, 1).text(), 'CDF')
        self.assertEqual(widgets[4].selectedIndexes(), [])
        self.assertEqual(widgets[1].layout().getItemPosition(2), (1, 1, 1, 1))
        menu['children'][0]['children'][0]['visible'] = False
        menu['children'][0]['children'][2]['enabled'] = True
        self.update()
        actions = widgets[0].actions()[0].menu().actions()
        self.assertEqual([action.text() for action in actions if not action.isSeparator()], ['Close'])
        self.assertTrue(actions[-1].isEnabled())
        self.snapshot['root']['children'].remove(menu)
        self.update()
        self.assertIs(self.bridge.layout.itemAt(0).widget(), self.widget(1))
        self.assertNotIn(10, self.bridge.nodes)
        self.assertEqual(self.messages, [])

    def test_modal_dialog_protocol(self):
        def accept():
            dialog = QApplication.activeModalWidget()
            if isinstance(dialog, QMessageBox):
                dialog.button(QMessageBox.StandardButton.Yes).click()
            else:
                QTimer.singleShot(5, accept)
        QTimer.singleShot(5, accept)
        self.bridge.commands.put(dict(command='dialog', id=9, dialog=dict(kind='Confirm', title='Proceed', message='Confirm?')))
        self.bridge.poll()
        self.assertEqual(self.messages, [dict(type='ack', id=9, value='Yes')])

    def test_selection_rejection_and_pending_acknowledgement(self):
        combo = control(20, 'ComboBox', items=['A', 'B', 'C'], selectedIndex=0, selectionRevision=7)
        self.snapshot['root']['children'] = [combo]
        self.update()
        widget = self.widget(20)
        widget.setCurrentIndex(1)
        self.assertEqual(self.messages.pop(), dict(type='event', kind='Change', elementId=20,
                                                  selectedIndex=1, selectionRevision=8))
        combo['selectionRevision'] = 8
        self.update()
        self.assertEqual(widget.currentIndex(), 0)
        widget.setCurrentIndex(1)
        widget.setCurrentIndex(2)
        self.assertEqual([event['selectionRevision'] for event in self.messages], [9, 10])
        self.messages.clear()
        combo['selectionRevision'] = 9
        self.update()
        self.assertEqual(widget.currentIndex(), 2)
        combo['selectionRevision'] = 10
        self.update()
        self.assertEqual(widget.currentIndex(), 0)
        combo['items'] = ['X', 'Y']
        self.update()
        self.assertEqual(self.messages, [])
        widget.setCurrentIndex(1)
        self.assertEqual(self.messages.pop()['selectionRevision'], 11)

    def test_program_close_emits_no_event(self):
        self.bridge.close()
        self.bridge.close()
        self.assertFalse(self.root.isVisible())
        self.assertEqual(self.messages, [])

    def test_bridge_process_protocol(self):
        requests = [
            dict(command='open', id=1, window=window()),
            dict(command='update', id=2, window=window(title='Updated')),
            dict(command='invalid', id=3),
            dict(command='close', id=4),
        ]
        process = subprocess.run(
            [sys.executable, '-u', str(BRIDGE)],
            cwd=BRIDGE.parent,
            input=''.join(json.dumps(request) + '\n' for request in requests),
            capture_output=True, text=True, encoding='utf-8', timeout=10,
        )
        self.assertEqual(process.returncode, 0, process.stderr)
        self.assertEqual([json.loads(line) for line in process.stdout.splitlines()], [
            dict(type='ack', id=1),
            dict(type='ack', id=2),
            dict(type='error', id=3, message='Unknown Qt bridge command'),
            dict(type='ack', id=4),
        ])

    def responsive_bounds(self, idents, width, height):
        # Resize as a user does, without a new snapshot from the program.
        self.root.resize(width, height)
        self.app.processEvents()
        self.assertEqual((self.root.width(), self.root.height()), (width, height))
        return {ident: (*widget.mapTo(self.root, QPoint(0, 0)).toTuple(), widget.width(), widget.height())
                for ident in idents for widget in [self.widget(ident)]}

    def test_responsive_containers_resize_with_the_window(self):
        library = (responsive.CAPTION, responsive.QUERY, responsive.GO, responsive.SHELVES,
                   responsive.BOOKS, responsive.REFRESH, responsive.STATUS)
        self.snapshot = responsive.library()
        self.update()
        small = self.responsive_bounds(library, 700, 460)
        responsive.verify_library(small, self.responsive_bounds(library, 1000, 700), (300, 240))
        table = self.widget(responsive.BOOKS)
        self.assertAlmostEqual(table.columnWidth(0), table.columnWidth(1), delta=2)
        self.assertGreater(table.columnWidth(0), 200)
        responsive.verify_fits(self.responsive_bounds(library, 460, 240), 460, 240)

        # Turning the property off and on again keeps the same native widgets.
        entry = self.widget(responsive.QUERY)
        page = self.snapshot['root']['children'][0]
        for container in (self.snapshot['root'], page, *page['children'][:2]):
            container['responsiveLayout'] = False
        self.update()
        self.assertIsInstance(self.widget(1).layout(), QBoxLayout)
        self.snapshot = responsive.library(1000, 700)
        self.update()
        self.assertIs(self.widget(responsive.QUERY), entry)
        responsive.verify_library(small, self.responsive_bounds(library, 1000, 700), (300, 240))

        # A control removed, hidden or shown between snapshots leaves a consistent layout.
        page = self.snapshot['root']['children'][0]
        page['children'][2]['visible'] = False
        del page['children'][1]['children'][2]
        self.update()
        self.assertFalse(self.widget(responsive.STATUS).isVisible())
        remaining = self.responsive_bounds((responsive.SHELVES, responsive.BOOKS), 1000, 700)
        self.assertGreater(remaining[responsive.BOOKS][2], 700)

        form = (responsive.FORM_LABEL, responsive.FORM_ENTRY, responsive.FORM_BUTTON, responsive.FORM_TABLE)
        self.snapshot = responsive.form()
        self.update()
        small = self.responsive_bounds(form, 700, 460)
        responsive.verify_form(small, self.responsive_bounds(form, 1000, 700), (300, 240))
        responsive.verify_fits(self.responsive_bounds(form, 420, 220), 420, 220)

    def test_wrapping_preserves_widgets_and_reports_client_size(self):
        self.snapshot = responsive.wrapping()
        self.update()
        ids = (responsive.WRAP_ENTRY, responsive.WRAP_BUTTON, responsive.WRAP_LAST, responsive.WRAP_FOOTER)
        entry = self.widget(responsive.WRAP_ENTRY)
        entry.setText('unsent draft')
        wide = self.responsive_bounds(ids, 600, 350)
        self.messages.clear()
        narrow = self.responsive_bounds(ids, 400, 350)
        responsive.verify_wrapping(wide, narrow)
        self.assertIs(self.widget(responsive.WRAP_ENTRY), entry)
        self.assertEqual(entry.text(), 'unsent draft')
        self.assertEqual([item for item in self.messages if item['kind'] == 'Resize'],
                         [dict(type='event', kind='Resize', clientWidth=400, clientHeight=350)])

    def test_fixed_width_wrapping_uses_its_own_width_in_grid(self):
        self.snapshot = responsive.fixed_wrapping_grid()
        self.update()
        ids = (responsive.FIXED_ROW, responsive.FIXED_FIRST, responsive.FIXED_SECOND, responsive.FIXED_THIRD,
               responsive.FIXED_TABLE)
        responsive.verify_fixed_wrapping(self.responsive_bounds(ids, 600, 350))


if __name__ == '__main__':
    unittest.main()
