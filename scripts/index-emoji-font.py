"""Index the PNG glyphs used by Unicode emoji sequences in a Noto CBDT font.

Run with fonttools and uharfbuzz installed. The font remains byte-for-byte
identical to upstream. Only this index is generated.
"""

import argparse
from pathlib import Path
from struct import unpack_from

import uharfbuzz as hb
from fontTools.ttLib import TTFont


def build_index(font_path, sequences_path):
    data = font_path.read_bytes()
    shaper = hb.Font(hb.Face(data))
    with TTFont(font_path) as font:
        table_offset = font.reader.tables["CBDT"].offset
        strike, = font["CBLC"].strikes
        glyphs = {}
        for subtable in strike.indexSubTables:
            if subtable.imageFormat != 17:
                raise ValueError(f"Unexpected CBDT image format: {subtable.imageFormat}")
            for name, (start, end) in zip(subtable.names, subtable.locations, strict=True):
                # CBDT format 17 stores 5 bytes of metrics, 4 of length, then PNG.
                length = unpack_from(">I", data, table_offset + start + 5)[0]
                offset = table_offset + start + 9
                if start + 9 + length > end or data[offset:offset + 8] != b"\x89PNG\r\n\x1a\n":
                    raise ValueError(f"Invalid PNG record for {name}")
                glyphs[name] = (offset, length)

        missing = []
        for line in sequences_path.read_text(encoding="utf-8").splitlines():
            sequence = line.partition("#")[0].strip()
            if not sequence:
                continue
            codepoints, status = sequence.split(";")
            text = "".join(chr(int(codepoint, 16)) for codepoint in codepoints.split())
            if text.isascii():
                continue
            buffer = hb.Buffer()
            buffer.add_str(text)
            buffer.guess_segment_properties()
            buffer.flags = hb.BufferFlags.REMOVE_DEFAULT_IGNORABLES
            hb.shape(shaper, buffer)
            visible = [info.codepoint for info, position in zip(
                buffer.glyph_infos, buffer.glyph_positions, strict=True
            ) if position.x_advance or info.codepoint == 0]
            if len(visible) == 1 and (glyph := glyphs.get(font.getGlyphName(visible[0]))):
                yield f"{text}\t{glyph[0]}\t{glyph[1]}\n"
            elif status.strip() == "fully-qualified":
                missing.append(codepoints.strip())

        if missing:
            raise ValueError(f"Missing fully qualified sequences: {', '.join(missing)}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("font", type=Path)
    parser.add_argument("sequences", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    rows = list(build_index(args.font, args.sequences))
    args.output.write_text("".join(rows), encoding="utf-8", newline="\n")
    print(f"Indexed {len(rows)} emoji sequences.")
