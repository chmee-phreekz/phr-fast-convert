"""Builds the ONNX models in src/PhrFastConvert.Core/Models from the official Real-ESRGAN weights.

  pip install numpy onnx
  python tools/build_realesrgan_onnx.py <folder with the .pth file> src/PhrFastConvert.Core/Models

realesr-general-wdn-x4v3.pth comes from
https://github.com/xinntao/Real-ESRGAN/releases/tag/v0.2.5.0 (BSD-3-Clause). It is the variant
that keeps noise: denoising is a separate step that always runs first, on the original picture.

Differences to the original network, none of which change the picture:
- uint8 RGB frames (N, H, W, 3) go in and come out, so conversion happens on the GPU.
- x2 is the 4x result averaged over 2x2 pixels. The average is folded into the last
  convolution, so the 4x picture never has to be held in memory.
- Weights are stored as 16-bit floats.
- The "-16bit" models take and return uint16 instead, for 10-bit video.

All networks share their weights except for the last layer. These are in realesr-general-weights.onnx,
the other files hold the rest. Appending one file to the other gives the complete model, because
that is how Protocol Buffers merge messages.
"""
import pickle
import sys
import zipfile
from collections import OrderedDict
from pathlib import Path

import numpy as np
import onnx
from onnx import TensorProto as T, helper as h, numpy_helper as nh


def load(path):
    """Reads a PyTorch checkpoint without PyTorch and without running code from it."""
    z = zipfile.ZipFile(path)
    pkl = next(n for n in z.namelist() if n.endswith("data.pkl"))
    root = pkl[: -len("data.pkl")]

    def rebuild(storage, offset, size, *_):
        return storage[offset : offset + int(np.prod(size))].reshape(size).copy()

    allowed = {"_rebuild_tensor_v2": rebuild, "OrderedDict": OrderedDict, "FloatStorage": np.float32}

    class Reader(pickle.Unpickler):
        def find_class(self, module, name):
            if name not in allowed:
                raise pickle.UnpicklingError(f"{module}.{name} is not allowed")
            return allowed[name]

        def persistent_load(self, pid):
            return np.frombuffer(z.read(f"{root}data/{pid[2]}"), pid[1])

    return Reader(z.open(pkl)).load()["params"]


def build(weights, scale, deep, folder):
    layers = sorted({int(k.split(".")[1]) for k in weights})
    last = layers[-1]
    params = {k: v.astype(np.float32) for k, v in weights.items()}
    if scale == 2:
        # channel c*16 + 4*y + x is the pixel (y, x) of a 4x4 block
        for name in (f"body.{last}.weight", f"body.{last}.bias"):
            v = params[name]
            rest = v.shape[1:]
            v = v.reshape(3, 2, 2, 2, 2, *rest).mean(axis=(2, 4))
            params[name] = v.reshape(12, *rest)

    f16 = lambda a: np.asarray(a, np.float16)
    # 65535 does not fit into a 16-bit float, so these two steps use 32 bits.
    outer, kind, white = (T.FLOAT, T.UINT16, np.float32(65535)) if deep else (T.FLOAT16, T.UINT8, f16(255))
    init = [nh.from_array(white, "white"), nh.from_array(f16(0), "zero"), nh.from_array(f16(1), "one"),
            nh.from_array(np.asarray(0.5, white.dtype), "half"), nh.from_array(np.array([1, 1, scale, scale], np.float32), "scales")]
    nodes = [
        h.make_node("Cast", ["input"], ["in_f"], to=outer),
        h.make_node("Div", ["in_f", "white"], ["in_n"]),
        h.make_node("Cast", ["in_n"], ["in_h"], to=T.FLOAT16),
        h.make_node("Transpose", ["in_h"], ["x"], perm=[0, 3, 1, 2]),
    ]
    cur = "x"
    for i in layers:
        w = params[f"body.{i}.weight"]
        name = f"t{i}"
        if w.ndim == 4:
            init += [nh.from_array(f16(w), f"w{i}"), nh.from_array(f16(params[f"body.{i}.bias"]), f"b{i}")]
            nodes.append(h.make_node("Conv", [cur, f"w{i}", f"b{i}"], [name], pads=[1] * 4, kernel_shape=[3, 3]))
        else:
            init.append(nh.from_array(f16(w.reshape(-1, 1, 1)), f"p{i}"))
            nodes.append(h.make_node("PRelu", [cur, f"p{i}"], [name]))
        cur = name
    nodes += [
        h.make_node("DepthToSpace", [cur], ["detail"], blocksize=scale, mode="CRD"),
        h.make_node("Resize", ["x", "", "scales"], ["base"], mode="nearest",
                    coordinate_transformation_mode="asymmetric", nearest_mode="floor"),
        h.make_node("Add", ["detail", "base"], ["sum"]),
        h.make_node("Clip", ["sum", "zero", "one"], ["clipped"]),
        h.make_node("Cast", ["clipped"], ["out_f"], to=outer),
        h.make_node("Mul", ["out_f", "white"], ["out_n"]),
        h.make_node("Add", ["out_n", "half"], ["rounded"]),
        h.make_node("Transpose", ["rounded"], ["out_t"], perm=[0, 2, 3, 1]),
        h.make_node("Cast", ["out_t"], ["output"], to=kind),
    ]
    graph = h.make_graph(
        nodes, "realesr-general-x4v3",
        [h.make_tensor_value_info("input", kind, [1, "height", "width", 3])],
        [h.make_tensor_value_info("output", kind, [1, "out_height", "out_width", 3])], init)
    model = h.make_model(graph, opset_imports=[h.make_opsetid("", 17)], ir_version=8)
    onnx.checker.check_model(model)

    own = {f"w{last}", f"b{last}"} | {i.name for i in init if i.name[0] not in "wbp" or i.name == "white"}
    shared = onnx.ModelProto()
    shared.graph.initializer.extend(i for i in init if i.name not in own)
    rest = onnx.ModelProto()
    rest.CopyFrom(model)
    del rest.graph.initializer[:]
    rest.graph.initializer.extend(i for i in init if i.name in own)
    onnx.save(shared, folder / "realesr-general-weights.onnx")
    onnx.save(rest, folder / f"realesr-general-x{scale}{'-16bit' if deep else ''}.onnx")


if __name__ == "__main__":
    src, dst = map(Path, sys.argv[1:3])
    weights = load(src / "realesr-general-wdn-x4v3.pth")
    for scale in (2, 4):
        for deep in (False, True):
            build(weights, scale, deep, dst)
