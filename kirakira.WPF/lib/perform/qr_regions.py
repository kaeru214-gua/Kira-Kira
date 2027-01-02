"""Find possible QR regions in greyscale frames. No content decoding or frame storage."""
import json
import sys

import cv2
import numpy as np


def scan(stream, width, height):
    cv2.setNumThreads(1)
    detector = cv2.QRCodeDetector()
    size = width * height
    regions = []
    index = 0
    truncated = False
    while True:
        frame = stream.read(size)
        if not frame:
            break
        if len(frame) != size:
            raise ValueError("incomplete video frame")
        image = np.frombuffer(frame, dtype=np.uint8).reshape(height, width)
        found, points = detector.detectMulti(image)
        if found:
            for box in points[:12]:
                x, y, w, h = cv2.boundingRect(box)
                if min(w, h) < 16 or w > h * 2 or h > w * 2:
                    continue
                # Bridge a single missed sample and cover small target movements.
                pad = max(w, h) * 0.22
                x0, y0 = max(0, x-pad), max(0, y-pad)
                x1, y1 = min(width, x+w+pad), min(height, y+h+pad)
                for r in reversed(regions):
                    if index-r[1] > 2 or r[1] == index:
                        continue
                    if min(x1,r[4])-max(x0,r[2]) < w*.45 or min(y1,r[5])-max(y0,r[3]) < h*.45:
                        continue
                    r[1:] = [index,min(r[2],x0),min(r[3],y0),max(r[4],x1),max(r[5],y1)]
                    break
                else:
                    if len(regions) >= 120:
                        truncated = True
                    else:
                        regions.append([index,index,x0,y0,x1,y1])
        index += 1
    print(json.dumps(dict(samples=index, regions=regions, truncated=truncated)))


if __name__ == "__main__":
    scan(sys.stdin.buffer, int(sys.argv[1]), int(sys.argv[2]))
