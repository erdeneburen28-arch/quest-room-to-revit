"""The object types the headset AI finder learns.

The first 80 are the ones it already knows (COCO, same order and the same names as
quest/Assets/RoomToRevit/Resources/AI/yolo_classes.txt, so ObjectDetector.cs keeps working).
The rest are new room/building items, taught with Google's Open Images photos.
"""

# 80 existing types (COCO order, names exactly as in yolo_classes.txt)
COCO = [
    "person", "bicycle", "car", "motorbike", "aeroplane", "bus", "train", "truck", "boat",
    "traffic light", "fire hydrant", "stop sign", "parking meter", "bench", "bird", "cat", "dog",
    "horse", "sheep", "cow", "elephant", "bear", "zebra", "giraffe", "backpack", "umbrella",
    "handbag", "tie", "suitcase", "frisbee", "skis", "snowboard", "sports ball", "kite",
    "baseball bat", "baseball glove", "skateboard", "surfboard", "tennis racket", "bottle",
    "wine glass", "cup", "fork", "knife", "spoon", "bowl", "banana", "apple", "sandwich", "orange",
    "broccoli", "carrot", "hot dog", "pizza", "donut", "cake", "chair", "sofa", "pottedplant", "bed",
    "diningtable", "toilet", "tvmonitor", "laptop", "mouse", "remote", "keyboard", "cell phone",
    "microwave", "oven", "toaster", "sink", "refrigerator", "book", "clock", "vase", "scissors",
    "teddy bear", "hair drier", "toothbrush",
]

# New types: our name -> Open Images display names that count as it.
NEW = {
    "door": ["Door"],
    "window": ["Window"],
    "socket": ["Power plugs and sockets"],
    "light switch": ["Light switch"],
    "radiator": ["Heater"],
    "cabinet": ["Cabinetry", "Cupboard", "Bathroom cabinet", "Filing cabinet"],
    "wardrobe": ["Wardrobe"],
    "drawers": ["Chest of drawers"],
    "shelf": ["Shelf", "Bookcase"],
    "desk": ["Desk"],
    "bathtub": ["Bathtub"],
    "shower": ["Shower"],
    "mirror": ["Mirror"],
    "lamp": ["Lamp"],
    "ceiling fan": ["Ceiling fan"],
    "washing machine": ["Washing machine"],
    "dishwasher": ["Dishwasher"],
    "stove": ["Gas stove"],
    "fireplace": ["Fireplace"],
    "stairs": ["Stairs"],
    "curtain": ["Curtain"],
    "blind": ["Window blind"],
    "countertop": ["Countertop"],
}

# Open Images labels that are the same thing as one of the 80 old types. Used only on the
# Open Images photos, so the old types are labelled there too (otherwise the AI would learn
# "a chair next to a door is not a chair").
OI_TO_COCO = {
    "Person": "person", "Man": "person", "Woman": "person", "Boy": "person", "Girl": "person",
    "Chair": "chair", "Couch": "sofa", "Sofa bed": "sofa", "Studio couch": "sofa", "Bed": "bed",
    "Table": "diningtable", "Kitchen & dining room table": "diningtable", "Coffee table": "diningtable",
    "Television": "tvmonitor", "Computer monitor": "tvmonitor", "Houseplant": "pottedplant",
    "Toilet": "toilet", "Sink": "sink", "Refrigerator": "refrigerator", "Oven": "oven",
    "Microwave oven": "microwave", "Laptop": "laptop", "Book": "book", "Clock": "clock",
    "Vase": "vase", "Bench": "bench", "Bottle": "bottle", "Mug": "cup", "Coffee cup": "cup",
    "Computer keyboard": "keyboard", "Computer mouse": "mouse", "Bowl": "bowl", "Toaster": "toaster",
    "Teddy bear": "teddy bear", "Cat": "cat", "Dog": "dog", "Backpack": "backpack",
    "Handbag": "handbag", "Suitcase": "suitcase", "Mobile phone": "cell phone",
}

NAMES = COCO + list(NEW.keys())
INDEX = {n: i for i, n in enumerate(NAMES)}
