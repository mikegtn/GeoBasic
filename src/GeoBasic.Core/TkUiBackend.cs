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
        import queue
        import sys
        import threading

        import tkinter as tk
        from tkinter import ttk

        def emit(message):
            print(json.dumps(message, ensure_ascii=True), flush=True)

        class TkBridge:
            def __init__(self, root, output=emit):
                self.root = root
                self.output = output
                self.nodes = {}
                self.root_id = None
                self.size = None
                self.updating = False
                self.closing = False
                self.commands = queue.Queue()
                root.withdraw()
                root.protocol('WM_DELETE_WINDOW', self.user_close)

            def event(self, kind, ident, **values):
                if not self.updating and not self.closing:
                    self.output(dict(type='event', kind=kind, elementId=ident, **values))

            def text_change(self, ident):
                if not self.updating and not self.closing and ident in self.nodes:
                    node = self.nodes[ident]
                    value = node['variable'].get()
                    node['pending'].append(value)
                    self.event('Change', ident, text=value)

            def checkbox_change(self, ident):
                if not self.updating and not self.closing and ident in self.nodes:
                    node = self.nodes[ident]
                    value = bool(node['variable'].get())
                    node['pending'].append(value)
                    self.event('Change', ident, checked=value)

            def create_node(self, control, parent):
                ident, kind = control['id'], control['kind']
                frame = ttk.Frame(parent)
                node = dict(frame=frame, widget=None, variable=None, content=None, parent=parent, kind=kind,
                            layout=None, pending=[], model=None)
                self.nodes[ident] = node
                if kind in ('StackPanel', 'Panel'):
                    node['content'] = ttk.Frame(frame)
                    node['content'].grid(row=0, column=0, sticky='nsew')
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
                else:
                    raise ValueError('Unknown Tk control kind: ' + kind)
                if node['widget'] is not None:
                    node['widget'].grid(row=0, column=0, sticky='nsew')
                frame.columnconfigure(0, weight=1)
                frame.rowconfigure(0, weight=1)
                return node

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
                width, height = control['width'], control['height']
                # Do not clip a toolkit widget below its natural dimensions.
                frame.columnconfigure(0, minsize=width)
                frame.rowconfigure(0, minsize=height)
                if widget is not None:
                    widget.state(['!disabled'] if enabled else ['disabled'])
                    if kind in ('Label', 'Button', 'CheckBox') and widget.cget('text') != control['text']:
                        widget.configure(text=control['text'])
                    if kind == 'TextBox':
                        self.set_input(node, control['text'])
                    elif kind == 'CheckBox':
                        self.set_input(node, control['checked'])
                else:
                    content = node['content']
                    children = control['children']
                    for child in children:
                        self.reconcile(child, content, enabled, seen)
                    layout = (control['orientation'], tuple(child['id'] for child in children if child['visible']))
                    if node['layout'] != layout:
                        for packed in content.pack_slaves():
                            packed.pack_forget()
                        side = 'top' if control['orientation'] == 'Vertical' else 'left'
                        fill = 'x' if side == 'top' else 'y'
                        for child in children:
                            if child['visible']:
                                self.nodes[child['id']]['frame'].pack(side=side, anchor='nw', fill=fill, padx=3, pady=3)
                        node['layout'] = layout
                return node

            def destroy_node(self, ident):
                node = self.nodes.pop(ident, None)
                if node is None:
                    return
                frame = node['frame']
                for child_id, child in list(self.nodes.items()):
                    if child['parent'] is node['content']:
                        self.destroy_node(child_id)
                frame.destroy()

            def apply(self, snapshot, show=False):
                self.updating = True
                try:
                    self.root.title(snapshot['title'])
                    size = (snapshot['width'], snapshot['height'])
                    if size != self.size:
                        self.root.geometry(f'{size[0]}x{size[1]}')
                        self.size = size
                    control = snapshot['root']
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

            def user_close(self):
                if not self.closing:
                    self.output(dict(type='event', kind='Close'))
                    self.close()

            def close(self):
                if not self.closing:
                    self.closing = True
                    self.root.destroy()

            def read_commands(self):
                try:
                    for line in sys.stdin:
                        self.commands.put(json.loads(line))
                finally:
                    self.commands.put(None)

            def poll(self):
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
                    self.root.after(15, self.poll)

        def main():
            try:
                root = tk.Tk()
                bridge = TkBridge(root)
                threading.Thread(target=bridge.read_commands, daemon=True).start()
                root.after(0, bridge.poll)
                root.mainloop()
            except Exception as error:
                emit(dict(type='error', message=str(error)))

        if __name__ == '__main__':
            main()
        """;
}
