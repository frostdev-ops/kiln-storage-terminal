"""Regenerate a Flame Relay look's source, rigid game mesh and inventory icon in Blender.

    blender -b -t 4 --python art/build_relay.py               the stone relay (flame-relay)
    blender -b -t 4 --python art/build_relay.py -- sconce     the wall sconce (flame-relay-sconce)
    blender -b -t 4 --python art/build_relay.py -- brazier    the brazier (flame-relay-brazier)
    blender -b -t 4 --python art/build_relay.py -- hanging    the hanging lantern (flame-relay-hanging)

Every look shares the stone relay's materials, its antler crown and its amber crystal. Axes in Blender: +Z up.
A wall look stands on the wall at the origin and comes out of it along -Y (the game's +Z); a ceiling look hangs
from the origin down -Z. The script prints each look's flame, the crystal point Kiln's motes leave from, in the
game's model space (LedgerReach.RelayLooks).
"""
import math
import struct
import sys
from pathlib import Path

import bpy
import numpy as np
from mathutils import Vector

ROOT = Path(__file__).resolve().parent.parent
ARGS = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
LOOK = ARGS[0] if ARGS else "stone"
STEMS = {"stone": "flame-relay", "sconce": "flame-relay-sconce", "brazier": "flame-relay-brazier",
         "hanging": "flame-relay-hanging"}
if LOOK not in STEMS:
    raise SystemExit(f"unknown look {LOOK!r}: one of {', '.join(STEMS)}")
STEM = STEMS[LOOK]
TITLES = {"stone": "Flame Relay | stone, cage and amber", "sconce": "Flame Relay Sconce | wall plate, arm and amber",
          "brazier": "Flame Relay Brazier | tripod, bowl and amber", "hanging": "Hanging Flame Relay | chain, cage and amber"}
bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.context.preferences.filepaths.save_version = 0
scene = bpy.context.scene
scene.unit_settings.system = "METRIC"
scene.view_settings.look = "AgX - Medium High Contrast"
model = bpy.data.collections.new(TITLES[LOOK])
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




def moved(obj, at):
    obj.location = at
    return obj


def slab(name, outline, y0, y1, mat, bevel=.002):
    """A flat piece on the wall: a convex outline of (x, z) points, from y0 out to y1 (toward -Y)."""
    n = len(outline)
    verts = [(x, y0, z) for x, z in outline] + [(x, y1, z) for x, z in outline]
    faces = [tuple(range(n)), tuple(reversed(range(n, 2*n)))]
    faces += [(i, n+i, n+(i+1) % n, (i+1) % n) for i in range(n)]
    return shape(name, verts, faces, mat, bevel)


def stud(name, x, z, y, width, height, mat):
    """A diamond-headed pin standing out of a wall face at depth y."""
    ring = [(x, y, z-height/2), (x+width/2, y, z), (x, y, z+height/2), (x-width/2, y, z)]
    verts = ring + [(x, y-.004, z)]
    return shape(name, verts, [(0,4,1),(1,4,2),(2,4,3),(3,4,0),(0,1,2,3)], mat)


def sweep(name, path, mat, side=(1,0,0), closed=False, bevel=.0012):
    """A forged bar along a path of (point, width, thickness): the width lies along `side`, squared to the path."""
    points = [Vector(p) for p, _, _ in path]
    n = len(points)
    verts = []
    for i, (p, width, thick) in enumerate(path):
        before = points[(i-1) % n] if closed else points[max(i-1, 0)]
        after = points[(i+1) % n] if closed else points[min(i+1, n-1)]
        tangent = (after - before).normalized()
        across = Vector(side)
        across = (across - tangent*across.dot(tangent)).normalized()
        normal = tangent.cross(across)
        for s, u in ((-1,-1), (1,-1), (1,1), (-1,1)):
            verts.append(tuple(points[i] + across*(s*width/2) + normal*(u*thick/2)))
    faces = []
    for j in range(n if closed else n-1):
        a, b = j*4, ((j+1) % n)*4
        faces.extend((a+i, a+(i+1) % 4, b+(i+1) % 4, b+i) for i in range(4))
    if not closed:
        faces = [(3,2,1,0)] + faces + [tuple(range(len(verts)-4, len(verts)))]
    return shape(name, verts, faces, mat, bevel)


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



# The stone relay's crystal, and its antler crown, as the other looks reuse them at their own scale.
CRYSTAL = [("Amber signal crystal", [(.500,-.006,0,.046,.15),(.563,-.007,0,.075,.34),
                                      (.641,.009,.004,.066,.44),(.690,.013,.007,.046,.53),
                                      (.751,-.018,.010,.002,.71)], 7, 45),
           ("Split ember", [(.508,.043,.002,.017,.3),(.554,.059,-.006,.026,.43),
                            (.600,.066,-.006,.021,.58),(.641,.079,.002,.001,.73)], 5, 33),
           ("Lower amber spall", [(.504,-.041,.019,.016,0),(.532,-.052,.021,.024,.2),
                                  (.570,-.062,.026,.020,.33),(.609,-.068,.018,.001,.48)], 5, 55)]
CRYSTAL_FOOT, FLAME_HEIGHT = .500, .72  # the stone relay's crystal foot and its flame (RelayFlame.CrystalHeight)
STANCHION = [(.379,.147,.055,.026,-.006),(.424,.168,.061,.031,-.004),(.484,.176,.044,.024,.005),
             (.551,.169,.029,.020,.017),(.610,.147,.027,.019,.026),(.651,.137,.031,.018,.022),
             (.681,.128,.021,.015,.014),(.706,.111,.005,.008,.002)]
TINE = [(.548,.167,.024,.016,.017),(.589,.159,.020,.013,.001),(.618,.147,.014,.012,-.021),(.639,.135,.003,.005,-.034)]


def crystal(center, scale, foot):
    """The stone relay's three shards at `scale`, the main crystal's foot `foot` above center; returns the flame."""
    cx, cy, cz = center
    for name, sections, sides, seed in CRYSTAL:
        shard(name, [((z-CRYSTAL_FOOT)*scale + cz + foot, x*scale + cx, y*scale + cy, r*scale, twist)
                     for z, x, y, r, twist in sections], sides, seed)
    return Vector((cx, cy, cz + foot + (FLAME_HEIGHT-CRYSTAL_FOOT)*scale))


def crown(center, scale, inset, foot, ribs=4):
    """The stone relay's antler stanchions, spines and returning tines at `scale`, `inset` nearer the axis."""
    def fit(profile):
        return [((z-STANCHION[0][0])*scale + foot, r*scale - inset, w*scale, d*scale, bias*scale)
                for z, r, w, d, bias in profile]
    for i in range(ribs):
        a = math.tau*i/ribs + math.pi/4
        profile = fit(STANCHION)
        moved(blade("Forged cage stanchion", a, profile, bronze), center)
        moved(blade("Hammered spine", a, [(z,r+d*.49,w*.24,.004*scale,bias) for z,r,w,d,bias in profile], brass, .0008), center)
        moved(blade("Returning tine", a, fit(TINE), bronze), center)



def build_stone():
    """The stone relay as 0.6.0 shipped it."""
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


    shard("Amber signal crystal", [(.500,-.006,0,.046,.15),(.563,-.007,0,.075,.34),
                                  (.641,.009,.004,.066,.44),(.690,.013,.007,.046,.53),
                                  (.751,-.018,.010,.002,.71)], 7, 45)
    shard("Split ember", [(.508,.043,.002,.017,.3),(.554,.059,-.006,.026,.43),
                           (.600,.066,-.006,.021,.58),(.641,.079,.002,.001,.73)], 5, 33)
    shard("Lower amber spall", [(.504,-.041,.019,.016,0),(.532,-.052,.021,.024,.2),
                                 (.570,-.062,.026,.020,.33),(.609,-.068,.018,.001,.48)], 5, 55)

    return Vector((0, 0, FLAME_HEIGHT))


def build_sconce():
    """A carved wall plate with an amber eye, a forged arm and a small crucible holding the crystal in its crown."""
    outline = [(0,.290),(.065,.262),(.105,.200),(.122,.100),(.120,-.050),(.100,-.170),(.060,-.250),(0,-.285),
               (-.060,-.250),(-.100,-.170),(-.120,-.050),(-.122,.100),(-.105,.200),(-.065,.262)]
    slab("Wall plate", outline, 0, -.030, stone, .003)
    # Three dark lancets under an amber eye, as the stone relay's pier panels.
    lancet = [(0,.100),(.020,.078),(.024,-.150),(0,-.172),(-.024,-.150),(-.020,.078)]
    for x0 in (-.058, 0, .058):
        slab("Pier faceted panel", [(x0+x, z) for x, z in lancet], -.029, -.036, iron)
    slab("Eye setting", [(.030*math.sin(math.tau*i/8), .160 + .036*math.cos(math.tau*i/8)) for i in range(8)],
         -.029, -.037, bronze)
    for x, z in [(0,.248),(.094,.150),(-.094,.150),(.096,-.128),(-.096,-.128),(0,-.240)]:
        stud("Plate pin", x, z, -.030, .022, .020, brass)
    stud("Amber eye", 0, .160, -.037, .040, .052, honey)
    slab("Iron strap", [(-.052,-.205),(.052,-.205),(.052,-.145),(-.052,-.145)], -.038, -.047, iron)
    # The arm's boss is turned on the wall's axis: course heights become depth out of the wall.
    boss = moved(course("Arm boss", [(.044,.030),(.050,.038),(.060,.034),(.066,.024)], bronze), (0, 0, -.175))
    boss.rotation_euler = (math.pi/2, 0, 0)
    sweep("Forged arm", [((0,-.060,-.176),.034,.022),((0,-.090,-.180),.034,.022),((0,-.130,-.170),.032,.021),
                         ((0,-.170,-.142),.030,.020),((0,-.203,-.104),.028,.019),((0,-.224,-.072),.027,.018),
                         ((0,-.234,-.050),.028,.019)], bronze)
    sweep("Scroll brace", [((0,-.046,-.236),.018,.012),((0,-.085,-.234),.018,.012),((0,-.126,-.218),.017,.011),
                           ((0,-.160,-.190),.016,.011),((0,-.178,-.156),.015,.010),((0,-.176,-.128),.014,.010),
                           ((0,-.162,-.114),.012,.009),((0,-.148,-.122),.010,.008)], iron)
    for z in (-.200, -.150):
        stud("Strap rivet", .040, z, -.047, .012, .012, brass)
        stud("Strap rivet", -.040, z, -.047, .012, .012, brass)
    cup = (0, -.235, -.004)
    moved(course("Cup knop", [(-.062,.014),(-.054,.026),(-.044,.030),(-.036,.024)], bronze), cup)
    moved(course("Cup collar", [(-.040,.036),(-.034,.054),(-.018,.058),(-.012,.050)], bronze), cup)
    moved(course("Cage bowl", [(-.016,.048),(-.006,.052),(.008,.046),(.026,.058),(.034,.060)], iron), cup)
    moved(course("Crucible rim", [(.024,.059),(.031,.068),(.040,.063),(.043,.053)], brass), cup)
    moved(course("Black crystal bed", [(.038,.055),(.044,.049),(.049,.034)], slate), cup)
    moved(course("Crystal socket", [(.046,.028),(.052,.032),(.058,.026)], bronze), cup)
    for i in range(4):
        moved(cabochon("Collar pin", math.tau*i/4, .058, -.026, .020, .012, brass), cup)
    crown(cup, .66, .037, .006)
    return crystal(cup, .85, .052)


def build_brazier():
    """A stone foot and slate stem in a bronze tripod, a wide iron bowl of embers and the crystal in a tall crown."""
    course("Slab foot", [(0,.205),(.012,.222),(.030,.222),(.043,.204)], slate)
    course("Carved plinth", [(.038,.200),(.054,.207),(.076,.198),(.094,.160)], stone)
    course("Plinth shadow", [(.085,.157),(.100,.160),(.108,.150)], iron)
    course("Slate stem", [(.100,.098),(.140,.084),(.300,.064),(.470,.060),(.520,.072),(.560,.090)], slate)
    course("Lower band", [(.178,.083),(.198,.087),(.218,.083)], iron)
    course("Upper band", [(.420,.068),(.440,.072),(.460,.068)], iron)
    course("Cast collar", [(.540,.084),(.555,.110),(.585,.112),(.598,.100)], bronze)
    course("Brazier bowl", [(.592,.096),(.606,.150),(.630,.200),(.668,.236),(.700,.248),(.712,.246)], iron)
    course("Crucible rim", [(.700,.244),(.712,.260),(.728,.254),(.734,.238)], brass)
    course("Coal bed", [(.712,.236),(.726,.210),(.742,.150),(.752,.080)], slate)
    course("Crystal socket", [(.748,.050),(.758,.058),(.768,.048)], bronze)
    for i in range(3):
        a = math.tau*i/3 + math.pi/6
        ca, sa = math.cos(a), math.sin(a)
        leg = [(.210,.046,.038,.024),(.228,.110,.039,.025),(.238,.230,.037,.024),(.232,.360,.035,.023),
               (.212,.470,.033,.022),(.182,.560,.031,.021),(.150,.615,.029,.020)]
        sweep("Tripod leg", [((ca*r, sa*r, z), w, t) for r, z, w, t in leg], bronze, side=(-sa, ca, 0))
        cabochon("Leg claw", a, .226, .072, .032, .032, brass)
    for i in range(8):
        a = math.tau*(i+.5)/8
        cabochon("Bowl pin", a, .230, .655, .030, .020, brass)
        cabochon("Stem inlay", a, .066, .380, .016, .028, brass)
        cabochon("Plinth chisel", a, .210, .066, .052, .014, slate)
    # Glowing embers on the coal bed around the crystal.
    for k, (angle, r, h) in enumerate([(.3,.150,.050),(1.5,.118,.064),(2.6,.168,.040),(3.7,.134,.058),
                                       (4.9,.160,.046),(5.8,.108,.052)]):
        x, y = r*math.cos(angle), r*math.sin(angle)
        base = .752 - (r-.08)/(.236-.08)*(.752-.712)
        shard("Ember", [(base-.004, x, y, .018, 0), (base+h*.45, x, y, .021, .3), (base+h, x+.004, y, .001, .6)], 5, 60+k)
    crown((0, 0, 0), .9, -.09, .716)
    return crystal((0, 0, 0), 1, .760)


def build_hanging():
    """A carved ceiling rose, an iron chain, and a bronze lantern cage holding the crystal on its bowl."""
    course("Ceiling rose", [(-.034,.074),(-.022,.102),(-.007,.110),(0,.102)], stone)
    course("Hanging boss", [(-.064,.016),(-.056,.030),(-.042,.036),(-.030,.030)], bronze)
    for i in range(8):
        cabochon("Rose pin", math.tau*(i+.5)/8, .106, -.016, .018, .012, brass)
    pitch, length = .040, .058
    for k in range(8):
        middle = -.058 - k*pitch - length/2
        ring = []
        for j in range(16):
            t = math.tau*j/16
            u, v = math.sin(t)*.0115, math.cos(t)*(length/2 - .0045)
            ring.append(((u, 0, middle+v) if k % 2 == 0 else (0, u, middle+v), .0085, .0085))
        sweep("Chain link", ring, iron, side=(0,1,0) if k % 2 == 0 else (1,0,0), closed=True, bevel=0)
    course("Cap finial", [(-.404,.012),(-.392,.022),(-.376,.022),(-.364,.012)], bronze)
    course("Lantern cap", [(-.456,.112),(-.444,.120),(-.430,.112),(-.412,.080),(-.398,.042),(-.390,.020)], bronze)
    course("Cap band", [(-.468,.110),(-.456,.116)], iron)
    for i in range(6):
        a = math.tau*i/6
        rib = [(-.866,.090,.026,.016,0),(-.820,.118,.028,.017,0),(-.740,.134,.026,.016,0),(-.640,.136,.024,.015,0),
               (-.550,.128,.024,.015,0),(-.484,.114,.026,.016,0),(-.458,.106,.024,.015,0)]
        blade("Cage rib", a, rib, bronze)
        blade("Hammered spine", a, [(z,r+d*.49,w*.24,.004,b) for z,r,w,d,b in rib], brass, .0008)
        cabochon("Cap pin", a, .118, -.437, .020, .014, brass)
    sweep("Cage hoop", [((.137*math.cos(t), .137*math.sin(t), -.600), .010, .006)
                        for t in (math.tau*j/24 for j in range(24))], iron, side=(0,0,1), closed=True)
    course("Cage bowl", [(-.902,.030),(-.890,.062),(-.874,.088),(-.860,.100),(-.850,.104)], iron)
    course("Crucible rim", [(-.858,.100),(-.850,.112),(-.840,.108),(-.836,.094)], brass)
    course("Black crystal bed", [(-.840,.096),(-.832,.084),(-.824,.058)], slate)
    course("Crystal socket", [(-.828,.040),(-.820,.046),(-.812,.038)], bronze)
    course("Drop finial", [(-1.012,.003),(-.986,.014),(-.952,.024),(-.926,.022),(-.906,.032),(-.896,.030)], bronze)
    for i in range(6):
        cabochon("Bowl fastener", math.tau*(i+.5)/6, .100, -.872, .022, .018, iron)
    return crystal((0, 0, 0), .86, -.814)


BUILD = {"stone": build_stone, "sconce": build_sconce, "brazier": build_brazier, "hanging": build_hanging}
flame = BUILD[LOOK]()
# Blender (x, y, z) is glTF's (x, z, -y): +Y up, and a sconce's -Y out of the wall is +Z. Kiln's modelcook then
# mirrors x into the game's left-handed space, so the game's model space is (-x, z, -y).
print(f"{STEM}: flame in model space ({-flame.x + 0.0:.4f}, {flame.z:.4f}, {-flame.y:.4f})")


# Keep the source in editable pieces. Bake a single rigid mesh with one
# primitive per material and the placed origin (floor, wall or ceiling) for the game export.
bpy.ops.object.select_all(action="DESELECT")
depsgraph = bpy.context.evaluated_depsgraph_get()
low, high = Vector((1e9,)*3), Vector((-1e9,)*3)
copies = []
for obj in model.objects:
    data = bpy.data.meshes.new_from_object(obj.evaluated_get(depsgraph), depsgraph=depsgraph)
    instance = bpy.data.objects.new("Export part", data)
    scene.collection.objects.link(instance)
    instance.matrix_world = obj.matrix_world.copy()
    instance.select_set(True)
    copies.append(instance)
    for corner in obj.bound_box:
        point = obj.matrix_world @ Vector(corner)
        low, high = Vector(map(min, low, point)), Vector(map(max, high, point))
bpy.context.view_layer.objects.active = copies[0]
bpy.ops.object.join()
game_mesh = bpy.context.object
bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)
game_mesh.name = game_mesh.data.name = TITLES[LOOK].split(" | ")[0]
bpy.ops.export_scene.gltf(filepath=str(ROOT/f"assets/models/{STEM}.glb"), export_format="GLB",
                          use_selection=True, export_yup=True, export_apply=True,
                          export_lights=False, export_cameras=False, export_animations=False)
bpy.data.objects.remove(game_mesh, do_unlink=True)
bpy.data.orphans_purge(do_recursive=True)


def aim(obj, target):
    obj.rotation_euler = (target - obj.location).to_track_quat("-Z","Y").to_euler()


# The stone relay's icon camera and lights, moved to each look's middle and fitted to its size.
STONE_TARGET = Vector((0,0,.347))
target = STONE_TARGET if LOOK == "stone" else (low + high)/2
camera = bpy.data.objects.new("Inventory icon", bpy.data.cameras.new("Inventory icon"))
scene.collection.objects.link(camera)
camera.location = target + Vector((1.45,-2.8,1.32)) - STONE_TARGET
camera.data.type, camera.data.ortho_scale = "ORTHO", .858
scene.camera = camera
aim(camera, target)
if LOOK != "stone":
    bpy.context.view_layer.update()
    view = camera.matrix_world.inverted()
    corners = [view @ Vector((x, y, z)) for x in (low.x, high.x) for y in (low.y, high.y) for z in (low.z, high.z)]
    camera.data.ortho_scale = 1.1*max(max(c.x for c in corners) - min(c.x for c in corners),
                                      max(c.y for c in corners) - min(c.y for c in corners))

for name, pos, color, power, size in [
    ("Warm window", (-1.4,-2.2,2.6), (1,.84,.68), 320, 1.8),
    ("Daylight bounce", (1.15,-1.1,.9), (.54,.69,1), 65, 1.4),
    ("Copper rim", (.8,1.45,1.9), (1,.71,.42), 195, 1.0),
]:
    data = bpy.data.lights.new(name, "AREA")
    data.color, data.energy, data.shape, data.size = color, power, "DISK", size
    lamp = bpy.data.objects.new(name, data)
    scene.collection.objects.link(lamp)
    lamp.location = Vector(pos) + target - STONE_TARGET
    aim(lamp, target)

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
scene.render.filepath = f"//../assets/icons/{STEM}.png"
bpy.ops.wm.save_as_mainfile(filepath=str(ROOT/f"art/{STEM}.blend"))
bpy.ops.render.render(write_still=True)


def drop_text_chunks(path):
    """Blender writes text chunks into the PNG (one names a build-machine path): keep the image chunks only."""
    data = path.read_bytes()
    out, at = bytearray(data[:8]), 8
    while at < len(data):
        size, kind = struct.unpack(">I4s", data[at:at+8])
        if kind not in (b"tEXt", b"zTXt", b"iTXt"):
            out += data[at:at+12+size]
        at += 12 + size
    path.write_bytes(bytes(out))


drop_text_chunks(ROOT/f"assets/icons/{STEM}.png")
