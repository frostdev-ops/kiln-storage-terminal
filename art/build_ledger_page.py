"""Build the Ledger Page icon with blender -b -t 4 -P art/build_ledger_page.py."""
import math
from pathlib import Path

import bpy
import numpy as np
from mathutils import Euler, Matrix, Vector

ROOT = Path(__file__).resolve().parent.parent
bpy.ops.wm.read_factory_settings(use_empty=True)
scene = bpy.context.scene
scene.unit_settings.system = "METRIC"
scene.view_settings.look = "AgX - Medium High Contrast"
bpy.ops.object.select_all(action="SELECT")
bpy.ops.object.delete(use_global=False)
model = bpy.data.collections.new("Ledger Page | icon subject")
scene.collection.children.link(model)
tau = math.tau


def srgb(linear):
    linear = np.clip(linear, 0, 1)
    return np.where(linear <= .0031308, 12.92 * linear, 1.055 * linear**(1/2.4) - .055)


def packed(name, rgb, colorspace="sRGB"):
    size = rgb.shape[0]
    rgba = np.ones((size, size, 4), dtype=np.float32)
    rgba[:, :, :3] = rgb
    img = bpy.data.images.new(name, size, size)
    img.colorspace_settings.name = colorspace
    img.pixels.foreach_set(rgba.ravel())
    img.pack()
    return img


def surface(name, color, rough, metal=0, light=0, grain=0, seed=0):
    mat = bpy.data.materials.new(name)
    mat.diffuse_color = (*color, 1)
    mat.use_nodes = True
    shader = mat.node_tree.nodes.get("Principled BSDF")
    shader.inputs["Base Color"].default_value = (*color, 1)
    shader.inputs["Roughness"].default_value = rough
    shader.inputs["Metallic"].default_value = metal
    shader.inputs["Emission Color"].default_value = (*color, 1)
    shader.inputs["Emission Strength"].default_value = light
    if grain:
        size = 128
        rng = np.random.default_rng(seed)
        x, y = np.meshgrid(np.arange(size) / size, np.arange(size) / size)
        pattern = np.zeros((size, size))
        for freq, weight in [(2, .24), (5, .22), (11, .16), (23, .1), (47, .06)]:
            a = rng.random(4) * 2 * np.pi
            pattern += weight * np.sin(x * tau * freq + a[0]) * np.cos(y * tau * (freq + 1) + a[1])
        pattern += rng.normal(0, .11, (size, size))
        linear = np.array(color) * (1 + grain * pattern[:, :, None])
        node = mat.node_tree.nodes.new("ShaderNodeTexImage")
        node.image = packed(name + " albedo", srgb(linear))
        mat.node_tree.links.new(node.outputs["Color"], shader.inputs["Base Color"])
    return mat


# The leaf: a rectangle in local XY (Z faces the viewer) with a folded top-right corner.
W, H = .66, .84
FOLD_A, FOLD_B = Vector((W/2 - .215, H/2)), Vector((W/2, H/2 - .235))
fold_dir = (FOLD_B - FOLD_A).normalized()
fold_out = Vector((fold_dir.y, -fold_dir.x))  # points toward the folded corner
if fold_out.dot(Vector((W/2, H/2)) - FOLD_A) < 0:
    fold_out = -fold_out


def lift(x, y):
    """Height of the leaf off its plane: a soft bow, a little cockling and a curled corner."""
    bow = .022 * (1 - (2*x/W)**2) + .012 * (2*y/H)
    cockle = .0045 * math.sin(7.1*x + 2.3) * math.sin(5.3*y + .7)
    curl = max(0, 1 - ((x + W/2)/.30 + (y + H/2)/.34))
    return bow + cockle + .14 * curl**2.2


def parchment(seed=4):
    """Albedo, gilt mask and fibre height for the leaf, painted in UV space."""
    size = 512
    rng = np.random.default_rng(seed)
    u, v = np.meshgrid((np.arange(size) + .5) / size, (np.arange(size) + .5) / size)
    mottle = np.zeros((size, size))
    for freq, weight in [(2, .30), (3, .24), (7, .14), (13, .08)]:
        a = rng.random(2) * tau
        mottle += weight * np.sin(u*tau*freq + a[0]) * np.cos(v*tau*(freq+1) + a[1])
    noise = rng.normal(0, 1, (size, size))
    kernel = 19
    fibre = np.cumsum(np.pad(noise, ((0, 0), (kernel, 0)), mode="wrap"), axis=1)
    fibre = (fibre[:, kernel:] - fibre[:, :-kernel]) / math.sqrt(kernel)
    fibre = .65*fibre + .35*rng.normal(0, 1, (size, size))

    base = np.array((.34, .225, .105))
    color = base * (1 + .16*mottle + .045*fibre)[:, :, None]

    # Singed, ember-brown margins with an uneven burn line.
    x, y = (u - .5) * W, (v - .5) * H
    edge = np.minimum(np.minimum(x + W/2, W/2 - x), np.minimum(y + H/2, H/2 - y))
    fold = (FOLD_A.x - x) * fold_out.x + (FOLD_A.y - y) * fold_out.y
    edge = np.minimum(edge, fold + .02)
    wobble = .010 * np.sin(u*tau*9 + 1.3) * np.cos(v*tau*7 + .4) + .006*mottle
    burn = np.clip(1 - (edge + wobble) / .07, 0, 1)**1.3
    ember = np.array((.085, .03, .009))
    color = color * (1 - .9*burn[:, :, None]) + ember * (.9*burn[:, :, None])

    ink = np.zeros((size, size))
    gilt = np.zeros((size, size))

    def bar(mask, u0, u1, vc, half, strength=1):
        i0, i1 = int(u0*size), int(u1*size)
        j0, j1 = int((vc - half)*size), int((vc + half)*size) + 1
        mask[j0:j1, i0:i1] = np.maximum(mask[j0:j1, i0:i1], strength)

    # Gilt header rule with a lozenge, then rows of ember-brown script.
    for u0, u1 in ((.13, .31), (.41, .60)):
        bar(gilt, u0, u1, .856, .0075)
        bar(gilt, u0, u1, .830, .0045)
    lozenge = np.clip(1 - (np.abs(u - .36)/.036 + np.abs(v - .843)/.040), 0, 1)
    gilt = np.maximum(gilt, (lozenge > 0) * 1.0)
    bar(ink, .09, .095, .48, .30, .55)
    rows = np.arange(.765, .14, -.068)
    for row, vc in enumerate(rows):
        right = .86 if vc > .40 else .40
        if vc > .70:
            right = min(right, .74 - (vc - .70) * 1.3)
        pos = .14 + (.05 if row % 3 == 0 else 0)
        while pos < right - .03:
            word = rng.uniform(.05, .16)
            bar(ink, pos, min(pos + word, right), vc, .0105, rng.uniform(.75, 1))
            pos += word + rng.uniform(.025, .04)
    ink_col = np.array((.085, .036, .014))
    gilt_col = np.array((.50, .19, .035))
    color = color * (1 - .78*ink[:, :, None]) + ink_col * (.78*ink[:, :, None])
    color = color * (1 - gilt[:, :, None]) + gilt_col * gilt[:, :, None]

    height = .5 + .18*fibre + .25*mottle - .2*ink
    return (packed("Ledger leaf albedo", srgb(color)),
            packed("Ledger leaf gilt", np.repeat(gilt[:, :, None], 3, 2), "Non-Color"),
            packed("Ledger leaf fibre", np.repeat(np.clip(height, 0, 1)[:, :, None], 3, 2), "Non-Color"))


def leaf_material():
    albedo, gilt, fibre = parchment()
    mat = surface("Ledger parchment", (.34, .225, .105), .74)
    tree = mat.node_tree
    shader = tree.nodes.get("Principled BSDF")
    shader.inputs["Emission Strength"].default_value = 0
    tex = tree.nodes.new("ShaderNodeTexImage")
    tex.image = albedo
    tree.links.new(tex.outputs["Color"], shader.inputs["Base Color"])
    mask = tree.nodes.new("ShaderNodeTexImage")
    mask.image = gilt
    metal = tree.nodes.new("ShaderNodeMapRange")
    metal.inputs["To Min"].default_value, metal.inputs["To Max"].default_value = 0, .45
    tree.links.new(mask.outputs["Color"], metal.inputs["Value"])
    tree.links.new(metal.outputs["Result"], shader.inputs["Metallic"])
    rough = tree.nodes.new("ShaderNodeMapRange")
    rough.inputs["To Min"].default_value, rough.inputs["To Max"].default_value = .74, .38
    tree.links.new(mask.outputs["Color"], rough.inputs["Value"])
    tree.links.new(rough.outputs["Result"], shader.inputs["Roughness"])
    grain = tree.nodes.new("ShaderNodeTexImage")
    grain.image = fibre
    bump = tree.nodes.new("ShaderNodeBump")
    bump.inputs["Strength"].default_value = .22
    bump.inputs["Distance"].default_value = .004
    tree.links.new(grain.outputs["Color"], bump.inputs["Height"])
    tree.links.new(bump.outputs["Normal"], shader.inputs["Normal"])
    return mat


leaf = leaf_material()
verso = surface("Parchment verso", (.22, .135, .06), .8, grain=.55, seed=21)
amber = surface("Altar amber", (.62, .10, .008), .28, .1, .55)
gold = surface("Flame gold", (.97, .405, .058), .26, .18, 2.4)
ribbon = surface("Ember ribbon", (.12, .026, .010), .62, grain=.6, seed=9)


def finish(obj, mat, thickness=0, smooth=True):
    model.objects.link(obj)
    obj.data.materials.append(mat)
    for poly in obj.data.polygons:
        poly.use_smooth = smooth
    if thickness:
        mod = obj.modifiers.new("Paper thickness", "SOLIDIFY")
        mod.thickness, mod.offset = thickness, -1
    return obj


def bevel(obj, amount, segments=3):
    bpy.context.view_layer.objects.active = obj
    mod = obj.modifiers.new("Rounded edges", "BEVEL")
    mod.width, mod.segments = amount, segments
    bpy.ops.object.modifier_apply(modifier=mod.name)


def mesh(name, verts, faces, mat, uvs=None, **kw):
    data = bpy.data.meshes.new(name)
    data.from_pydata(verts, [], faces)
    data.update()
    uvs = uvs or [(x/W + .5, y/H + .5) for x, y, _ in verts]
    layer = data.uv_layers.new()
    for loop in data.loops:
        layer.data[loop.index].uv = uvs[loop.vertex_index]
    return finish(bpy.data.objects.new(name, data), mat, **kw)


def leaf_mesh():
    nx, ny = 44, 56
    rng = np.random.default_rng(7)
    rough = {side: np.cumsum(rng.normal(0, .0028, n)) for side, n in
             (("l", ny+1), ("r", ny+1), ("b", nx+1), ("t", nx+1))}
    for side in rough:
        rough[side] = .007 * np.sin(np.linspace(0, 9, len(rough[side])) + len(side)) + rough[side] - rough[side].mean()
    verts, uvs = [], []
    for j in range(ny+1):
        for i in range(nx+1):
            p = Vector(((i/nx - .5)*W, (j/ny - .5)*H))
            if i == 0: p.x += rough["l"][j]
            if i == nx: p.x += rough["r"][j]
            if j == 0: p.y += rough["b"][i]
            if j == ny: p.y += rough["t"][i]
            beyond = (p - FOLD_A).dot(fold_out)
            if beyond > 0:
                p -= fold_out * beyond
            verts.append((p.x, p.y, lift(p.x, p.y)))
            uvs.append((p.x/W + .5, p.y/H + .5))
    faces = [(j*(nx+1)+i, j*(nx+1)+i+1, (j+1)*(nx+1)+i+1, (j+1)*(nx+1)+i)
             for j in range(ny) for i in range(nx)]
    obj = mesh("Ledger leaf", verts, faces, leaf, uvs, thickness=.007)
    bpy.context.view_layer.objects.active = obj
    bpy.ops.object.mode_set(mode="EDIT")
    bpy.ops.mesh.select_all(action="SELECT")
    bpy.ops.mesh.remove_doubles(threshold=.0015)
    bpy.ops.object.mode_set(mode="OBJECT")
    return obj


def fold_flap():
    corner = Vector((W/2, H/2))
    tip = corner - 2 * fold_out * (corner - FOLD_A).dot(fold_out)
    verts, faces, n = [], [], 10
    for k in range(n+1):
        t = k / n
        a = FOLD_A.lerp(tip, t)
        b = FOLD_B.lerp(tip, t)
        for s in range(n+1):
            p = a.lerp(b, s / n)
            base = max(0, (p - FOLD_A).dot(-fold_out))
            verts.append((p.x, p.y, lift(FOLD_A.x, FOLD_A.y) + .004 + .05 * base**1.2))
    for k in range(n):
        for s in range(n):
            q = k*(n+1) + s
            faces.append((q, q+1, q+n+2, q+n+1))
    obj = mesh("Dog-eared corner", verts, faces, verso, thickness=.007)
    bpy.context.view_layer.objects.active = obj
    bpy.ops.object.mode_set(mode="EDIT")
    bpy.ops.mesh.select_all(action="SELECT")
    bpy.ops.mesh.remove_doubles(threshold=.0005)
    bpy.ops.object.mode_set(mode="OBJECT")
    return obj


def plate(name, outline, z0, depth, mat, rounding, segments=3):
    n = len(outline)
    verts = [(x, y, z0 + h*depth) for h in (0, 1) for x, y in outline]
    faces = [tuple(reversed(range(n))), tuple(range(n, 2*n))]
    faces += [(i, (i+1) % n, (i+1) % n + n, i+n) for i in range(n)]
    obj = mesh(name, verts, faces, mat, smooth=False)
    if rounding:
        bevel(obj, rounding, segments)
        for poly in obj.data.polygons:
            poly.use_smooth = True
        obj.modifiers.new("Weighted normals", "WEIGHTED_NORMAL").keep_sharp = True
    return obj


leaf_mesh()
fold_flap()

# A round amber wax seal pressed near the lower right, with two ribbon tails under it.
SX, SY, R = .115, -.215, .148
sz = lift(SX, SY)
rng = np.random.default_rng(13)
phase = rng.random(3) * tau
blob = []
for k in range(56):
    a = k / 56 * tau
    r = R * (1 + .05*math.sin(3*a + phase[0]) + .035*math.sin(5*a + phase[1]) + .025*math.sin(8*a + phase[2]))
    blob.append((SX + r*math.cos(a), SY + r*math.sin(a)))
for side, spread in ((-1, .30), (1, -.05)):
    a0 = -math.pi/2 + side*spread
    root = Vector((SX + .3*R*math.cos(a0), SY + .3*R*math.sin(a0)))
    d = Vector((math.cos(a0 - side*.08), math.sin(a0 - side*.08)))
    nrm = Vector((-d.y, d.x))
    tail, half = .30, .042
    end = root + d * tail
    notch = root + d * (tail - .045)
    outline = [root + nrm*half, end + nrm*half*1.08, notch, end - nrm*half*1.08, root - nrm*half]
    verts = [(p.x, p.y, sz + .004 + .006*(p - root).length) for p in outline]
    mesh("Ribbon tail", verts, [(0, 1, 2), (0, 2, 4), (2, 3, 4)], ribbon, thickness=.006)
plate("Wax seal", blob, sz - .006, .038, amber, .016, 4)
ring = [(SX + .74*R*math.cos(k/40*tau), SY + .74*R*math.sin(k/40*tau)) for k in range(40)]
inner = [(SX + .60*R*math.cos(k/40*tau), SY + .60*R*math.sin(k/40*tau)) for k in range(40)]
rim = plate("Pressed seal rim", ring, sz + .030, .010, gold, .004, 2)
hole = plate("Seal well", inner, sz + .029, .013, amber, .004, 2)
rim.modifiers.clear()
bool_mod = rim.modifiers.new("Ring", "BOOLEAN")
bool_mod.object, bool_mod.operation = hole, "DIFFERENCE"
bpy.context.view_layer.objects.active = rim
bpy.ops.object.modifier_apply(modifier=bool_mod.name)
bpy.data.objects.remove(hole, do_unlink=True)
rim.modifiers.new("Weighted normals", "WEIGHTED_NORMAL").keep_sharp = True
flame = [(0,-.065),(.029,-.048),(.038,-.023),(.035,.002),(.016,.028),(.018,.003),
         (.010,-.011),(.009,.018),(-.005,.041),(.002,.078),(-.020,.052),(-.033,.022),
         (-.040,-.014),(-.030,-.045)]
plate("Pressed flame", [(SX + x*1.05, SY - .004 + y*1.05) for x, y in flame], sz + .030, .010, gold, .003, 2)

# Stand the leaf up, leaning back and turned a little, like a page held up to the light.
pose = Matrix.Translation((0, 0, .36)) @ Euler((math.radians(52), 0, math.radians(14))).to_matrix().to_4x4() \
    @ Euler((0, 0, math.radians(-9))).to_matrix().to_4x4()
for obj in model.objects:
    obj.matrix_world = pose @ obj.matrix_world


def aim(obj, target):
    obj.rotation_euler = (Vector(target)-obj.location).to_track_quat("-Z","Y").to_euler()


def lamp(name, pos, color, energy, size):
    data = bpy.data.lights.new(name, "AREA")
    data.color, data.energy, data.shape, data.size = color, energy, "DISK", size
    obj = bpy.data.objects.new(name, data)
    scene.collection.objects.link(obj)
    obj.location = pos
    aim(obj, (0,0,.36))


camera = bpy.data.objects.new("Three-quarter view", bpy.data.cameras.new("Three-quarter view"))
scene.collection.objects.link(camera)
camera.location = (1.39,-2.20,1.54)
camera.data.type = "ORTHO"
aim(camera, (0,0,.36))
scene.camera = camera
lamp("Warm key", (.2,-2.4,3.1),(1,.82,.67),410,2.4)
lamp("Cool fill", (-2,-.9,1.7),(.56,.71,1),160,2.0)
lamp("Edge light", (1.4,1.5,2.3),(1,.71,.47),340,1.8)

# Frame the whole subject: fit the ortho window to its projected bounds.
depsgraph = bpy.context.evaluated_depsgraph_get()
view = camera.matrix_world.inverted()
points = []
for obj in model.objects:
    evaluated = obj.evaluated_get(depsgraph)
    data = evaluated.to_mesh()
    points += [view @ (obj.matrix_world @ v.co) for v in data.vertices]
    evaluated.to_mesh_clear()
xs, ys = [p.x for p in points], [p.y for p in points]
span = max(max(xs) - min(xs), max(ys) - min(ys)) / .9
camera.data.ortho_scale = span
camera.data.shift_x = (max(xs) + min(xs)) / 2 / span
camera.data.shift_y = (max(ys) + min(ys)) / 2 / span

scene.world = bpy.data.worlds.new("Studio")
scene.world.use_nodes = True
scene.world.node_tree.nodes["Background"].inputs["Color"].default_value = (.075,.091,.105,1)
scene.world.node_tree.nodes["Background"].inputs["Strength"].default_value = .47
scene.render.engine = "CYCLES"
scene.cycles.samples = 32
scene.cycles.use_denoising = True
scene.render.image_settings.file_format = "PNG"
scene.render.image_settings.color_mode = "RGBA"
scene.render.resolution_x = scene.render.resolution_y = 256
scene.render.resolution_percentage = 100
scene.render.film_transparent = True
scene.render.filepath = str(ROOT/"assets/icons/ledger-page.png")
bpy.ops.render.render(write_still=True)
