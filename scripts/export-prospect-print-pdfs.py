#!/usr/bin/env python3
"""Export print-ready PDFs of brochure scans attached to prospects.

One PDF per prospect. Rack cards are placed on the closest standard trim
(4 x 9, 4 x 8.5, or 3.5 x 8.5 inches). Letter-size pieces stay 8.5 x 11.
Each page has a 1/8 inch bleed, crop marks, and the account name outside
the trim. The bleed is the scan's edge pixels extended outward, because
these files are scans of finished pieces and have no designer bleed.
"""

from __future__ import annotations

import argparse
import csv
import io
import json
import re
import sys
from collections import defaultdict
from pathlib import Path

import fitz
from PIL import Image, ImageOps

INCH = 72.0
BLEED_IN = 0.125
MARK_GAP_IN = 0.0625
MARK_LEN_IN = 0.25
MARGIN_IN = BLEED_IN + MARK_GAP_IN + MARK_LEN_IN

# height / width for a portrait page
STANDARDS = (
    ("4x9", 4.0, 9.0),
    ("4x8.5", 4.0, 8.5),
    ("3.5x8.5", 3.5, 8.5),
    ("Letter", 8.5, 11.0),
)
STANDARD_MATCH = 0.035

ROOT = Path(__file__).resolve().parents[1]
CONTENT = ROOT / "src" / "AdRackHub"
PRIMARY = CONTENT / "App_Data" / "Uploads" / "brochures"
SCANS = CONTENT / "Data" / "Scans"


def connection_parts() -> dict[str, str]:
    cfg = json.loads((CONTENT / "appsettings.json").read_text())
    parts: dict[str, str] = {}
    for piece in cfg["ConnectionStrings"]["DefaultConnection"].split(";"):
        if "=" in piece:
            key, value = piece.split("=", 1)
            parts[key.strip().lower()] = value
    return parts


def load_rows() -> list[tuple]:
    import pymssql

    parts = connection_parts()
    conn = pymssql.connect(
        server=parts["server"],
        user=parts["user id"],
        password=parts["password"],
        database=parts["database"],
        login_timeout=20,
        timeout=180,
    )
    try:
        cur = conn.cursor()
        cur.execute(
            """
            SELECT c.Id, c.CustomerName, ISNULL(c.City, ''), ISNULL(c.State, ''),
                   s.Id, s.OriginalFileName, s.StoredFileName
            FROM Customers c
            JOIN CustomerBrochureScans s ON s.CustomerId = c.Id
            WHERE c.Type = 'Prospect'
            ORDER BY c.CustomerName, c.Id, s.UploadedAt, s.Id
            """
        )
        return list(cur.fetchall())
    finally:
        conn.close()


def batch_index() -> dict[str, Path]:
    index: dict[str, Path] = {}
    if not SCANS.exists():
        return index
    for path in SCANS.rglob("*.png"):
        if path.name.startswith("_"):
            continue
        index.setdefault(path.name.lower(), path)
    return index


def resolve_source(customer_id: int, original_name: str, stored_name: str, batches: dict[str, Path]) -> Path | None:
    batched = batches.get((original_name or "").lower())
    if batched and batched.exists():
        return batched
    uploaded = PRIMARY / str(customer_id) / stored_name
    if uploaded.exists():
        return uploaded
    return None


def load_image(path: Path) -> Image.Image:
    if path.suffix.lower() == ".pdf":
        doc = fitz.open(path)
        try:
            page = doc[0]
            images = page.get_images(full=True)
            if len(images) == 1:
                info = doc.extract_image(images[0][0])
                image = Image.open(io.BytesIO(info["image"]))
                image = ImageOps.exif_transpose(image).convert("RGB")
                return image
            pix = page.get_pixmap(matrix=fitz.Matrix(150 / 72, 150 / 72), alpha=False)
            return Image.frombytes("RGB", (pix.width, pix.height), pix.samples)
        finally:
            doc.close()

    image = ImageOps.exif_transpose(Image.open(path))
    if image.mode != "RGB":
        image = image.convert("RGB")
    return image


def crop_panel(image: Image.Image) -> Image.Image:
    gray = image.convert("L")
    width, height = gray.size
    pixels = gray.load()
    step_y, step_x = 3, 3
    dark, col_min, row_min, pad = 240, 6, 6, 12
    col_dark = [0] * width
    row_dark = [0] * height
    for x in range(0, width, step_x):
        dark_count = 0
        for y in range(0, height, step_y):
            if pixels[x, y] < dark:
                dark_count += 1
                row_dark[y] += 1
        col_dark[x] = dark_count
        for dx in range(1, step_x):
            if x + dx < width:
                col_dark[x + dx] = dark_count
    xs = [i for i, count in enumerate(col_dark) if count >= col_min]
    ys = [i for i, count in enumerate(row_dark) if count >= row_min]
    if not xs or not ys:
        return image
    left = max(0, xs[0] - pad)
    right = min(width, xs[-1] + 1 + pad)
    top = max(0, ys[0] - pad)
    bottom = min(height, ys[-1] + 1 + pad)
    if (right - left) < width * 0.15 or (bottom - top) < height * 0.15:
        return image
    return image.crop((left, top, right, bottom))


def portrait_ratio(image: Image.Image) -> float:
    short, long = sorted((image.width, image.height))
    return long / short if short else 0


def prepare_art(image: Image.Image) -> Image.Image:
    ratio = portrait_ratio(image)
    # Letter beds and odd scans often still include the scanner margin.
    if ratio < 1.9 or ratio > 2.55:
        image = crop_panel(image)
    if image.width > image.height and 1.95 <= (image.width / image.height) <= 2.55:
        image = image.rotate(90, expand=True)
    return image


def guess_dpi(image: Image.Image, path: Path) -> int:
    if path.name.lower().startswith("sc"):
        return 150
    for dim in (image.width, image.height):
        for nominal, dpi in ((8.5 * 150, 150), (11 * 150, 150), (8.5 * 200, 200), (11 * 200, 200), (9 * 200, 200)):
            if abs(dim - nominal) / nominal < 0.02:
                return dpi
    if max(image.width, image.height) > 1550:
        return 200
    return 150


def choose_trim(image: Image.Image, path: Path) -> tuple[str, float, float, str]:
    """Return folder name, trim width, trim height, and how the art was fitted."""
    portrait = image.height >= image.width
    ratio = (image.height / image.width) if portrait else (image.width / image.height)
    best_name, best_w, best_h, best_err = "Custom", 0.0, 0.0, 99.0
    for name, width, height in STANDARDS:
        standard_ratio = height / width
        err = abs(standard_ratio - ratio) / standard_ratio
        if err < best_err:
            best_name, best_w, best_h, best_err = name, width, height, err
    if best_err <= STANDARD_MATCH:
        if portrait:
            return best_name, best_w, best_h, "standard"
        return best_name, best_h, best_w, "standard"

    dpi = guess_dpi(image, path)
    trim_w = image.width / dpi
    trim_h = image.height / dpi
    return "Custom", trim_w, trim_h, "native"


def cover_to_aspect(image: Image.Image, trim_w: float, trim_h: float) -> Image.Image:
    target = trim_w / trim_h
    source = image.width / image.height
    if abs(source - target) / target < 0.002:
        return image
    if source > target:
        new_w = int(round(image.height * target))
        left = max(0, (image.width - new_w) // 2)
        return image.crop((left, 0, left + new_w, image.height))
    new_h = int(round(image.width / target))
    top = max(0, (image.height - new_h) // 2)
    return image.crop((0, top, image.width, top + new_h))


def extend_edges(image: Image.Image, pad: int) -> Image.Image:
    if pad <= 0:
        return image
    width, height = image.size
    out = Image.new("RGB", (width + 2 * pad, height + 2 * pad))
    out.paste(image, (pad, pad))
    left = image.crop((0, 0, 1, height)).resize((pad, height), Image.Resampling.NEAREST)
    right = image.crop((width - 1, 0, width, height)).resize((pad, height), Image.Resampling.NEAREST)
    top = image.crop((0, 0, width, 1)).resize((width, pad), Image.Resampling.NEAREST)
    bottom = image.crop((0, height - 1, width, height)).resize((width, pad), Image.Resampling.NEAREST)
    out.paste(left, (0, pad))
    out.paste(right, (pad + width, pad))
    out.paste(top, (pad, 0))
    out.paste(bottom, (pad, pad + height))
    corners = (
        ((0, 0), image.getpixel((0, 0))),
        ((pad + width, 0), image.getpixel((width - 1, 0))),
        ((0, pad + height), image.getpixel((0, height - 1))),
        ((pad + width, pad + height), image.getpixel((width - 1, height - 1))),
    )
    for (x, y), color in corners:
        Image.Image.paste(out, Image.new("RGB", (pad, pad), color), (x, y))
    return out


def art_for_page(image: Image.Image, trim_w: float, trim_h: float) -> tuple[bytes, float]:
    fitted = cover_to_aspect(image, trim_w, trim_h)
    pad = max(1, int(round(fitted.width * BLEED_IN / trim_w)))
    extended = extend_edges(fitted, pad)
    dpi = fitted.width / trim_w
    buffer = io.BytesIO()
    extended.save(buffer, format="JPEG", quality=93, subsampling=0)
    return buffer.getvalue(), dpi


def draw_crop_marks(page: fitz.Page, ox: float, oy: float, tw: float, th: float) -> None:
    bleed = BLEED_IN * INCH
    gap = MARK_GAP_IN * INCH
    length = MARK_LEN_IN * INCH
    shape = page.new_shape()
    corners = (
        (ox, oy, -1, -1),
        (ox + tw, oy, 1, -1),
        (ox, oy + th, -1, 1),
        (ox + tw, oy + th, 1, 1),
    )
    for x, y, sx, sy in corners:
        shape.draw_line(
            fitz.Point(x + sx * (bleed + gap + length), y),
            fitz.Point(x + sx * (bleed + gap), y),
        )
        shape.draw_line(
            fitz.Point(x, y + sy * (bleed + gap + length)),
            fitz.Point(x, y + sy * (bleed + gap)),
        )
    shape.finish(color=(0, 0, 0), width=0.4)
    shape.commit()


def trim_label(width: float, height: float) -> str:
    def num(value: float) -> str:
        text = f"{value:.2f}".rstrip("0").rstrip(".")
        return text

    return f"{num(width)} x {num(height)} in"


def safe_filename(customer_id: int, name: str) -> str:
    cleaned = re.sub(r'[\\/:*?"<>|]+', " ", name or "")
    cleaned = re.sub(r"\s+", " ", cleaned).strip()
    if not cleaned:
        cleaned = "Prospect"
    return f"{customer_id:04d} {cleaned[:80]}"


def add_page(doc: fitz.Document, image: Image.Image, trim_w: float, trim_h: float, slug: str) -> float:
    margin = MARGIN_IN * INCH
    bleed = BLEED_IN * INCH
    tw = trim_w * INCH
    th = trim_h * INCH
    page = doc.new_page(width=tw + 2 * margin, height=th + 2 * margin)
    ox, oy = margin, margin
    trim = fitz.Rect(ox, oy, ox + tw, oy + th)
    bleed_rect = fitz.Rect(ox - bleed, oy - bleed, ox + tw + bleed, oy + th + bleed)
    jpeg, dpi = art_for_page(image, trim_w, trim_h)
    page.insert_image(bleed_rect, stream=jpeg)
    draw_crop_marks(page, ox, oy, tw, th)
    page.set_trimbox(trim)
    page.set_bleedbox(bleed_rect)
    page.set_artbox(trim)

    fontsize = 7
    max_width = tw - 8
    while fontsize > 5 and fitz.get_text_length(slug, fontname="helv", fontsize=fontsize) > max_width:
        fontsize -= 0.5
    text_width = fitz.get_text_length(slug, fontname="helv", fontsize=fontsize)
    baseline = oy + th + bleed + MARK_GAP_IN * INCH + MARK_LEN_IN * INCH * 0.72
    page.insert_text(
        fitz.Point(ox + (tw - text_width) / 2, baseline),
        slug,
        fontsize=fontsize,
        fontname="helv",
        color=(0, 0, 0),
    )
    return dpi


def write_about(path: Path) -> None:
    path.write_text(
        "\n".join(
            [
                "Ad-Rack prospect brochures",
                "",
                "Each PDF is one prospect. Pages are the brochure scans on that account,",
                "in the order they were attached.",
                "",
                "Trim sizes",
                "  4 x 9 in, 4 x 8.5 in, and 3.5 x 8.5 in are rack cards.",
                "  Letter is 8.5 x 11 in.",
                "  Custom is the measured size of a scan that does not match those trims.",
                "",
                "Every page includes:",
                "  1/8 inch bleed, made by extending the edge pixels of the scan",
                "  crop marks aligned to the trim",
                "  the prospect name under the marks, outside the trim",
                "",
                "These are scans of printed pieces, about 150 to 200 dots per inch,",
                "in RGB. They are sized for the rack or the letter page. They are not",
                "300 DPI files from the original designer.",
                "",
                "Cut to the crop marks. The name under the page is not part of the piece.",
                "",
            ]
        )
    )


def main() -> int:
    parser = argparse.ArgumentParser(description="Export print-ready prospect brochure PDFs.")
    parser.add_argument(
        "--out",
        type=Path,
        default=Path.home() / "Desktop" / "Ad-Rack Prospect Brochures",
    )
    parser.add_argument("--limit", type=int, default=0, help="Export only the first N prospects.")
    parser.add_argument("--ids", default="", help="Comma-separated customer ids to export.")
    args = parser.parse_args()

    print("Loading prospects...", flush=True)
    rows = load_rows()
    batches = batch_index()
    grouped: dict[int, dict] = {}
    order: list[int] = []
    for customer_id, name, city, state, _scan_id, original_name, stored_name in rows:
        if customer_id not in grouped:
            grouped[customer_id] = {
                "name": name or "",
                "city": city or "",
                "state": state or "",
                "sources": [],
            }
            order.append(customer_id)
        source = resolve_source(customer_id, original_name or "", stored_name or "", batches)
        grouped[customer_id]["sources"].append((original_name or stored_name or "", source))

    wanted = {int(part) for part in args.ids.split(",") if part.strip().isdigit()}
    if wanted:
        order = [customer_id for customer_id in order if customer_id in wanted]
    elif args.limit > 0:
        order = order[: args.limit]

    out = args.out
    out.mkdir(parents=True, exist_ok=True)
    index_path = out / "index.csv"
    failures = 0
    folder_counts: dict[str, int] = defaultdict(int)

    with index_path.open("w", newline="") as handle:
        writer = csv.writer(handle)
        writer.writerow(
            ["customer_id", "name", "city", "state", "folder", "pages", "trims", "dpi", "pdf", "notes"]
        )
        for index, customer_id in enumerate(order, 1):
            record = grouped[customer_id]
            name = record["name"]
            notes: list[str] = []
            pages: list[tuple[Image.Image, str, float, float, str, Path]] = []
            for label, source in record["sources"]:
                if source is None:
                    notes.append(f"missing file {label}")
                    continue
                try:
                    image = prepare_art(load_image(source))
                    folder, trim_w, trim_h, fit = choose_trim(image, source)
                    pages.append((image, folder, trim_w, trim_h, fit, source))
                except Exception as exc:  # noqa: BLE001 — keep going through the batch
                    notes.append(f"{label}: {exc}")

            if not pages:
                failures += 1
                writer.writerow(
                    [customer_id, name, record["city"], record["state"], "", 0, "", "", "", "; ".join(notes) or "no pages"]
                )
                continue

            folders = {page[1] for page in pages}
            folder = next(iter(folders)) if len(folders) == 1 else "Mixed"
            folder_dir = out / folder
            folder_dir.mkdir(parents=True, exist_ok=True)
            pdf_path = folder_dir / f"{safe_filename(customer_id, name)}.pdf"

            doc = fitz.open()
            dpis: list[int] = []
            trims: list[str] = []
            try:
                for page_no, (image, _folder, trim_w, trim_h, _fit, _source) in enumerate(pages, 1):
                    label = trim_label(trim_w, trim_h)
                    trims.append(label)
                    slug = f"{name}    {label}    {page_no} of {len(pages)}"
                    dpi = add_page(doc, image, trim_w, trim_h, slug)
                    dpis.append(int(round(dpi)))
                doc.set_metadata(
                    {
                        "title": name,
                        "author": "Ad-Rack Services LLC",
                        "subject": "Print-ready brochure scanned for a prospect",
                        "creator": "AdRackHub",
                    }
                )
                doc.save(pdf_path, deflate=True, garbage=3)
            finally:
                doc.close()

            folder_counts[folder] += 1
            writer.writerow(
                [
                    customer_id,
                    name,
                    record["city"],
                    record["state"],
                    folder,
                    len(pages),
                    " | ".join(trims),
                    min(dpis) if dpis else "",
                    str(pdf_path.relative_to(out)),
                    "; ".join(notes),
                ]
            )
            if index % 25 == 0 or index == len(order):
                print(f"  {index}/{len(order)} {name}", flush=True)

    write_about(out / "About these files.txt")
    print("Wrote", out)
    for folder, count in sorted(folder_counts.items()):
        print(f"  {folder}: {count}")
    if failures:
        print(f"  failed: {failures}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
