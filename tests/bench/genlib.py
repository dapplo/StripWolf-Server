#!/usr/bin/env python3
"""Generates the benchmark comic library (identical for every server under test).

    python3 genlib.py generate --out /var/tmp/bench-lib-small --series 20 --books 200
    python3 genlib.py generate --out /var/tmp/bench-lib-large --series 300 --books 3000
    python3 genlib.py mutate  --out DIR   # touch 1 % of the CBZs (new mtime) and add 1 % new CBZs
    python3 genlib.py restore --out DIR   # undo mutate (old mtimes back, added files removed)

Needs Pillow and numpy. Pages are 1988x3056 JPEGs (about 170-250 KB each: gradients, low-frequency noise, panel frames and
text, so they don't compress to nothing). A pool of distinct pages is rendered once (cached next to the library in
<out>.pool) and every page written into a book gets a unique JPEG comment segment, so no two page entries or books are
byte-identical. Everything is derived from --seed, so two runs produce the same library (apart from file times).

Mix: CBZ (85 % with ComicInfo.xml, 80 % stored and 20 % deflated entries), a few image PDFs (the JPEGs embedded with
DCTDecode) and EPUBs (fixed-layout image comics plus some reflowable text novels). No CBR: no RAR encoder is available.
"""

import argparse
import io
import json
import os
import random
import sys
import time
import zipfile
from concurrent.futures import ProcessPoolExecutor

W, H = 1988, 3056
POOL_SIZE = 48


def render_page(seed):
    import numpy as np
    from PIL import Image, ImageDraw

    r = np.random.default_rng(seed)
    y = np.linspace(0, 1, H)[:, None]
    x = np.linspace(0, 1, W)[None, :]
    base = np.zeros((H, W, 3), np.float32)
    for c in range(3):
        a, b, cc = r.uniform(40, 200, 3)
        base[..., c] = a + (b - a) * y + (cc - a) * 0.5 * x
    amp = r.uniform(5, 12)
    small = r.normal(0, amp, (H // 24, W // 24, 3)).astype(np.float32)
    lf = np.array(Image.fromarray(np.clip(small + 128, 0, 255).astype(np.uint8)).resize((W, H), Image.BICUBIC), np.float32) - 128
    im = Image.fromarray(np.clip(base + lf, 0, 255).astype(np.uint8))
    d = ImageDraw.Draw(im)
    for _ in range(int(r.integers(4, 8))):
        x0, y0 = int(r.integers(0, W - 300)), int(r.integers(0, H - 300))
        d.rectangle([x0, y0, x0 + int(r.integers(200, 900)), y0 + int(r.integers(200, 900))], outline=(10, 10, 10), width=12)
    for _ in range(40):
        d.text((int(r.integers(0, W - 200)), int(r.integers(0, H - 60))), "WHAM! " * 3, fill=(0, 0, 0))
    out = io.BytesIO()
    im.save(out, "JPEG", quality=int(r.integers(55, 63)))
    return out.getvalue()


def load_pool(out):
    pool_dir = out.rstrip("/") + ".pool"
    os.makedirs(pool_dir, exist_ok=True)
    missing = [i for i in range(POOL_SIZE) if not os.path.exists(f"{pool_dir}/{i:03}.jpg")]
    if missing:
        print(f"rendering {len(missing)} pool pages ...", flush=True)
        with ProcessPoolExecutor() as ex:
            for i, data in zip(missing, ex.map(render_page, [1000 + i for i in missing])):
                with open(f"{pool_dir}/{i:03}.jpg", "wb") as f:
                    f.write(data)
    pool = []
    for i in range(POOL_SIZE):
        with open(f"{pool_dir}/{i:03}.jpg", "rb") as f:
            pool.append(f.read())
    return pool


def unique(jpeg, tag):
    """The same JPEG with a comment segment (FF FE) right after SOI: decodes identically, but the bytes differ"""
    text = tag.encode()
    return jpeg[:2] + b"\xff\xfe" + (len(text) + 2).to_bytes(2, "big") + text + jpeg[2:]


GENRES = ["Action", "Adventure", "Comedy", "Drama", "Fantasy", "Horror", "Mystery", "Science Fiction", "Slice of Life"]
PUBLISHERS = ["North Press", "Harbor Comics", "Lantern House", "Blue Fox"]


def comic_info(series_title, number, count, pages, rnd):
    return f"""<?xml version="1.0" encoding="utf-8"?>
<ComicInfo xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:xsd="http://www.w3.org/2001/XMLSchema">
  <Title>{series_title}, chapter {number}</Title>
  <Series>{series_title}</Series>
  <Number>{number}</Number>
  <Count>{count}</Count>
  <Volume>1</Volume>
  <Summary>Issue {number} of {series_title}. A generated book for the benchmark.</Summary>
  <Year>{2000 + rnd.randint(0, 24)}</Year>
  <Month>{rnd.randint(1, 12)}</Month>
  <Writer>Writer {rnd.randint(1, 40)}</Writer>
  <Penciller>Artist {rnd.randint(1, 60)}</Penciller>
  <Colorist>Colorist {rnd.randint(1, 20)}</Colorist>
  <Publisher>{rnd.choice(PUBLISHERS)}</Publisher>
  <Genre>{rnd.choice(GENRES)}, {rnd.choice(GENRES)}</Genre>
  <Tags>bench, generated</Tags>
  <PageCount>{pages}</PageCount>
  <LanguageISO>en</LanguageISO>
  <AgeRating>Everyone 10+</AgeRating>
</ComicInfo>
"""


def write_cbz(path, pool, rnd, tag, info, deflate):
    pages = rnd.randint(20, 26)
    tmp = path + ".tmp"
    with zipfile.ZipFile(tmp, "w") as z:
        if info is not None:
            z.writestr("ComicInfo.xml", info(pages), compress_type=zipfile.ZIP_DEFLATED)
        for p in range(1, pages + 1):
            data = unique(pool[rnd.randrange(len(pool))], f"{tag} p{p}")
            zi = zipfile.ZipInfo(f"{p:03}.jpg", date_time=(2024, 1, 1, 0, 0, 0))
            zi.compress_type = zipfile.ZIP_DEFLATED if deflate else zipfile.ZIP_STORED
            z.writestr(zi, data, compresslevel=1 if deflate else None)
    os.replace(tmp, path)
    return pages


def write_pdf(path, jpegs):
    objects = []

    def add(body, stream=None):
        objects.append((body, stream))
        return len(objects)

    catalog = add(None)
    pages_node = add(None)
    kids = []
    for jpeg in jpegs:
        img = add(f"<< /Type /XObject /Subtype /Image /Width {W} /Height {H} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode", jpeg)
        content = add("<<", f"q {W} 0 0 {H} 0 0 cm /Im0 Do Q".encode())
        kids.append(add(f"<< /Type /Page /Parent {pages_node} 0 R /MediaBox [0 0 {W} {H}] /Resources << /XObject << /Im0 {img} 0 R >> >> /Contents {content} 0 R >>"))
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
    with open(path, "wb") as f:
        f.write(out.getvalue())


CONTAINER = """<?xml version="1.0" encoding="UTF-8"?>
<container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
  <rootfiles><rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/></rootfiles>
</container>"""


def write_epub(path, title, images=None, chapters=0):
    manifest, spine, files = [], [], []
    for i, image in enumerate(images or []):
        files.append((f"OEBPS/images/p{i + 1}.jpg", image))
        files.append((f"OEBPS/pages/page{i + 1}.xhtml", f"""<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE html>
<html xmlns="http://www.w3.org/1999/xhtml"><head><title>Page {i + 1}</title><meta name="viewport" content="width={W}, height={H}"/></head>
<body><div><img src="../images/p{i + 1}.jpg" alt=""/></div></body></html>""".encode()))
        manifest.append(f'<item id="img{i}" href="images/p{i + 1}.jpg" media-type="image/jpeg"{" properties=\"cover-image\"" if i == 0 else ""}/>')
        manifest.append(f'<item id="page{i}" href="pages/page{i + 1}.xhtml" media-type="application/xhtml+xml"/>')
        spine.append(f'<itemref idref="page{i}"/>')
    for c in range(1, chapters + 1):
        text = f"<p>Chapter {c}. It was a dark and stormy night; the rain fell in torrents, except at occasional intervals.</p>" * 40
        files.append((f"OEBPS/ch{c}.xhtml", f'<?xml version="1.0" encoding="UTF-8"?><html xmlns="http://www.w3.org/1999/xhtml"><head><title>Chapter {c}</title></head><body><h1>Chapter {c}</h1>{text}</body></html>'.encode()))
        manifest.append(f'<item id="ch{c}" href="ch{c}.xhtml" media-type="application/xhtml+xml"/>')
        spine.append(f'<itemref idref="ch{c}"/>')
    layout = '<meta property="rendition:layout">pre-paginated</meta>' if images else ""
    opf = f"""<?xml version="1.0" encoding="UTF-8"?>
<package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="id">
  <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
    <dc:identifier id="id">urn:uuid:{abs(hash(title)) % 10**12:012}-0000-4000-8000-000000000000</dc:identifier>
    <dc:title>{title}</dc:title>
    <dc:creator>Bench Author</dc:creator>
    <dc:language>en</dc:language>
    <meta property="dcterms:modified">2024-01-01T00:00:00Z</meta>
    {layout}
  </metadata>
  <manifest>
    <item id="nav" href="nav.xhtml" media-type="application/xhtml+xml" properties="nav"/>
    {chr(10).join(manifest)}
  </manifest>
  <spine>{"".join(spine)}</spine>
</package>"""
    nav = b'<?xml version="1.0" encoding="UTF-8"?><html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops"><head><title>Nav</title></head><body><nav epub:type="toc"><ol><li><a href="nav.xhtml">Start</a></li></ol></nav></body></html>'
    with zipfile.ZipFile(path, "w") as z:
        z.writestr(zipfile.ZipInfo("mimetype"), "application/epub+zip", compress_type=zipfile.ZIP_STORED)
        z.writestr("META-INF/container.xml", CONTAINER, compress_type=zipfile.ZIP_DEFLATED)
        z.writestr("OEBPS/content.opf", opf, compress_type=zipfile.ZIP_DEFLATED)
        z.writestr("OEBPS/nav.xhtml", nav, compress_type=zipfile.ZIP_DEFLATED)
        for name, data in files:
            z.writestr(name, data, compress_type=zipfile.ZIP_STORED if name.endswith(".jpg") else zipfile.ZIP_DEFLATED)


def series_plan(series, books, seed):
    """Book counts per series: between 3 and 20, summing to `books`"""
    rnd = random.Random(seed)
    counts = [3] * series
    for _ in range(books - 3 * series):
        while True:
            i = rnd.randrange(series)
            if counts[i] < 20:
                counts[i] += 1
                break
    return counts


def build_series(job):
    out, s, count, seed = job
    pool = load_pool(out)
    rnd = random.Random(seed * 100003 + s)
    title = f"Series {s + 1:03}"
    folder = os.path.join(out, f"{title} - {rnd.choice(['The', 'A', 'Our', 'No'])} {rnd.choice(['Lost', 'Iron', 'Silent', 'Red', 'Last'])} {rnd.choice(['City', 'Garden', 'Signal', 'Harbor', 'Moon'])}")
    os.makedirs(folder, exist_ok=True)
    total = 0
    for b in range(1, count + 1):
        has_info = rnd.random() < 0.85
        deflate = rnd.random() < 0.2
        info = (lambda pages, b=b: comic_info(title, b, count, pages, rnd)) if has_info else None
        path = os.path.join(folder, f"{title} {b:03}.cbz")
        if not os.path.exists(path):
            write_cbz(path, pool, rnd, f"s{s} b{b}", info, deflate)
        total += 1
    return total


def generate(args):
    out = os.path.abspath(args.out)
    os.makedirs(out, exist_ok=True)
    started = time.time()
    load_pool(out)
    counts = series_plan(args.series, args.books, args.seed)
    jobs = [(out, s, c, args.seed) for s, c in enumerate(counts)]
    done = 0
    with ProcessPoolExecutor(max_workers=args.workers) as ex:
        for n in ex.map(build_series, jobs, chunksize=2):
            done += n
            if done % 200 < n:
                print(f"{done} CBZs", flush=True)
    pool = load_pool(out)
    rnd = random.Random(args.seed + 7)
    pdf_dir = os.path.join(out, "PDF Comics")
    os.makedirs(pdf_dir, exist_ok=True)
    for i in range(args.pdfs):
        path = os.path.join(pdf_dir, f"PDF Comic {i + 1:03}.pdf")
        if not os.path.exists(path):
            write_pdf(path, [unique(pool[rnd.randrange(len(pool))], f"pdf{i} p{p}") for p in range(20)])
    epub_dir = os.path.join(out, "EPUB Comics")
    os.makedirs(epub_dir, exist_ok=True)
    for i in range(args.epubs):
        path = os.path.join(epub_dir, f"EPUB Comic {i + 1:03}.epub")
        if not os.path.exists(path):
            write_epub(path, f"EPUB Comic {i + 1}", images=[unique(pool[rnd.randrange(len(pool))], f"epub{i} p{p}") for p in range(20)])
    novel_dir = os.path.join(out, "Novels")
    os.makedirs(novel_dir, exist_ok=True)
    for i in range(args.novels):
        path = os.path.join(novel_dir, f"Novel {i + 1:03}.epub")
        if not os.path.exists(path):
            write_epub(path, f"Novel {i + 1}", chapters=12)
    summary = {
        "cbz": done, "pdf": args.pdfs, "epub_comic": args.epubs, "epub_text": args.novels,
        "series_folders": args.series + 3, "seconds": round(time.time() - started, 1),
    }
    with open(out.rstrip("/") + ".json", "w") as f:
        json.dump(summary, f)
    print(json.dumps(summary))


def cbz_files(out):
    result = []
    for root, _, files in os.walk(out):
        result.extend(os.path.join(root, f) for f in files if f.endswith(".cbz") and not f.startswith("added "))
    return sorted(result)


def mutate(args):
    out = os.path.abspath(args.out)
    state_path = out.rstrip("/") + ".mutate.json"
    if os.path.exists(state_path):
        sys.exit("already mutated: run restore first")
    files = cbz_files(out)
    rnd = random.Random(args.seed + 99)
    n = max(1, len(files) // 100)
    touched = rnd.sample(files, n)
    state = {"touched": {p: os.stat(p).st_mtime_ns for p in touched}, "added": []}
    now = time.time()
    for p in touched:
        os.utime(p, (now, now))
    pool = load_pool(out)
    for i, p in enumerate(rnd.sample(files, n)):
        target = os.path.join(os.path.dirname(p), f"added {i + 1:03}.cbz")
        write_cbz(target, pool, rnd, f"added {i}", lambda pages: comic_info("Added", i + 1, 1, pages, rnd), False)
        state["added"].append(target)
    with open(state_path, "w") as f:
        json.dump(state, f)
    print(json.dumps({"touched": len(touched), "added": len(state["added"])}))


def restore(args):
    out = os.path.abspath(args.out)
    state_path = out.rstrip("/") + ".mutate.json"
    if not os.path.exists(state_path):
        return
    with open(state_path) as f:
        state = json.load(f)
    for p, mtime in state["touched"].items():
        os.utime(p, ns=(mtime, mtime))
    for p in state["added"]:
        if os.path.exists(p):
            os.remove(p)
    os.remove(state_path)
    print("restored")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("command", choices=["generate", "mutate", "restore"])
    parser.add_argument("--out", required=True)
    parser.add_argument("--series", type=int, default=20)
    parser.add_argument("--books", type=int, default=200)
    parser.add_argument("--pdfs", type=int, default=None)
    parser.add_argument("--epubs", type=int, default=None)
    parser.add_argument("--novels", type=int, default=None)
    parser.add_argument("--seed", type=int, default=42)
    parser.add_argument("--workers", type=int, default=os.cpu_count())
    args = parser.parse_args()
    scale = max(1, args.books // 200)
    args.pdfs = args.pdfs if args.pdfs is not None else 2 * scale
    args.epubs = args.epubs if args.epubs is not None else 2 * scale
    args.novels = args.novels if args.novels is not None else max(1, scale // 2)
    {"generate": generate, "mutate": mutate, "restore": restore}[args.command](args)


if __name__ == "__main__":
    main()
