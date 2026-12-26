"""Exercise the Tk adapter's real widgets in a withdrawn native window."""

from pathlib import Path
import sys
import tempfile
import textwrap
import time
import tkinter as tk
from tkinter import ttk
from types import SimpleNamespace
import unittest
from unittest.mock import patch

import ui_responsive_fixture as responsive


def load_bridge():
    directory = Path(__file__).resolve().parents[1] / 'src' / 'GeoBasic.Core'
    sys.path.insert(0, str(directory))
    source = (directory / 'TkUiBackend.cs').read_text(encoding='utf-8')
    script = source.split('internal const string BridgeScript = """', 1)[1].split('""";', 1)[0]
    module = {'__name__': 'tk_bridge_fixture'}
    exec(textwrap.dedent(script), module)
    return module['TkBridge']


TkBridge = load_bridge()


def element(ident, kind, **overrides):
    return dict(dict(id=ident, kind=kind, name='control' + str(ident), text='',
                     enabled=True, visible=True, checked=False, orientation='Vertical',
                     width=0, height=0, children=[], row=0, column=0, rowSpan=1, columnSpan=1,
                     spacing=6, items=None, columns=None, rows=None, selectedIndex=-1),
                **overrides)


def snapshot():
    items = ['Bath', 'Temple Meads', 'Clifton']
    menu = element(2, 'MenuBar', children=[element(3, 'Menu', text='File', children=[
        element(4, 'MenuItem', text='Open'),
        element(5, 'Separator'),
        element(6, 'Menu', text='Recent', children=[element(7, 'MenuItem', text='Rail')]),
        element(8, 'MenuItem', text='Disabled', enabled=False),
        element(9, 'MenuItem', text='Hidden', visible=False)
    ])])
    grid = element(10, 'Grid', children=[
        element(11, 'ListBox', items=items, row=0, column=0),
        element(12, 'ComboBox', items=items, row=0, column=1, selectedIndex=1),
        element(13, 'DataGrid', columns=['Station', 'Distance'],
                rows=[['Bath', '10'], ['Bristol', '22']], row=1, column=0, columnSpan=2)
    ])
    return dict(title='Tk UI', width=500, height=400,
                root=element(1, 'StackPanel', children=[menu, grid]))


class TkUiBridgeTest(unittest.TestCase):
    def setUp(self):
        self.root = tk.Tk()
        self.messages = []
        self.bridge = TkBridge(self.root, self.messages.append)
        self.snapshot = snapshot()
        self.apply()

    def tearDown(self):
        self.bridge.close()

    def apply(self):
        self.bridge.apply(self.snapshot)
        self.root.update()

    def widget(self, ident):
        return self.bridge.nodes[ident]['widget']

    def controls(self):
        return self.snapshot['root']['children'][1]['children']

    def test_canvas_rendering_revision_and_logical_click(self):
        png = 'iVBORw0KGgoAAAANSUhEUgAAAAQAAAACCAIAAADwyuo0AAAAEklEQVR4nGP4z8AARwjWfwYGAG+qB/lC/d2tAAAAAElFTkSuQmCC'
        description = element(21, 'Canvas', canvasPng=png, canvasRevision=8, canvasWidth=4, canvasHeight=2,
                              width=80, height=80)
        self.snapshot['root']['children'] = [description]
        self.apply()
        node = self.bridge.nodes[21]
        self.bridge.paint_canvas(node, 80, 80)
        self.assertEqual(node['canvas_rect'], (0, 20, 80, 40))
        self.assertEqual(node['scaled'].get(0, 0), (255, 0, 0))
        self.bridge.canvas_click(21, SimpleNamespace(x=70, y=50))
        self.assertEqual(self.messages, [dict(type='event', kind='Click', elementId=21, x=3, y=1, canvasRevision=8)])
        self.messages.clear()
        picture = node['picture']
        self.apply()
        self.assertIs(node['picture'], picture)
        self.bridge.canvas_click(21, SimpleNamespace(x=10, y=0))
        self.assertEqual(self.messages, [])
        description.update(canvasPng=None, canvasRevision=0, canvasWidth=0, canvasHeight=0)
        self.apply()
        self.assertIsNone(node['picture'])
        self.assertIsNone(node['canvas_rect'])

    def test_tracked_canvas_drag_and_scroll(self):
        png = 'iVBORw0KGgoAAAANSUhEUgAAAAQAAAACCAIAAADwyuo0AAAAEklEQVR4nGP4z8AARwjWfwYGAG+qB/lC/d2tAAAAAElFTkSuQmCC'
        description = element(21, 'Canvas', canvasPng=png, canvasRevision=8, canvasWidth=4, canvasHeight=2,
                              width=80, height=80, trackInput=True)
        self.snapshot['root']['children'] = [description]
        self.apply()
        self.bridge.paint_canvas(self.bridge.nodes[21], 80, 80)

        def pointer(x, y, **extras):
            return SimpleNamespace(x=x, y=y, state=1, **extras)

        self.bridge.canvas_click(21, pointer(10, 25))
        self.assertEqual(self.messages, [])
        self.bridge.canvas_move(21, pointer(30, 35))
        self.bridge.canvas_release(21, pointer(70, 50))
        self.assertEqual([(item['kind'], item['x'], item['y']) for item in self.messages],
                         [('DragStart', 0, 0), ('DragMove', 1, 0), ('Drop', 3, 1)])
        self.assertTrue(all(item['button'] == 'Left' and item['shift'] and item['canvasRevision'] == 8
                            for item in self.messages))
        self.messages.clear()

        self.bridge.canvas_click(21, pointer(10, 25))
        self.bridge.canvas_move(21, pointer(30, 35))
        self.bridge.canvas_release(21, pointer(82, 35))
        self.assertEqual([item['kind'] for item in self.messages], ['DragStart', 'DragMove', 'DragCancel'])
        self.assertNotIn('x', self.messages[-1])
        self.messages.clear()

        self.bridge.canvas_click(21, pointer(10, 25))
        self.bridge.canvas_release(21, pointer(10, 25))
        self.bridge.canvas_click(21, pointer(10, 25), double=True)
        self.bridge.canvas_release(21, pointer(10, 25))
        self.assertEqual([item['kind'] for item in self.messages], ['Click', 'DoubleClick'])
        self.messages.clear()

        # Tk reports rightward and Shift+down scrolling as a downward wheel with Shift.
        plain = SimpleNamespace(x=70, y=50, state=0)
        self.bridge.canvas_scroll(21, pointer(70, 50), number=5)
        self.bridge.canvas_scroll(21, pointer(70, 50), number=4)
        self.bridge.canvas_scroll(21, plain, number=5)
        self.bridge.canvas_scroll(21, plain, number=4)
        notch = 1 if self.bridge.aqua else 120
        self.bridge.canvas_scroll(21, pointer(70, 50, delta=-notch))
        self.bridge.canvas_scroll(21, SimpleNamespace(x=70, y=50, state=0, delta=notch))
        self.assertEqual([(item['kind'], item['x'], item['y'], item['deltaX'], item['deltaY'])
                          for item in self.messages],
                         [('Scroll', 3, 1, *delta) for delta in
                          ((1.0, 0.0), (-1.0, 0.0), (0.0, -1.0), (0.0, 1.0), (1.0, 0.0), (0.0, 1.0))])

    def test_tracked_canvas_hover_and_tooltip(self):
        png = 'iVBORw0KGgoAAAANSUhEUgAAAAQAAAACCAIAAADwyuo0AAAAEklEQVR4nGP4z8AARwjWfwYGAG+qB/lC/d2tAAAAAElFTkSuQmCC'
        self.snapshot['root']['children'] = [
            element(21, 'Canvas', canvasPng=png, canvasRevision=8, canvasWidth=4, canvasHeight=2,
                    width=80, height=80, trackInput=True)]
        self.apply()
        node = self.bridge.nodes[21]
        self.bridge.paint_canvas(node, 80, 80)

        def hover(x, y):
            self.messages.clear()
            self.bridge.canvas_move(21, SimpleNamespace(x=x, y=y, state=0))
            deadline = time.monotonic() + 3
            while time.monotonic() < deadline:
                self.root.update()
                found = [item for item in self.messages if item['kind'] == 'Hover']
                if found:
                    return found[0]
                time.sleep(0.01)
            self.fail('The resting pointer did not produce a Hover event.')

        # Keep the real pointer from interfering with the injected positions.
        for sequence in ('<Motion>', '<Enter>', '<Leave>'):
            node['widget'].unbind(sequence)
        first = hover(70, 50)
        self.assertEqual((first['x'], first['y'], first['canvasRevision']), (3, 1, 8))
        node['hover'].tooltip(first['hoverId'], 'Station')
        self.assertIsNotNone(node['tooltip_window'])
        second = hover(10, 25)
        self.assertIsNone(node['tooltip_window'])
        self.assertNotEqual(first['hoverId'], second['hoverId'])
        node['hover'].tooltip(first['hoverId'], 'Stale')
        self.assertIsNone(node['tooltip_window'])
        node['hover'].tooltip(second['hoverId'], 'Station')
        self.bridge.canvas_scroll(21, SimpleNamespace(x=10, y=25, state=0), number=4)
        self.assertIsNone(node['tooltip_window'])

    def test_web_canvas_uses_native_client_or_reports_missing_dependency(self):
        png = 'iVBORw0KGgoAAAANSUhEUgAAAAQAAAACCAIAAADwyuo0AAAAEklEQVR4nGP4z8AARwjWfwYGAG+qB/lC/d2tAAAAAElFTkSuQmCC'
        description = element(21, 'Canvas', canvasWebUrl='https://example.com/', canvasRevision=8,
                              canvasWidth=80, canvasHeight=80)
        self.snapshot['root']['children'] = [description]
        try:
            from tkwry import WebView
        except ImportError:
            with self.assertRaisesRegex(RuntimeError, 'optional tkwry native web client'):
                self.apply()
        else:
            description.update(canvasWebUrl=None,
                               canvasWebHtml='<title>Initial</title><script>document.title="Script executed"</script>')
            self.apply()
            node = self.bridge.nodes[21]
            browser = node['browser']
            self.root.deiconify()
            self.assertTrue(browser.wait_until_ready(10), str(browser.creation_error))
            titles = []
            browser.set_on_title_changed(titles.append)
            browser.load_html('<title>Initial</title><script>document.title="Script executed"</script>')
            deadline = time.monotonic() + 10
            while 'Script executed' not in titles and time.monotonic() < deadline:
                self.root.update()
                time.sleep(0.02)
            self.assertIn('Script executed', titles, str(self.messages))
            self.apply()
            self.assertIs(node['browser'], browser)
            if sys.platform == 'win32':
                import ctypes
                handle = ctypes.c_void_p(node['browser_host'].winfo_id())
                description['enabled'] = False
                self.apply()
                self.assertFalse(ctypes.windll.user32.IsWindowEnabled(handle))
                description['enabled'] = True
                self.apply()
                self.assertTrue(ctypes.windll.user32.IsWindowEnabled(handle))
            with tempfile.TemporaryDirectory() as folder:
                page = Path(folder) / 'page.html'
                page.write_text('<title>Local file</title>', encoding='utf-8')
                description.update(canvasRevision=9, canvasWebHtml=None, canvasWebUrl=page.as_uri())
                self.apply()
                deadline = time.monotonic() + 10
                while 'Local file' not in titles and time.monotonic() < deadline:
                    self.root.update()
                    time.sleep(0.02)
                self.assertIn('Local file', titles)
        description.update(canvasWebUrl=None, canvasWebHtml=None, canvasRevision=10, canvasPng=png,
                           canvasWidth=4, canvasHeight=2)
        self.apply()
        node = self.bridge.nodes[21]
        self.assertIsNone(node['browser'])
        self.assertIsNotNone(node['picture'])

    def test_masked_secret_dialog_keeps_invalid_cells_private(self):
        self.root.deiconify()
        self.root.update()
        tokens = [dict(kind='Digit'), dict(kind='Literal', literal='/'), dict(kind='Letter')]
        errors = []

        def descendants(widget):
            for child in widget.winfo_children():
                yield child
                yield from descendants(child)

        def exercise():
            dialog = next(child for child in self.root.winfo_children() if isinstance(child, tk.Toplevel))
            try:
                entries = [child for child in descendants(dialog) if isinstance(child, ttk.Entry)]
                button = next(child for child in descendants(dialog) if isinstance(child, ttk.Button) and child.cget('text') == 'OK')
                self.assertEqual(len(entries), 2)
                self.assertTrue(all(entry.cget('show') for entry in entries))
                entries[0].insert(0, 'x')
                entries[1].insert(0, 'B')
                button.invoke()
                self.assertTrue(dialog.winfo_exists())
                self.assertEqual(self.messages, [])
                entries[0].delete(0, 'end')
                entries[0].insert(0, '4')
                button.invoke()
            except Exception as error:
                errors.append(error)
                if dialog.winfo_exists():
                    dialog.destroy()

        self.root.after(50, exercise)
        result = self.bridge.show_secret(dict(title='Secret cells', message='Code', tokens=tokens,
                                               individualCells=True, conceal=True))
        if errors:
            raise errors[0]
        self.assertEqual(result, '4/B')
        self.assertEqual(self.messages, [])

    def test_native_controls_and_layout(self):
        self.assertIsInstance(self.widget(11), tk.Listbox)
        self.assertIsInstance(self.widget(12), ttk.Combobox)
        self.assertIsInstance(self.widget(13), ttk.Treeview)
        self.assertEqual(self.widget(11).get(0, tk.END), tuple(self.controls()[0]['items']))
        self.assertEqual(self.widget(12).current(), 1)
        self.assertEqual(str(self.widget(12).cget('state')), 'readonly')
        tree = self.widget(13)
        self.assertEqual(tuple(tree.heading(column, 'text') for column in tree['columns']),
                         ('Station', 'Distance'))
        self.assertEqual(tuple(tree.item(row, 'values') for row in tree.get_children()),
                         (('Bath', '10'), ('Bristol', '22')))
        data_frame = self.bridge.nodes[13]['frame']
        self.assertEqual(data_frame.grid_info()['row'], 1)
        self.assertEqual(data_frame.grid_info()['columnspan'], 2)
        self.controls()[2]['columnSpan'] = 1
        self.controls()[2]['column'] = 1
        self.apply()
        self.assertEqual(data_frame.grid_info()['columnspan'], 1)
        self.assertEqual(data_frame.grid_info()['column'], 1)
        self.assertEqual(self.messages, [])

    def test_form_input_revision_resets_pending_draft(self):
        field = element(21, 'TextBox', text='Committed', gridRevision=201)
        self.snapshot['root']['children'] = [field]
        self.apply()
        self.bridge.nodes[21]['variable'].set('stale draft')
        field['gridRevision'] = 202
        self.apply()
        self.assertEqual(self.widget(21).get(), 'Committed')
        self.bridge.nodes[21]['variable'].set('new draft')
        self.assertEqual(self.messages, [
            dict(type='event', kind='Change', elementId=21, text='stale draft', gridRevision=201),
            dict(type='event', kind='Change', elementId=21, text='new draft', gridRevision=202)])

    def test_selection_pending_and_programmatic_refresh(self):
        listbox = self.widget(11)
        listbox.selection_set(0)
        self.assertTrue(listbox.bind('<<ListboxSelect>>'))
        # Tk suppresses Listbox virtual events on a withdrawn toplevel.
        # Deliver its native selection to the registered handler directly.
        self.bridge.selection_change(11)
        listbox.selection_clear(0, tk.END)
        listbox.selection_set(2)
        self.bridge.selection_change(11)
        combo = self.widget(12)
        combo.current(0)
        combo.event_generate('<<ComboboxSelected>>')
        grid = self.widget(13)
        grid.selection_set(grid.get_children()[1])
        self.root.update()
        self.assertEqual(self.messages, [
            dict(type='event', kind='Change', elementId=11, selectedIndex=0, selectionRevision=1),
            dict(type='event', kind='Change', elementId=11, selectedIndex=2, selectionRevision=2),
            dict(type='event', kind='Change', elementId=12, selectedIndex=0, selectionRevision=1),
            dict(type='event', kind='Change', elementId=13, selectedIndex=1, selectionRevision=1),
        ])
        self.messages.clear()
        self.apply()  # model still holds previous selection
        self.assertEqual(listbox.curselection(), (2,))
        self.controls()[0]['selectedIndex'] = 0
        self.apply()  # acknowledgement of first input keeps newer input
        self.assertEqual(listbox.curselection(), (2,))
        self.controls()[0]['selectedIndex'] = 2
        self.controls()[1]['selectedIndex'] = 0
        self.controls()[2]['selectedIndex'] = 1
        self.apply()
        self.controls()[0]['selectedIndex'] = -1
        self.controls()[1]['selectedIndex'] = 2
        self.controls()[2]['selectedIndex'] = -1
        self.apply()
        self.assertEqual(listbox.curselection(), ())
        self.assertEqual(combo.current(), 2)
        self.assertEqual(grid.selection(), ())
        self.assertEqual(self.messages, [])

        # Replacing a data source clears stale selection and applies new model.
        self.controls()[0]['items'] = ['Wells']
        self.controls()[0]['selectedIndex'] = 0
        self.controls()[2]['rows'] = [['Wells', '7']]
        self.controls()[2]['selectedIndex'] = 0
        self.apply()
        self.assertEqual(listbox.get(0, tk.END), ('Wells',))
        self.assertEqual(listbox.curselection(), (0,))
        self.assertEqual(grid.selection(), (grid.get_children()[0],))
        self.assertEqual(self.messages, [])

    def test_native_menus(self):
        bar = self.root.nametowidget(str(self.root['menu']))
        menu = self.root.nametowidget(bar.entrycget(0, 'menu'))
        self.assertEqual(menu.entrycget(0, 'label'), 'Open')
        self.assertEqual(menu.type(1), 'separator')
        self.assertEqual(menu.entrycget(3, 'state'), 'disabled')
        self.assertEqual(menu.index('end'), 3)
        menu.invoke(0)
        recent = self.root.nametowidget(menu.entrycget(2, 'menu'))
        recent.invoke(0)
        menu.invoke(3)
        self.assertEqual(self.messages, [
            dict(type='event', kind='Click', elementId=4),
            dict(type='event', kind='Click', elementId=7)
        ])
        bar_model = self.snapshot['root']['children'][0]
        bar_model['children'][0]['children'][0]['text'] = 'Open updated'
        self.apply()
        replaced_bar = self.root.nametowidget(str(self.root['menu']))
        replaced_menu = self.root.nametowidget(replaced_bar.entrycget(0, 'menu'))
        self.assertEqual(replaced_menu.entrycget(0, 'label'), 'Open updated')
        bar_model['visible'] = False
        self.apply()
        self.assertEqual(str(self.root['menu']), '')
        self.assertEqual(len(self.messages), 2)

    def test_blank_combo_choice_is_distinct_from_no_selection(self):
        model = self.controls()[1]
        model.update(items=['', 'Another'], selectedIndex=-1)
        self.apply()
        self.assertEqual(self.messages, [])
        combo = self.widget(12)
        combo.current(0)
        combo.event_generate('<<ComboboxSelected>>')
        self.root.update()
        self.assertEqual(self.messages, [
            dict(type='event', kind='Change', elementId=12, selectedIndex=0, selectionRevision=1)])
        self.messages.clear()
        model['selectedIndex'] = 0
        self.apply()
        model['selectedIndex'] = -1
        self.apply()
        self.assertEqual(self.messages, [])
        combo.current(0)
        combo.event_generate('<<ComboboxSelected>>')
        self.root.update()
        self.assertEqual(self.messages, [
            dict(type='event', kind='Change', elementId=12, selectedIndex=0, selectionRevision=2)])

    def test_selection_revision_acknowledges_rejected_input(self):
        model = self.controls()[0]
        model.update(selectedIndex=0, selectionRevision=5)
        self.apply()
        listbox = self.widget(11)

        def select(index):
            listbox.selection_clear(0, tk.END)
            listbox.selection_set(index)
            self.bridge.selection_change(11)

        select(1)
        select(2)
        self.assertEqual(self.messages, [
            dict(type='event', kind='Change', elementId=11, selectedIndex=1, selectionRevision=6),
            dict(type='event', kind='Change', elementId=11, selectedIndex=2, selectionRevision=7)
        ])
        self.messages.clear()
        model['selectionRevision'] = 6
        self.apply()  # rejected first selection, keep newer pending selection
        self.assertEqual(listbox.curselection(), (2,))
        model['selectionRevision'] = 7
        self.apply()  # rejected latest selection, restore previous model
        self.assertEqual(listbox.curselection(), (0,))
        self.assertEqual(self.messages, [])
        model.update(items=['Wells', 'Bath', 'Bristol'])
        self.apply()
        select(1)
        self.assertEqual(self.messages, [
            dict(type='event', kind='Change', elementId=11, selectedIndex=1, selectionRevision=8)])
        model['selectedIndex'] = 2  # external model change, no event acknowledged
        self.apply()
        self.assertEqual(listbox.curselection(), (2,))

    def test_dialog_acknowledgements(self):
        with patch('tkinter.messagebox.askyesnocancel', return_value=None) as confirm, \
                patch('tkinter.messagebox.showinfo', return_value='ok') as message, \
                patch('tkinter.filedialog.askopenfilename', return_value='C:/stations.txt') as opened, \
                patch('tkinter.filedialog.asksaveasfilename', return_value='') as saved:
            for index, kind in enumerate(('Message', 'Confirm', 'OpenFile', 'SaveFile'), 1):
                self.bridge.commands.put(dict(id=index, command='dialog',
                                              dialog=dict(kind=kind, title='Title', message='Text')))
            self.bridge.poll()
            self.assertEqual(self.messages, [
                dict(type='ack', id=1, value='OK'),
                dict(type='ack', id=2, value='Cancel'),
                dict(type='ack', id=3, value='C:/stations.txt'),
                dict(type='ack', id=4, value='')
            ])
            for function in (confirm, message, opened, saved):
                self.assertIs(function.call_args.kwargs['parent'], self.root)

    def test_database_grid_cell_editor_preserves_committed_snapshot(self):
        model = self.controls()[2]
        model.update(columns=['Id', 'Station', 'Platforms'], rows=[['1', 'Bath', '3'], ['2', 'Bristol', '10']],
                     selectedIndex=0, editableColumns=[1, 2], gridRevision=18)
        self.bridge.apply(self.snapshot, show=True)
        self.root.update()
        tree = self.widget(13)

        def click(row, column):
            x, y, width, height = tree.bbox(str(row), column)
            self.bridge.edit_grid_cell(13, SimpleNamespace(x=x + width // 2, y=y + height // 2))

        def controls():
            dialog = self.bridge.cell_editor[1]
            panel = dialog.winfo_children()[0]
            children = panel.winfo_children()
            return (next(child for child in children if isinstance(child, ttk.Combobox)),
                    next(child for child in children if isinstance(child, ttk.Entry) and not isinstance(child, ttk.Combobox)),
                    {child.cget('text'): child for child in children if isinstance(child, ttk.Button)})

        click(0, 'column0')
        self.assertIsNone(self.bridge.cell_editor)
        click(0, 'column1')
        choice, entry, buttons = controls()
        self.assertEqual(entry.get(), 'Bath')
        self.assertEqual(tuple(choice.cget('values')), ('Station', 'Platforms'))
        entry.delete(0, tk.END)
        entry.insert(0, 'Bath Spa')
        buttons['OK'].invoke()
        self.assertIsNone(self.bridge.cell_editor)
        self.assertEqual(tree.item('0', 'values'), ('1', 'Bath', '3'))
        self.assertEqual(self.messages, [
            dict(type='event', kind='CellEdit', elementId=13,
                 rowIndex=0, columnIndex=1, gridRevision=18, text='Bath Spa')])
        self.messages.clear()

        self.bridge.edit_grid_cell(13)  # F2 or Return on selected row
        choice, entry, buttons = controls()
        choice.current(1)
        choice.event_generate('<<ComboboxSelected>>')
        self.root.update()
        self.assertEqual(entry.get(), '3')
        entry.delete(0, tk.END)
        entry.insert(0, '4')
        model.update(rows=[['2', 'Bristol', '10']], gridRevision=19)
        self.apply()  # A refresh proceeds while the modeless editor is open.
        self.assertEqual(entry.get(), '4')
        buttons['OK'].invoke()
        self.assertEqual(self.messages, [
            dict(type='event', kind='CellEdit', elementId=13,
                 rowIndex=0, columnIndex=2, gridRevision=18, text='4')])
        self.assertEqual(tree.item('0', 'values'), ('2', 'Bristol', '10'))
        self.messages.clear()
        self.bridge.edit_grid_cell(13)
        choice, entry, buttons = controls()
        entry.delete(0, tk.END)
        entry.insert(0, 'discarded')
        buttons['Cancel'].invoke()
        self.assertIsNone(self.bridge.cell_editor)
        self.assertEqual(self.messages, [])
        self.assertEqual(tree.item('0', 'values'), ('2', 'Bristol', '10'))
        self.bridge.grid_record_action(13, 'RowInsert')
        self.bridge.grid_record_action(13, 'RowDelete')
        self.assertEqual(self.messages, [
            dict(type='event', kind='RowInsert', elementId=13, gridRevision=19),
            dict(type='event', kind='RowDelete', elementId=13, rowIndex=0, gridRevision=19)])
        self.assertEqual(tree.item('0', 'values'), ('2', 'Bristol', '10'))

    def responsive_bounds(self, idents, width, height):
        # Resize as a user does, without a new snapshot from the program.
        self.root.geometry(f'{width}x{height}')
        self.root.update()
        self.assertEqual((self.root.winfo_width(), self.root.winfo_height()), (width, height))
        return {ident: (frame.winfo_rootx() - self.root.winfo_rootx(), frame.winfo_rooty() - self.root.winfo_rooty(),
                        frame.winfo_width(), frame.winfo_height())
                for ident in idents for frame in [self.bridge.nodes[ident]['frame']]}

    def test_responsive_containers_resize_with_the_window(self):
        self.root.deiconify()
        library = (responsive.CAPTION, responsive.QUERY, responsive.GO, responsive.SHELVES,
                   responsive.BOOKS, responsive.REFRESH, responsive.STATUS)
        # Tk includes the spacing around each control in the proportions it keeps, then rounds to whole pixels.
        spacing = 24
        self.snapshot = responsive.library()
        self.apply()
        small = self.responsive_bounds(library, 700, 460)
        responsive.verify_library(small, self.responsive_bounds(library, 1000, 700), (300, 240), spacing)
        responsive.verify_fits(self.responsive_bounds(library, 460, 240), 460, 240)
        responsive.verify_library(small, self.responsive_bounds(library, 1000, 700), (300, 240), spacing)

        # Turning the property off and on again keeps the same native widgets.
        entry = self.widget(responsive.QUERY)
        for container in (self.snapshot['root'], *self.snapshot['root']['children'][0]['children'][:2],
                          self.snapshot['root']['children'][0]):
            container['responsiveLayout'] = False
        self.apply()
        self.assertEqual(self.bridge.nodes[1]['content'].grid_slaves(), [])
        self.snapshot = responsive.library(1000, 700)
        self.apply()
        self.assertIs(self.widget(responsive.QUERY), entry)
        responsive.verify_library(small, self.responsive_bounds(library, 1000, 700), (300, 240), spacing)

        form = (responsive.FORM_LABEL, responsive.FORM_ENTRY, responsive.FORM_BUTTON, responsive.FORM_TABLE)
        self.snapshot = responsive.form()
        self.apply()
        small = self.responsive_bounds(form, 700, 460)
        responsive.verify_form(small, self.responsive_bounds(form, 1000, 700), (300, 240))
        responsive.verify_fits(self.responsive_bounds(form, 420, 220), 420, 220)

    def test_wrapping_preserves_widgets_and_reports_client_size(self):
        self.snapshot = responsive.wrapping()
        self.bridge.apply(self.snapshot, show=True)
        self.root.update()
        self.assertFalse(any(message['kind'] == 'Resize' for message in self.messages))
        ids = (responsive.WRAP_ENTRY, responsive.WRAP_BUTTON, responsive.WRAP_LAST, responsive.WRAP_FOOTER)
        entry = self.widget(responsive.WRAP_ENTRY)
        entry.insert(0, 'unsent draft')
        wide = self.responsive_bounds(ids, 600, 350)
        self.messages.clear()
        narrow = self.responsive_bounds(ids, 400, 350)
        responsive.verify_wrapping(wide, narrow)
        self.assertIs(self.widget(responsive.WRAP_ENTRY), entry)
        self.assertEqual(entry.get(), 'unsent draft')
        self.assertEqual([item for item in self.messages if item['kind'] == 'Resize'],
                         [dict(type='event', kind='Resize', clientWidth=400, clientHeight=350)])
        self.assertEqual(self.responsive_bounds(ids, 600, 350), wide)

    def test_fixed_width_wrapping_uses_its_own_width_in_grid(self):
        self.snapshot = responsive.fixed_wrapping_grid()
        self.bridge.apply(self.snapshot, show=True)
        self.root.update()
        ids = (responsive.FIXED_ROW, responsive.FIXED_FIRST, responsive.FIXED_SECOND, responsive.FIXED_THIRD,
               responsive.FIXED_TABLE)
        responsive.verify_fixed_wrapping(self.responsive_bounds(ids, 600, 350))


if __name__ == '__main__':
    unittest.main()
