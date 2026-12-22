"""Offline two-sub audit. Run python tests/room-robustness.py [worker [prior-worker]].

Only NumPy and T80 are required. Each worker receives two inputs at one seat.
The displaced microphones exist only in Python. These are deterministic stress
cases for small changes in position, not measured rooms or pass/fail rankings.
RMS is error against a common 3 dB tilt. Loss is cancellation relative to the
sum of path magnitudes. Both use 1/f weights on 20..160 Hz. L and R refer to
the fitted seat. Worst is the largest of the four displaced-mic readings.
"""
from pathlib import Path
import subprocess
import sys
import tempfile
import wave

import numpy as np

FS = 48000
F = np.arange(20, 161)
# Width, length, height in metres, sub coordinates in the floor plane, reflection gain.
ROOMS = {
    'front': ((4.7, 6.3, 2.5), ((.40, .28), (3.85, .55)), .38),
    'opposed': ((4.1, 5.4, 2.4), ((.46, .38), (3.65, 5.02)), .53),
    'side': ((5.1, 7.2, 2.7), ((.34, 3.2), (3.70, .29)), .44),
}
SHIFTS = [(0, 0), (-.18, .10), (.18, -.10)]


def db(v):
    return 20 * np.log10(np.maximum(abs(v), 1e-12))


def pressure(f, size, source, mic, reflection, sub):
    """Direct sound, two wall images and damped axial resonances."""
    def ray(xyz):
        d = np.linalg.norm(mic - xyz)
        return np.exp(-2j * np.pi * f * d / 343) / d

    direct = ray(source)
    field = direct + reflection * (ray((-source[0], *source[1:]))
                                 + ray((source[0], 2 * size[1] - source[1], source[2])))
    # At opposite ends an odd axial mode changes sign. Both subs see the
    # same mode frequencies as the mains, with different coupling.
    for length, src, dst in zip(size, source, mic):
        for n in (1, 2):
            s = 1j * f / (343 * n / (2 * length))
            coupling = np.cos(np.pi * n * src / length) * np.cos(np.pi * n * dst / length)
            field += .26 * coupling * (s / 8) / (1 + s / 8 + s*s)
    # Sealed-box high-pass and relative drive. The two subs share the bass feed.
    s = 1j * f / (29 if sub else 41)
    return (.53 if sub else .75) * field * s*s / (1 + 1.4*s + s*s)


def axis(f, hz):
    """Prewarped bilinear frequency, used for both LR24 and the EQ sections."""
    return 1j * np.tan(np.pi * f / FS) / np.tan(np.pi * hz / FS)


def lr(f, hz, high=False):
    s = axis(f, hz)
    return ((s*s if high else 1) / (1 + np.sqrt(2)*s + s*s))**2


def fixture(folder, size, subs, reflection):
    w, length, _ = size
    sources = [(.24*w, .70, .92), (.78*w, .88, .92), *(xy + (.35,) for xy in subs)]
    seats = []
    for dx, dy in SHIFTS:
        mic = np.array([.47*w + dx, .63*length + dy, 1.04])
        f = np.arange(FS//2 + 1) if not (dx or dy) else F
        paths = np.array([pressure(f, size, xyz, mic, reflection, i >= 2)
                          for i, xyz in enumerate(sources)])
        if not (dx or dy):
            # One second of PCM puts each integer Hz on its own DFT bin.
            for j, side in enumerate('LR'):
                d = folder / ('fit-' + side)
                d.mkdir(parents=True)
                m, a, b = paths[[j, 2, 3]] * [lr(f, 80, True), lr(f, 80), lr(f, 80)]
                for name, v in zip(('main', 'sub1', 'sub2', 'sum'), (m, a, b, m+a+b)):
                    y = np.fft.irfft(v)
                    assert max(abs(y)) < 1
                    with wave.open(str(d / (name + '.wav')), 'wb') as out:
                        out.setparams((1, 4, FS, FS, 'NONE', ''))
                        out.writeframes(np.rint(y * 2**31).astype('<i4').tobytes())
            paths = paths[:, F]
        seats.append(paths[[[0, 2, 3], [1, 2, 3]]])
    return np.array(seats)


PROGRAM = r"""
(dolist (root (rest *arguments*))
  (let ((lab (room:prepare (room:read-sites root))))
    (dolist (mode (if (equal "prior" (first *arguments*)) '(:summation) '(:response :summation)))
      (let* ((d (room:crossover :stage :bass :high '(:lr24 80) :low '(:lr24 80)
                                :mains :lock :span 20 :focus mode))
             (p (room:fit lab :design d))
             (r (room:settings p)))
        (assert (zerop (getf r :main-ms)))
        (with-open-file (out (concatenate 'string root "/" (first *arguments*) "-" (symbol-name mode) ".txt")
                             :direction :output :if-exists :error :if-does-not-exist :create)
          (flet ((row (tag numbers)
                   (format out "~A~{ ~A~}~%" tag (mapcar (lambda (x) (float x 1d0)) numbers))))
            (row "XO" (list (getf p :hp) (getf p :lp)))
            (dolist (s (or (getf r :subs) (list (getf r :sub1) (getf r :sub2)))) (row "SUB" s))
            (dolist (cut (getf r :shared-cuts)) (row "PEAK" (cons 0 cut)))
            (loop for group in (getf r :filters) for i from 1 do
              (dolist (section group) (row (symbol-name (first section)) (cons i (rest section)))))
            (dolist (site (getf lab :sites))
              (loop for v across (room:predict site p) do
                (row "P" (list (realpart v) (imagpart v)))))))))))
"""


def section(kind, hz, *args):
    s = axis(F, hz)
    if kind == 'AP':
        q, = args
        return (1 - s/q + s*s) / (1 + s/q + s*s)
    assert kind == 'PEAK'
    gain, q = args
    a = 10**(gain/40)
    return (1 + s*a/q + s*s) / (1 + s/(a*q) + s*s)


def replay(path, seats):
    """Replace the crossover on raw acoustic paths and apply only published settings."""
    rows = []
    for line in path.read_text(encoding='utf-8-sig').splitlines():
        tag, *nums = line.split()
        rows.append((tag, [float(v.lower().replace('d', 'e')) for v in nums]))
    tag, (hp, lp) = rows.pop(0)
    assert tag == 'XO' and hp == 80 and 60 <= lp <= 100
    factors = [lr(F, hp, True)]
    for _ in range(2):
        tag, (ms, trim, polarity) = rows.pop(0)
        assert tag == 'SUB' and 0 <= ms <= 30 and trim <= 0 and polarity in (-1, 1)
        factors.append(lr(F, lp) * polarity * 10**(trim/20) * np.exp(-2j*np.pi*F*ms/1000))
    local = []
    while rows[0][0] != 'P':
        kind, (i, *params) = rows.pop(0)
        assert i in (0, 1, 2)
        if i:
            local.append(f'S{int(i)}-{kind}')
        for j in (1, 2) if i == 0 else (int(i),):
            factors[j] *= section(kind, *params)
    measured = seats * factors
    predicted = np.array([complex(*pair) for tag, pair in rows if tag == 'P']).reshape(2, len(F))
    error = np.max(abs(measured[0].sum(axis=1) - predicted))
    assert error < 2e-6, (path, error)
    return measured, f'LP {lp:g}  {",".join(local) or "-"}  err {error:.1e}'


def show(name, paths, target, info=''):
    total = paths.sum(axis=2)
    rms = np.sqrt(np.average((db(total) - target)**2, axis=-1, weights=1/F))
    loss = np.average(db(abs(paths).sum(axis=2)) - db(total), axis=-1, weights=1/F)
    print(f'{name:10} {rms[0,0]:5.2f} {rms[0,1]:5.2f} {rms[1:].max():5.2f}'
          f'   {loss[0,0]:5.2f} {loss[0,1]:5.2f} {loss[1:].max():5.2f}   {info}')


def run(root, worker, prior=None):
    # Control points for independent section replay, including runs where
    # the fitter rejects every local section.
    ap = section('AP', 80, 1)
    np.testing.assert_allclose(abs(ap), 1)
    assert ap[F == 80].item() == -1
    np.testing.assert_allclose(db(section('PEAK', 80, -6, 2))[F == 80], -6)
    np.testing.assert_allclose(abs(lr(F, 80) + lr(F, 80, True)), 1)
    script = root / 'fit.lisp'
    script.write_text(PROGRAM, encoding='utf-8')
    rooms = {name: fixture(root/name, *args) for name, args in ROOMS.items()}
    for label, exe in [('current', worker), ('prior', prior)]:
        if not exe:
            continue
        subprocess.run([Path(exe).resolve(), '--run', script, '--', label,
                        *((root/name).as_posix() for name in rooms)], check=True)
    for name, seats in rooms.items():
        raw = seats * [lr(F, 80, True), lr(F, 80), lr(F, 80)]
        tilt = np.log2(160/F)
        target = tilt + (db(raw[0].sum(axis=1)) - tilt)[:, F >= 110].mean()
        print(f'\n{name:10} RMS dB L/R/worst   Loss dB L/R/worst')
        show('as wired', raw, target)
        for label, file in [('response', 'current-RESPONSE'), ('prior sum', 'prior-SUMMATION'),
                            ('summation', 'current-SUMMATION')]:
            if prior or label != 'prior sum':
                trial, info = replay(root/name/(file + '.txt'), seats)
                show(label, trial, target, info)


if __name__ == '__main__':
    with tempfile.TemporaryDirectory() as tmp:
        run(Path(tmp), *(sys.argv[1:] or ['out/lisp/t80-lisp.exe']))
