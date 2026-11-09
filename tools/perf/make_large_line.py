"""Writes a large test line for layout performance: many devices on a grid, some carrying a large CAD mesh.

Usage: python -I make_large_line.py <out-folder> [--devices 100] [--cad-devices 10] [--triangles 1000000]
Creates <out-folder>/large-line.vvproj and <out-folder>/large-part.stl (a binary STL sphere of about the given size).
"""
import argparse
import json
import math
import os
import struct


def write_sphere_stl(path, triangles, radius_mm=400.0):
    # Latitude/longitude sphere: rings * segments * 2 triangles.
    segments = max(8, int(math.sqrt(triangles / 2)))
    rings = max(4, triangles // (2 * segments))
    count = rings * segments * 2

    def point(ring, segment):
        theta = math.pi * ring / rings
        phi = 2 * math.pi * segment / segments
        return (radius_mm * math.sin(theta) * math.cos(phi),
                radius_mm * math.sin(theta) * math.sin(phi),
                radius_mm + radius_mm * math.cos(theta))

    with open(path, 'wb') as f:
        f.write(b'VirtualVision layout performance test part'.ljust(80, b' '))
        f.write(struct.pack('<I', count))
        facet = struct.Struct('<12fH')
        for ring in range(rings):
            for segment in range(segments):
                a, b = point(ring, segment), point(ring + 1, segment)
                c, d = point(ring + 1, segment + 1), point(ring, segment + 1)
                for tri in ((a, b, c), (a, c, d)):
                    f.write(facet.pack(0.0, 0.0, 0.0, *tri[0], *tri[1], *tri[2], 0))
    return count


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('out')
    parser.add_argument('--devices', type=int, default=100)
    parser.add_argument('--cad-devices', type=int, default=10)
    parser.add_argument('--triangles', type=int, default=1000000)
    args = parser.parse_args()
    os.makedirs(args.out, exist_ok=True)
    count = write_sphere_stl(os.path.join(args.out, 'large-part.stl'), args.triangles)

    columns = math.ceil(math.sqrt(args.devices))
    devices = []
    for i in range(args.devices):
        row, column = divmod(i, columns)
        device = {
            'id': f'eq{i + 1}',
            'type': 'io.virtual' if i % 10 == 0 else 'equipment.static',
            'displayName': f'Station {i + 1}',
            'pose': {'x': column * 1500, 'y': row * 1500, 'z': 0, 'yawDeg': (i * 15) % 360},
        }
        if i < args.cad_devices:
            device['type'] = 'equipment.static'
            device['model'] = {'path': 'large-part.stl', 'millimetersPerUnit': 1, 'up': 'plusZ',
                               'widthMm': 800, 'depthMm': 800, 'heightMm': 800}
        devices.append(device)

    project = {'schema': 'vv.project/1', 'name': f'Large line ({args.devices} devices)', 'units': 'mm', 'seed': 1, 'devices': devices}
    with open(os.path.join(args.out, 'large-line.vvproj'), 'w', encoding='utf-8') as f:
        json.dump(project, f, indent=2)
    print(f'{args.devices} devices, {args.cad_devices} with a {count}-triangle mesh')


main()
