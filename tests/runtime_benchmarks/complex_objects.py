"""Complex instance routines with nested loops and virtual calls."""


class AccumulatorBase:
    def __init__(self, seed):
        self.seed = seed
        self.value = seed % 7

    def adjust(self, input):
        return (self.seed + input + self.value) % 97

    def process(self, batch):
        checksum = 0
        for step_index in range(16):
            if (step_index + batch) % 2 == 0:
                self.value = (self.value + 3 + step_index) % 251
            else:
                self.value = (self.value + batch + 1) % 251
            adjusted = self.adjust((step_index + batch) % 19)
            self.value = (self.value + adjusted) % 251
            checksum = checksum + adjusted + self.value
        return checksum


class AccumulatorA(AccumulatorBase):
    def adjust(self, input):
        return (self.seed * 2 + input + self.value) % 97


class AccumulatorB(AccumulatorBase):
    def adjust(self, input):
        return (self.seed + input * 2 + self.value) % 97


def complex_object_routine():
    items = [None] * 64
    for i in range(len(items)):
        if i % 2 == 0:
            items[i] = AccumulatorA(i + 5)
        else:
            items[i] = AccumulatorB(i + 5)

    checksum = 0
    for round_index in range(8):
        for i in range(len(items)):
            checksum = checksum + items[i].process((i + round_index) % 17)
    return checksum
