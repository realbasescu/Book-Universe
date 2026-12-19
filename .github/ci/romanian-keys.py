#!/usr/bin/env python3
"""Apasă tastele fizice (XTest) pentru „Călinescu șțâîă ȘȚ” pe aranjamentul românesc standard (setxkbmap ro -variant std):
ă=[  î=]  ș=;  ț='  â=\\  (codurile evdev ale tastelor)."""
import time
from Xlib import X, display
from Xlib.ext import xtest

SHIFT = 50
KEYS = [(SHIFT, 54), 34, 46, 31, 57, 26, 39, 54, 30, 65, 47, 48, 51, 35, 34, 65, (SHIFT, 47), (SHIFT, 48)]

d = display.Display()
for k in KEYS:
    mods, key = (k[0], k[1]) if isinstance(k, tuple) else (None, k)
    if mods:
        xtest.fake_input(d, X.KeyPress, mods)
    xtest.fake_input(d, X.KeyPress, key)
    xtest.fake_input(d, X.KeyRelease, key)
    if mods:
        xtest.fake_input(d, X.KeyRelease, mods)
    d.sync()
    time.sleep(0.12)
