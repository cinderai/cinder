import audioop
import hashlib
import json
import os
import random
import struct
import sys

here = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.environ.get("CINDER_PY", os.path.join(here, "..", "..", "..", "cinder-ui")))

import voice


def frag(rng, n, kind):
    if kind == "zero":
        return bytes(n * 2)
    if kind == "edge":
        vals = [rng.choice((-32768, 32767, -1, 0, 1, -32767)) for _ in range(n)]
    elif kind == "small":
        vals = [rng.randint(-40, 40) for _ in range(n)]
    else:
        vals = [rng.randint(-32768, 32767) for _ in range(n)]
    return struct.pack("<%dh" % n, *vals)


def main(out):
    rng = random.Random(7)
    cases = []
    for i in range(60):
        kind = ("zero", "edge", "small", "wide")[i % 4]
        n = rng.choice((0, 2, 6, 12, 40, 96, 480, 1920, 3846))
        data = frag(rng, n, kind)
        mono = audioop.tomono(data, 2, 0.5, 0.5)
        lr = audioop.tomono(data, 2, 0.7, 0.4)
        rate, state = audioop.ratecv(mono, 2, 1, 48000, 16000, None)
        rate2, _ = audioop.ratecv(data, 2, 2, 48000, 22050, None)
        factor = rng.choice((0.0, 0.5, 1.0, 1.7, 20.0, 3.3333))
        cases.append({
            "data": data.hex(),
            "rms": audioop.rms(data, 2),
            "max": audioop.max(data, 2),
            "mono": hashlib.sha256(mono).hexdigest(),
            "lr": hashlib.sha256(lr).hexdigest(),
            "ratecv": hashlib.sha256(rate).hexdigest(),
            "ratecv_len": len(rate),
            "state": [state[0], [list(s) for s in state[1]]],
            "ratecv2": hashlib.sha256(rate2).hexdigest(),
            "factor": factor,
            "mul": hashlib.sha256(audioop.mul(data, 2, factor)).hexdigest(),
            "wav": hashlib.sha256(voice.to_wav(data if len(data) % 4 == 0 else data[:len(data) // 4 * 4])).hexdigest(),
        })
    with open(out, "w") as f:
        json.dump(cases, f, indent=0)


if __name__ == "__main__":
    main(sys.argv[1])
