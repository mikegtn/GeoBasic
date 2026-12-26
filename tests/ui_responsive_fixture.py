"""A resolved responsive window and the behaviour every Python UI adapter must give it.

UiResponsiveTests.cs checks the same window's sizing rules in the shared model.
"""


def element(ident, kind, **properties):
    return dict(dict(id=ident, kind=kind, name='control' + str(ident), text='', enabled=True, visible=True,
                     checked=False, orientation='Vertical', width=0, height=0, children=[], row=0, column=0,
                     rowSpan=1, columnSpan=1, spacing=10, items=None, columns=None, rows=None, selectedIndex=-1,
                     responsive=False, responsiveLayout=False, flexible=False, grow=0, verticalFit=None,
                     columnWeights=None, rowWeights=None), **properties)


CAPTION, QUERY, GO, SHELVES, BOOKS, REFRESH, STATUS = 11, 12, 13, 21, 22, 23, 30
FORM_LABEL, FORM_ENTRY, FORM_BUTTON, FORM_TABLE = 41, 42, 43, 44
WRAP_ENTRY, WRAP_BUTTON, WRAP_LAST, WRAP_FOOTER = 71, 72, 73, 74
FIXED_ROW, FIXED_FIRST, FIXED_SECOND, FIXED_THIRD, FIXED_TABLE = 81, 82, 83, 84, 85


def container(ident, kind, children, **properties):
    return element(ident, kind, responsive=True, responsiveLayout=True, flexible=True, children=children, **properties)


def library(width=700, height=460):
    """A search row above a list and a table which divide the remaining space 1:3."""
    held = dict(flexible=True, verticalFit='Fill')
    search = container(10, 'StackPanel', [
        element(CAPTION, 'Label', text='Find', width=60, **held),
        element(QUERY, 'TextBox', grow=160, **held),
        element(GO, 'Button', text='Search', width=110, **held),
    ], orientation='Horizontal', verticalFit='Fill')
    content = container(20, 'StackPanel', [
        element(SHELVES, 'ListBox', items=['Railways', 'Folklore'], width=100, grow=100, **held),
        element(BOOKS, 'DataGrid', columns=['Title', 'Author'], rows=[['Rings of Saturn', 'Sebald']],
                width=300, height=200, grow=300, **held),
        element(REFRESH, 'Button', text='Refresh', width=110, flexible=True, verticalFit='Top'),
    ], orientation='Horizontal', verticalFit='Fill', grow=200)
    page = container(2, 'StackPanel', [search, content, element(STATUS, 'Label', text='Ready', **held)],
                     verticalFit='Fill', grow=300)
    return dict(title='Responsive', width=width, height=height, root=container(1, 'StackPanel', [page]))


def form(width=700, height=460):
    """A Grid whose text column and table row grow, while single-line controls keep their height."""
    cell = dict(flexible=True)
    grid = container(40, 'Grid', [
        element(FORM_LABEL, 'Label', text='Name', width=80, verticalFit='Center', **cell),
        element(FORM_ENTRY, 'TextBox', column=1, verticalFit='Center', **cell),
        element(FORM_BUTTON, 'Button', text='Find', row=1, verticalFit='Top', **cell),
        element(FORM_TABLE, 'DataGrid', columns=['Title'], rows=[['Austerlitz']], row=1, column=1, verticalFit='Fill', **cell),
    ], columnWeights=[0, 160], rowWeights=[0, 180], verticalFit='Fill', grow=180)
    return dict(title='Responsive form', width=width, height=height, root=container(1, 'StackPanel', [grid]))


def wrapping(width=600, height=350):
    row = container(2, 'StackPanel', [
        element(WRAP_ENTRY, 'TextBox', width=150, flexible=True),
        element(WRAP_BUTTON, 'Button', width=150, text='Second', flexible=True),
        element(WRAP_LAST, 'Button', width=150, text='Third', flexible=True),
    ], orientation='Horizontal', wrap=True, heightDependsOnWidth=True)
    root = container(1, 'StackPanel', [row, element(WRAP_FOOTER, 'Label', text='After row')],
                     heightDependsOnWidth=True)
    return dict(title='Wrapping', width=width, height=height, root=root, trackResize=True)


def verify_wrapping(wide, narrow):
    assert wide[WRAP_ENTRY][1] == wide[WRAP_LAST][1], f'Unnecessary row break: {wide}'
    assert narrow[WRAP_ENTRY][1] == narrow[WRAP_BUTTON][1], f'Leading children wrapped: {narrow}'
    assert narrow[WRAP_LAST][0] == narrow[WRAP_ENTRY][0] and narrow[WRAP_LAST][1] > narrow[WRAP_ENTRY][1], narrow
    assert narrow[WRAP_FOOTER][1] > wide[WRAP_FOOTER][1], f'Later sibling did not move: {wide}, {narrow}'


def fixed_wrapping_grid(width=600, height=350):
    row = element(FIXED_ROW, 'StackPanel', orientation='Horizontal', width=250,
                  responsiveLayout=True, heightDependsOnWidth=True, wrap=True, verticalFit='Fill',
                  children=[element(ident, 'Button', width=100, height=25, text=str(index))
                            for index, ident in enumerate((FIXED_FIRST, FIXED_SECOND, FIXED_THIRD), 1)])
    table = element(FIXED_TABLE, 'DataGrid', row=1, height=80, columns=['Name'], rows=[['Bath']],
                    flexible=True, verticalFit='Fill')
    grid = container(1, 'Grid', [row, table], heightDependsOnWidth=True,
                     columnWeights=[320], rowWeights=[0, 80])
    return dict(title='Fixed wrapping row', width=width, height=height, root=grid)


def verify_fixed_wrapping(bounds):
    row = bounds[FIXED_ROW]
    first, second, third = (bounds[ident] for ident in (FIXED_FIRST, FIXED_SECOND, FIXED_THIRD))
    assert row[2] == 250, f'Fixed wrapping stack filled its Grid cell: {bounds}'
    assert first[1] == second[1] and third[1] >= first[1] + first[3] and third[0] == first[0], bounds
    assert third[3] > 1 and bounds[FIXED_TABLE][1] >= third[1] + third[3], bounds


def close(actual, expected, tolerance, message):
    assert abs(actual - expected) <= tolerance, f'{message}: expected {expected}, got {actual}'


def verify_library(small, large, growth, proportion_tolerance=6):
    """Compare {ident: (x, y, width, height)} before and after growing the window by (across, down)."""
    across, down = growth
    for ident in (CAPTION, GO, REFRESH):
        close(large[ident][2], small[ident][2], 1, f'control {ident} changed width')
        close(large[ident][3], small[ident][3], 1, f'control {ident} changed height')
    close(large[QUERY][2] - small[QUERY][2], across, 2, 'text box growth')
    close(large[QUERY][3], small[QUERY][3], 1, 'text box height')
    for bounds in (small, large):
        close(bounds[BOOKS][2], bounds[SHELVES][2] * 3, proportion_tolerance, 'list and table proportions')
        close(bounds[SHELVES][3], bounds[BOOKS][3], 2, 'list and table heights')
        close(bounds[GO][0] + bounds[GO][2], bounds[REFRESH][0] + bounds[REFRESH][2], 2, 'right edges')
        close(bounds[REFRESH][1], bounds[BOOKS][1], 2, 'button beside the table is not at the top')
    close(large[BOOKS][3] - small[BOOKS][3], down, 2, 'table growth')
    close(large[STATUS][1] - small[STATUS][1], down, 2, 'status movement')


def verify_form(small, large, growth):
    across, down = growth
    close(large[FORM_LABEL][2], small[FORM_LABEL][2], 1, 'label column width')
    close(large[FORM_ENTRY][2] - small[FORM_ENTRY][2], across, 2, 'entry growth')
    close(large[FORM_ENTRY][3], small[FORM_ENTRY][3], 1, 'entry height')
    close(large[FORM_BUTTON][3], small[FORM_BUTTON][3], 1, 'button height')
    close(large[FORM_TABLE][3] - small[FORM_TABLE][3], down, 2, 'table growth')
    middle = [bounds[1] + bounds[3] / 2 for bounds in (small[FORM_LABEL], small[FORM_ENTRY])]
    close(middle[0], middle[1], 2, 'label and entry alignment')


def verify_fits(bounds, width, height):
    for ident, (x, y, own_width, own_height) in bounds.items():
        assert own_width > 1 and own_height > 1, f'control {ident} vanished: {own_width}x{own_height}'
        assert x >= 0 and y >= 0 and x + own_width <= width and y + own_height <= height, (
            f'control {ident} at {x},{y} sized {own_width}x{own_height} leaves a {width}x{height} window')
