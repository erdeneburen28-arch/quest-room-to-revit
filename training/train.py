"""Teaches the headset's AI finder the new object types, then exports it for Unity.

  python train.py --data C:\\Users\\HiTech\\r2r-ai\\data\\rooms\\rooms.yaml --out C:\\Users\\HiTech\\r2r-ai\\runs
  python train.py ... --resume        (carry on after a stop / restart)
  python train.py ... --quick         (10-minute test run on a small slice, to check everything works)

Starts from the same small YOLOv9 model the headset uses today (yolov9t), so it keeps what it
knows and only has to learn the new items. Result:
  <out>/rooms/weights/best.pt        trained model
  <out>/export/rooms_yolov9t.onnx    for Unity (same input/output shape as the current model)
  <out>/export/yolo_classes.txt      the names, one per line, same order as the model
"""
import argparse
import os
import shutil
import sys
import time

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from classes import NAMES  # noqa: E402


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--data", required=True)
    ap.add_argument("--out", required=True)
    ap.add_argument("--epochs", type=int, default=60)
    ap.add_argument("--batch", type=int, default=32)
    ap.add_argument("--workers", type=int, default=8)
    ap.add_argument("--device", default="0", help="0 = graphics card, cpu = processor")
    ap.add_argument("--no-amp", action="store_true", help="turn off mixed precision if training errors on the GPU")
    ap.add_argument("--resume", action="store_true")
    ap.add_argument("--quick", action="store_true")
    a = ap.parse_args()
    a.out = os.path.abspath(a.out)  # ultralytics 8.4 puts relative paths under runs/detect/

    import torch
    from ultralytics import YOLO

    if a.device != "cpu":
        if not torch.cuda.is_available():
            sys.exit("PyTorch can't see the graphics card. Check the AMD driver / PyTorch install.")
        print("Graphics card:", torch.cuda.get_device_name(0), flush=True)

    run_dir = os.path.join(a.out, "rooms" if not a.quick else "quick")
    t0 = time.time()
    if a.resume:
        model = YOLO(os.path.join(run_dir, "weights", "last.pt"))
        model.train(resume=True)
    else:
        model = YOLO("yolov9t.pt")  # downloads the 80-type starting model (~5 MB) the first time
        model.train(
            data=a.data,
            epochs=2 if a.quick else a.epochs,
            fraction=0.03 if a.quick else 1.0,
            imgsz=640,
            batch=a.batch,
            workers=a.workers,
            device=a.device,
            amp=not a.no_amp,
            patience=15,          # stop early if it stops improving
            close_mosaic=10,
            project=a.out,
            name=os.path.basename(run_dir),
            exist_ok=True,
            plots=True,
        )
    print(f"Training took {(time.time() - t0) / 3600:.1f} hours", flush=True)

    best = os.path.join(run_dir, "weights", "best.pt")
    trained = YOLO(best)
    names = [trained.names[i] for i in range(len(trained.names))]
    if names != NAMES:
        print("WARNING: model names differ from classes.py", flush=True)

    # Same shape as the model in the app now: input 1x3x640x640, output 1x(4+classes)x8400.
    onnx = trained.export(format="onnx", imgsz=640, opset=12, simplify=True, dynamic=False, nms=False)
    exp = os.path.join(a.out, "export")
    os.makedirs(exp, exist_ok=True)
    dest = os.path.join(exp, "rooms_yolov9t.onnx")
    shutil.copy(onnx, dest)
    with open(os.path.join(exp, "yolo_classes.txt"), "w") as f:
        f.write("\n".join(names) + "\n")

    m = trained.val(data=a.data, imgsz=640, batch=a.batch, device=a.device, plots=False, split="val")
    with open(os.path.join(exp, "scores.txt"), "w") as f:
        f.write(f"overall mAP50: {m.box.map50:.3f}  mAP50-95: {m.box.map:.3f}\n")
        for i, n in enumerate(names):
            if i in m.box.ap_class_index:
                k = list(m.box.ap_class_index).index(i)
                f.write(f"{n:16s} mAP50 {m.box.ap50[k]:.3f}\n")
    print("Exported:", dest, flush=True)
    print("Scores:", os.path.join(exp, "scores.txt"), flush=True)


if __name__ == "__main__":
    main()
