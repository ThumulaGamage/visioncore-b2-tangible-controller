"""Fake tracker for testing Unity without a camera.
Sends a box pose that moves in a circle and spins, 30 times a second.
Every 6 seconds it reports 'lost' for 1 second, to test hiding.
Run:  python test_sender.py      (Ctrl+C to stop)
"""
import math
import socket
import time

ADDR = ("127.0.0.1", 5065)
sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
t0 = time.time()
print("Sending test poses to", ADDR)
while True:
    t = time.time() - t0
    x = 0.15 * math.cos(t)          # metres, OpenCV camera frame (x right, y down, z forward)
    y = 0.10 * math.sin(t)
    z = 0.60
    a = t                           # spin around the vertical axis
    qx, qy, qz, qw = 0.0, math.sin(a / 2), 0.0, math.cos(a / 2)
    valid = 0 if (t % 6) > 5 else 1
    msg = f"{valid},{x:.4f},{y:.4f},{z:.4f},{qx:.4f},{qy:.4f},{qz:.4f},{qw:.4f}"
    sock.sendto(msg.encode("ascii"), ADDR)
    time.sleep(1 / 30)
