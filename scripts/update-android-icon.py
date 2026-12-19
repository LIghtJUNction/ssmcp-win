"""Render the official SSMCP Android outline already mirrored in App.xaml into the Windows icon."""

from pathlib import Path
import io
import struct
import subprocess
import xml.etree.ElementTree as ET


ROOT = Path(__file__).resolve().parents[1]
XAML = ROOT / "src" / "App.xaml"
TARGET = ROOT / "src" / "ssmcp.ico"
PRESENTATION = "{http://schemas.microsoft.com/winfx/2006/xaml/presentation}"
KEY = "{http://schemas.microsoft.com/winfx/2006/xaml}Key"
SIZES = (16, 24, 32, 48, 64, 128, 256)


def build() -> bytes:
    geometry = next(
        element for element in ET.parse(XAML).iter(PRESENTATION + "StreamGeometry")
        if element.attrib.get(KEY) == "AndroidMark"
    )
    outline = geometry.text.strip()
    # Same #131518 launcher layer, with a fixed Windows-friendly adaptive-icon mask
    # and the Android foreground centered inside the visible launcher crop.
    svg = ET.fromstring(
        '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 100 100">'
        '<rect x="2" y="2" width="96" height="96" rx="22" fill="#131518"/>'
        '<path transform="translate(16 16) scale(.68)" fill="#FFFFFF"/>'
        "</svg>"
    )
    svg[-1].set("d", outline)
    image = ET.tostring(svg, encoding="utf-8")
    output = io.BytesIO()
    output.write(struct.pack("<HHH", 0, 1, len(SIZES)))
    offset = 6 + 16 * len(SIZES)
    frames = []
    for size in SIZES:
        frame = subprocess.run(
            ["rsvg-convert", "-w", str(size), "-h", str(size)],
            input=image, stdout=subprocess.PIPE, check=True,
        ).stdout
        assert frame[:8] == b"\x89PNG\r\n\x1a\n"
        assert struct.unpack_from(">II", frame, 16) == (size, size)
        output.write(struct.pack("<BBBBHHII", size % 256, size % 256, 0, 0, 1, 32, len(frame), offset))
        offset += len(frame)
        frames.append(frame)
    for frame in frames:
        output.write(frame)
    return output.getvalue()


if __name__ == "__main__":
    TARGET.write_bytes(build())
