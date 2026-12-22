"""Test the real Qt widgets without displaying application windows.

Requires Python with PySide6 or PySide6-Essentials installed.
Run with python tests/qt_ui_bridge_test.py.
"""

import json
import os
from pathlib import Path
import subprocess
import sys
import unittest

os.environ['QT_QPA_PLATFORM'] = 'offscreen'
BRIDGE = Path(__file__).resolve().parents[1] / 'src' / 'GeoBasic.Core' / 'QtUiBridge.py'
sys.path.insert(0, str(BRIDGE.parent))

from PySide6.QtCore import Qt
from PySide6.QtTest import QTest
from PySide6.QtWidgets import QApplication, QBoxLayout, QCheckBox, QLabel, QLineEdit, QPushButton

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
        self.app.processEvents()

    def widget(self, ident):
        return self.bridge.nodes[ident]['widget']

    def update(self):
        self.bridge.apply(self.snapshot)
        self.app.processEvents()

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
            [sys.executable, '-u', '-c', BRIDGE.read_text(encoding='utf-8')],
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


if __name__ == '__main__':
    unittest.main()
