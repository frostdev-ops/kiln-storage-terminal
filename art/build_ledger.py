"""Build the Flamebound Ledger with blender -b -t 4 -P art/build_ledger.py."""
import math
from pathlib import Path

import bpy
import numpy as np
from mathutils import Vector

ROOT = Path(__file__).resolve().parent.parent
bpy.ops.wm.read_factory_settings(use_empty=True)
scene = bpy.context.scene
scene.unit_settings.system = "METRIC"
scene.view_settings.look = "AgX - Medium High Contrast"
bpy.ops.object.select_all(action="SELECT")
bpy.ops.object.delete(use_global=False)
model = bpy.data.collections.new("Flamebound Ledger | game mesh")
scene.collection.children.link(model)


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
        rgba = np.ones((size, size, 4), dtype=np.float32)
        linear = np.clip(np.array(color) * (1 + grain * pattern[:, :, None]), 0, 1)
        rgba[:, :, :3] = np.where(linear <= .0031308, 12.92 * linear, 1.055 * linear**(1/2.4) - .055)
        img = bpy.data.images.new(name + " albedo", size, size)
        img.pixels.foreach_set(rgba.ravel())
        img.pack()
        node = mat.node_tree.nodes.new("ShaderNodeTexImage")
        node.image = img
        mat.node_tree.links.new(node.outputs["Color"], shader.inputs["Base Color"])
    return mat


tau = math.tau
stone = surface("Ash limestone", (.127, .112, .088), .88, grain=1.25, seed=8)
edge = surface("Dressed limestone", (.218, .177, .128), .82, grain=.81, seed=33)
iron = surface("Forged iron", (.052, .045, .035), .68, .65, grain=.75, seed=16)
bronze = surface("Worn bronze", (.364, .190, .071), .48, .62, grain=.94, seed=11)
slate = surface("Black slate", (.042, .037, .032), .77, grain=1.0, seed=56)
folio = surface("Ember-stained slate", (.068, .052, .038), .77, grain=.95, seed=62)
amber = surface("Altar amber", (.78, .153, .015), .37, .25, 1.05)
gold = surface("Flame gold", (.97, .405, .058), .28, .18, 2.4)
grooves = surface("Gilt inscriptions", (.45, .244, .076), .59, .47)


def piece(obj, name, mat):
    obj.name = name
    for collection in list(obj.users_collection):
        collection.objects.unlink(obj)
    model.objects.link(obj)
    obj.data.materials.append(mat)
    return obj


def bevel(obj, amount, segments=2):
    if amount <= 0:
        return
    bpy.context.view_layer.objects.active = obj
    mod = obj.modifiers.new("Chiseled edges", "BEVEL")
    mod.width, mod.segments = amount, segments
    bpy.ops.object.modifier_apply(modifier=mod.name)
    mod = obj.modifiers.new("Weighted normals", "WEIGHTED_NORMAL")
    mod.keep_sharp = True


def box(name, pos, dim, mat, radius=.012, tilt=0):
    bpy.ops.mesh.primitive_cube_add(size=1, location=pos, rotation=(tilt, 0, 0))
    obj = piece(bpy.context.object, name, mat)
    obj.dimensions = dim
    bpy.ops.object.transform_apply(location=False, rotation=False, scale=True)
    bevel(obj, radius)
    return obj


def mesh(name, verts, faces, mat, rounding=0):
    data = bpy.data.meshes.new(name)
    data.from_pydata(verts, [], faces)
    data.update()
    obj = bpy.data.objects.new(name, data)
    model.objects.link(obj)
    obj.data.materials.append(mat)
    if rounding:
        bpy.context.view_layer.objects.active = obj
        obj.select_set(True)
        bevel(obj, rounding)
        obj.select_set(False)
    return obj


def course(name, bottom, top, lower, upper, mat, cut=.08):
    def ring(z, width, depth):
        x, y = width / 2, depth / 2
        c = min(cut, x / 2, y / 2)
        return [(-x+c,-y,z),(x-c,-y,z),(x,-y+c,z),(x,y-c,z),
                (x-c,y,z),(-x+c,y,z),(-x,y-c,z),(-x,-y+c,z)]
    vertices = ring(bottom, *lower) + ring(top, *upper)
    faces = [tuple(reversed(range(8))), tuple(range(8, 16))]
    faces += [(i, (i+1)%8, (i+1)%8+8, i+8) for i in range(8)]
    obj = mesh(name, vertices, faces, mat, .008)
    bpy.ops.object.select_all(action="DESELECT")
    obj.select_set(True)
    bpy.context.view_layer.objects.active = obj
    bpy.ops.object.mode_set(mode="EDIT")
    bpy.ops.mesh.select_all(action="SELECT")
    bpy.ops.uv.smart_project(island_margin=.02)
    bpy.ops.object.mode_set(mode="OBJECT")
    return obj


course("Footing", .006, .068, (.88,.56), (.84,.52), edge)
course("Plinth", .069, .145, (.80,.49), (.72,.46), stone)
course("Carved register", .140, .446, (.70,.43), (.76,.49), stone)
course("Crown band", .417, .483, (.78,.50), (.83,.53), edge)
course("Bronze collar", .460, .493, (.79,.51), (.82,.52), bronze)
for side in (-1, 1):
    box("Split buttress", (side*.307,-.206,.282), (.131,.112,.278), edge, .026)
    box("Bronze cheek plate", (side*.307,-.268,.292), (.065,.023,.191), bronze, .009)
    box("Dark channel bed", (side*.307,-.282,.292), (.027,.009,.162), iron, .006)
    box("Inset gold channel", (side*.307,-.290,.305), (.010,.004,.12), amber, .003)
    for y in (-.225,.218):
        box("Iron foot shoe", (side*.361,y,.069), (.121,.094,.12), iron, .011)
    for z in (.20, .384):
        box("Hammered cheek rivet", (side*.307,-.291,z), (.028,.016,.030), grooves, .008)

# The sloped black reading stone sits above a sealed front fire chamber.
box("Recessed chamber", (0,-.231,.280), (.424,.055,.216), iron, .038)
box("Raised bronze chamber rim", (0,-.263,.280), (.347,.034,.177), bronze, .031)
box("Black chamber bed", (0,-.282,.280), (.301,.018,.137), slate, .024)
tilt = .29
box("Lectern mount", (0,.002,.53), (.827,.474,.116), iron, .028, tilt)
box("Bronze frame", (0,.002,.579), (.803,.450,.053), bronze, .021, tilt)
box("Slate folio base", (0,.000,.598), (.742,.386,.043), slate, .012, tilt)

# Inlays use explicit surface geometry, which survives the rigid-model cook.
def line(name, a, b, width, mat):
    a, b = Vector(a), Vector(b)
    obj = box(name, (a+b)*.5, (width,width,(b-a).length), mat, width*.18)
    obj.rotation_euler = (b-a).to_track_quat("Z","Y").to_euler()


def face(x,y,h=.012):
    return (x, math.cos(tilt)*y-math.sin(tilt)*h, .626+math.sin(tilt)*y+math.cos(tilt)*h)


def trace(name, points, width, mat, coords):
    for a,b in zip(points,points[1:]):
        line(name, coords(*a), coords(*b), width, mat)


def shaped_plate(name, outline, coords, material, rounding):
    """Extrude a planar polygon, with projected UVs for packed albedo."""
    verts = [coords(x, y, h) for h in (0, 1) for x, y in outline]
    n = len(outline)
    faces = [tuple(reversed(range(n))), tuple(range(n, n*2))]
    faces += [(i, (i+1) % n, (i+1) % n + n, i+n) for i in range(n)]
    obj = mesh(name, verts, faces, material)
    uv = obj.data.uv_layers.new()
    for loop in obj.data.loops:
        x, y = outline[loop.vertex_index % n]
        uv.data[loop.index].uv = (x / .46 + .5, y / .38 + .5)
    if rounding:
        bpy.context.view_layer.objects.active = obj
        bevel(obj, rounding)
    return obj


seal = [(0,-.105),(.078,-.020),(.078,.048),(0,.133),(-.078,.048),(-.078,-.020)]
shaped_plate("Raised flame seal", seal, lambda x,y,h: face(x,y,-.011+h*.022), bronze, .005)
trace("Seal keyline", [*((x*.83,y*.83) for x,y in seal), (0, -.105*.83)], .006, iron, face)
flame = [(0,-.065),(.029,-.048),(.038,-.023),(.035,.002),(.016,.028),(.018,.003),
         (.010,-.011),(.009,.018),(-.005,.041),(.002,.078),(-.020,.052),(-.033,.022),
         (-.040,-.014),(-.030,-.045)]
shaped_plate("Carved fire mark", flame, lambda x,y,h: face(x,y,.011+h*.008), gold, .0015)
trace("Ember inlay", [(-.008,-.046),(-.017,-.031),(-.014,-.003),(.001,-.023),(.015,-.020)], .006, amber,
      lambda x,y: face(x,y,.021))

for side in (-1,1):
    leaf = [(.013,-.141),(.095,-.163),(.306,-.152),(.350,-.124),(.349,.131),
            (.308,.155),(.106,.158),(.021,.124)]
    shaped_plate("Carved ledger leaf", leaf if side > 0 else leaf[::-1],
                 lambda x,y,h: face(side*x,y,-.017+h*(.018+.015*(.35-x))),
                 folio, .006)
    trace("Border engraving", [(side*.099,-.128),(side*.303,-.119),(side*.323,-.101),
                               (side*.323,.114),(side*.300,.128),(side*.094,.128)], .004, grooves,
          lambda x,y: face(x,y,.007))
    for i in range(4):
        y = .088 - i*.049
        x = side*.115
        trace("Binding sigil", [(x,y-.013),(x+side*.014,y),(x,y+.013),(x-side*.011,y),(x,y-.013)],
              .0048, amber, face)
        trace("Chiseled register lines", [(x+side*.034,y+.006),(x+side*(.153-i*.009),y+.006)], .004,
              grooves, lambda a,b: face(a,b,.009))
        trace("Chiseled register lines", [(x+side*.034,y-.007),(x+side*(.128-(i%2)*.012),y-.007)], .003,
              grooves, lambda a,b: face(a,b,.009))
    corners = [[(.304,-.166),(.349,-.164),(.363,-.150),(.364,-.109),(.345,-.104),(.332,-.139),(.304,-.147)],
               [(.304,.166),(.318,.147),(.343,.137),(.344,.106),(.362,.106),(.363,.154),(.341,.172)]]
    for clip in corners:
        shaped_plate("Cast bronze page clasp", clip if side > 0 else clip[::-1],
                     lambda x,y,h: face(side*x,y,-.005+h*.019), bronze, .004)

    trace("Binding conduit",[(side*.117,.013),(side*.080,.013),(side*.049,.039)], .008,
          amber, lambda x,z: (x,-.297,.255+z))
    trace("Chiseled side ornament", [(-.133,.244),(-.070,.204),(.105,.204),(.148,.254),
                                    (.113,.307),(-.036,.307),(-.080,.283)], .005,
          grooves, lambda y,z: (side*(.353+(z-.140)*(.03/.306)),y,z))

# A rough-cut amber crystal cradled under the writing surface.
outline = [(-.036,.239),(.011,.225),(.046,.255),(.040,.302),(-.012,.339),(-.049,.283)]
shaped_plate("Crown of the hearth", [(x*1.13, .282+(z-.282)*1.13) for x,z in outline],
             lambda x,z,h: (x,-.290-h*.016,z), bronze, .004)
verts = [(x,-.304,z) for x,z in outline]
verts += [(-.019,-.328,.270),(-.005,-.338,.303),(.024,-.329,.269)]
crystal = mesh("Hearth crystal", verts,
               [(0,1,6),(1,2,8),(1,8,6),(2,3,8),(3,4,7),(3,7,8),(4,5,7),(5,0,6),(5,6,7),(6,8,7)],
               amber)
crystal.data.materials.append(gold)
crystal.data.polygons[4].material_index = 1
crystal.data.polygons[7].material_index = 1

bpy.ops.object.select_all(action="DESELECT")
for obj in model.objects:
    obj.select_set(True)
bpy.ops.export_scene.gltf(filepath=str(ROOT/"assets/models/flamebound-ledger.glb"), export_format="GLB",
                         use_selection=True, export_yup=True, export_apply=True, export_lights=False,
                         export_cameras=False)

# Neutral studio views. These lights and backdrop are not in the game model.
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
camera.data.ortho_scale = 1.24
aim(camera, (0,0,.34))
scene.camera = camera
lamp("Warm key", (.2,-2.4,3.1),(1,.82,.67),410,2.4)
lamp("Cool fill", (-2,-.9,1.7),(.56,.71,1),160,2.0)
lamp("Edge light", (1.4,1.5,2.3),(1,.71,.47),340,1.8)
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
scene.render.filepath = str(ROOT/"assets/icons/flamebound-ledger.png")
bpy.ops.render.render(write_still=True)

# A separate presentation render with an untextured stage.
stage_mat = surface("Studio stage", (.031,.034,.039), .87)
bpy.ops.mesh.primitive_plane_add(size=200, location=(0,0,-.004))
bpy.context.object.name = "Preview stage"
bpy.context.object.data.materials.append(stage_mat)
scene.render.film_transparent = False
scene.render.resolution_x, scene.render.resolution_y = 1100, 900
camera.data.ortho_scale = 1.46
scene.render.filepath = "//flamebound-ledger.png"
bpy.ops.wm.save_as_mainfile(filepath=str(ROOT/"art/flamebound-ledger.blend"))
bpy.ops.render.render(write_still=True)
