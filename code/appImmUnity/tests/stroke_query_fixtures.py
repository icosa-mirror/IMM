"""Write two deterministic, spatially shuffled paint layers via the real exporter."""
from pathlib import Path
import ctypes as c
import math
import os
import sys

from exporter_benchmark import Exporter, Point, Transform


def generate(exporter, directory, count):
    seq = exporter.create_sequence(1, 0, 0., 0., 0., 30, 0, 0, 0, 0)
    tr = Transform(0, 0, 0, 0, 0, 0, 1, 1)
    layer = exporter.create_paint_layer(seq, None, b"Paint", 1, 1., c.byref(tr), c.byref(tr), 0, 0, 0)
    drawing = exporter.create_drawing(layer)
    assert exporter.drawing_init(drawing, count, 0)
    for i in range(count):
        element = exporter.drawing_get_element(drawing, i)
        assert exporter.element_init(element, 32, 1 + i % 4, 1)
        cell = i * 7919 % count
        x, y = cell % 100 * .025, cell // 100 * .025
        points = (Point * 32)(*(
            Point(x + j * .002, y + math.sin(j / 6) * .01, math.sin(x + y) * .025,
                  0, 0, 1, 0, 1, 0, .5, .3, .9, 1, .003, j * .002, j / 31)
            for j in range(32)))
        assert exporter.element_set_points(element, 0, points, 32)
        exporter.compute_element_bounds(element)
    exporter.compute_drawing_bounds(drawing)
    exporter.paint_add_frame(layer, exporter.get_drawing_index(drawing))
    exporter.destroy_drawing(drawing)
    path = directory / f"{count}.imm"
    assert exporter.export_to_file(seq, str(path).encode(), 96000, 0)


if __name__ == "__main__":
    folder = Path(sys.argv[1]).resolve()
    with os.add_dll_directory(str(folder)):
        api = Exporter(c.CDLL(str(folder / "ImmUnityPlugin.dll")))
        for size in (1000, 10000):
            generate(api, folder, size)
