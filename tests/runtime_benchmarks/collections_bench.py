'''Collection cases for the cross-language runtime benchmark.'''


def array_fill_sum() -> int:
    size = 4096
    values = [0] * size
    for i in range(size):
        values[i] = i * 3 + 1
    for i in range(size):
        values[i] = values[i] + 2
    total = 0
    for i in range(size):
        total = total + values[i]
    return total


def list_append_lookup() -> int:
    size = 4096
    values = []
    for i in range(size):
        values.append(i * 3 + 1)
    for i in range(size):
        values[i] = values[i] + 2
    total = 0
    for i in range(size):
        total = total + values[i]
    return total


def dictionary_insert_lookup() -> int:
    size = 4096
    values = {}
    for i in range(size):
        values[i] = i * 3 + 1
    for i in range(size):
        values[i] = values[i] + 2
    total = 0
    for i in range(size):
        total = total + values[i]
    return total
