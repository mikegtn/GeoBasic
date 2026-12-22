"""Object construction and virtual dispatch workloads shared with GeoBasic and C#."""


class CounterItem:
    def __init__(self, identifier):
        self.identifier = identifier
        self.value = identifier * 3

    def add(self, delta):
        self.value += delta

    def score(self, weight):
        return self.identifier * weight + self.value


def object_allocate():
    items = [None] * 800
    for i in range(len(items)):
        items[i] = CounterItem(i)

    checksum = 0
    for i in range(len(items)):
        item = items[i]
        item.add(i % 7)
        item.value += 1
        checksum = checksum + item.score(2) + item.value
    return checksum


class DispatchBase:
    def __init__(self, initial_value):
        self.initial_value = initial_value
        self.adjustment = initial_value % 7

    def compute(self, value):
        return self.initial_value + value + self.adjustment


class DispatchA(DispatchBase):
    def __init__(self, initial_value):
        super().__init__(initial_value)

    def compute(self, value):
        return self.initial_value + value * 2 + self.adjustment


class DispatchB(DispatchBase):
    def __init__(self, initial_value):
        super().__init__(initial_value)

    def compute(self, value):
        return self.initial_value * 2 + value + self.adjustment


def virtual_dispatch():
    items = [None] * 96
    for i in range(len(items)):
        if i % 2 == 0:
            items[i] = DispatchA(i + 5)
        else:
            items[i] = DispatchB(i + 5)

    checksum = 0
    for round_index in range(40):
        for i in range(len(items)):
            item = items[i]
            item.adjustment = (item.adjustment + round_index) % 17
            checksum += item.compute((i + round_index) % 19)
    return checksum
