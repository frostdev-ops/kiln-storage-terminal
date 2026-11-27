"""Regenerate the Flame Relay source, rigid game mesh and inventory icon in Blender."""
import math
from pathlib import Path

import bpy
import numpy as np
from mathutils import Vector

ROOT = Path(__file__).resolve().parent.parent
bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.context.preferences.filepaths.save_version = 0
scene = bpy.context.scene
scene.unit_settings.system = "METRIC"
scene.view_settings.look = "AgX - Medium High Contrast"
model = bpy.data.collections.new("Flame Relay | stone, cage and amber")
scene.collection.children.link(model)


def material(name, color, roughness, metal=0, *, glow=0, flecks=None, seed=0):
    mat = bpy.data.materials.new(name)
    mat.diffuse_color = (*color, 1)
    mat.use_nodes = True
    shader = mat.node_tree.nodes.get("Principled BSDF")
    shader.inputs["Base Color"].default_value = (*color, 1)
    shader.inputs["Roughness"].default_value = roughness
    shader.inputs["Metallic"].default_value = metal
    shader.inputs["Emission Color"].default_value = (*color, 1)
    shader.inputs["Emission Strength"].default_value = glow
    if flecks:
        # Seamless coarse staining, mineral grains and smaller tool streaks. A packed
        # albedo works in both the offline icon and Kiln's rigid-model material cook.
        size = 128  # Kiln requires a power-of-two albedo.
        x, y = np.meshgrid(np.arange(size) / size, np.arange(size) / size)
        rng = np.random.default_rng(seed)
        signal = np.zeros((size, size))
        for freq, weight in ((2, .75), (5, .40), (10, .31), (22, .24), (43, .19)):
            a, b = rng.uniform(0, math.tau, 2)
            signal += weight * np.sin(freq*x*math.tau + a) * np.cos((freq+1)*y*math.tau + b)
        speckle = rng.normal(0, .09, (size, size))
        patina = np.clip((signal - .14) * .91, 0, .84)[:, :, None]
        color_grid = np.array(color) * (1 - patina) + np.array(flecks) * patina
        color_grid *= 1 + (.24*signal + speckle)[:, :, None]
        rgba = np.ones((size, size, 4), dtype=np.float32)
        rgba[:, :, :3] = np.clip(color_grid, 0, 1)**(1/2.2)
        img = bpy.data.images.new(name + " albedo", size, size)
        img.pixels.foreach_set(rgba.ravel())
        img.pack()
        texture = mat.node_tree.nodes.new("ShaderNodeTexImage")
        texture.image = img
        mat.node_tree.links.new(texture.outputs["Color"], shader.inputs["Base Color"])
    return mat


stone = material("Carved limestone", (.24,.20,.143), .88, flecks=(.064,.063,.056), seed=12)
slate = material("Basalt slate", (.049,.061,.065), .83, flecks=(.10,.106,.094), seed=16)
iron = material("Forged iron", (.043,.039,.032), .67, .56, flecks=(.109,.069,.039), seed=31)
bronze = material("Bronze", (.265,.132,.052), .54, .67, flecks=(.056,.125,.109), seed=27)
brass = material("Burnished ridges", (.394,.206,.074), .40, .68, flecks=(.222,.129,.051), seed=8)
amber = material("Kindled amber", (.66,.115,.012), .30, .13, glow=.53)
honey = material("Honey facets", (.87,.325,.036), .28, .1, glow=.76)
cinder = material("Smoked amber", (.203,.035,.007), .33, .14, glow=.2)


def shape(name, verts, faces, mat, bevel=0, uv_scale=.18):
    data = bpy.data.meshes.new(name)
    data.from_pydata(verts, [], faces)
    data.materials.append(mat)
    data.update()
    # Box projection in physical units keeps the mineral pattern at the same scale
    # on the cast stanchions and the flat faces of the footing.
    layer = data.uv_layers.new()
    for face in data.polygons:
        axis = max(range(3), key=lambda n: abs(face.normal[n]))
        uv_axes = ((1,2),(0,2),(0,1))[axis]
        for i in face.loop_indices:
            point = data.vertices[data.loops[i].vertex_index].co
            layer.data[i].uv = (point[uv_axes[0]]/uv_scale, point[uv_axes[1]]/uv_scale)
    obj = bpy.data.objects.new(name, data)
    model.objects.link(obj)
    if bevel:
        edge = obj.modifiers.new("Chisel the arrises", "BEVEL")
        edge.width, edge.segments = bevel, 1
        obj.modifiers.new("Flat face normals", "WEIGHTED_NORMAL").keep_sharp = True
    return obj


def course(name, profile, mat, sides=8, bevel=.002):
    """Turn a closed profile of (height, circumradius) on the stonecutter's axis."""
    verts = []
    for z, radius in profile:
        for i in range(sides):
            a = math.tau*(i+.5)/sides
            verts.append((radius*math.cos(a), radius*math.sin(a), z))
    n = len(profile)
    faces = [tuple(reversed(range(sides)))]
    for j in range(n-1):
        for i in range(sides):
            a = j*sides + i
            b = j*sides + (i+1)%sides
            faces.append((a,b,b+sides,a+sides))
    faces.append(tuple(range((n-1)*sides, n*sides)))
    return shape(name, verts, faces, mat, bevel)


def radial(angle, radius, cross, z):
    ca, sa = math.cos(angle), math.sin(angle)
    return (ca*radius - sa*cross, sa*radius + ca*cross, z)


def blade(name, angle, profile, mat, bevel=.0022):
    """A forged rib or carved panel. Each station fixes its width and wall thickness."""
    verts = []
    for z, r, width, thickness, bias in profile:
        verts.extend(radial(angle, r+dr, bias+dv, z) for dr,dv in
                     [(-thickness/2,-width/2), (thickness/2,-width/2),
                      (thickness/2,width/2), (-thickness/2,width/2)])
    faces = [(3,2,1,0)]
    for first in range(0, len(verts)-4, 4):
        faces.extend((first+i, first+(i+1)%4, first+(i+1)%4+4, first+i+4) for i in range(4))
    faces.append(tuple(range(len(verts)-4, len(verts))))
    return shape(name, verts, faces, mat, bevel)


def cabochon(name, angle, r, z, width, height, mat):
    # Diamond-headed pins and short punched lozenges in the foot and the collar.
    ring = [(0,-height/2), (width/2,0), (0,height/2), (-width/2,0)]
    verts = [radial(angle, r, x, z+y) for x,y in ring]
    verts.append(radial(angle, r+.004, 0, z))
    return shape(name, verts, [(0,1,4),(1,2,4),(2,3,4),(3,0,4),(3,2,1,0)], mat)


# Three stepped beds with visible mortar lines. The original foot spans 0.447 m.
course("Slab foot", [(0,.225),(.012,.242),(.032,.242),(.045,.224)], slate)
course("Carved plinth", [(.040,.221),(.055,.229),(.079,.221),(.098,.187)], stone)
course("Plinth shadow", [(.087,.184),(.105,.188),(.113,.179)], iron)
course("Upper plinth", [(.104,.193),(.129,.188),(.157,.154)], stone)
course("Eight-sided pier", [(.139,.153),(.185,.143),(.304,.109),(.337,.116),(.364,.150)], slate)
course("Neck moulding", [(.336,.115),(.343,.142),(.355,.151),(.364,.149)], stone)
course("Collar gasket", [(.357,.145),(.372,.147)], iron)
course("Cast collar", [(.366,.145),(.375,.163),(.398,.163),(.406,.152)], bronze)
course("Cage bowl", [(.399,.138),(.412,.140),(.428,.128),(.465,.148),(.477,.149)], iron)
course("Crucible rim", [(.459,.147),(.470,.159),(.483,.151),(.487,.137)], brass)
course("Black crystal bed", [(.478,.139),(.488,.130),(.494,.095)], slate)
course("Crystal socket", [(.490,.080),(.500,.087),(.509,.076)], bronze)

for side in range(8):
    a = math.tau*side/8
    # Recessed dark stone behind pale shaped fretwork. The stepped tail ends
    # in a pendant at the foot of each face.
    blade("Pier faceted panel", a,
          [(.153,.140,.053,.008,0),(.176,.136,.074,.009,0),(.284,.107,.050,.009,0),
           (.316,.105,.031,.009,0),(.331,.108,.005,.006,0)], iron)
    for handed in (-1,1):
        blade("Limestone fork", a,
              [(.157,.139,.009,.012,handed*.027),(.187,.136,.018,.016,handed*.035),
               (.280,.112,.013,.014,handed*.023),(.311,.108,.010,.012,handed*.010),
               (.323,.109,.003,.008,0)], stone)
    cabochon("Pier inlay", a, .133, .202, .022, .033, brass)
    cabochon("Collar pin", a, .152, .386, .028, .016, brass)
    cabochon("Plinth chisel", a, .210, .066, .052, .014, slate)

# Four swept bronze antlers cradle the crystal. A darker iron ridge and small
# burnished spine on each rib keep its silhouette readable under neutral light.
for i in range(4):
    a = math.tau*i/4 + math.pi/4
    profile = [(.379,.147,.055,.026,-.006),(.424,.168,.061,.031,-.004),
               (.484,.176,.044,.024,.005),(.551,.169,.029,.020,.017),
               (.610,.147,.027,.019,.026),(.651,.137,.031,.018,.022),
               (.681,.128,.021,.015,.014),(.706,.111,.005,.008,.002)]
    blade("Forged cage stanchion", a, profile, bronze)
    blade("Hammered spine", a, [(z,r+d*.49,w*.24,.004,bias) for z,r,w,d,bias in profile], brass, .0008)
    cabochon("Bowl fastener", a, .179, .424, .031, .026, iron)
    blade("Claw inside", a, [(.449,.146,.035,.014,-.004),(.480,.163,.030,.013,.004),
                             (.526,.161,.013,.012,.012)], iron)
    # A short opposed branch on the shoulder gives the cage its forked crown.
    blade("Returning tine", a, [(.548,.167,.024,.016,.017),(.589,.159,.020,.013,.001),
                                (.618,.147,.014,.012,-.021),(.639,.135,.003,.005,-.034)], bronze)


def shard(name, sections, sides, seed):
    # Staggered helical rings and off-centre tips give each cut face its own
    # angle. Discrete warm and smoked facets survive the model cook.
    rng = np.random.default_rng(seed)
    verts = []
    for z,x,y,r,twist in sections:
        for i in range(sides):
            a = i*math.tau/sides + twist
            k = r * rng.uniform(.88,1.08)
            verts.append((x+k*math.cos(a), y+k*math.sin(a)*.87, z))
    faces = [tuple(reversed(range(sides)))]
    for j in range(len(sections)-1):
        for i in range(sides):
            p, q = j*sides+i, j*sides+(i+1)%sides
            faces.extend([(p,q,q+sides), (p,q+sides,p+sides)])
    faces.append(tuple(range(len(verts)-sides,len(verts))))
    shard_obj = shape(name, verts, faces, amber)
    shard_obj.data.materials.append(honey)
    shard_obj.data.materials.append(cinder)
    for i,face in enumerate(shard_obj.data.polygons):
        row = (i-1)//(2*sides)
        side = ((i-1)//2)%sides
        if side == 0 or (side == sides-2 and row >= 1) or (side == sides-3 and i%2 and row == 2):
            face.material_index = 1
        elif (side == 2 and row < 2) or (side == sides-1 and not i%2 and row == 0):
            face.material_index = 2


shard("Amber signal crystal", [(.500,-.006,0,.046,.15),(.563,-.007,0,.075,.34),
                              (.641,.009,.004,.066,.44),(.690,.013,.007,.046,.53),
                              (.751,-.018,.010,.002,.71)], 7, 45)
shard("Split ember", [(.508,.043,.002,.017,.3),(.554,.059,-.006,.026,.43),
                       (.600,.066,-.006,.021,.58),(.641,.079,.002,.001,.73)], 5, 33)
shard("Lower amber spall", [(.504,-.041,.019,.016,0),(.532,-.052,.021,.024,.2),
                             (.570,-.062,.026,.020,.33),(.609,-.068,.018,.001,.48)], 5, 55)

# Keep the source in editable pieces. Bake a single rigid mesh with one
# primitive per material and an origin at floor level for the game export.
bpy.ops.object.select_all(action="DESELECT")
depsgraph = bpy.context.evaluated_depsgraph_get()
copies = []
for obj in model.objects:
    data = bpy.data.meshes.new_from_object(obj.evaluated_get(depsgraph), depsgraph=depsgraph)
    instance = bpy.data.objects.new("Export part", data)
    scene.collection.objects.link(instance)
    instance.matrix_world = obj.matrix_world.copy()
    instance.select_set(True)
    copies.append(instance)
bpy.context.view_layer.objects.active = copies[0]
bpy.ops.object.join()
game_mesh = bpy.context.object
game_mesh.name = "Flame Relay"
game_mesh.data.name = "Flame Relay"
bpy.ops.export_scene.gltf(filepath=str(ROOT/"assets/models/flame-relay.glb"), export_format="GLB",
                          use_selection=True, export_yup=True, export_apply=True,
                          export_lights=False, export_cameras=False, export_animations=False)
bpy.data.objects.remove(game_mesh, do_unlink=True)
bpy.data.orphans_purge(do_recursive=True)


def aim(obj):
    obj.rotation_euler = (Vector((0,0,.347)) - obj.location).to_track_quat("-Z","Y").to_euler()


camera = bpy.data.objects.new("Inventory icon", bpy.data.cameras.new("Inventory icon"))
scene.collection.objects.link(camera)
camera.location = (1.45,-2.8,1.32)
camera.data.type, camera.data.ortho_scale = "ORTHO", .858
scene.camera = camera
aim(camera)

for name, pos, color, power, size in [
    ("Warm window", (-1.4,-2.2,2.6), (1,.84,.68), 320, 1.8),
    ("Daylight bounce", (1.15,-1.1,.9), (.54,.69,1), 65, 1.4),
    ("Copper rim", (.8,1.45,1.9), (1,.71,.42), 195, 1.0),
]:
    data = bpy.data.lights.new(name, "AREA")
    data.color, data.energy, data.shape, data.size = color, power, "DISK", size
    lamp = bpy.data.objects.new(name, data)
    scene.collection.objects.link(lamp)
    lamp.location = pos
    aim(lamp)

scene.world = bpy.data.worlds.new("Studio")
scene.world.use_nodes = True
bg = scene.world.node_tree.nodes["Background"]
bg.inputs["Color"].default_value = (.102,.123,.143,1)
bg.inputs["Strength"].default_value = .45
scene.render.engine = "CYCLES"
scene.cycles.samples = 40
scene.cycles.use_denoising = True
scene.render.film_transparent = True
scene.render.image_settings.color_mode = "RGBA"
scene.render.resolution_x = scene.render.resolution_y = 256
scene.render.resolution_percentage = 100
scene.render.filepath = "//../assets/icons/flame-relay.png"
bpy.ops.wm.save_as_mainfile(filepath=str(ROOT/"art/flame-relay.blend"))
bpy.ops.render.render(write_still=True)
