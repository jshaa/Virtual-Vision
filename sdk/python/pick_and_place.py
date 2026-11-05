"""Sample inspection program in Python.

Start the simulation first:
    vv serve samples/line-a/line-a.vvproj --scenario samples/line-a/external-program.scenario.json
Then, after running generate.py once:
    python pick_and_place.py [address] [cycles]
"""
import datetime
import sys

import grpc

sys.path.insert(0, "generated")
from virtualvision.v1 import virtualvision_pb2 as vv  # noqa: E402
from virtualvision.v1 import virtualvision_pb2_grpc as rpc  # noqa: E402

PLC = "plc1"
CAMERA = "cam1"
GANTRY = "gantry"
LINE = "python"


def write_tag(plc, tag, value):
    plc.WriteTags(vv.TagValues(device=PLC, values=[vv.TagValue(tag=tag, value=value)]))


def wait_for_tag(plc, tag, expected):
    # WatchTags sends the current value first, so a change just before this call is not missed.
    stream = plc.WatchTags(vv.TagNames(device=PLC, tags=[tag]))
    try:
        for update in stream:
            if any(v.tag == tag and v.value == expected for v in update.values):
                return
    finally:
        stream.cancel()
    raise RuntimeError(f"The simulation ended while waiting for {tag}")


def move(motion, axis, position):
    result = motion.Move(
        vv.MoveRequest(device=GANTRY, targets_mm={axis: position}, velocity_mm_per_s=500, acceleration_mm_per_s2=3000)
    )
    if result.outcome != "Completed":
        raise RuntimeError(f"Move failed: {result.outcome} {result.message}")


def main():
    address = sys.argv[1] if len(sys.argv) > 1 else "127.0.0.1:50051"
    cycles = int(sys.argv[2]) if len(sys.argv) > 2 else 20

    with grpc.insecure_channel(address, options=[("grpc.max_receive_message_length", 256 * 1024 * 1024)]) as channel:
        plc = rpc.PlcStub(channel)
        camera = rpc.CameraStub(channel)
        motion = rpc.MotionStub(channel)
        report = rpc.ReportStub(channel)

        motion.Home(vv.HomeRequest(device=GANTRY, axis="X"))
        motion.Home(vv.HomeRequest(device=GANTRY, axis="Z"))

        for i in range(1, cycles + 1):
            wait_for_tag(plc, "Part.Present", 1)
            report.BeginCycle(vv.CycleBegin(line=LINE))

            # Always pass a timeout: a dropped frame otherwise waits forever, just like on a real camera.
            frame = camera.Grab(vv.GrabRequest(device=CAMERA, include_pixels=True), timeout=5)
            ok = frame.result == vv.INSPECTION_OK

            write_tag(plc, "Vision.Result", 1 if ok else 2)
            move(motion, "X", 300)
            move(motion, "X", 0)
            write_tag(plc, "Vision.Done", 1)

            wait_for_tag(plc, "Part.Present", 0)
            write_tag(plc, "Vision.Done", 0)
            cycle = report.EndCycle(vv.CycleEnd(line=LINE, ok=ok))
            result = vv.Inspection.Name(frame.result)
            print(f"cycle {i}: frame {frame.frame_number} {result} {len(frame.pixels)} bytes, {cycle.duration_ms:.1f} ms")

        stats = report.GetStatistics(vv.StatisticsRequest(line=LINE))
        print(f"done: {stats.ok}/{stats.total} ok, mean {stats.mean_ms:.1f} ms, p95 {stats.p95_ms:.1f} ms")


if __name__ == "__main__":
    main()
