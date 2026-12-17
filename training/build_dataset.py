"""Downloads and prepares the teaching photos for the AI finder (run once, needs internet).

  python build_dataset.py --root C:\\Users\\HiTech\\r2r-ai\\data

Makes  <root>/rooms/images/{train,val}/*.jpg  +  <root>/rooms/labels/{train,val}/*.txt  and
<root>/rooms/rooms.yaml (the file the trainer reads). Photos are shrunk to 640 px on the long
side to save disk and time. Safe to stop and run again: finished photos are skipped.

Sources (both free to use):
  * COCO 2017 (annotations CC BY 4.0) - keeps the 80 types the model already knows.
  * Open Images V7 boxes (CC BY 4.0; photos CC BY 2.0) - the new room items.
"""
import argparse
import csv
import hashlib
import io
import json
import os
import sys
import time
import urllib.request
import zipfile
from collections import defaultdict
from concurrent.futures import ThreadPoolExecutor, as_completed

from PIL import Image

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from classes import COCO, NEW, OI_TO_COCO, NAMES, INDEX  # noqa: E402

COCO_ANN = "http://images.cocodataset.org/annotations/annotations_trainval2017.zip"
COCO_IMG = "http://images.cocodataset.org/{split}2017/{file}"
OI_CLASSES = "https://storage.googleapis.com/openimages/v7/oidv7-class-descriptions-boxable.csv"
OI_BOXES = {
    "train": "https://storage.googleapis.com/openimages/v6/oidv6-train-annotations-bbox.csv",
    "val": "https://storage.googleapis.com/openimages/v5/validation-annotations-bbox.csv",
}
OI_IMG = "https://open-images-dataset.s3.amazonaws.com/{split}/{id}.jpg"

# COCO types that matter indoors: every photo with one of these is used.
COCO_INDOOR = {"chair", "sofa", "pottedplant", "bed", "diningtable", "toilet", "tvmonitor", "laptop",
               "microwave", "oven", "toaster", "sink", "refrigerator", "book", "clock", "vase", "bench",
               "keyboard", "mouse", "remote", "cup", "bottle", "teddy bear", "hair drier", "toothbrush"}


def log(*a):
    print(time.strftime("%H:%M:%S"), *a, flush=True)


def fetch(url, dest):
    """Download url to dest (resumable by re-running; skips if already there)."""
    if os.path.exists(dest) and os.path.getsize(dest) > 0:
        return dest
    os.makedirs(os.path.dirname(dest), exist_ok=True)
    tmp = dest + ".part"
    log("downloading", url)
    with urllib.request.urlopen(url, timeout=120) as r, open(tmp, "wb") as f:
        total = int(r.headers.get("Content-Length") or 0)
        done, last = 0, 0
        while True:
            chunk = r.read(1 << 20)
            if not chunk:
                break
            f.write(chunk)
            done += len(chunk)
            if total and done - last > total / 20:
                last = done
                log(f"  {done * 100 // total}%  ({done >> 20} of {total >> 20} MB)")
    os.replace(tmp, dest)
    return dest


def stable_order(ids):
    """Same 'random' order every run, so re-runs pick the same photos."""
    return sorted(ids, key=lambda s: hashlib.md5(s.encode()).hexdigest())


def save_photo(url, img_path, lbl_path, lines):
    if os.path.exists(img_path) and os.path.exists(lbl_path):
        return True
    for attempt in range(3):
        try:
            with urllib.request.urlopen(url, timeout=60) as r:
                data = r.read()
            im = Image.open(io.BytesIO(data)).convert("RGB")
            im.thumbnail((640, 640))
            im.save(img_path, "JPEG", quality=90)
            with open(lbl_path, "w") as f:
                f.write("\n".join(lines) + "\n")
            return True
        except Exception:
            time.sleep(1 + attempt * 2)
    return False


def download_all(jobs, out, split, threads):
    img_dir = os.path.join(out, "images", split)
    lbl_dir = os.path.join(out, "labels", split)
    os.makedirs(img_dir, exist_ok=True)
    os.makedirs(lbl_dir, exist_ok=True)
    ok = bad = 0
    with ThreadPoolExecutor(threads) as pool:
        futs = [pool.submit(save_photo, url, os.path.join(img_dir, name + ".jpg"),
                            os.path.join(lbl_dir, name + ".txt"), lines) for name, url, lines in jobs]
        for i, fut in enumerate(as_completed(futs), 1):
            if fut.result():
                ok += 1
            else:
                bad += 1
            if i % 1000 == 0 or i == len(futs):
                log(f"  {split}: {i}/{len(futs)} photos ({bad} failed)")
    return ok, bad


# ---------------- COCO ----------------

def coco_jobs(raw, split, max_images):
    z = fetch(COCO_ANN, os.path.join(raw, "coco", "annotations_trainval2017.zip"))
    with zipfile.ZipFile(z) as zf:
        d = json.load(zf.open(f"annotations/instances_{split}2017.json"))
    cat_to_idx = {c["id"]: i for i, c in enumerate(sorted(d["categories"], key=lambda c: c["id"]))}
    images = {im["id"]: im for im in d["images"]}
    boxes = defaultdict(list)
    for a in d["annotations"]:
        boxes[a["image_id"]].append(a)
    indoor = {INDEX[n] for n in COCO_INDOOR}
    with_indoor, others = [], []
    for img_id, anns in boxes.items():
        (with_indoor if any(cat_to_idx[a["category_id"]] in indoor for a in anns) else others).append(str(img_id))
    # Mostly indoor photos, plus some of everything else so nothing is forgotten.
    n_other = max_images // 5
    pick = stable_order(with_indoor)[: max_images - n_other] + stable_order(others)[:n_other]
    jobs = []
    for sid in pick:
        im = images[int(sid)]
        w, h = im["width"], im["height"]
        lines = []
        for a in boxes[int(sid)]:
            if a.get("iscrowd"):
                continue
            x, y, bw, bh = a["bbox"]
            if bw < 1 or bh < 1:
                continue
            lines.append(f"{cat_to_idx[a['category_id']]} {(x + bw / 2) / w:.6f} {(y + bh / 2) / h:.6f} {bw / w:.6f} {bh / h:.6f}")
        if lines:
            jobs.append(("coco_" + im["file_name"][:-4], COCO_IMG.format(split=split, file=im["file_name"]), lines))
    log(f"COCO {split}: {len(jobs)} photos chosen")
    return jobs


# ---------------- Open Images ----------------

def oi_jobs(raw, split, per_class):
    names = {}
    with open(fetch(OI_CLASSES, os.path.join(raw, "openimages", "classes.csv")), encoding="utf-8") as f:
        for row in csv.reader(f):
            names[row[1]] = row[0]
    mid_to_idx = {}
    for ours, theirs in NEW.items():
        for t in theirs:
            mid_to_idx[names[t]] = INDEX[ours]
    for theirs, ours in OI_TO_COCO.items():
        if theirs in names:
            mid_to_idx[names[theirs]] = INDEX[ours]
    new_idx = {INDEX[n] for n in NEW}

    path = fetch(OI_BOXES[split], os.path.join(raw, "openimages", f"boxes_{split}.csv"))
    log(f"reading Open Images {split} boxes (takes a few minutes for train)...")
    boxes = defaultdict(list)
    skip = set()
    with open(path, encoding="utf-8") as f:
        r = csv.reader(f)
        next(r)
        for row in r:
            idx = mid_to_idx.get(row[2])
            if idx is None:
                continue
            img = row[0]
            if row[10] == "1" or row[11] == "1":  # group box, or a drawing/picture of the thing
                if idx in new_idx:
                    skip.add(img)  # can't label it properly: leave this photo out
                continue  # for the old 80 types just leave that box out
            x0, x1, y0, y1 = map(float, row[4:8])
            boxes[img].append((idx, (x0 + x1) / 2, (y0 + y1) / 2, x1 - x0, y1 - y0))
    by_class = defaultdict(list)
    for img, bs in boxes.items():
        if img in skip:
            continue
        for c in {b[0] for b in bs if b[0] in new_idx}:
            by_class[c].append(img)
    chosen = set()
    count = defaultdict(int)
    # Rarest types first, so they get every photo there is.
    for c in sorted(by_class, key=lambda c: len(by_class[c])):
        for img in stable_order(by_class[c]):
            if count[c] >= per_class:
                break
            if img not in chosen:
                chosen.add(img)
                for cc in {b[0] for b in boxes[img] if b[0] in new_idx}:
                    count[cc] += 1
    for c in sorted(new_idx):
        log(f"  {NAMES[c]:16s} {count[c]:5d} photos (of {len(by_class[c])} available)")
    folder = "train" if split == "train" else "validation"
    jobs = [("oi_" + img, OI_IMG.format(split=folder, id=img),
             [f"{c} {x:.6f} {y:.6f} {w:.6f} {h:.6f}" for c, x, y, w, h in boxes[img]]) for img in sorted(chosen)]
    log(f"Open Images {split}: {len(jobs)} photos chosen")
    return jobs


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--root", required=True, help="folder for all data (NOT inside OneDrive)")
    ap.add_argument("--coco-train", type=int, default=25000)
    ap.add_argument("--coco-val", type=int, default=2500)
    ap.add_argument("--oi-per-class", type=int, default=2000)
    ap.add_argument("--oi-val-per-class", type=int, default=150)
    ap.add_argument("--threads", type=int, default=32)
    a = ap.parse_args()
    if "onedrive" in os.path.abspath(a.root).lower():
        sys.exit("Please put the data outside OneDrive (it would try to upload gigabytes).")
    raw = os.path.join(a.root, "raw")
    out = os.path.join(a.root, "rooms")

    total = {}
    for split, jobs in (
        ("val", coco_jobs(raw, "val", a.coco_val) + oi_jobs(raw, "val", a.oi_val_per_class)),
        ("train", coco_jobs(raw, "train", a.coco_train) + oi_jobs(raw, "train", a.oi_per_class)),
    ):
        log(f"downloading {len(jobs)} {split} photos...")
        total[split] = download_all(jobs, out, split, a.threads)

    with open(os.path.join(out, "rooms.yaml"), "w") as f:
        f.write(f"path: {out.replace(os.sep, '/')}\ntrain: images/train\nval: images/val\nnames:\n")
        for i, n in enumerate(NAMES):
            f.write(f"  {i}: {n}\n")
    log("done:", {k: f"{v[0]} ok, {v[1]} failed" for k, v in total.items()})
    log("dataset file:", os.path.join(out, "rooms.yaml"))


if __name__ == "__main__":
    main()
