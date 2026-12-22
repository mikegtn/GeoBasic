"""Toolkit-independent helpers used by GeoBasic's three Python UI adapters."""

import unicodedata


def token_matches(token, char):
    if len(char) != 1:
        return False
    kind = token['kind']
    digit = '0' <= char <= '9'
    letter = 'A' <= char <= 'Z' or 'a' <= char <= 'z'
    if kind == 'Digit':
        return digit
    if kind == 'Letter':
        return letter
    if kind == 'Alphanumeric':
        return digit or letter
    if kind == 'Any':
        return ord(char) <= 0xffff and unicodedata.category(char) not in ('Cc', 'Cs')
    if kind == 'Literal':
        return char == token.get('literal')
    return False


def valid_secret(tokens, value):
    if tokens:
        return len(value) == len(tokens) and all(token_matches(token, char)
                                                for token, char in zip(tokens, value))
    try:
        return len(value.encode('utf-16-le')) <= 8192 and all(
            unicodedata.category(char) != 'Cc' for char in value)
    except UnicodeError:
        return False


def assemble_secret(tokens, values):
    """Insert mask literals alongside the editable cells, preserving exact text."""
    next_value = iter(values).__next__
    return ''.join(token['literal'] if token['kind'] == 'Literal' else next_value()
                   for token in tokens)


def secret_paste(tokens, value):
    """Accept a full masked value or a compact string of editable cells."""
    editable = [token for token in tokens if token['kind'] != 'Literal']
    if valid_secret(tokens, value):
        return [char for token, char in zip(tokens, value) if token['kind'] != 'Literal']
    if len(value) == len(editable) and all(token_matches(token, char)
                                         for token, char in zip(editable, value)):
        return list(value)
    return None


def fit_image(width, height, area_width, area_height):
    """Centred integer-pixel aspect fit, used for rendering and logical hit testing."""
    if min(width, height, area_width, area_height) <= 0:
        return None
    if area_width * height <= area_height * width:
        fitted_width = area_width
        fitted_height = max(1, round(height * area_width / width))
    else:
        fitted_height = area_height
        fitted_width = max(1, round(width * area_height / height))
    return ((area_width - fitted_width) // 2, (area_height - fitted_height) // 2,
            fitted_width, fitted_height)


def logical_point(rect, width, height, x, y):
    if rect is None:
        return None
    left, top, drawn_width, drawn_height = rect
    if not (left <= x < left + drawn_width and top <= y < top + drawn_height):
        return None
    return (min(width - 1, int((x - left) * width / drawn_width)),
            min(height - 1, int((y - top) * height / drawn_height)))
