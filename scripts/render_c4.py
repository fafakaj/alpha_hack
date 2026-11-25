"""Build each Mermaid diagram from docs/c4.md in a separate browser process."""
import argparse
from pathlib import Path
import re
import subprocess
from xml.etree import ElementTree


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    parser.add_argument("--mmdc", default="mmdc")
    parser.add_argument("--browser-config", required=True)
    args = parser.parse_args()
    source = Path(__file__).resolve().parents[1] / "docs/c4.md"
    diagrams = re.findall(r"^```mermaid\n(.+?)^```$", source.read_text(), re.M | re.S)
    if not diagrams:
        parser.error(f"No Mermaid diagrams in {source}")
    args.output.mkdir(parents=True, exist_ok=True)
    for index, diagram in enumerate(diagrams, start=1):
        input_file = args.output / f"c4-{index}.mmd"
        svg = input_file.with_suffix(".svg")
        input_file.write_text(diagram)
        subprocess.run([args.mmdc, "-i", str(input_file), "-o", str(svg),
                        "-p", args.browser_config], check=True)
        if ElementTree.parse(svg).getroot().tag != "{http://www.w3.org/2000/svg}svg":
            raise ValueError(f"Invalid SVG in {svg}")
    print(f"Rendered {len(diagrams)} diagrams.")


if __name__ == "__main__":
    main()
