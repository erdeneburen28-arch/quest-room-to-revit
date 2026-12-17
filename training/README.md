# Teaching the headset AI finder new object types

The headset's AI finder starts from a small YOLOv9 model (`yolov9t`) that knows 80 everyday things.
These scripts teach it 23 more room and building items: door, window, socket, light switch,
radiator, cabinet, wardrobe, drawers, shelf, desk, bathtub, shower, mirror, lamp, ceiling fan,
washing machine, dishwasher, stove, fireplace, stairs, curtain, blind and countertop. It keeps
the original 80. The list is in `classes.py`.

## On Burnee (Windows, AMD RX 7900 XT)

You need Python 3.12 and AMD's PyTorch for Windows (ROCm 7.2.1, which needs Adrenalin driver
26.2.2 or newer). Then install `ultralytics onnx onnxslim onnxruntime`. Keep the data and the
virtual environment **outside OneDrive**, in `C:\Users\HiTech\r2r-ai`.

```
cd C:\Users\HiTech\r2r-ai
venv\Scripts\activate
python scripts\build_dataset.py --root C:\Users\HiTech\r2r-ai\data          (about 1 hour, ~5 GB)
python scripts\train.py --data data\rooms\rooms.yaml --out runs --quick     (10-minute check)
python scripts\train.py --data data\rooms\rooms.yaml --out runs             (overnight)
python scripts\train.py --data data\rooms\rooms.yaml --out runs --resume    (after a stop)
```

The output goes in `runs\export\`:
- `rooms_yolov9t.onnx` has the same input and output shape as the model the app uses now
  (1x3x640x640 in, 1x107x8400 out).
- `yolo_classes.txt` lists the names in order.
- `scores.txt` shows how well it does on each type.

To put it in the app, Unity converts the ONNX file to `.sentis` (the same way Meta's sample
does) and it replaces `quest/Assets/RoomToRevit/Resources/AI/`.

## Licences
- Photos: COCO 2017 (annotations CC BY 4.0) and Open Images V7 (boxes CC BY 4.0, photos CC BY 2.0).
- Trainer: Ultralytics, AGPL-3.0. That's fine for a private app. If the app is ever shared or
  sold, either publish its source or get an Ultralytics licence, or retrain with an MIT-licensed
  trainer.
