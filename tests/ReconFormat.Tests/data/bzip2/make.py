# Copyright (c) 2026 CAE Tech Limited
# SPDX-License-Identifier: MIT
"""
Makes the bzip2 test vectors with Python's bz2 module (libbzip2), so the
decoder in src/ReconFormat/Codecs/Bzip2.cs is checked against the reference
implementation of the format. Run from anywhere:

    python -I tests/ReconFormat.Tests/data/bzip2/make.py

Writes NAME.bz2 for each case and cases.json with each output's length and
SHA-256. Deterministic: the same files every time.
"""
import bz2
import hashlib
import json
import os
import random

HERE = os.path.dirname(os.path.abspath(__file__))


def cases():
    rnd = random.Random(20261220)
    yield "empty", b"", 9
    yield "one-byte", b"x", 9
    yield "hello", b"hello, recon\n" * 3, 9
    yield "all-bytes", bytes(range(256)) * 4, 9
    # Runs around the initial run-length coding's limits: 4 equal bytes, then a count up to 255
    for n in (3, 4, 5, 8, 255, 258, 259, 260, 263, 1000):
        yield "run-%d" % n, b"ab" + b"z" * n + b"cd" + b"z" * n, 9
    yield "runs-mixed", b"".join(bytes([i % 7]) * (i % 300) for i in range(400)), 9
    yield "random-level-1", bytes(rnd.getrandbits(8) for _ in range(250_000)), 1  # 3 blocks
    yield "random-level-9", bytes(rnd.getrandbits(8) for _ in range(50_000)), 9
    yield "text-level-5", b" ".join(b"word%d" % rnd.randrange(5000) for _ in range(120_000)), 5
    yield "zeros-multiblock", bytes(2_000_000), 1  # a long run split over blocks
    # Few distinct bytes (small alphabets), and floats like a meld column
    yield "two-symbols", bytes(rnd.choice(b"01") for _ in range(30_000)), 9
    import struct
    yield "doubles", b"".join(struct.pack(">d", i * 0.001) for i in range(20_000)), 9


def main():
    manifest = []
    for name, data, level in cases():
        comp = bz2.compress(data, level)
        with open(os.path.join(HERE, name + ".bz2"), "wb") as fp:
            fp.write(comp)
        manifest.append({"name": name, "length": len(data), "sha256": hashlib.sha256(data).hexdigest()})
    # Two streams concatenated: a block holds every stream in turn (CLARIFICATIONS.md 7.1)
    a, b = b"first stream;", b"second stream" * 50
    with open(os.path.join(HERE, "concatenated.bz2"), "wb") as fp:
        fp.write(bz2.compress(a, 9) + bz2.compress(b, 1))
    manifest.append({"name": "concatenated", "length": len(a + b), "sha256": hashlib.sha256(a + b).hexdigest()})
    with open(os.path.join(HERE, "cases.json"), "w", newline="\n") as fp:
        json.dump(manifest, fp, indent=1)
        fp.write("\n")


if __name__ == "__main__":
    main()
