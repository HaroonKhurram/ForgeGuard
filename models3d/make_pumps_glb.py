"""
M2 - ForgeGuard low-poly pump scene exporter (pure Python, no Blender needed).

Writes pumps.glb containing:
  floor
  pump1, pump2, pump3          <- root node names match machine IDs exactly
    pumpN_base, pumpN_motor, pumpN_housing, pumpN_shaft, pumpN_pipe   (static)
    pumpN_impeller                                                    (MOVING: rotate about local X)
      pumpN_impeller_hub, pumpN_blade_0 ... pumpN_blade_5

Run:  python make_pumps_glb.py            -> pumps.glb (same folder)
"""
import json
import math
import struct
import sys
from pathlib import Path

OUT = Path(sys.argv[1]) if len(sys.argv) > 1 else Path(__file__).with_name("pumps.glb")

# ---------------------------------------------------------------- geometry
def box(w, h, d):
    x, y, z = w / 2, h / 2, d / 2
    faces = [  # normal, 4 corners (counter-clockwise seen from outside)
        ((0, 0, 1), [(-x, -y, z), (x, -y, z), (x, y, z), (-x, y, z)]),
        ((0, 0, -1), [(x, -y, -z), (-x, -y, -z), (-x, y, -z), (x, y, -z)]),
        ((1, 0, 0), [(x, -y, z), (x, -y, -z), (x, y, -z), (x, y, z)]),
        ((-1, 0, 0), [(-x, -y, -z), (-x, -y, z), (-x, y, z), (-x, y, -z)]),
        ((0, 1, 0), [(-x, y, z), (x, y, z), (x, y, -z), (-x, y, -z)]),
        ((0, -1, 0), [(-x, -y, -z), (x, -y, -z), (x, -y, z), (-x, -y, z)]),
    ]
    pos, nor, idx = [], [], []
    for n, quad in faces:
        b = len(pos)
        pos += quad
        nor += [n] * 4
        idx += [b, b + 1, b + 2, b, b + 2, b + 3]
    return pos, nor, idx


def cylinder_x(r, length, seg=16):
    """Cylinder whose axis is the X axis (pumps are horizontal)."""
    pos, nor, idx = [], [], []
    h = length / 2
    for i in range(seg):  # side
        a0, a1 = 2 * math.pi * i / seg, 2 * math.pi * (i + 1) / seg
        c0, s0, c1, s1 = math.cos(a0), math.sin(a0), math.cos(a1), math.sin(a1)
        b = len(pos)
        pos += [(-h, r * c0, r * s0), (-h, r * c1, r * s1), (h, r * c1, r * s1), (h, r * c0, r * s0)]
        nor += [(0, c0, s0), (0, c1, s1), (0, c1, s1), (0, c0, s0)]
        idx += [b, b + 2, b + 1, b, b + 3, b + 2]
    for sign in (-1, 1):  # caps
        c = len(pos)
        pos.append((sign * h, 0, 0))
        nor.append((sign, 0, 0))
        for i in range(seg):
            a = 2 * math.pi * i / seg
            pos.append((sign * h, r * math.cos(a), r * math.sin(a)))
            nor.append((sign, 0, 0))
        for i in range(seg):
            a, b2 = c + 1 + i, c + 1 + (i + 1) % seg
            idx += [c, a, b2] if sign > 0 else [c, b2, a]
    return pos, nor, idx


def cylinder_y(r, height, seg=16):
    """Vertical cylinder (axis Y) for the inlet pipe."""
    pos, nor, idx = [], [], []
    h = height / 2
    for i in range(seg):
        a0, a1 = 2 * math.pi * i / seg, 2 * math.pi * (i + 1) / seg
        c0, s0, c1, s1 = math.cos(a0), math.sin(a0), math.cos(a1), math.sin(a1)
        b = len(pos)
        pos += [(r * c0, -h, r * s0), (r * c1, -h, r * s1), (r * c1, h, r * s1), (r * c0, h, r * s0)]
        nor += [(c0, 0, s0), (c1, 0, s1), (c1, 0, s1), (c0, 0, s0)]
        idx += [b, b + 1, b + 2, b, b + 2, b + 3]
    for sign in (-1, 1):
        c = len(pos)
        pos.append((0, sign * h, 0))
        nor.append((0, sign, 0))
        for i in range(seg):
            a = 2 * math.pi * i / seg
            pos.append((r * math.cos(a), sign * h, r * math.sin(a)))
            nor.append((0, sign, 0))
        for i in range(seg):
            a, b2 = c + 1 + i, c + 1 + (i + 1) % seg
            idx += [c, b2, a] if sign > 0 else [c, a, b2]
    return pos, nor, idx


# ---------------------------------------------------------------- glTF builder
class Gltf:
    def __init__(self):
        self.bin = bytearray()
        self.views, self.accessors, self.meshes, self.materials = [], [], [], []
        self.nodes, self._mesh_cache, self._mat_cache = [], {}, {}

    def _pad(self):
        while len(self.bin) % 4:
            self.bin.append(0)

    def _add(self, data, target, ctype, count, typ, minmax=None):
        self._pad()
        self.views.append({"buffer": 0, "byteOffset": len(self.bin), "byteLength": len(data), "target": target})
        self.bin += data
        acc = {"bufferView": len(self.views) - 1, "componentType": ctype, "count": count, "type": typ}
        if minmax:
            acc["min"], acc["max"] = minmax
        self.accessors.append(acc)
        return len(self.accessors) - 1

    def material(self, name, rgb, metal=0.3, rough=0.6):
        if name not in self._mat_cache:
            self.materials.append({"name": name, "pbrMetallicRoughness": {
                "baseColorFactor": [*rgb, 1.0], "metallicFactor": metal, "roughnessFactor": rough}})
            self._mat_cache[name] = len(self.materials) - 1
        return self._mat_cache[name]

    def mesh(self, key, geom, mat):
        if key in self._mesh_cache:
            return self._mesh_cache[key]
        pos, nor, idx = geom
        mn = [min(p[i] for p in pos) for i in range(3)]
        mx = [max(p[i] for p in pos) for i in range(3)]
        a_pos = self._add(b"".join(struct.pack("<3f", *p) for p in pos), 34962, 5126, len(pos), "VEC3", [mn, mx])
        a_nor = self._add(b"".join(struct.pack("<3f", *n) for n in nor), 34962, 5126, len(nor), "VEC3")
        a_idx = self._add(struct.pack(f"<{len(idx)}H", *idx), 34963, 5123, len(idx), "SCALAR")
        self.meshes.append({"name": key, "primitives": [{
            "attributes": {"POSITION": a_pos, "NORMAL": a_nor}, "indices": a_idx, "material": mat}]})
        self._mesh_cache[key] = len(self.meshes) - 1
        return self._mesh_cache[key]

    def node(self, name, mesh=None, t=None, q=None, children=None):
        n = {"name": name}
        if mesh is not None:
            n["mesh"] = mesh
        if t:
            n["translation"] = list(t)
        if q:
            n["rotation"] = list(q)
        if children:
            n["children"] = children
        self.nodes.append(n)
        return len(self.nodes) - 1

    def save(self, path, roots):
        self._pad()
        doc = {
            "asset": {"version": "2.0", "generator": "ForgeGuard make_pumps_glb.py"},
            "scene": 0, "scenes": [{"name": "ForgeGuardScene", "nodes": roots}],
            "nodes": self.nodes, "meshes": self.meshes, "materials": self.materials,
            "accessors": self.accessors, "bufferViews": self.views,
            "buffers": [{"byteLength": len(self.bin)}],
        }
        js = json.dumps(doc, separators=(",", ":")).encode()
        js += b" " * ((4 - len(js) % 4) % 4)
        total = 12 + 8 + len(js) + 8 + len(self.bin)
        with open(path, "wb") as f:
            f.write(struct.pack("<4sII", b"glTF", 2, total))
            f.write(struct.pack("<I4s", len(js), b"JSON") + js)
            f.write(struct.pack("<I4s", len(self.bin), b"BIN\x00") + bytes(self.bin))


def qx(theta):  # rotation about X
    return (math.sin(theta / 2), 0, 0, math.cos(theta / 2))


# ---------------------------------------------------------------- scene
def build():
    g = Gltf()
    m_floor = g.material("floor_mat", (0.18, 0.19, 0.21), 0.0, 0.9)
    m_base = g.material("base_mat", (0.25, 0.27, 0.30), 0.4, 0.6)
    m_motor = g.material("motor_mat", (0.10, 0.35, 0.70), 0.3, 0.5)
    m_house = g.material("housing_mat", (0.55, 0.58, 0.62), 0.7, 0.4)
    m_shaft = g.material("shaft_mat", (0.80, 0.82, 0.85), 0.9, 0.3)
    m_imp = g.material("impeller_mat", (0.95, 0.50, 0.10), 0.3, 0.5)
    m_pipe = g.material("pipe_mat", (0.45, 0.48, 0.52), 0.6, 0.5)

    me_floor = g.mesh("mesh_floor", box(12, 0.1, 6), m_floor)
    me_base = g.mesh("mesh_base", box(2.2, 0.1, 1.0), m_base)
    me_motor = g.mesh("mesh_motor", cylinder_x(0.35, 0.9), m_motor)
    me_house = g.mesh("mesh_housing", cylinder_x(0.45, 0.5), m_house)
    me_shaft = g.mesh("mesh_shaft", cylinder_x(0.07, 0.4), m_shaft)
    me_hub = g.mesh("mesh_hub", cylinder_x(0.12, 0.12), m_imp)
    me_blade = g.mesh("mesh_blade", box(0.05, 0.28, 0.09), m_imp)
    me_pipe = g.mesh("mesh_pipe", cylinder_y(0.12, 0.5), m_pipe)

    roots = [g.node("floor", me_floor, t=(0, -0.05, 0))]
    Y = 0.6  # shaft height above floor
    for i, x in enumerate((-3.5, 0.0, 3.5), start=1):
        p = f"pump{i}"
        blades = []
        for b in range(6):
            th = 2 * math.pi * b / 6
            r = 0.26
            blades.append(g.node(f"{p}_blade_{b}", me_blade,
                                 t=(0, r * math.cos(th), r * math.sin(th)), q=qx(th)))
        hub = g.node(f"{p}_impeller_hub", me_hub)
        impeller = g.node(f"{p}_impeller", t=(0.9, Y, 0), children=[hub, *blades])
        kids = [
            g.node(f"{p}_base", me_base, t=(0.1, 0.05, 0)),
            g.node(f"{p}_motor", me_motor, t=(-0.5, Y, 0)),
            g.node(f"{p}_housing", me_house, t=(0.2, Y, 0)),
            g.node(f"{p}_shaft", me_shaft, t=(0.65, Y, 0)),
            g.node(f"{p}_pipe", me_pipe, t=(0.2, Y + 0.7, 0)),
            impeller,
        ]
        roots.append(g.node(p, t=(x, 0, 0), children=kids))
    g.save(OUT, roots)
    print(f"wrote {OUT}  ({OUT.stat().st_size} bytes)")


if __name__ == "__main__":
    build()
