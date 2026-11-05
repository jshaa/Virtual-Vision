"""Converts a STEP or IGES file to a binary STL in millimeters and reports what it found as JSON on stdout.

Runs as a separate process on purpose: a CAD kernel can crash or run for minutes on a bad file, and neither should take
the application down. OpenCascade converts every length to millimeters while reading, whatever unit the file declares.

Usage: cad_to_stl.py <input> <output.stl>
Exit codes: 0 success, 2 the file could not be read, 3 the file holds no geometry.
"""
import json
import math
import os
import struct
import sys

from OCP.BRep import BRep_Tool
from OCP.BRepBndLib import BRepBndLib
from OCP.BRepMesh import BRepMesh_IncrementalMesh
from OCP.Bnd import Bnd_Box
from OCP.IFSelect import IFSelect_RetDone
from OCP.IGESControl import IGESControl_Reader
from OCP.STEPControl import STEPControl_Reader
from OCP.TopAbs import TopAbs_FACE, TopAbs_REVERSED, TopAbs_SOLID
from OCP.TopExp import TopExp_Explorer
from OCP.TopLoc import TopLoc_Location
from OCP.TopoDS import TopoDS

STL_HEADER = b"VirtualVision mesh, millimeters".ljust(80, b" ")

# Fine enough to judge layout and interference without making large assemblies unusably heavy in the 3D view.
RELATIVE_DEFLECTION = 0.0008
MIN_DEFLECTION_MM = 0.05
ANGULAR_DEFLECTION_RAD = 0.5


def fail(code, message):
    print(json.dumps({"error": message}, ensure_ascii=False))
    sys.exit(code)


def read_shape(path):
    extension = os.path.splitext(path)[1].lower()
    reader = IGESControl_Reader() if extension in (".igs", ".iges") else STEPControl_Reader()
    if reader.ReadFile(path) != IFSelect_RetDone:
        fail(2, "The kernel could not read this file.")
    reader.TransferRoots()
    shape = reader.OneShape()
    if shape is None or shape.IsNull():
        fail(3, "The file holds no geometry.")
    return shape


def write_stl(shape, output):
    triangles = 0
    low = [math.inf] * 3
    high = [-math.inf] * 3
    pack = struct.Struct("<12fH").pack
    temporary = output + ".tmp"
    with open(temporary, "wb") as stl:
        stl.write(STL_HEADER)
        stl.write(struct.pack("<I", 0))
        explorer = TopExp_Explorer(shape, TopAbs_FACE)
        while explorer.More():
            face = TopoDS.Face(explorer.Current())
            location = TopLoc_Location()
            mesh = BRep_Tool.Triangulation_s(face, location)
            explorer.Next()
            if mesh is None:
                continue
            transform = location.Transformation()
            reversed_face = face.Orientation() == TopAbs_REVERSED
            nodes = []
            for i in range(1, mesh.NbNodes() + 1):
                p = mesh.Node(i).Transformed(transform)
                point = (p.X(), p.Y(), p.Z())
                nodes.append(point)
                for axis in range(3):
                    if point[axis] < low[axis]:
                        low[axis] = point[axis]
                    if point[axis] > high[axis]:
                        high[axis] = point[axis]
            for i in range(1, mesh.NbTriangles() + 1):
                a, b, c = mesh.Triangle(i).Get()
                if reversed_face:
                    b, c = c, b
                pa, pb, pc = nodes[a - 1], nodes[b - 1], nodes[c - 1]
                stl.write(pack(0.0, 0.0, 0.0, *pa, *pb, *pc, 0))
                triangles += 1
        stl.seek(80)
        stl.write(struct.pack("<I", triangles))
    os.replace(temporary, output)
    return triangles, low, high


def count_solids(shape):
    explorer = TopExp_Explorer(shape, TopAbs_SOLID)
    count = 0
    while explorer.More():
        count += 1
        explorer.Next()
    return count


def main():
    if len(sys.argv) != 3:
        fail(2, "Usage: cad_to_stl.py <input> <output.stl>")
    sys.stdout.reconfigure(encoding="utf-8")
    source, output = sys.argv[1], sys.argv[2]
    shape = read_shape(source)

    box = Bnd_Box()
    BRepBndLib.Add_s(shape, box)
    if box.IsVoid():
        fail(3, "The file holds no geometry.")
    low, high = box.CornerMin(), box.CornerMax()
    diagonal = low.Distance(high)
    deflection = max(MIN_DEFLECTION_MM, diagonal * RELATIVE_DEFLECTION)
    BRepMesh_IncrementalMesh(shape, deflection, False, ANGULAR_DEFLECTION_RAD, True)

    triangles, low, high = write_stl(shape, output)
    if triangles == 0:
        fail(3, "The file holds no surfaces that could be meshed.")
    print(json.dumps({"triangles": triangles, "solids": count_solids(shape), "deflectionMm": deflection, "min": low, "max": high}))


if __name__ == "__main__":
    main()
