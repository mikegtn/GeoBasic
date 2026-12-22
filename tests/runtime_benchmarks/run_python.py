import importlib
import sys
from time import perf_counter

MODULES = {
    "integer_arithmetic": "arithmetic",
    "string_operations": "strings",
    "string_split_join": "strings",
    "array_fill_sum": "collections_bench",
    "list_append_lookup": "collections_bench",
    "dictionary_insert_lookup": "collections_bench",
    "object_allocate": "objects",
    "virtual_dispatch": "objects",
    "complex_object_routine": "complex_objects",
}


def main():
    name, warmups, repetitions = sys.argv[1:]
    work = getattr(importlib.import_module(MODULES[name]), name)
    warmups, repetitions = int(warmups), int(repetitions)
    for _ in range(warmups):
        work()
    checksum = 0
    started = perf_counter()
    for _ in range(repetitions):
        checksum += work()
    elapsed = perf_counter() - started
    print(checksum)
    print(elapsed * 1000 / repetitions)


if __name__ == "__main__":
    main()
