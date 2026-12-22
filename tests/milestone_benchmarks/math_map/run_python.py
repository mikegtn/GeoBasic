"""Matched primitive statistics and locally rasterised geographic points.

Pillow provides the Python drawing surface; the C# and GeoBasic versions use
SkiaSharp. The checks cover opaque interior/background pixels common to both.
"""

import json
import math
import statistics
import sys
import time


def math_work(values):
    # Python integers accumulate exactly, like GeoBasic and C# Int128.
    return int(sum(values) / len(values)) + int(statistics.median(values))


def map_work(points, image, draw):
    radius = 6378137
    period = 2 * math.pi * radius
    scale = period / 256 / 1024
    period_pixels = period / scale
    max_latitude = 85.0511287798066
    width, height = 320, 240
    point_radius, margin = 5, 10
    degrees = math.pi / 180
    with image.new("RGBA", (width, height), "white") as bitmap:
        canvas = draw.Draw(bitmap)
        for longitude, latitude in points:
            if not (math.isfinite(longitude) and -180 <= longitude <= 180
                    and math.isfinite(latitude) and -90 <= latitude <= 90):
                raise ValueError("Invalid geographic coordinates")
            projected_x = radius * longitude * degrees
            projected_y = radius * math.asinh(math.tan(max(-max_latitude, min(max_latitude, latitude)) * degrees))
            projected_x += round(-projected_x / period) * period
            x = width / 2 + projected_x / scale
            y = height / 2 - projected_y / scale
            if y < -margin or y > height + margin:
                continue
            first = math.ceil((-margin - x) / period_pixels)
            last = math.floor((width + margin - x) / period_pixels)
            for copy in range(first, last + 1):
                centre = x + copy * period_pixels
                canvas.ellipse((centre - point_radius, y - point_radius,
                                centre + point_radius, y + point_radius), fill="red")
        return int(bitmap.getpixel((160, 120)) == (255, 0, 0, 255)
                   and bitmap.getpixel((0, 0)) == (255, 255, 255, 255))


def main():
    case, fixture, warmups, repetitions = sys.argv[1:]
    warmups, repetitions = int(warmups), int(repetitions)
    if case == "math_numeric_list":
        values = list(range(100001, 0, -1))
        work = lambda: math_work(values)
        expected = 100002
    elif case == "map_offscreen_points":
        from PIL import Image, ImageDraw
        with open(fixture, encoding="utf-8") as source:
            points = [tuple(feature["geometry"]["coordinates"]) for feature in json.load(source)["features"]]
        work = lambda: map_work(points, Image, ImageDraw)
        expected = 1
    else:
        raise ValueError(f"Unknown benchmark {case}")
    for _ in range(warmups):
        if work() != expected:
            raise RuntimeError("Incorrect warmup result")
    started = time.perf_counter()
    checksum = sum(work() for _ in range(repetitions))
    elapsed = time.perf_counter() - started
    print(checksum)
    print(elapsed * 1000 / repetitions)


if __name__ == "__main__":
    main()
