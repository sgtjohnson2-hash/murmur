"""Generates the Murmur's original textures and shapes. Run: python3 tools/gen_assets.py
Everything here is procedural, no game art is copied."""
import json, os, random, math
import numpy as np
from PIL import Image

ROOT = os.path.join(os.path.dirname(__file__), "..", "assets", "murmur")
rng = np.random.default_rng(7)
random.seed(7)

FLESH = np.array([176, 162, 150]); BRUISE = np.array([96, 58, 112]); DEEP = np.array([52, 28, 44])
AMBER = np.array([232, 160, 60]); PALE = np.array([214, 204, 190]); MAROON = np.array([92, 34, 48])

def noise(w, h, scale, octaves=3):
    out = np.zeros((h, w))
    amp = 1.0
    for o in range(octaves):
        s = max(1, int(scale / (2 ** o)))
        gw, gh = w // s + 2, h // s + 2
        g = rng.random((gh, gw))
        ys = np.linspace(0, gh - 2, h, endpoint=False); xs = np.linspace(0, gw - 2, w, endpoint=False)
        y0 = ys.astype(int); x0 = xs.astype(int); fy = ys - y0; fx = xs - x0
        fy = fy * fy * (3 - 2 * fy); fx = fx * fx * (3 - 2 * fx)
        a = g[y0][:, x0]; b = g[y0][:, x0 + 1]; c = g[y0 + 1][:, x0]; d = g[y0 + 1][:, x0 + 1]
        top = a + (b - a) * fx; bot = c + (d - c) * fx
        out += (top + (bot - top) * fy[:, None]) * amp
        amp *= 0.5
    out -= out.min(); out /= max(1e-6, out.max())
    return out

def mix(a, b, t):
    return a + (b - a) * t[..., None]

def veins(img, n, color, w, h, alpha=None, length=40, wrap=True):
    for _ in range(n):
        x, y = random.uniform(0, w), random.uniform(0, h)
        ang = random.uniform(0, 2 * math.pi)
        for i in range(length):
            ang += random.uniform(-0.6, 0.6)
            x += math.cos(ang); y += math.sin(ang)
            xi, yi = int(x) % w, int(y) % h
            if not wrap and (x < 0 or y < 0 or x >= w or y >= h): break
            img[yi, xi, :3] = color
            if alpha is not None: alpha[yi, xi] = 255

def specks(img, n, color, w, h, alpha=None, size=1):
    for _ in range(n):
        x, y = random.randrange(w), random.randrange(h)
        for dx in range(size):
            for dy in range(size):
                img[(y + dy) % h, (x + dx) % w, :3] = color
                if alpha is not None: alpha[(y + dy) % h, (x + dx) % w] = 255

def save(arr, alpha, path):
    full = os.path.join(ROOT, "textures", path)
    os.makedirs(os.path.dirname(full), exist_ok=True)
    rgba = np.dstack([np.clip(arr, 0, 255).astype(np.uint8), alpha.astype(np.uint8)])
    Image.fromarray(rgba, "RGBA").save(full)

def flesh(w, h, base_a, base_b, scale):
    n = noise(w, h, scale)
    img = mix(base_a.astype(float), base_b.astype(float), n)
    img += rng.normal(0, 6, img.shape)
    return img

# ---- rot ground top: pale fungal skin, bruised veins, amber spore specks
w = h = 32
img = flesh(w, h, PALE, BRUISE, 8)
veins(img, 7, DEEP, w, h, length=30)
specks(img, 10, AMBER, w, h)
save(img, np.full((h, w), 255), "block/rot-top.png")

# ---- rot side overlay: rot creeping down from the top edge (transparent below)
img = flesh(w, h, PALE, BRUISE, 8); a = np.zeros((h, w))
for x in range(w):
    depth = int(5 + 4 * noise(w, 1, 6)[0, x] + random.randint(0, 3))
    if random.random() < 0.2: depth += random.randint(4, 12)
    a[:depth, x] = 255
veins(img, 4, DEEP, w, h, length=12)
save(img, a, "block/rot-side.png")

# ---- tendrils: thin curling stalks with amber tips, transparent background
img = np.zeros((h, w, 3)); a = np.zeros((h, w))
for _ in range(14):
    x = random.uniform(3, w - 3); y = h - 1; ang = -math.pi / 2 + random.uniform(-0.3, 0.3)
    L = random.randint(10, 26)
    for i in range(L):
        ang += random.uniform(-0.22, 0.22)
        x += math.cos(ang) * 0.9; y += math.sin(ang) * 0.9
        if x < 0 or x >= w or y < 0: break
        c = mix(BRUISE.astype(float)[None], PALE.astype(float)[None], np.array([i / L]))[0]
        img[int(y), int(x)] = c; a[int(y), int(x)] = 255
    if 0 <= x < w and 0 <= y < h:
        img[int(y), int(x)] = AMBER; a[int(y), int(x)] = 255
save(img, a, "block/rottendrils.png")

# ---- pod membrane
img = flesh(w, h, MAROON, PALE, 6); veins(img, 6, BRUISE, w, h, length=25); specks(img, 14, AMBER, w, h)
save(img, np.full((h, w), 255), "block/rotpod.png")

# ---- heart (64): dark flesh, violet ridges, bright amber cores; glow patch at top-left 16x16
w = h = 64
img = flesh(w, h, DEEP, MAROON, 12); veins(img, 18, BRUISE, w, h, length=50); specks(img, 30, AMBER, w, h, size=2)
g = flesh(16, 16, AMBER, np.array([255, 220, 140]), 4); img[:16, :16] = g
save(img, np.full((h, w), 255), "block/rotheart.png")

# ---- thrall skin (64): grey husk, violet growth patches; eyes patch at top-left
img = flesh(w, h, np.array([150, 144, 136]), np.array([110, 100, 98]), 10)
patch = noise(w, h, 10) > 0.62
img[patch] = mix(BRUISE.astype(float), DEEP.astype(float), noise(w, h, 4))[patch]
veins(img, 10, DEEP, w, h, length=40); specks(img, 18, AMBER, w, h)
img[0:8, 0:8] = [70, 60, 66]
img[1:2, 0:2] = AMBER; img[1:2, 2:4] = AMBER   # eyes (front of head)
save(img, np.full((h, w), 255), "entity/thrall.png")

# ---- crawler skin (32)
w = h = 32
img = flesh(w, h, BRUISE, PALE, 6); veins(img, 6, DEEP, w, h, length=20); specks(img, 8, AMBER, w, h)
img[0:4, 0:4] = AMBER   # sac glow patch
save(img, np.full((h, w), 255), "entity/crawler.png")

# =================== SHAPES ===================
def faces(dims, tex, origin_uv, tw):
    """Six faces with UV patches sized like the face, placed at origin_uv (wrapping in tw)."""
    dx, dy, dz = dims
    u, v = origin_uv
    def r(w_, h_, uu, vv):
        uu = uu % max(1, tw - w_); vv = vv % max(1, tw - h_)
        return [round(uu, 2), round(vv, 2), round(uu + w_, 2), round(vv + h_, 2)]
    return {
        "north": {"texture": tex, "uv": r(dx, dy, u, v)},
        "south": {"texture": tex, "uv": r(dx, dy, u + dx, v)},
        "east":  {"texture": tex, "uv": r(dz, dy, u + 2 * dx, v)},
        "west":  {"texture": tex, "uv": r(dz, dy, u + 2 * dx + dz, v)},
        "up":    {"texture": tex, "uv": r(dx, dz, u, v + dy)},
        "down":  {"texture": tex, "uv": r(dx, dz, u + dx, v + dy)},
    }

class El:
    def __init__(self, name, frm, to, origin=None, rot=(0, 0, 0), tex="#skin", uv=None, tw=64, override=None):
        self.name, self.frm, self.to = name, frm, to
        self.origin = origin or [(frm[i] + to[i]) / 2 for i in range(3)]
        self.rot, self.tex, self.tw = rot, tex, tw
        self.uv = uv or (random.randint(8, 48), random.randint(8, 48))
        self.override = override or {}
        self.children = []
    def add(self, *cs):
        self.children.extend(cs); return self
    def to_json(self, parent_from=(0, 0, 0)):
        rel = lambda p: [round(p[i] - parent_from[i], 3) for i in range(3)]
        dims = [self.to[i] - self.frm[i] for i in range(3)]
        f = faces(dims, self.tex, self.uv, self.tw)
        for k, val in self.override.items(): f[k] = val
        j = {"name": self.name, "from": rel(self.frm), "to": rel(self.to), "rotationOrigin": rel(self.origin), "faces": f}
        for axis, val in zip("XYZ", self.rot):
            if val: j["rotation" + axis] = val
        if self.children: j["children"] = [c.to_json(self.frm) for c in self.children]
        return j

def kf(frame, **els):
    """Keyframe. VS needs every axis of a group (rotation/offset/stretch) once any axis of it is set,
    otherwise it errors every tick, so missing axes are filled with neutral values."""
    out = {}
    for name, vals in els.items():
        v = {}
        for k, val in vals.items():
            v[k.replace("scale", "stretch")] = val
        for group, neutral in (("rotation", 0), ("offset", 0), ("stretch", 1)):
            if any(k.startswith(group) for k in v):
                for ax in "XYZ":
                    v.setdefault(group + ax, neutral)
        out[name] = v
    return {"frame": frame, "elements": out}

def anim(code, frames, keyframes, end="Repeat", stop="EaseOut"):
    return {"name": code, "code": code, "quantityframes": frames, "onActivityStopped": stop, "onAnimationEnd": end, "keyframes": keyframes}

def write_shape(path, elements, tw, th, textures, animations=None):
    j = {"editor": {"allAngles": False, "entityTextureMode": False}, "textureWidth": tw, "textureHeight": th,
         "textures": textures, "elements": [e.to_json() for e in elements]}
    if animations: j["animations"] = animations
    full = os.path.join(ROOT, "shapes", path)
    os.makedirs(os.path.dirname(full), exist_ok=True)
    json.dump(j, open(full, "w"), indent=1)

# ---- Thrall: hunched husk, one swollen arm, amber pustules on its back. Faces -X.
face_override = {"west": {"texture": "#skin", "uv": [0, 0, 4, 4.5]}}
legL = El("LLeg", (7, 0, 5.5), (9, 10.5, 7.5), origin=(8, 10.5, 6.5))
legR = El("RLeg", (7, 0, 8.5), (9, 10.5, 10.5), origin=(8, 10.5, 9.5))
head = El("Head", (5, 20.5, 6), (9, 25, 10), origin=(8, 20.5, 8), rot=(0, 0, -12), override=face_override).add(
    El("Growth", (6.5, 24.5, 6.5), (9.5, 26.5, 8.5), rot=(15, 0, 0)))
armL = El("LArm", (7, 11, 2.5), (9, 19.5, 4.5), origin=(8, 19.5, 3.5), rot=(-8, 0, -15)).add(
    El("LClaw", (6.5, 8.5, 2.3), (9, 11, 4.7)))
armR = El("RArm", (6.5, 8, 11.5), (9.5, 19.5, 14), origin=(8, 19.5, 12.75), rot=(10, 0, -10)).add(
    El("RLump", (6, 12, 11), (10, 16, 14.5)))
torso = El("Torso", (6, 12, 4.5), (10, 20.5, 11.5), origin=(8, 12, 8), rot=(0, 0, 22)).add(
    head, armL, armR,
    El("Pustules", (9.5, 14.5, 5.5), (12.5, 19.5, 10.5)),
    El("Pustule2", (10, 19, 7), (12, 21.5, 9)))
hips = El("Hips", (6.5, 10, 5), (9.5, 12.5, 11), origin=(8, 0, 8)).add(torso, legL, legR)
thrall_anims = [
    anim("walk", 30, [kf(0, LLeg={"rotationZ": 28}, RLeg={"rotationZ": -28}, LArm={"rotationZ": -18}, RArm={"rotationZ": 12}, Torso={"rotationY": 6}),
                      kf(15, LLeg={"rotationZ": -28}, RLeg={"rotationZ": 28}, LArm={"rotationZ": 18}, RArm={"rotationZ": -12}, Torso={"rotationY": -6})]),
    anim("run", 20, [kf(0, LLeg={"rotationZ": 40}, RLeg={"rotationZ": -40}, LArm={"rotationZ": -30}, RArm={"rotationZ": 20}, Torso={"rotationZ": 10}),
                     kf(10, LLeg={"rotationZ": -40}, RLeg={"rotationZ": 40}, LArm={"rotationZ": 30}, RArm={"rotationZ": -20}, Torso={"rotationZ": 10})]),
    anim("idle", 60, [kf(0, Torso={"rotationZ": 0}, Head={"rotationY": 0}),
                      kf(30, Torso={"rotationZ": 5}, Head={"rotationY": 14, "rotationX": 8})]),
    anim("attack", 20, [kf(0, LArm={"rotationZ": 0}, RArm={"rotationZ": 0}),
                        kf(8, LArm={"rotationZ": -110}, RArm={"rotationZ": -120}, Torso={"rotationZ": -10}),
                        kf(13, LArm={"rotationZ": -20}, RArm={"rotationZ": -10}, Torso={"rotationZ": 25}),
                        kf(19, LArm={"rotationZ": 0}, RArm={"rotationZ": 0}, Torso={"rotationZ": 0})], end="Stop"),
    anim("hurt", 10, [kf(0, Torso={"rotationZ": 0}), kf(4, Torso={"rotationZ": -18}, Head={"rotationZ": -10}), kf(9, Torso={"rotationZ": 0})], end="Stop"),
    anim("die", 20, [kf(0, Hips={"rotationX": 0}), kf(14, Hips={"rotationX": 90, "offsetY": -2}), kf(19, Hips={"rotationX": 88, "offsetY": -2})], end="Hold", stop="PlayTillEnd"),
]
write_shape("entity/thrall.json", [hips], 64, 64, {"skin": "murmur:entity/thrall"}, thrall_anims)

# ---- Crawler: low six-legged carrier with a glowing spore sac. Faces -X.
legs = []
for i, x in enumerate((5, 8, 11)):
    legs.append(El(f"LegL{i}", (x, 0, 3), (x + 1, 3.5, 5), origin=(x + 0.5, 3.5, 5), rot=(-35, 0, 0), tw=32))
    legs.append(El(f"LegR{i}", (x, 0, 11), (x + 1, 3.5, 13), origin=(x + 0.5, 3.5, 11), rot=(35, 0, 0), tw=32))
body = El("Body", (4, 2, 5), (12, 6, 11), origin=(8, 3, 8), tw=32).add(
    El("Maw", (1.5, 2, 6), (4.5, 5.5, 10), origin=(4.5, 3.5, 8), tw=32),
    El("Sac", (8, 5, 6), (12, 9, 10), tw=32, uv=(0, 0), override={k: {"texture": "#skin", "uv": [0, 0, 4, 4]} for k in ("north", "south", "east", "west", "up", "down")}),
    *legs)
crawl_walk0 = {f"LegL{i}": {"rotationZ": 30 if i % 2 == 0 else -30} for i in range(3)}
crawl_walk0.update({f"LegR{i}": {"rotationZ": -30 if i % 2 == 0 else 30} for i in range(3)})
crawl_walk1 = {k: {"rotationZ": -v["rotationZ"]} for k, v in crawl_walk0.items()}
crawler_anims = [
    anim("walk", 12, [kf(0, **crawl_walk0), kf(6, **crawl_walk1)]),
    anim("run", 8, [kf(0, **crawl_walk0), kf(4, **crawl_walk1)]),
    anim("idle", 40, [kf(0, Sac={"offsetY": 0}), kf(20, Sac={"offsetY": 0.6, "scaleX": 1.1, "scaleZ": 1.1})]),
    anim("attack", 14, [kf(0, Body={"rotationZ": 0}), kf(5, Body={"rotationZ": -20}, Maw={"rotationZ": 25}), kf(13, Body={"rotationZ": 0}, Maw={"rotationZ": 0})], end="Stop"),
    anim("hurt", 8, [kf(0, Body={"offsetY": 0}), kf(3, Body={"offsetY": 1}), kf(7, Body={"offsetY": 0})], end="Stop"),
    anim("die", 16, [kf(0, Body={"rotationX": 0}), kf(12, Body={"rotationX": 180, "offsetY": 4})], end="Hold", stop="PlayTillEnd"),
]
write_shape("entity/crawler.json", [body], 32, 32, {"skin": "murmur:entity/crawler"}, crawler_anims)

# ---- Heart block
glow = {k: {"texture": "#heart", "uv": [0, 0, 8, 8]} for k in ("north", "south", "east", "west", "up", "down")}
heart = [El("Core", (2, 0, 2), (14, 10, 14), tex="#heart", tw=32),
         El("Crown", (4, 10, 4), (12, 14, 12), tex="#heart", tw=32),
         El("Glow", (6, 14, 6), (10, 15.5, 10), tex="#heart", tw=32, override=glow),
         El("Lump1", (0.5, 0, 4), (2, 6, 10), tex="#heart", tw=32),
         El("Lump2", (14, 0, 5), (15.5, 7, 11), tex="#heart", tw=32),
         El("Lump3", (5, 0, 0.5), (11, 5, 2), tex="#heart", tw=32),
         El("Lump4", (4, 0, 14), (10, 6, 15.5), tex="#heart", tw=32)]
write_shape("block/rotheart.json", heart, 32, 32, {"heart": "murmur:block/rotheart"})

# ---- Pod block
pod = [El("Stalk", (7, 0, 7), (9, 3, 9), tex="#pod", tw=16),
       El("Bulb", (4, 3, 4), (12, 11, 12), tex="#pod", tw=16),
       El("Tip", (6, 11, 6), (10, 13, 10), tex="#pod", tw=16)]
write_shape("block/rotpod.json", pod, 16, 16, {"pod": "murmur:block/rotpod"})

# ---- Tendrils (two crossed planes)
def plane(name, ry):
    e = El(name, (0, 0, 8), (16, 16, 8), origin=(8, 0, 8), rot=(0, ry, 0), tex="#tendrils", tw=16)
    e.override = {"north": {"texture": "#tendrils", "uv": [0, 0, 16, 16]}, "south": {"texture": "#tendrils", "uv": [0, 0, 16, 16]}}
    return e
def plane_json(e):
    j = e.to_json(); j["faces"] = e.override; j["shade"] = False; return j
tj = {"editor": {"allAngles": False}, "textureWidth": 16, "textureHeight": 16, "textures": {"tendrils": "murmur:block/rottendrils"},
      "elements": [plane_json(plane("A", 45)), plane_json(plane("B", -45))]}
json.dump(tj, open(os.path.join(ROOT, "shapes", "block", "rottendrils.json"), "w"), indent=1)
print("ok")

# =================== v0.2 textures (appended so earlier art stays identical) ===================
w = h = 32
# blighted bark: pale ribbed bark, violet rot running down it, amber blisters
img = flesh(w, h, np.array([168, 156, 146]), np.array([120, 104, 110]), 6)
for x in range(0, w, 4):
    img[:, x] = img[:, x] * 0.75
veins(img, 6, BRUISE, w, h, length=40)
specks(img, 8, AMBER, w, h)
save(img, np.full((h, w), 255), "block/rotbark.png")
# trunk rings (top/bottom)
yy, xx = np.mgrid[0:h, 0:w]
rings = (np.sqrt((xx - 15.5) ** 2 + (yy - 15.5) ** 2) % 4 < 1.2).astype(float)
img = mix(np.array([200, 186, 170]).astype(float), BRUISE.astype(float), rings * 0.7)
veins(img, 3, DEEP, w, h, length=12)
save(img, np.full((h, w), 255), "block/rotbark-top.png")
# fungal canopy: clumps of pale caps and violet threads, with holes
img = flesh(w, h, PALE, BRUISE, 4)
a = (noise(w, h, 4) > 0.38).astype(float) * 255
veins(img, 6, DEEP, w, h, alpha=a, length=18)
specks(img, 10, AMBER, w, h, alpha=a)
save(img, a, "block/rotleaves.png")
# spire flesh: vertical ridges, dark maroon and violet
img = flesh(w, h, MAROON, BRUISE, 8)
for x in range(w):
    img[:, x] *= 0.8 + 0.25 * math.sin(x * 0.9)
veins(img, 5, PALE, w, h, length=30)
specks(img, 6, AMBER, w, h)
save(img, np.full((h, w), 255), "block/rotspire.png")
# spire cap: glowing gills
img = flesh(w, h, AMBER, np.array([255, 214, 150]), 4)
for y in range(0, h, 3):
    img[y] = img[y] * 0.55 + MAROON * 0.45
specks(img, 20, PALE, w, h)
save(img, np.full((h, w), 255), "block/rotspirecap.png")
print("v0.2 ok")
