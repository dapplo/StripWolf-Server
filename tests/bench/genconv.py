#!/usr/bin/env python3
"""Generates the inputs of the conversion benchmark (convbench.py and tests/bench/ConvBench):

    python3 genconv.py --out /var/tmp/bench-conv

Writes into <out>/Conv (a library folder) and <out>/pages:

- "Image PDF 200.pdf": 200 pages of 1988x3056 JPEGs with a small text line on top of each, so PDFium renders the page (no JPEG
  passthrough): the render, encode and zip path.
- "Image PDF reader.pdf": its first 20 pages, for reading pages rendered on request.
- "Passthrough PDF 200.pdf": the same pages without the text line: every page is its own JPEG, passed through unchanged.
- "Text PDF.pdf": 60 pages of dense black text on white (a novel), rendered like any page; a text-like PDF.
- "Image EPUB.epub": a fixed-layout EPUB of 60 JPEG pages.
- "Solid 7z.cb7": a solid 7z (LZMA2) of 60 JPEG pages plus ComicInfo.xml: the byte-copy repack path.
- pages/page-NN.jpg: single 1988x3056 JPEGs (page transcoding and cover tests of the in-process harness).

Uses genlib.py's page pool (rendered once into <out>.pool), Pillow, numpy and py7zr.
"""

import argparse
import io
import os
import random
import zipfile

import genlib

W, H = genlib.W, genlib.H


def pdf_bytes(pages):
    """pages: list of (jpeg or None, content bytes, text?)"""
    objects = []

    def add(body, stream=None):
        objects.append((body, stream))
        return len(objects)

    catalog = add(None)
    pages_node = add(None)
    font = add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")
    kids = []
    for jpeg, content, width, height in pages:
        resources = f"/Font << /F1 {font} 0 R >>"
        if jpeg is not None:
            img = add(f"<< /Type /XObject /Subtype /Image /Width {W} /Height {H} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode", jpeg)
            resources += f" /XObject << /Im0 {img} 0 R >>"
        stream = add("<<", content)
        kids.append(add(f"<< /Type /Page /Parent {pages_node} 0 R /MediaBox [0 0 {width} {height}] /Resources << {resources} >> /Contents {stream} 0 R >>"))
    objects[catalog - 1] = (f"<< /Type /Catalog /Pages {pages_node} 0 R >>", None)
    objects[pages_node - 1] = (f"<< /Type /Pages /Kids [{' '.join(f'{k} 0 R' for k in kids)}] /Count {len(kids)} >>", None)
    out = io.BytesIO()
    out.write(b"%PDF-1.7\n%\xe2\xe3\xcf\xd3\n")
    offsets = []
    for n, (body, stream) in enumerate(objects, 1):
        offsets.append(out.tell())
        out.write(f"{n} 0 obj\n".encode())
        if stream is None:
            out.write(body.encode() + b"\nendobj\n")
        else:
            out.write(f"{body} /Length {len(stream)} >>\nstream\n".encode() + stream + b"\nendstream\nendobj\n")
    xref = out.tell()
    out.write(f"xref\n0 {len(objects) + 1}\n0000000000 65535 f \n".encode())
    for o in offsets:
        out.write(f"{o:010} 00000 n \n".encode())
    out.write(f"trailer\n<< /Size {len(objects) + 1} /Root {catalog} 0 R >>\nstartxref\n{xref}\n%%EOF\n".encode())
    return out.getvalue()


WORDS = ("the of and a to in is was he for it with as his on be at by had not are but from or have an they which one you were her all "
         "she there would their we him been has when who will more no if out so said what up its about into than them can only other "
         "new some could time these two may then do first any my now such like our over man me even most made after also did many").split()


def text_page(rnd):
    lines = []
    for _ in range(44):
        line = []
        while sum(len(w) + 1 for w in line) < 80:
            line.append(rnd.choice(WORDS))
        lines.append(" ".join(line).replace("\\", "").replace("(", "").replace(")", ""))
    body = "BT /F1 10 Tf 12 TL 50 760 Td " + " ".join(f"({line}) Tj T*" for line in lines) + " ET"
    return body.encode()


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--out", required=True)
    parser.add_argument("--seed", type=int, default=7)
    args = parser.parse_args()
    rnd = random.Random(args.seed)
    pool = genlib.load_pool(args.out)
    lib = os.path.join(args.out, "Conv")
    pages_dir = os.path.join(args.out, "pages")
    os.makedirs(lib, exist_ok=True)
    os.makedirs(pages_dir, exist_ok=True)

    for i in range(8):
        with open(os.path.join(pages_dir, f"page-{i + 1:02}.jpg"), "wb") as f:
            f.write(pool[i])

    jpegs = [genlib.unique(pool[rnd.randrange(len(pool))], f"conv p{p}") for p in range(200)]
    image = f"q {W} 0 0 {H} 0 0 cm /Im0 Do Q".encode()
    with open(os.path.join(lib, "Image PDF 200.pdf"), "wb") as f:
        f.write(pdf_bytes([(j, image + f" BT /F1 24 Tf 40 40 Td (Page {n + 1}) Tj ET".encode(), W, H) for n, j in enumerate(jpegs)]))
    with open(os.path.join(lib, "Image PDF reader.pdf"), "wb") as f:
        f.write(pdf_bytes([(j, image + f" BT /F1 24 Tf 40 40 Td (Page {n + 1}) Tj ET".encode(), W, H) for n, j in enumerate(jpegs[:20])]))
    with open(os.path.join(lib, "Passthrough PDF 200.pdf"), "wb") as f:
        f.write(pdf_bytes([(j, image, W, H) for j in jpegs]))
    with open(os.path.join(lib, "Text PDF.pdf"), "wb") as f:
        f.write(pdf_bytes([(None, text_page(rnd), 612, 792) for _ in range(60)]))

    genlib.write_epub(os.path.join(lib, "Image EPUB.epub"), "Image EPUB", images=jpegs[:60])

    import py7zr
    staging = os.path.join(args.out, "staging7z")
    os.makedirs(staging, exist_ok=True)
    names = []
    for p in range(60):
        name = f"{p + 1:03}.jpg"
        with open(os.path.join(staging, name), "wb") as f:
            f.write(jpegs[p])
        names.append(name)
    with open(os.path.join(staging, "ComicInfo.xml"), "w") as f:
        f.write('<?xml version="1.0"?><ComicInfo><Title>Solid</Title><Series>Conv</Series><Number>1</Number></ComicInfo>')
    names.append("ComicInfo.xml")
    target = os.path.join(lib, "Solid 7z.cb7")
    if os.path.exists(target):
        os.remove(target)
    with py7zr.SevenZipFile(target, "w", filters=[{"id": py7zr.FILTER_LZMA2, "preset": 1}]) as z:
        for name in names:
            z.write(os.path.join(staging, name), name)
    for name in names:
        os.remove(os.path.join(staging, name))
    os.rmdir(staging)
    for name in sorted(os.listdir(lib)):
        print(f"{name}: {os.path.getsize(os.path.join(lib, name)) / 2**20:.1f} MiB")


if __name__ == "__main__":
    main()
