"""Generates the Python client code from the proto file into ./generated."""
import pathlib

from grpc_tools import protoc

here = pathlib.Path(__file__).parent
proto_root = here.parent / "proto"
out = here / "generated"
out.mkdir(exist_ok=True)

code = protoc.main(
    [
        "protoc",
        f"-I{proto_root}",
        f"--python_out={out}",
        f"--grpc_python_out={out}",
        str(proto_root / "virtualvision" / "v1" / "virtualvision.proto"),
    ]
)
raise SystemExit(code)
