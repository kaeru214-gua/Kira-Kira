"""Offline crop hints. Emit only horizontal centres or candidate scores, never save frames."""
import sys
import os
import cv2
import numpy as np


def face_path(frames):
    cv2.setNumThreads(1)
    model = cv2.CascadeClassifier(os.path.join(cv2.data.haarcascades, 'haarcascade_frontalface_alt2.xml'))
    if model.empty():
        return []
    hints = []
    previous = None
    for i, small in enumerate(frames):
        frame = cv2.resize(small, (320, 180), interpolation=cv2.INTER_LINEAR)
        faces = model.detectMultiScale(cv2.equalizeHist(frame), scaleFactor=1.11, minNeighbors=5, minSize=(31, 31))
        def rank(face):
            x, y, width, height = face
            distance = abs((x + width / 2) / 320 - (0.5 if previous is None else previous))
            return width / (1 + (1 if previous is None else 3) * distance)
        if len(faces):
            x, y, width, height = max(faces, key=rank)
            previous = (x + width / 2) / 320
            hints.append((i, previous))
    # Ignore isolated detections and long gaps in which the subject might change.
    return [(i, x) for i, x in hints if any(0 < abs(i-j) <= 3 and abs(x-y) <= .14 for j, y in hints)]


def cover_scores(frames):
    """Prefer visible, expressive faces. No detection leaves the sharpness ranking alone."""
    cv2.setNumThreads(1)
    def classifier(name):
        return cv2.CascadeClassifier(os.path.join(cv2.data.haarcascades, 'haarcascade_' + name + '.xml'))
    face = classifier('frontalface_alt2')
    eyes = classifier('eye')
    smile = classifier('smile')
    if any(c.empty() for c in (face, eyes, smile)):
        return
    for i, frame in enumerate(frames):
        gray = cv2.equalizeHist(frame)
        boxes = face.detectMultiScale(gray, scaleFactor=1.12, minNeighbors=5, minSize=(36, 36))
        best = 0
        for x, y, w, h in sorted(boxes, key=lambda box: -int(box[2]))[:3]:
            if x < 2 or y < 2 or x+w >= 318 or y+h >= 178:
                continue
            patch = cv2.resize(gray[y:y+h, x:x+w], (96, 96))
            visible = eyes.detectMultiScale(patch[:58], 1.1, 5, minSize=(12, 12))
            pair = any(a[0] < 40 < b[0] and b[0]-a[0] > 20 and abs(a[1]-b[1]) < 15
                       for a in visible for b in visible)
            smiling = len(smile.detectMultiScale(patch[46:], 1.16, 22, minSize=(24, 12))) > 0
            best = max(best, .15 + .45 * pair + .35 * smiling)
        if best:
            yield i, best


if __name__ == "__main__" and "--covers" in sys.argv:
    data = sys.stdin.buffer.read(320 * 180 * 6 + 1)
    if len(data) == 320 * 180 * 6:
        for index, score in cover_scores(np.frombuffer(data, dtype=np.uint8).reshape((-1, 180, 320))):
            print(index, round(float(score), 3))
elif __name__ == "__main__":
    data = sys.stdin.buffer.read(128 * 72 * 120 + 1)
    if 0 < len(data) <= 128 * 72 * 120 and len(data) % (128 * 72) == 0:
        for index, centre in face_path(np.frombuffer(data, dtype=np.uint8).reshape((-1, 72, 128))):
            print(index, round(float(centre), 4))
