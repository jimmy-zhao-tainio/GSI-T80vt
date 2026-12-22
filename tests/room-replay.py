"""Verify the silent ROOM replay using saved microphone samples (NumPy).
Run python tests/room-replay.py out/NAME after a headless replay.
"""
from pathlib import Path
import re
import sys
import numpy as np

fs = 48000
hz = np.arange(20, 161)


def read(folder, path):
    with open(folder / path, 'rb') as f:
        # measure:write-wave emits mono FLOAT32, fmt(18), fact(4), data.
        header = f.read(58)
        assert header[:4] == b'RIFF' and header[8:16] == b'WAVEfmt '
        assert header[20:24] == b'\x03\0\x01\0' and header[50:54] == b'data'
        assert int.from_bytes(header[24:28], 'little') == fs
        samples = np.frombuffer(f.read(), dtype='<f4').astype(float)
        assert len(samples)*4 == int.from_bytes(header[-4:], 'little')
        assert np.isfinite(samples).all()
        return samples


def transfer(folder, path):
    ir = read(folder, path)
    assert ir.shape == (60000,)
    return np.fft.rfft(ir, 2*fs)[hz*2]


def db(x):
    return 20*np.log10(np.abs(x))


def raw_response(folder, name):
    # Independent magnitude estimate. No knowledge of speaker parameters,
    # phase, recovered impulse, optimizer or acoustic reference arrival.
    y = read(folder, 'mic/'+name+'.wav')
    assert np.max(abs(y)) < .99
    n = 4*fs
    i = np.arange(n)
    k = np.log(210/16)/n
    taper = np.minimum(1, np.minimum(i, n-1-i)/4800)
    x = 10**(-42/20)*(.5-.5*np.cos(np.pi*taper))*np.sin(2*np.pi*16/(fs*k)*np.expm1(k*i))
    # Exclude the two timing markers. Use integer Hz bins, keep decay.
    rec = y[fs:6*fs]
    return np.fft.rfft(rec)[hz*5]/np.fft.rfft(x)[hz*4]


def pressure_check(folder):
    # Only magnitudes are needed here. The virtual mic gets each main
    # at half level, and the sum of those two bass feeds at each sub.
    original = [np.abs(transfer(folder,f'fit-M1-{s}/main.wav')) for s in ('L','R')]
    a, b = [np.abs(transfer(folder, f'fit-M1-L/{k}.wav')) for k in ('sub1','sub2')]
    text = ' '.join((folder/'report.txt').read_text(encoding='utf-8-sig').split())
    data = {}
    for mode in ('Original', 'Response', 'Summation'):
        part = text.split(mode+' HP ')[1]
        head = part.split(' L RMS ')[0]
        hp, lp = re.match(r'(\d+) LP (\d+)',head).groups()
        assert int(hp) == 80
        g1, g2 = [10**(int(g)/20) for g in re.findall(r'ms (-?\d+) dB',head)]
        w = np.pi*hz/fs
        def lr(c):
            return 1/(1+(np.tan(w)/np.tan(np.pi*c/fs))**4)
        scale = lr(int(lp))/lr(80)
        for center, gain, q in re.findall(r'\((\d+) (-\d+) (\d+)\)',head):
            r = np.tan(w)/np.tan(np.pi*int(center)/fs)
            u = (1-r**2)**2
            t = (r/int(q))**2
            scale *= np.sqrt((u+t*10**(int(gain)/20))/(u+t*10**(-int(gain)/20)))
        actual = np.abs(transfer(folder,f'playback/{mode}-LR.wav'))
        ceiling = (original[0]+original[1])/2+(g1*a+g2*b)*scale
        diff = db(ceiling)-db(actual)
        expected = float(part.split(' LR RMS ')[1].split(' cancellation ')[1].split()[0])
        data[mode] = np.average(diff,weights=1/hz)
        print(mode, 'mean loss', round(data[mode], 3), 'model', expected)
        assert abs(data[mode]-expected) < .05
    assert data['Summation'] < data['Response']


def verify(folder):
    groups = []
    for side in ('L', 'R'):
        main, a, b, total, repeat = [transfer(folder, f'fit-M1-{side}/{key}.wav')
                                      for key in ('main', 'sub1', 'sub2', 'sum', 'repeat')]
        assert np.linalg.norm(total-repeat)/np.linalg.norm(total) < .01
        assert np.linalg.norm(main+a+b-total)/np.linalg.norm(total) < .01
        groups.append(total)
        for key, path, band in [('main', main, hz >= 100), ('sub1', a, hz <= 70), ('sub2', b, hz <= 70)]:
            print(side, key, 'passband range', round(float(np.ptp(db(path[band]))), 2), 'dB')
    rise = np.log2(160/hz)
    target = np.mean((db(groups)-rise)[:,hz>=110])+rise
    def score(y):
        return np.sqrt(np.average((db(y)-target)**2, weights=1/hz))
    # A clock error in the opposite-marker R survey can preserve solo
    # levels while spoiling the LR prediction. Check every replay against
    # the projection, including the simultaneous programme excluded from fit.
    text = ' '.join((folder/'report.txt').read_text(encoding='utf-8-sig').split())
    results = {}
    for mode in ('Original', 'Fixed', 'Response', 'Settling', 'Crossover', 'Summation'):
        l, r, both = [transfer(folder, f'playback/{mode}-{side}.wav') for side in ('L', 'R', 'LR')]
        direct = raw_response(folder, mode)
        diff = abs(db(direct)-db(both))
        assert max(diff[1:-1]) < .1, (mode, max(diff[1:-1]))
        assert abs(score(both)-score(direct)) < .01
        rows = text.split(mode+' HP ')[1].split(' RMS ')
        for i, observed in enumerate((l, r, both), 1):
            values = rows[i].split(' predicted ')[1]
            predicted = float(values.split()[0])
            gap = float(values.split(' max gap ')[1].split()[0])
            assert gap < .1 and abs(score(observed)-predicted) < .05, (mode, i, gap)
        results[mode] = np.array([score(l), score(r), score(both)])
        print(mode, 'RMS L R LR', results[mode].round(3), 'direct', round(score(direct), 3),
              'max interior difference', round(max(diff[1:-1]), 4), 'dB')
    # Search for new holes between the integer fit bins too. Evaluate the
    # recorded 1.25 s impulses on a denser grid, keeping the design anchor.
    # This interpolates the spectrum without changing the observation time.
    dense = np.arange(20*8, 160*8+1)
    aim = target[-1] + np.log2(160*8/dense)
    for side in ('L', 'R', 'LR'):
        ir = read(folder, f'playback/Response-{side}.wav')
        deviation = db(np.fft.rfft(ir, 8*fs)[dense])-aim
        print(side, '44 Hz', round(deviation[8*(44-20)], 2),
              'min', round(deviation.min(), 2), 'at', dense[deviation.argmin()]/8, 'Hz',
              'max', round(deviation.max(), 2))
        # The old one-output-at-a-time fit passed the RMS test but opened
        # a 5.5 dB hole. Check the entire band on each path independently.
        assert deviation.min() >= -3 and deviation.max() <= 4.5, side
    # These are acceptance checks for this fixed synthetic specimen.
    # No ordering of the optimizers is assumed.
    for mode in ('Fixed', 'Response', 'Settling', 'Crossover', 'Summation'):
        assert np.all(results[mode] < results['Original'])
    pressure_check(folder)
    return results


if __name__ == '__main__':
    verify(Path(sys.argv[1]))
