"""Offline end-to-end comparison with directly filtered time-domain paths.
Run python tests/room-reference.py in the project root (NumPy, SciPy).
The artificial left and right programmes share physical subwoofer paths.
"""
from pathlib import Path
import subprocess
import tempfile
import sys
import numpy as np
from scipy import signal
from scipy.io import wavfile

FS, N, OLD = 48000, 60000, 80
F = np.arange(20,161)
SEATS = {'fit-M1-L': -.35, 'fit-M1-R': .49}
PATHS = ('main','sub1','sub2')

def amp(db):
    return 10**(db/20)

def db(x):
    return 20*np.log10(np.maximum(np.abs(x),1e-12))

def lr(hz,high=False):
    sec = signal.butter(2,hz,fs=FS,btype='highpass' if high else 'lowpass',output='sos')
    return np.vstack([sec,sec])

def bell(hz,g,q):
    # Prewarped analog peaking section, transformed independently of T80.
    w = 2*FS*np.tan(np.pi*hz/FS)
    a = 10**(g/40)
    return signal.bilinear([1,w*a/q,w*w],[1,w/a/q,w*w],FS)

def local_section(tag, hz, *args):
    if tag == 'PEAK':
        return bell(hz, *args)
    assert tag == 'AP'
    q, = args
    w = 2*FS*np.tan(np.pi*hz/FS)
    return signal.bilinear([1, -w/q, w*w], [1, w/q, w*w], FS)

def paths(side):
    # Ideal calibrated pressure, t=0 at sample 12000. Delayed direct, floor and
    # rear wall arrivals. The two subs couple differently to modes at 41 and 68.
    x = .22
    for j,(gain,delay,m1,m2,reflection,lag) in enumerate((
        (-.3*side,  .75*side,  1, -2, -.16,4.2+side),
        (-6+x, -3+1.4*x, 8+2*x, 5-2*x,   .27,13+x),
        (-7-x,  4-1.6*x, 6-2*x,-3+3*x,  -.22,8-1.2*x))):
        y = np.zeros(N)
        i = 12000 + round(48*delay)
        y[[i,i+round(48*lag),i+round(48*(22+x))]] = amp(gain)*np.array([1.,reflection,.095])
        for peq in ((41,m1,4.1),(68,m2,4.5),(114,3+2*x,5.1)):
            y = signal.lfilter(*bell(*peq),y)
        yield y

def filter_ir(y,j,hp,lp,cuts,local=()):
    z = signal.sosfilt(lr(hp if j==0 else lp,j==0),y)
    if j:
        for cut in cuts:
            z = signal.lfilter(*bell(*cut),z)
        for section in local:
            z = signal.lfilter(*local_section(*section), z)
    return z

def create():
    rng = np.random.default_rng(706)
    for name,x in SEATS.items():
        d = DATA/name
        d.mkdir(exist_ok=True,parents=True)
        def save(key,v):
            wavfile.write(d/(key+'.wav'),FS,v.astype('f4'))
        parts = [filter_ir(v,j,OLD,OLD,[]) for j,v in enumerate(paths(x))]
        for key,y in zip(PATHS,parts):
            save(key,y)
        for key in ('sum','repeat'):
            save(key, np.sum(parts,axis=0)+rng.normal(0,8e-8,N))

def fft(y):
    return np.fft.rfft(y,2*FS)[2*F]

def load(name,key):
    fs,y = wavfile.read(DATA/name/(key+'.wav'))
    assert fs==FS and y.shape==(N,)
    return fft(y.astype(float))


PROGRAM = r"""
(let* ((root (first *arguments*))
       (lab (room:prepare (room:read-sites root))))
  (dolist (mode '(:fixed :response :decay :summation))
    (let* ((d (room:crossover :stage :bass :high '(:lr24 80) :low '(:lr24 80)
                    :span (if (eq mode :fixed) 0 20)
                    :focus (if (eq mode :fixed) :response mode)))
           (p (room:fit lab :design d))
           (settings (room:settings p)))
      (assert (zerop (getf settings :main-ms)))
      (with-open-file (out (concatenate 'string root "/" (symbol-name mode) ".txt")
                           :direction :output :if-exists :error :if-does-not-exist :create)
        (format out "~D ~D~%" (getf p :hp) (getf p :lp))
        (dolist (s (list (getf settings :sub1) (getf settings :sub2)))
          (format out "~A ~D ~D~%" (float (first s) 1d0) (second s) (third s)))
        (loop for (f gain q) in (getf settings :shared-cuts) do (format out "cut ~D ~D ~D~%" f gain q))
        (loop for bank in (getf settings :filters) for i from 1 do
          (loop for (tag . args) in bank do
            (format out "local ~D ~A~{ ~F~}~%" i tag args)))
        (loop for s in (getf lab :sites) for r in (room:report lab p) do
          (format out "site ~A ~A ~A ~A~%" (getf s :name) (getf r :trial-rms)
                    (getf (room:settling s p) :after) (getf (getf r :cancellation) :mean-db))
          (loop for v across (getf r :prediction) do
            (format out "~A ~A~%" (realpart v) (imagpart v))))))))
"""

def tail(v, origin=None):
    spec = np.zeros(1024, dtype=complex)
    edge = np.minimum(10, np.minimum(F-20,160-F))
    spec[F] = v*.5*(1-np.cos(np.pi*edge/10))
    env = abs(np.fft.ifft(spec))
    k = np.argmax(env) if origin is None else origin
    t = np.arange(-30,308)
    energy = env[(k+t)%1024]**2
    return k, 10*np.log10(energy[t>=82].sum()/energy[t<82].sum())

def verify(mode):
    rows = (DATA/(mode+'.txt')).read_text(encoding='utf-8-sig').splitlines()
    def numbers(line):
        return [float(s.replace('d','e')) for s in line.split()]
    hp, lp = numbers(rows.pop(0))
    assert hp == OLD
    a, b = [numbers(rows.pop(0)) for _ in range(2)]
    def lag(leg):
        ms,gain,sign = leg
        assert ms >= 0
        return sign*amp(gain)*np.exp(-2j*np.pi*F*ms/1000)
    cuts = []
    while rows[0].startswith('cut '):
        cuts.append(numbers(rows.pop(0)[4:]))
    local = [[], [], []]
    while rows[0].startswith('local '):
        _, sub, tag, args = rows.pop(0).split(maxsplit=3)
        assert sub in ('1', '2')
        local[int(sub)].append((tag, *numbers(args)))
    print(mode, 'LP', lp, 'subs', a, b, 'cuts', cuts, 'local', local[1:])
    tilt = np.log2(160/F)
    anchor = np.mean([(db(load(name,'sum'))-tilt)[F>=110] for name in SEATS])
    def rms(v):
        return np.sqrt(np.average((db(v)-anchor-tilt)**2, weights=1/F))
    metrics = []
    for name,side in SEATS.items():
        main,sub1,sub2 = [fft(filter_ir(y,j,hp,lp,cuts,local[j])) for j,y in enumerate(paths(side))]
        v = main+lag(a)*sub1+lag(b)*sub2
        ceiling = np.abs(main)+np.abs(lag(a)*sub1)+np.abs(lag(b)*sub2)
        loss = np.average(db(ceiling)-db(v), weights=1/F)
        tag,site,r,t,c = rows.pop(0).split()
        assert (tag,site) == ('site',name)
        wanted = np.array([complex(*numbers(rows.pop(0))) for _ in F])
        baseline = load(name,'sum')
        origin,before = tail(baseline)
        after = tail(v,origin)[1]
        discrepancy = max(abs(v-wanted))
        print(f'{name} RMS {rms(baseline):.3f} -> {rms(v):.3f} dB, late/early {before:.3f} -> {after:.3f} dB, max complex error {discrepancy:.1e}')
        assert discrepancy < 2e-6 and abs(rms(v)-numbers(r)[0]) < 1e-4
        assert abs(after-numbers(t)[0]) < .001
        assert abs(loss-numbers(c)[0]) < .0001
        e = db(v)-anchor-tilt
        metrics.append([rms(v), -min(e), max(e), after, loss])
    assert not rows
    return np.array(metrics)

if __name__ == '__main__':
    worker = Path(sys.argv[1] if len(sys.argv)>1 else 'out/lisp/t80-lisp.exe').resolve()
    with tempfile.TemporaryDirectory() as folder:
        DATA = Path(folder)
        create()
        script = DATA/'reference.lisp'
        script.write_text(PROGRAM,encoding='utf-8')
        subprocess.run([worker,'--run',script,'--',DATA.as_posix()],check=True)
        check = {k:verify(k) for k in ('FIXED','RESPONSE','DECAY','SUMMATION')}
        delta = check['SUMMATION'] - check['RESPONSE']
        # The limits apply separately to the two inputs. Allow for float IRs.
        assert np.all(delta <= np.array([0, .15, .15, 0, 0])+.0001), delta
