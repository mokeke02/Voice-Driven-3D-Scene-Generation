"""Render front, side and rear views of every GLB below the given folders, with one camera setup for all.

Run through Blender, usually via `run_evaluation.py views`:
  blender --background --factory-startup --python evaluation/render_mesh_views.py -- <folder or .glb> ...

Each object.glb gets view-front.png, view-side.png and view-rear.png next to it. The camera is orthographic
and fits the mesh's largest dimension, so every mesh fills the frame the same way. Front looks at the glTF +Z
side, which Blender's importer turns into -Y. Workbench rendering shows the base color texture under fixed
studio lighting.
"""
import math
import sys
from pathlib import Path

import bpy
from mathutils import Vector

VIEWS = {"front": 0, "side": 90, "rear": 180}
ELEVATION = math.radians(15)

targets = [Path(arg) for arg in sys.argv[sys.argv.index("--") + 1:]]
paths = [glb for target in targets for glb in (sorted(target.rglob("*.glb")) if target.is_dir() else [target])]
if not paths:
    sys.exit("No GLB files found in " + ", ".join(map(str, targets)))

for path in paths:
    bpy.ops.wm.read_factory_settings(use_empty=True)
    scene = bpy.context.scene
    scene.render.engine = "BLENDER_WORKBENCH"
    scene.display.shading.light = "STUDIO"
    scene.display.shading.color_type = "TEXTURE"
    scene.render.resolution_x = scene.render.resolution_y = 1024
    scene.world = bpy.data.worlds.new("Background")
    scene.world.color = (0.75, 0.75, 0.75)
    bpy.ops.import_scene.gltf(filepath=str(path))

    corners = [obj.matrix_world @ Vector(corner) for obj in scene.objects if obj.type == "MESH" for corner in obj.bound_box]
    if not corners:
        print(f"Skipped {path}: no mesh")
        continue
    low = Vector([min(c[i] for c in corners) for i in range(3)])
    high = Vector([max(c[i] for c in corners) for i in range(3)])
    center, size = (low + high) / 2, max(high - low)

    camera = bpy.data.objects.new("Camera", bpy.data.cameras.new("Camera"))
    camera.data.type = "ORTHO"
    camera.data.ortho_scale = size * 1.3
    camera.data.clip_end = size * 10
    scene.collection.objects.link(camera)
    scene.camera = camera
    for name, azimuth in VIEWS.items():
        angle = math.radians(azimuth)
        direction = Vector((math.sin(angle) * math.cos(ELEVATION), -math.cos(angle) * math.cos(ELEVATION), math.sin(ELEVATION)))
        camera.location = center + direction * size * 3
        camera.rotation_euler = (center - camera.location).to_track_quat("-Z", "Y").to_euler()
        scene.render.filepath = str(path.with_name(f"view-{name}.png"))
        bpy.ops.render.render(write_still=True)
    print(f"Rendered {path}")
