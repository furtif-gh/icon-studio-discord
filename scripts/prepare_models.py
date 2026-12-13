#!/usr/bin/env python3
"""
Prépare les deux modèles d'IA d'Icon Studio dans le dossier « models/ ».

1. Détourage : « Silueta » (U²-Net allégé, 43 Mo, licence Apache-2.0), publié par le projet rembg.
   Téléchargé puis vérifié par empreinte (la même que celle utilisée par rembg).
2. Amélioration : « Real-ESRGAN general x4v3 » (licence BSD-3), publié au format PyTorch (.pth).
   Il est converti en ONNX SANS installer PyTorch :
     - le fichier .pth est lu avec un « dépickleur » restreint (aucun code ne peut s'exécuter) ;
     - le graphe ONNX est construit couche par couche ;
     - le résultat est comparé à une implémentation de référence en NumPy (écart maximal contrôlé).

Utilisation :  python scripts/prepare_models.py
Dépendances :  pip install numpy onnx onnxruntime
"""
from __future__ import annotations

import collections
import hashlib
import io
import pickle
import sys
import urllib.request
import zipfile
from pathlib import Path

import numpy as np
import onnx
from onnx import TensorProto, helper, numpy_helper

ROOT = Path(__file__).resolve().parent.parent
MODELS = ROOT / "models"
CACHE = ROOT / ".model-cache"

SEGMENTATION_URL = "https://github.com/danielgatis/rembg/releases/download/v0.0.0/silueta.onnx"
SEGMENTATION_MD5 = "55e59e0d8062d2f5d013f4725ee84782"  # empreinte publiée par rembg (sessions/silueta.py)

UPSCALE_URL = "https://github.com/xinntao/Real-ESRGAN/releases/download/v0.2.5.0/realesr-general-x4v3.pth"


def download(url: str, target: Path) -> bytes:
    if target.exists():
        return target.read_bytes()
    print(f"Téléchargement : {url}")
    request = urllib.request.Request(url, headers={"User-Agent": "icon-studio-build"})
    with urllib.request.urlopen(request, timeout=120) as response:
        data = response.read()
    target.parent.mkdir(parents=True, exist_ok=True)
    tmp = target.with_suffix(target.suffix + ".part")
    tmp.write_bytes(data)
    tmp.replace(target)
    return data


def write_atomic(path: Path, data: bytes) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp = path.with_suffix(path.suffix + ".tmp")
    tmp.write_bytes(data)
    tmp.replace(path)


# --------------------------------------------------------------------------- lecture .pth sûre

def load_pth(data: bytes) -> dict:
    """Lit un fichier PyTorch (format zip) en tableaux NumPy, sans PyTorch et sans exécuter de code."""
    archive = zipfile.ZipFile(io.BytesIO(data))
    pkl_name = next(n for n in archive.namelist() if n.endswith("/data.pkl") or n == "data.pkl")
    prefix = pkl_name[: -len("data.pkl")]
    dtypes = {
        "FloatStorage": np.float32, "HalfStorage": np.float16, "DoubleStorage": np.float64,
        "LongStorage": np.int64, "IntStorage": np.int32, "ByteStorage": np.uint8,
    }

    def rebuild_tensor(storage, offset, size, stride, *_args):
        if len(size) == 0:
            return storage[offset].copy()
        item = storage.itemsize
        view = np.lib.stride_tricks.as_strided(storage[offset:], shape=tuple(size),
                                               strides=tuple(s * item for s in stride))
        return np.array(view, copy=True)

    class SafeUnpickler(pickle.Unpickler):
        def find_class(self, module, name):  # liste blanche stricte
            if module == "collections" and name == "OrderedDict":
                return collections.OrderedDict
            if module == "torch._utils" and name == "_rebuild_tensor_v2":
                return rebuild_tensor
            if module == "torch._utils" and name == "_rebuild_parameter":
                return lambda tensor, *_a: tensor
            if module == "torch" and name in dtypes:
                return name
            raise pickle.UnpicklingError(f"Contenu non autorisé dans le modèle : {module}.{name}")

        def persistent_load(self, pid):
            kind, storage_type, key, _location, _numel = pid
            if kind != "storage":
                raise pickle.UnpicklingError("Format de stockage inattendu")
            dtype = dtypes[storage_type if isinstance(storage_type, str) else str(storage_type)]
            return np.frombuffer(archive.read(f"{prefix}data/{key}"), dtype=dtype)

    obj = SafeUnpickler(io.BytesIO(archive.read(pkl_name))).load()
    for key in ("params_ema", "params"):
        if isinstance(obj, dict) and key in obj:
            return obj[key]
    return obj


# --------------------------------------------------------------------------- architecture SRVGGNetCompact

def layers_from_state(state: dict) -> list[tuple[str, np.ndarray, np.ndarray | None]]:
    """Liste ordonnée des couches : ('conv', poids, biais) ou ('prelu', pente, None)."""
    indices = sorted({int(k.split(".")[1]) for k in state if k.startswith("body.")})
    layers = []
    for i in indices:
        weight = np.asarray(state[f"body.{i}.weight"], dtype=np.float32)
        if weight.ndim == 4:
            layers.append(("conv", weight, np.asarray(state[f"body.{i}.bias"], dtype=np.float32)))
        elif weight.ndim == 1:
            layers.append(("prelu", weight, None))
        else:
            raise ValueError(f"Couche inattendue body.{i}")
    if layers[-1][0] != "conv" or layers[-1][1].shape[0] != 3 * 16:
        raise ValueError("Ce n'est pas un modèle Real-ESRGAN compact ×4.")
    return layers


def build_onnx(layers) -> onnx.ModelProto:
    nodes, inits = [], []
    current = "input"
    for idx, (kind, w, b) in enumerate(layers):
        out = f"x{idx}"
        if kind == "conv":
            inits += [numpy_helper.from_array(w, f"w{idx}"), numpy_helper.from_array(b, f"b{idx}")]
            nodes.append(helper.make_node("Conv", [current, f"w{idx}", f"b{idx}"], [out],
                                          kernel_shape=[3, 3], pads=[1, 1, 1, 1]))
        else:
            inits.append(numpy_helper.from_array(w.reshape(-1, 1, 1), f"s{idx}"))
            nodes.append(helper.make_node("PRelu", [current, f"s{idx}"], [out]))
        current = out
    nodes.append(helper.make_node("DepthToSpace", [current], ["shuffled"], blocksize=4, mode="CRD"))
    inits.append(numpy_helper.from_array(np.array([1, 1, 4, 4], dtype=np.float32), "scales"))
    nodes.append(helper.make_node("Resize", ["input", "", "scales"], ["base"], mode="nearest",
                                  coordinate_transformation_mode="asymmetric", nearest_mode="floor"))
    nodes.append(helper.make_node("Add", ["shuffled", "base"], ["output"]))
    graph = helper.make_graph(
        nodes, "realesr_general_x4v3",
        [helper.make_tensor_value_info("input", TensorProto.FLOAT, [1, 3, "height", "width"])],
        [helper.make_tensor_value_info("output", TensorProto.FLOAT, [1, 3, "height_x4", "width_x4"])],
        inits)
    model = helper.make_model(graph, opset_imports=[helper.make_opsetid("", 17)],
                              producer_name="icon-studio")
    model.ir_version = 8
    onnx.checker.check_model(model)
    return model


def reference_forward(layers, x: np.ndarray) -> np.ndarray:
    """Implémentation NumPy (lente mais simple) du même réseau, pour vérifier la conversion."""
    h = x[0]
    for kind, w, b in layers:
        if kind == "conv":
            c, hh, ww = h.shape
            padded = np.pad(h, ((0, 0), (1, 1), (1, 1)))
            cols = np.stack([padded[:, dy:dy + hh, dx:dx + ww] for dy in range(3) for dx in range(3)], axis=1)
            h = np.tensordot(w.reshape(w.shape[0], c * 9), cols.reshape(c * 9, hh * ww), axes=1).reshape(-1, hh, ww)
            h = h + b[:, None, None]
        else:
            h = np.where(h >= 0, h, h * w[:, None, None])
    c, hh, ww = h.shape
    out = h.reshape(3, 4, 4, hh, ww).transpose(0, 3, 1, 4, 2).reshape(3, hh * 4, ww * 4)
    base = x[0].repeat(4, axis=1).repeat(4, axis=2)
    return (out + base)[None]


def verify(model: onnx.ModelProto, layers) -> None:
    import onnxruntime as ort
    session = ort.InferenceSession(model.SerializeToString(), providers=["CPUExecutionProvider"])
    rng = np.random.default_rng(0)
    x = rng.random((1, 3, 7, 9), dtype=np.float32)
    got = session.run(None, {"input": x})[0]
    expected = reference_forward(layers, x)
    if got.shape != (1, 3, 28, 36):
        raise SystemExit(f"Forme de sortie inattendue : {got.shape}")
    diff = float(np.max(np.abs(got - expected)))
    print(f"Vérification de la conversion : écart maximal = {diff:.2e}")
    if diff > 1e-3:
        raise SystemExit("La conversion du modèle d'amélioration est incorrecte.")


def main() -> int:
    MODELS.mkdir(exist_ok=True)

    seg = download(SEGMENTATION_URL, CACHE / "silueta.onnx")
    md5 = hashlib.md5(seg).hexdigest()
    if md5 != SEGMENTATION_MD5:
        raise SystemExit(f"Empreinte du modèle de détourage incorrecte ({md5}). Téléchargement corrompu ?")
    onnx.checker.check_model(onnx.load_from_string(seg))
    write_atomic(MODELS / "segmentation.onnx", seg)
    print(f"segmentation.onnx prêt ({len(seg) / 1e6:.1f} Mo, SHA-256 {hashlib.sha256(seg).hexdigest()})")

    pth = download(UPSCALE_URL, CACHE / "realesr-general-x4v3.pth")
    print(f"realesr-general-x4v3.pth : SHA-256 {hashlib.sha256(pth).hexdigest()}")
    layers = layers_from_state(load_pth(pth))
    model = build_onnx(layers)
    verify(model, layers)
    data = model.SerializeToString()
    write_atomic(MODELS / "upscale-x4.onnx", data)
    print(f"upscale-x4.onnx prêt ({len(data) / 1e6:.1f} Mo, SHA-256 {hashlib.sha256(data).hexdigest()})")
    return 0


if __name__ == "__main__":
    sys.exit(main())
