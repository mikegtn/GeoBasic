using System.Diagnostics;

namespace GeoBasic.Core;

/// <summary>Optional cross-platform adapter backed by a Python tkinter toolkit process.</summary>
internal sealed class TkUiBackend : PythonUiBackend
{
    private const string DependencyInstructions =
        "Install Python with tkinter or set GEOBASIC_PYTHON to its executable.";

    public TkUiBackend() : this(PythonExecutable(), BridgeScript) { }

    internal TkUiBackend(string executable, string bridge) : base("Tk", DependencyInstructions, executable, bridge) { }

    internal TkUiBackend(Func<ProcessStartInfo> createProcess) : base("Tk", DependencyInstructions, createProcess) { }

    // Tk must run on the process main thread. A blocking stdin reader only enqueues
    // commands; the Tk event loop applies them and writes acknowledgements and events.
    internal const string BridgeScript = """
        import json
        import math
        import os
        import queue
        import sys
        import threading

        import tkinter as tk
        from tkinter import filedialog, font, messagebox, ttk
        from UiBridgeCommon import (CanvasGesture, CanvasHover, ResponsivePlan, SMALLEST_GROWING_SIZE, WindowResize, assemble_secret,
                                    canvas_key_name, fixed_wrap_width, logical_point, secret_paste, token_matches, valid_secret)

        def emit(message):
            print(json.dumps(message, ensure_ascii=True), flush=True)

        class TkBridge:
            def __init__(self, root, output=emit):
                self.root = root
                self.style = ttk.Style(root)
                self.aqua = root.tk.call('tk', 'windowingsystem') == 'aqua'
                # The native ttk theme supplies colors and metrics for modern
                # controls; align classic Tk widgets with that same palette.
                line_height = font.nametofont('TkDefaultFont', root=root).metrics('linespace')
                row_height = self.style.lookup('Treeview', 'rowheight')
                if not row_height or root.winfo_pixels(row_height) < line_height + 4:
                    self.style.configure('Treeview', rowheight=line_height + 4)
                background = self.style.lookup('TFrame', 'background')
                if background:
                    root.configure(background=background)
                self.output = output
                self.nodes = {}
                self.selection_counters = {}
                self.root_id = None
                self.size = None
                self.resize = WindowResize(output)
                self.resize_pending = False
                self.menu = None
                self.menu_model = None
                self.cell_editor = None
                self.web_session = None
                self.updating = False
                self.closing = False
                self.poll_id = None
                self.commands = queue.Queue()
                root.withdraw()
                root.protocol('WM_DELETE_WINDOW', self.user_close)
                root.bind('<Configure>', self.window_configured, add='+')

            def window_configured(self, event):
                if event.widget is self.root and not self.closing and not self.resize_pending:
                    self.resize_pending = True
                    self.root.after_idle(self.report_resize)

            def report_resize(self):
                self.resize_pending = False
                if not self.closing and self.root.state() in ('normal', 'zoomed'):
                    self.resize.observe(self.root.winfo_width(), self.root.winfo_height())

            def event(self, kind, ident, **values):
                if not self.updating and not self.closing:
                    self.output(dict(type='event', kind=kind, elementId=ident, **values))

            def text_change(self, ident):
                if not self.updating and not self.closing and ident in self.nodes:
                    node = self.nodes[ident]
                    value = node['variable'].get()
                    node['pending'].append(value)
                    revision = node['grid_revision']
                    self.event('Change', ident, text=value, **({'gridRevision': revision} if revision else {}))

            def checkbox_change(self, ident):
                if not self.updating and not self.closing and ident in self.nodes:
                    node = self.nodes[ident]
                    value = bool(node['variable'].get())
                    node['pending'].append(value)
                    revision = node['grid_revision']
                    self.event('Change', ident, checked=value, **({'gridRevision': revision} if revision else {}))

            def selection_index(self, node):
                widget, kind = node['widget'], node['kind']
                if kind == 'ComboBox':
                    return widget.current()
                if kind == 'ListBox':
                    selected = widget.curselection()
                    return int(selected[0]) if selected else -1
                selected = widget.selection()
                return int(selected[0]) if selected else -1

            def selection_change(self, ident):
                if self.updating or self.closing or ident not in self.nodes:
                    return
                node = self.nodes[ident]
                index = self.selection_index(node)
                # Treeview may queue a virtual selection event even when its
                # selection was applied by the bridge itself.
                if index == node['native_selection']:
                    return
                node['native_selection'] = index
                if node['enabled']:
                    revision = self.selection_counters.get(ident, 0) + 1
                    self.selection_counters[ident] = revision
                    node['pending'].append((revision, index))
                    self.event('Change', ident, selectedIndex=index, selectionRevision=revision)
                else:
                    self.write_selection(node, node['model'])

            def create_node(self, control, parent):
                ident, kind = control['id'], control['kind']
                frame = ttk.Frame(parent)
                node = dict(frame=frame, widget=None, variable=None, content=None, parent=parent, kind=kind,
                            layout=None, pending=[], model=None, data=None, native_selection=-1,
                            acknowledged_revision=0, enabled=True, tracks=(0, 0),
                            editable_columns=(), grid_revision=0, request=(0, 0), struts=[],
                            wrap_plan=None, wrap_pending=False)
                self.nodes[ident] = node
                if kind in ('StackPanel', 'Panel', 'Grid'):
                    node['content'] = ttk.Frame(frame)
                    node['content'].grid(row=0, column=0, sticky='nsew')
                    node['content'].bind('<Configure>', lambda _: self.schedule_wrap(node), add='+')
                elif kind == 'Label':
                    node['widget'] = ttk.Label(frame)
                elif kind == 'Button':
                    node['widget'] = ttk.Button(frame, command=lambda: self.event('Click', ident))
                elif kind == 'TextBox':
                    node['variable'] = tk.StringVar(frame)
                    node['widget'] = ttk.Entry(frame, textvariable=node['variable'])
                    node['variable'].trace_add('write', lambda *_: self.text_change(ident))
                elif kind == 'CheckBox':
                    node['variable'] = tk.BooleanVar(frame)
                    node['widget'] = ttk.Checkbutton(frame, variable=node['variable'],
                                                     command=lambda: self.checkbox_change(ident))
                elif kind == 'ListBox':
                    options = dict(font='TkDefaultFont')
                    for attribute, color, state in (
                            ('background', 'fieldbackground', ()),
                            ('foreground', 'foreground', ()),
                            ('selectbackground', 'background', ('selected',)),
                            ('selectforeground', 'foreground', ('selected',))):
                        value = self.style.lookup('Treeview', color, state)
                        if value:
                            options[attribute] = value
                    node['widget'] = tk.Listbox(frame, selectmode='browse', exportselection=False, **options)
                    node['widget'].bind('<<ListboxSelect>>', lambda _: self.selection_change(ident))
                elif kind == 'ComboBox':
                    node['widget'] = ttk.Combobox(frame, state='readonly')
                    node['widget'].bind('<<ComboboxSelected>>', lambda _: self.selection_change(ident))
                elif kind == 'DataGrid':
                    node['widget'] = ttk.Treeview(frame, show='headings', selectmode='browse')
                    node['widget'].bind('<<TreeviewSelect>>', lambda _: self.selection_change(ident))
                    # The standard Treeview bindings need an explicit guard for
                    # disabled state to prevent keyboard and mouse interaction.
                    node['widget'].bind('<ButtonPress-1>', lambda _: 'break' if not node['enabled'] else None)
                    node['widget'].bind('<KeyPress>', lambda _: 'break' if not node['enabled'] else None)
                    node['widget'].bind('<Double-Button-1>', lambda event: self.edit_grid_cell(ident, event))
                    node['widget'].bind('<F2>', lambda event: self.edit_grid_cell(ident))
                    node['widget'].bind('<Return>', lambda event: self.edit_grid_cell(ident))
                    node['widget'].bind('<Insert>', lambda _: self.grid_record_action(ident, 'RowInsert'))
                    node['widget'].bind('<Delete>', lambda _: self.grid_record_action(ident, 'RowDelete'))
                elif kind == 'Canvas':
                    options = {}
                    background = self.style.lookup('TFrame', 'background')
                    if background:
                        options['background'] = background
                    node['widget'] = tk.Canvas(frame, highlightthickness=0, borderwidth=0, width=1, height=1,
                                               takefocus=0, **options)
                    node['image_item'] = node['widget'].create_image(0, 0, anchor='nw')
                    node.update(picture=None, scaled=None, rendered=None, canvas_rect=None,
                                canvas_size=(0, 0), browser=None, browser_host=None,
                                track_input=False, last_motion=None, tooltip_window=None,
                                gesture=CanvasGesture(lambda kind, **values: self.event(kind, ident, **values)))
                    node['hover'] = CanvasHover(
                        lambda kind, **values: self.event(kind, ident, **values),
                        self.root.after, self.root.after_cancel,
                        lambda x, y, text: self.canvas_tooltip(node, x, y, text),
                        lambda: self.hide_canvas_tooltip(node))
                    node['widget'].bind('<Configure>', lambda event: self.paint_canvas(node, event.width, event.height))
                    buttons = ('Left', 'Right', 'Middle') if self.aqua else ('Left', 'Middle', 'Right')
                    for number, button in enumerate(buttons, 1):
                        node['widget'].bind(f'<Button-{number}>',
                                            lambda event, button=button: self.canvas_click(ident, event, button))
                        node['widget'].bind(f'<Double-Button-{number}>',
                                            lambda event, button=button: self.canvas_click(ident, event, button, True))
                    node['widget'].bind('<Motion>', lambda event: self.canvas_move(ident, event))
                    node['widget'].bind('<Enter>', lambda event: self.canvas_move(ident, event))
                    node['widget'].bind('<Leave>', lambda _: self.canvas_leave(node))
                    node['widget'].bind('<Unmap>', lambda _: self.canvas_leave(node))
                    node['widget'].bind('<KeyPress>', lambda event: self.canvas_key(ident, event))
                    node['widget'].bind('<ButtonRelease-1>', lambda event: self.canvas_release(ident, event))
                    node['widget'].bind('<FocusOut>', lambda _: node['gesture'].cancel())
                    node['widget'].bind('<MouseWheel>', lambda event: self.canvas_scroll(ident, event))
                    # Tk 8.6 rejects bindings for buttons 6 and 7 and reports them as Shift with 4 and 5.
                    for number in (4, 5):
                        node['widget'].bind(f'<Button-{number}>',
                                            lambda event, number=number: self.canvas_scroll(ident, event, number))
                else:
                    raise ValueError('Unknown Tk control kind: ' + kind)
                if node['widget'] is not None:
                    node['widget'].grid(row=0, column=0, sticky='nsew')
                if kind in ('ListBox', 'DataGrid'):
                    vertical = ttk.Scrollbar(frame, orient='vertical', command=node['widget'].yview)
                    vertical.grid(row=0, column=1, sticky='ns')
                    horizontal = ttk.Scrollbar(frame, orient='horizontal', command=node['widget'].xview)
                    horizontal.grid(row=1, column=0, sticky='ew')
                    node['widget'].configure(yscrollcommand=vertical.set, xscrollcommand=horizontal.set)
                frame.columnconfigure(0, weight=1)
                frame.rowconfigure(0, weight=1)
                return node

            def canvas_modifiers(self, state):
                # Aqua maps Option to Mod2. X11 and Windows can report Alt as
                # Mod1, and Tk Win32 can also report it on its extended bit.
                alt_mask = 0x0010 if self.aqua else 0x20008
                return dict(shift=bool(state & 0x0001), control=bool(state & 0x0004), alt=bool(state & alt_mask))

            def canvas_position(self, node, event):
                point = logical_point(node['canvas_rect'], *node['canvas_size'], event.x, event.y)
                if point is not None:
                    return dict(x=point[0], y=point[1], canvasRevision=node['model'][0])
                return None

            def canvas_click(self, ident, event, button='Left', double=False):
                node = self.nodes.get(ident)
                if node is None or not node['enabled'] or (not node['track_input'] and button != 'Left'):
                    return
                node['hover'].clear()
                position = self.canvas_position(node, event)
                if node['track_input'] and button == 'Left':
                    if position is not None:
                        node['widget'].focus_set()
                    # Tk implicitly grabs the pointer through button release.
                    node['gesture'].begin(event.x, event.y, position, self.canvas_modifiers(event.state), double)
                    return
                if position is None:
                    return
                if not node['track_input']:
                    self.event('Click', ident, **position)
                    return
                node['widget'].focus_set()
                kind = 'DoubleClick' if double else button + 'Click'
                self.event(kind, ident, button=button, **position, **self.canvas_modifiers(event.state))

            def canvas_move(self, ident, event):
                node = self.nodes.get(ident)
                if node is None or not node['track_input'] or self.updating or self.closing:
                    return
                position = self.canvas_position(node, event)
                modifiers = self.canvas_modifiers(event.state)
                held = node['gesture'].pressed or bool(event.state & 0x0700)
                node['hover'].move(event.x, event.y, None if held else position, modifiers)
                if node['gesture'].move(event.x, event.y, position, modifiers):
                    node['last_motion'] = None
                    return
                if position is not None:
                    position.update(modifiers)
                if position != node['last_motion']:
                    node['last_motion'] = position
                    if position is not None:
                        self.event('PointerMove', ident, **position)

            def canvas_leave(self, node):
                node['hover'].clear()
                node['last_motion'] = None

            def canvas_release(self, ident, event):
                node = self.nodes.get(ident)
                if node is None or not node['track_input']:
                    return
                node['hover'].clear()
                position = self.canvas_position(node, event)
                node['gesture'].end(event.x, event.y, position, self.canvas_modifiers(event.state))

            def canvas_scroll(self, ident, event, number=None):
                node = self.nodes.get(ident)
                if node is None or not node['track_input']:
                    return
                node['hover'].clear()
                position = self.canvas_position(node, event)
                if position is None:
                    return
                modifiers = self.canvas_modifiers(event.state)
                if number is not None:
                    delta = 1.0 if number == 4 else -1.0
                else:
                    delta = event.delta / (1.0 if self.aqua else 120.0)
                # Tk marks horizontal scrolling with Shift and uses negative values for rightward movement.
                delta_x, delta_y = (-delta, 0.0) if modifiers['shift'] else (0.0, delta)
                if delta_x or delta_y:
                    self.event('Scroll', ident, deltaX=delta_x, deltaY=delta_y, **position, **modifiers)
                    return 'break'

            def canvas_key(self, ident, event):
                node = self.nodes.get(ident)
                if node is None or not node['track_input']:
                    return
                node['hover'].clear()
                key = canvas_key_name(event.keysym)
                if not key or key == 'Tab':
                    return
                text = event.char if event.char.isprintable() else ''
                self.event('KeyDown', ident, key=key, text=text, **self.canvas_modifiers(event.state))
                return 'break'

            def canvas_tooltip(self, node, x, y, text):
                widget = node['widget']
                tip = tk.Toplevel(widget)
                tip.withdraw()
                tip.overrideredirect(True)
                label = ttk.Label(tip, text=text, padding=5, relief='solid', wraplength=320)
                label.pack()
                tip.geometry(f'+{widget.winfo_rootx() + x + 12}+{widget.winfo_rooty() + y + 18}')
                tip.deiconify()
                node['tooltip_window'] = tip

            def hide_canvas_tooltip(self, node):
                tip = node['tooltip_window']
                if tip is not None:
                    node['tooltip_window'] = None
                    tip.destroy()

            def show_tooltip(self, request):
                node = self.nodes.get(request['elementId'])
                if node is not None and node['kind'] == 'Canvas':
                    node['hover'].tooltip(request['hoverId'], request['text'])

            def update_canvas(self, node, control):
                model = (control.get('canvasRevision', 0), control.get('canvasPng'),
                         control.get('canvasWidth', 0), control.get('canvasHeight', 0),
                         control.get('canvasWebUrl'), control.get('canvasWebHtml'))
                url, html = model[4:]
                web = url is not None or html is not None
                width = control['width'] or model[2] or 1
                height = control['height'] or model[3] or 1
                widget = node['widget']
                track_input = bool(control.get('trackInput') and node['enabled'] and model[1] and not web)
                if node['track_input'] != track_input:
                    node['hover'].clear()
                    node['gesture'].cancel()
                    node.update(track_input=track_input, last_motion=None)
                    widget.configure(takefocus=int(track_input))
                if node['model'] != model:
                    node['hover'].clear()
                if web:
                    if node['browser'] is None:
                        try:
                            from tkwry import WebSession, WebView
                        except ImportError as error:
                            raise RuntimeError('Tk canvas web pages require the optional tkwry native web client (0.1.9 or later).') from error
                        host = tk.Frame(node['frame'], width=width, height=height, borderwidth=0)
                        try:
                            if self.web_session is None:
                                if sys.platform == 'win32':
                                    directory = os.path.join(os.environ['LOCALAPPDATA'], 'GeoBasic', 'TkWebView2')
                                elif sys.platform == 'darwin':
                                    directory = os.path.expanduser('~/Library/Application Support/GeoBasic/TkWebView')
                                else:
                                    directory = os.path.join(os.environ.get('XDG_DATA_HOME') or
                                                             os.path.expanduser('~/.local/share'), 'geobasic', 'tk-webview')
                                os.makedirs(directory, exist_ok=True)
                                self.web_session = WebSession(data_directory=directory)
                            def failed(error):
                                if not self.closing:
                                    self.output(dict(type='error', message='Tk native web client failed to initialise: ' + str(error)))
                            node['browser'] = WebView(host, url=url, html=html, focused=False,
                                                      session=self.web_session, on_creation_failed=failed)
                        except Exception:
                            host.destroy()
                            raise
                        node['browser_host'] = host
                        widget.grid_remove()
                        host.grid(row=0, column=0, sticky='nsew')
                    elif node['model'] != model:
                        if url is not None:
                            node['browser'].load_url(url)
                        else:
                            node['browser'].load_html(html)
                    node['browser_host'].configure(width=width, height=height)
                    if sys.platform == 'win32':
                        # Native child windows inherit the enabled state of
                        # their Win32 parent even though Tk frames lack State.
                        import ctypes
                        ctypes.windll.user32.EnableWindow(ctypes.c_void_p(node['browser_host'].winfo_id()),
                                                         int(node['enabled']))
                    node['canvas_rect'] = None
                    node['picture'] = node['scaled'] = None
                    node['model'] = model
                    return
                self.release_browser(node)
                if node['model'] != model:
                    node['model'] = model
                    node['canvas_size'] = model[2:4]
                    node['picture'] = tk.PhotoImage(master=node['widget'], data=model[1]) if model[1] else None
                    node['rendered'] = None
                    node['scaled'] = None
                if int(widget.cget('width')) != width or int(widget.cget('height')) != height:
                    widget.configure(width=width, height=height)
                self.paint_canvas(node, widget.winfo_width(), widget.winfo_height())

            def release_browser(self, node):
                if node.get('browser') is not None:
                    node['browser'].destroy()
                    node['browser_host'].destroy()
                    node['browser'] = node['browser_host'] = None
                    node['widget'].grid()

            def paint_canvas(self, node, area_width, area_height):
                widget, picture = node['widget'], node['picture']
                area = (max(1, area_width), max(1, area_height))
                if node['rendered'] == area:
                    return
                node['hover'].clear()
                node['rendered'] = area
                if picture is None:
                    widget.itemconfigure(node['image_item'], image='')
                    node['canvas_rect'] = None
                    node['scaled'] = None
                    return
                width, height = picture.width(), picture.height()
                # Tk's native photo operations support integral zoom/subsample
                # factors. Choose the closest ratio that fits both dimensions;
                # no third-party Python image dependency is required.
                denominator = max(1, math.ceil(width / area[0]), math.ceil(height / area[1]))
                best_zoom, best_sample = 1, denominator
                for sample in range(1, max(33, denominator + 1)):
                    sampled_width = (width + sample - 1) // sample
                    sampled_height = (height + sample - 1) // sample
                    zoom = min(area[0] // sampled_width, area[1] // sampled_height)
                    if zoom > 0 and zoom * best_sample > best_zoom * sample:
                        best_zoom, best_sample = zoom, sample
                if best_zoom == best_sample == 1:
                    scaled = picture
                else:
                    scaled = tk.PhotoImage(master=widget)
                    widget.tk.call(str(scaled), 'copy', str(picture), '-zoom', best_zoom, best_zoom,
                                   '-subsample', best_sample, best_sample)
                node['scaled'] = scaled
                left, top = (area[0] - scaled.width()) // 2, (area[1] - scaled.height()) // 2
                node['canvas_rect'] = (left, top, scaled.width(), scaled.height())
                widget.coords(node['image_item'], left, top)
                widget.itemconfigure(node['image_item'], image=str(scaled))

            def set_input(self, node, value):
                # Each event is applied by the BASIC program thread on delivery. A refresh
                # of an older model must not erase newer edits already entered in the UI.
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
                if node['variable'].get() != value:
                    node['variable'].set(value)

            def write_selection(self, node, index):
                widget, kind = node['widget'], node['kind']
                if kind == 'ListBox':
                    widget.configure(state='normal')
                    widget.selection_clear(0, tk.END)
                    if index >= 0:
                        widget.selection_set(index)
                        widget.activate(index)
                        widget.see(index)
                    widget.configure(state='normal' if node['enabled'] else 'disabled')
                elif kind == 'ComboBox':
                    if index >= 0:
                        widget.current(index)
                    else:
                        widget.set('')
                else:
                    if index >= 0:
                        ident = str(index)
                        widget.selection_set(ident)
                        widget.focus(ident)
                        widget.see(ident)
                    else:
                        widget.selection_remove(widget.selection())
                # A cleared readonly Combobox displays an empty string. Tk
                # current() reports a matching empty item as selected, although
                # the user has not selected that item. Preserve the distinction.
                node['native_selection'] = index if kind == 'ComboBox' else self.selection_index(node)

            def update_choices(self, node, control):
                widget, kind = node['widget'], node['kind']
                if kind == 'DataGrid':
                    columns = tuple(control.get('columns') or ())
                    rows = tuple(tuple(row) for row in (control.get('rows') or ()))
                    data = (columns, rows)
                    count = len(rows)
                    node['editable_columns'] = tuple(column for column in (control.get('editableColumns') or ())
                                                     if 0 <= column < len(columns))
                    node['record_actions'] = control.get('editableColumns') is not None
                    node['grid_revision'] = control.get('gridRevision', 0)
                else:
                    data = tuple(control.get('items') or ())
                    count = len(data)
                index = control.get('selectedIndex', -1)
                if index < 0 or index >= count:
                    index = -1
                revision = control.get('selectionRevision', 0)
                ident = control['id']
                self.selection_counters[ident] = max(self.selection_counters.get(ident, 0), revision)
                acknowledged = revision > node['acknowledged_revision']
                node['acknowledged_revision'] = max(node['acknowledged_revision'], revision)
                if data != node['data']:
                    # A changed data source invalidates queued selection
                    # acknowledgements for the previous set of rows.
                    node['data'] = data
                    node['pending'].clear()
                    if kind == 'ListBox':
                        widget.configure(state='normal')
                        widget.delete(0, tk.END)
                        if data:
                            widget.insert(tk.END, *data)
                    elif kind == 'ComboBox':
                        widget.configure(values=data)
                    else:
                        widget.delete(*widget.get_children())
                        column_ids = tuple('column' + str(i) for i in range(len(columns)))
                        widget.configure(columns=column_ids)
                        for column, title in zip(column_ids, columns):
                            widget.heading(column, text=title)
                            widget.column(column, minwidth=40, width=120, stretch=True)
                        for row_index, row in enumerate(rows):
                            widget.insert('', tk.END, iid=str(row_index), values=row)
                    node['model'] = index
                    self.write_selection(node, index)
                elif acknowledged:
                    # A delivered event may be rejected or normalised by the
                    # model's setter. A revision acknowledges it even when the
                    # selected index in the model did not change.
                    node['pending'][:] = [pending for pending in node['pending'] if pending[0] > revision]
                    node['model'] = index
                    if not node['pending']:
                        current = node['native_selection'] if kind == 'ComboBox' else self.selection_index(node)
                        if current != index:
                            self.write_selection(node, index)
                elif index != node['model']:
                    node['model'] = index
                    if 'selectionRevision' not in control:
                        # Older snapshot producers acknowledge by value.
                        try:
                            acknowledgement = next(i for i, pending in enumerate(node['pending'])
                                                   if pending[1] == index)
                            del node['pending'][:acknowledgement + 1]
                            if node['pending']:
                                return
                        except StopIteration:
                            node['pending'].clear()
                    else:
                        # An external model assignment supersedes pending user
                        # edits if the snapshot did not acknowledge an event.
                        node['pending'].clear()
                    current = node['native_selection'] if kind == 'ComboBox' else self.selection_index(node)
                    if current != index:
                        self.write_selection(node, index)

            def grid_record_action(self, ident, action):
                node = self.nodes.get(ident)
                if node is None or not node['enabled'] or not node.get('record_actions') or self.cell_editor is not None:
                    return
                if action == 'RowInsert':
                    self.event(action, ident, gridRevision=node['grid_revision'])
                    return 'break'
                row = self.selection_index(node)
                if row >= 0:
                    self.event(action, ident, rowIndex=row, gridRevision=node['grid_revision'])
                    return 'break'

            def edit_grid_cell(self, ident, event=None):
                node = self.nodes.get(ident)
                if node is None or not node['enabled'] or not node['editable_columns']:
                    return
                widget = node['widget']
                editable = node['editable_columns']
                if event is None:
                    row = self.selection_index(node)
                    column = editable[0]
                else:
                    if widget.identify_region(event.x, event.y) != 'cell':
                        return
                    item = widget.identify_row(event.y)
                    hit_column = widget.identify_column(event.x)
                    if not item or not hit_column:
                        return
                    row, column = int(item), int(hit_column[1:]) - 1
                headings, rows = node['data']
                if row < 0 or row >= len(rows) or column not in editable:
                    return
                # Keep the snapshot that the user actually edited. Background
                # refreshes keep rendering committed rows and may advance its revision.
                self.close_cell_editor()
                revision = node['grid_revision']
                values = rows[row]
                dialog = tk.Toplevel(self.root)
                dialog.title('Edit data grid cell')
                dialog.transient(self.root)
                panel = ttk.Frame(dialog, padding=12)
                panel.grid(sticky='nsew')
                dialog.columnconfigure(0, weight=1)
                panel.columnconfigure(1, weight=1)
                ttk.Label(panel, text='Column').grid(row=0, column=0, sticky='w', padx=(0, 8), pady=4)
                choice = ttk.Combobox(panel, values=[headings[i] for i in editable], state='readonly')
                choice.grid(row=0, column=1, columnspan=2, sticky='ew', pady=4)
                choice.current(editable.index(column))
                ttk.Label(panel, text='Value').grid(row=1, column=0, sticky='w', padx=(0, 8), pady=4)
                entry = ttk.Entry(panel, width=42)
                entry.grid(row=1, column=1, columnspan=2, sticky='ew', pady=4)
                self.cell_editor = (ident, dialog)

                def load_value(*unused):
                    target = editable[choice.current()]
                    entry.delete(0, tk.END)
                    entry.insert(0, values[target])
                    entry.selection_range(0, tk.END)

                def save(*unused):
                    target, value = editable[choice.current()], entry.get()
                    self.close_cell_editor()
                    self.event('CellEdit', ident, rowIndex=row, columnIndex=target,
                               text=value, gridRevision=revision)

                choice.bind('<<ComboboxSelected>>', load_value)
                ttk.Button(panel, text='OK', command=save).grid(row=2, column=1, sticky='e', pady=(8, 0))
                ttk.Button(panel, text='Cancel', command=self.close_cell_editor).grid(row=2, column=2, sticky='e', pady=(8, 0))
                dialog.bind('<Return>', save)
                dialog.bind('<Escape>', lambda _: self.close_cell_editor())
                dialog.protocol('WM_DELETE_WINDOW', self.close_cell_editor)
                load_value()
                entry.focus_set()
                return 'break'

            def close_cell_editor(self):
                if self.cell_editor is not None:
                    ident, dialog = self.cell_editor
                    self.cell_editor = None
                    dialog.destroy()

            def request_size(self, node, width, height):
                # Empty frames beside the widget ask for its starting size. Unlike
                # a minimum size, a request lets the widget become smaller.
                if node['request'] == (width, height):
                    return
                node['request'] = (width, height)
                if not node['struts']:
                    node['struts'] = [ttk.Frame(node['frame']) for _ in range(2)]
                    node['struts'][0].grid(row=2, column=0, columnspan=2, sticky='w')
                    node['struts'][1].grid(row=0, column=2, rowspan=2, sticky='n')
                node['struts'][0].configure(width=width)
                node['struts'][1].configure(height=height)

            def arrange(self, node, control, children):
                content = node['content']
                spacing = control.get('spacing', 6)
                orientation = control['orientation']
                visible = [child for child in children if child['visible']]
                positions = tuple((child['id'], child.get('row', 0), child.get('column', 0),
                                   child.get('rowSpan', 1), child.get('columnSpan', 1)) for child in visible)
                responsive = bool(control.get('responsiveLayout'))
                wrapping = control.get('wrap', False) and orientation == 'Horizontal'
                if wrapping:
                    node['wrap_plan'] = ResponsivePlan(control)
                    self.schedule_wrap(node)
                elif node['wrap_plan'] is not None:
                    node['wrap_plan'] = None
                    content.configure(width=0, height=0)
                sizing = responsive and (tuple((child.get('grow', 0), child.get('verticalFit'), fixed_wrap_width(child))
                                                 for child in visible),
                                         tuple(control.get('columnWeights') or ()), tuple(control.get('rowWeights') or ()))
                layout = (orientation, spacing, positions, sizing, wrapping)
                if node['layout'] == layout:
                    return
                for packed in content.pack_slaves():
                    packed.pack_forget()
                for gridded in content.grid_slaves():
                    gridded.grid_forget()
                for placed in content.place_slaves():
                    placed.place_forget()
                padding = (spacing // 2, spacing - spacing // 2)
                old_rows, old_columns = node['tracks']
                for row in range(old_rows):
                    content.rowconfigure(row, weight=0, uniform='', minsize=0)
                for column in range(old_columns):
                    content.columnconfigure(column, weight=0, uniform='', minsize=0)
                node['tracks'] = (0, 0)
                node['layout'] = layout
                if wrapping:
                    return
                if responsive:
                    self.arrange_responsive(node, positions, *sizing, padding, orientation)
                elif node['kind'] == 'Grid':
                    rows = max((row + row_span for _, row, _, row_span, _ in positions), default=0)
                    columns = max((column + column_span for _, _, column, _, column_span in positions), default=0)
                    for row in range(rows):
                        content.rowconfigure(row, weight=1)
                    for column in range(columns):
                        content.columnconfigure(column, weight=1)
                    node['tracks'] = (rows, columns)
                    for ident, row, column, row_span, column_span in positions:
                        self.nodes[ident]['frame'].grid(row=row, column=column, rowspan=row_span,
                            columnspan=column_span, sticky='nsew', padx=padding, pady=padding)
                else:
                    side = 'top' if orientation == 'Vertical' else 'left'
                    fill = 'x' if side == 'top' else 'y'
                    for child in visible:
                        self.nodes[child['id']]['frame'].pack(side=side, anchor='nw', fill=fill,
                                                               padx=padding, pady=padding)

            def schedule_wrap(self, node):
                if node['wrap_plan'] is not None and not node['wrap_pending'] and not self.closing:
                    node['wrap_pending'] = True
                    self.root.after_idle(lambda: self.arrange_wrapped(node))

            def arrange_wrapped(self, node):
                node['wrap_pending'] = False
                plan, content = node['wrap_plan'], node['content']
                if self.closing or plan is None or not content.winfo_exists():
                    return
                children = [self.nodes[child['id']] for child in plan.children]
                measure = self.wrap_measure(node)
                width = max(1, content.winfo_width())
                natural = plan.extent(1, measure, width)[1]
                if int(content.cget('height')) != max(1, natural):
                    content.configure(height=max(1, natural))
                for index, x, y, child_width, child_height in plan.place(width, max(natural, content.winfo_height()), measure):
                    frame = children[index]['frame']
                    if child_width and child_height:
                        frame.place(x=x, y=y, width=child_width, height=child_height)
                    else:
                        frame.place_forget()

            def wrap_measure(self, node):
                def measure(index, axis, width):
                    child = self.nodes[node['wrap_plan'].children[index]['id']]
                    if axis and width is not None and child['wrap_plan'] is not None:
                        return child['wrap_plan'].extent(1, self.wrap_measure(child), width)
                    frame = child['frame']
                    extent = frame.winfo_reqheight() if axis else frame.winfo_reqwidth()
                    return extent, extent
                return measure

            def arrange_responsive(self, node, positions, sizing, columns, rows, padding, orientation):
                # Tk's grid geometry manager also arranges stacks here, as a
                # single row or column. Members of one uniform group keep sizes
                # proportional to their weights as the window grows or shrinks.
                content = node['content']
                if node['kind'] != 'Grid':
                    lengths = tuple(grow for grow, _, _ in sizing)
                    vertical = orientation == 'Vertical'
                    rows, columns = (lengths, (1,)) if vertical else ((1,), lengths)
                    positions = tuple((position[0], index if vertical else 0, 0 if vertical else index, 1, 1)
                                      for index, position in enumerate(positions))
                for configure, weights in ((content.rowconfigure, rows), (content.columnconfigure, columns)):
                    for track, weight in enumerate(weights):
                        configure(track, weight=weight, uniform='grow' if weight else '',
                                  minsize=min(weight, SMALLEST_GROWING_SIZE))
                node['tracks'] = (len(rows), len(columns))
                sticky = {'Center': 'ew', 'Top': 'new'}
                for (ident, row, column, row_span, column_span), (_, fit, fixed_width) in zip(positions, sizing):
                    anchor = sticky.get(fit, 'nsew')
                    if fixed_width:
                        anchor = anchor.replace('e', '')
                    self.nodes[ident]['frame'].grid(row=row, column=column, rowspan=row_span, columnspan=column_span,
                                                    sticky=anchor, padx=padding, pady=padding)

            def reconcile(self, control, parent, enabled, seen):
                ident, kind = control['id'], control['kind']
                seen.add(ident)
                node = self.nodes.get(ident)
                if node is not None and (node['kind'] != kind or node['parent'] is not parent):
                    self.destroy_node(ident)
                    node = None
                if node is None:
                    node = self.create_node(control, parent)

                frame, widget = node['frame'], node['widget']
                enabled = enabled and control['enabled']
                node['enabled'] = enabled
                width, height = control['width'], control['height']
                # Do not clip a toolkit widget below its natural dimensions.
                flexible = bool(control.get('flexible'))
                frame.columnconfigure(0, minsize=0 if flexible else width)
                frame.rowconfigure(0, minsize=0 if flexible else height)
                self.request_size(node, width if flexible else 0, height if flexible else 0)
                if widget is not None:
                    if kind in ('TextBox', 'CheckBox') and node['grid_revision'] != control.get('gridRevision', 0):
                        node['grid_revision'] = control.get('gridRevision', 0)
                        node['pending'].clear()
                        node['model'] = None
                    if kind in ('ListBox', 'ComboBox', 'DataGrid'):
                        self.update_choices(node, control)
                    if kind == 'DataGrid' and self.cell_editor is not None and self.cell_editor[0] == ident and (
                            not enabled or not control['visible'] or not node['editable_columns']):
                        self.close_cell_editor()
                    if kind in ('ListBox', 'Canvas'):
                        widget.configure(state='normal' if enabled else 'disabled')
                    elif kind == 'ComboBox':
                        widget.configure(state='readonly' if enabled else 'disabled')
                    else:
                        widget.state(['!disabled'] if enabled else ['disabled'])
                    if kind in ('Label', 'Button', 'CheckBox') and widget.cget('text') != control['text']:
                        widget.configure(text=control['text'])
                    if kind == 'TextBox':
                        self.set_input(node, control['text'])
                    elif kind == 'CheckBox':
                        self.set_input(node, control['checked'])
                    elif kind == 'Canvas':
                        self.update_canvas(node, control)
                else:
                    content = node['content']
                    children = [child for child in control['children'] if child['kind'] != 'MenuBar']
                    for child in children:
                        self.reconcile(child, content, enabled, seen)
                    self.arrange(node, control, children)
                return node

            def fill_menu(self, menu, control, enabled):
                for child in control['children']:
                    if not child['visible']:
                        continue
                    kind, ident = child['kind'], child['id']
                    active = enabled and child['enabled']
                    state = 'normal' if active else 'disabled'
                    if kind == 'Menu':
                        submenu = tk.Menu(menu, tearoff=False)
                        self.fill_menu(submenu, child, active)
                        menu.add_cascade(label=child['text'], menu=submenu, state=state)
                    elif kind == 'MenuItem':
                        menu.add_command(label=child['text'], state=state,
                                         command=lambda ident=ident: self.event('Click', ident))
                    elif kind == 'Separator':
                        menu.add_separator()

            def update_menu(self, control):
                bar = next((child for child in control['children'] if child['kind'] == 'MenuBar'), None)
                if bar is not None and (not bar['visible'] or not control['visible']):
                    bar = None
                enabled = control['enabled']
                model = (bar, enabled)
                if model == self.menu_model:
                    return
                previous = self.menu
                self.menu = None
                if bar is not None:
                    self.menu = tk.Menu(self.root, tearoff=False)
                    self.fill_menu(self.menu, bar, enabled and bar['enabled'])
                self.root.configure(menu=self.menu if self.menu is not None else '')
                if previous is not None:
                    previous.destroy()
                # Keep an immutable copy because callers may update the same
                # snapshot dictionary in an embedding host or test.
                self.menu_model = (json.loads(json.dumps(bar)), enabled)

            def destroy_node(self, ident):
                if self.cell_editor is not None and self.cell_editor[0] == ident:
                    self.close_cell_editor()
                node = self.nodes.pop(ident, None)
                if node is None:
                    return
                if node['kind'] == 'Canvas':
                    node['hover'].clear()
                self.release_browser(node)
                frame = node['frame']
                for child_id, child in list(self.nodes.items()):
                    if child['parent'] is node['content']:
                        self.destroy_node(child_id)
                frame.destroy()

            def apply(self, snapshot, show=False):
                self.updating = True
                try:
                    self.resize.enabled = snapshot.get('trackResize', False)
                    self.root.title(snapshot['title'])
                    size = (snapshot['width'], snapshot['height'])
                    if size != self.size:
                        self.root.geometry(f'{size[0]}x{size[1]}')
                        self.size = size
                    control = snapshot['root']
                    self.update_menu(control)
                    if self.root_id is not None and self.root_id != control['id']:
                        self.destroy_node(self.root_id)
                    self.root_id = control['id']
                    seen = set()
                    node = self.reconcile(control, self.root, True, seen)
                    for ident in list(self.nodes):
                        if ident not in seen:
                            self.destroy_node(ident)
                    if control['visible']:
                        if not node['frame'].winfo_manager():
                            node['frame'].pack(fill='both', expand=True, padx=8, pady=8)
                    else:
                        node['frame'].pack_forget()
                    if show:
                        self.root.deiconify()
                finally:
                    self.updating = False

            def show_dialog(self, dialog):
                kind, title = dialog['kind'], dialog['title']
                message = dialog.get('message') or ''
                if kind == 'Message':
                    messagebox.showinfo(title, message, parent=self.root)
                    return 'OK'
                if kind == 'Confirm':
                    answer = messagebox.askyesnocancel(title, message, parent=self.root)
                    return 'Cancel' if answer is None else 'Yes' if answer else 'No'
                if kind in ('OpenFile', 'SaveFile'):
                    options = dict(title=title, parent=self.root)
                    if message:
                        if os.path.isdir(message):
                            options['initialdir'] = message
                        else:
                            directory, name = os.path.split(message)
                            if directory:
                                options['initialdir'] = directory
                            if name:
                                options['initialfile'] = name
                    chooser = filedialog.askopenfilename if kind == 'OpenFile' else filedialog.asksaveasfilename
                    return chooser(**options) or ''
                raise ValueError('Unknown dialog kind: ' + kind)

            def show_secret(self, request):
                tokens = request.get('tokens') or []
                individual = request.get('individualCells', False)
                dialog = tk.Toplevel(self.root)
                dialog.title(request['title'])
                dialog.transient(self.root)
                dialog.resizable(False, False)
                panel = ttk.Frame(dialog, padding=12)
                panel.pack(fill='both', expand=True)
                ttk.Label(panel, text=request.get('message') or '', wraplength=480).pack(anchor='w', pady=(0, 8))
                fields = ttk.Frame(panel)
                fields.pack(anchor='w', fill='x')
                entries, variables = [], []
                editable = [token for token in tokens if token['kind'] != 'Literal']
                conceal = '\u2022' if request.get('conceal', True) else ''
                setting = False
                result = None

                def advance(index):
                    if setting:
                        return
                    value = variables[index].get()
                    if index < len(editable) and token_matches(editable[index], value) and index + 1 < len(entries):
                        entries[index + 1].focus_set()
                        entries[index + 1].selection_range(0, 'end')

                def paste(index):
                    nonlocal setting
                    try:
                        pasted = dialog.clipboard_get()
                    except tk.TclError:
                        return 'break'
                    values = secret_paste(tokens, pasted)
                    start = 0
                    if values is None:
                        start = index
                        values = list(pasted)
                        remaining = editable[index:]
                        if len(values) > len(remaining) or not all(token_matches(token, char)
                                                                  for token, char in zip(remaining, values)):
                            return 'break'
                    setting = True
                    try:
                        for target, value in enumerate(values, start):
                            variables[target].set(value)
                    finally:
                        setting = False
                    if entries:
                        entries[min(start + len(values), len(entries) - 1)].focus_set()
                    return 'break'

                if individual:
                    for column, token in enumerate(tokens):
                        if token['kind'] == 'Literal':
                            ttk.Label(fields, text=token['literal']).grid(row=0, column=column, padx=2)
                            continue
                        index = len(entries)
                        variable = tk.StringVar(dialog)
                        check_length = (dialog.register(lambda value: len(value) <= 1), '%P')
                        entry = ttk.Entry(fields, width=3, justify='center', show=conceal, textvariable=variable,
                                          validate='key', validatecommand=check_length)
                        entry.grid(row=0, column=column, padx=2)
                        entry.bind('<<Paste>>', lambda _, index=index: paste(index))
                        entry.bind('<BackSpace>', lambda _, index=index:
                                   entries[index - 1].focus_set() if index and not variables[index].get() else None)
                        variables.append(variable)
                        entries.append(entry)
                        variable.trace_add('write', lambda *_, index=index: advance(index))
                else:
                    variable = tk.StringVar(dialog)
                    entry = ttk.Entry(fields, width=42, textvariable=variable, show=conceal)
                    entry.pack(fill='x', expand=True)
                    entries.append(entry)
                    variables.append(variable)

                warning = ttk.Label(panel, text='')
                warning.pack(anchor='w', pady=(6, 4))
                if tokens and not individual:
                    mask = {'Digit': '#', 'Letter': '@', 'Alphanumeric': '?', 'Any': '*'}
                    ttk.Label(panel, text='Format: ' + ''.join(token.get('literal') or mask[token['kind']]
                                                               for token in tokens), wraplength=480).pack(anchor='w')

                def submit(_=None):
                    nonlocal result
                    values = [variable.get() for variable in variables]
                    value = assemble_secret(tokens, values) if individual else values[0]
                    if not valid_secret(tokens, value):
                        warning.configure(text='Enter a value matching the requested format.')
                        return 'break'
                    result = value
                    dialog.destroy()
                    return 'break'

                def cancel(_=None):
                    dialog.destroy()
                    return 'break'

                buttons = ttk.Frame(panel)
                buttons.pack(anchor='e', pady=(4, 0))
                ttk.Button(buttons, text='Cancel', command=cancel).pack(side='right', padx=(6, 0))
                ttk.Button(buttons, text='OK', command=submit).pack(side='right')
                dialog.bind('<Return>', submit)
                dialog.bind('<Escape>', cancel)
                dialog.protocol('WM_DELETE_WINDOW', cancel)
                dialog.wait_visibility()
                dialog.grab_set()
                if entries:
                    entries[0].focus_set()
                dialog.wait_window()
                return result

            def user_close(self):
                if not self.closing:
                    self.output(dict(type='event', kind='Close'))
                    self.close()

            def close(self):
                if not self.closing:
                    self.closing = True
                    if self.poll_id is not None:
                        self.root.after_cancel(self.poll_id)
                        self.poll_id = None
                    for node in self.nodes.values():
                        if node['kind'] == 'Canvas':
                            node['hover'].clear()
                        self.release_browser(node)
                    if self.web_session is not None:
                        self.web_session.close()
                        self.web_session = None
                    self.root.destroy()

            def read_commands(self):
                try:
                    for line in sys.stdin:
                        self.commands.put(json.loads(line))
                finally:
                    self.commands.put(None)

            def poll(self):
                self.poll_id = None
                # Use a bounded poll so command bursts do not starve actual UI events.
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
                            self.show_tooltip(message['tooltip'])
                        elif command == 'dialog':
                            value = self.show_dialog(message['dialog'])
                            self.output(dict(type='ack', id=message['id'], value=value))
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
                            raise ValueError('Unknown Tk bridge command')
                        self.output(dict(type='ack', id=message['id']))
                    except Exception as error:
                        self.output(dict(type='error', id=message['id'], message=str(error)))
                if not self.closing:
                    self.poll_id = self.root.after(15, self.poll)

        def main():
            try:
                root = tk.Tk()
                bridge = TkBridge(root)
                threading.Thread(target=bridge.read_commands, daemon=True).start()
                bridge.poll_id = root.after(0, bridge.poll)
                root.mainloop()
            except Exception as error:
                emit(dict(type='error', message=str(error)))

        if __name__ == '__main__':
            main()
        """;
}
