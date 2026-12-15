"""Rebuild original mono Foley from scratch with Python, numpy and scipy.
No input recordings. Air is turbulent flow through resonant bands, water
impulses excite shrinking bubbles, hard contacts excite damped modes.
"""
from pathlib import Path
import numpy as np
from scipy.io import wavfile
from scipy.signal import butter, sosfilt

OUT = Path(__file__).resolve().parents[2] / 'Resources' / 'Audio'
OUT.mkdir(exist_ok=True, parents=True)
SR = 32000


def foley_stream(offset):
    # PCG64 checkpoints in the original bank. Keep every non-marine take
    # bit-identical when changing the duration or grain density of the sea.
    stream = np.random.Generator(np.random.PCG64(18047))
    stream.bit_generator.advance(offset)
    return stream


rng = foley_stream(0)


def u(*args):
    return rng.uniform(*args)


def time(seconds):
    return np.arange(round(SR * seconds)) / SR


def band(t, lo, hi):
    sos = butter(2, [lo, hi], btype='bandpass', fs=SR, output='sos')
    y = sosfilt(sos, rng.standard_normal(t.size))
    return y / (np.std(y) + 1e-9)


def plume(t, width):
    # Several eddy sizes, asynchronous pressure maxima.
    x = np.arange(0, t[-1]+width*2, width)
    env = np.interp(t, x, u(.18, 1, len(x)))
    return env * (.78 + .22*np.sin(t*u(1, 4)+u(0, 6)))


def add(y, seconds, sound):
    i = int(seconds * SR)
    if i < len(y):
        y[i:i+len(sound)] += sound[:len(y)-i]


def grains(t, rate, freq, life, kind):
    result = np.zeros_like(t)
    for start in u(0, t[-1], rng.poisson(t[-1]*rate)):
        f = freq * np.exp(u(-.76, .65))
        tau = life * u(.55, 1.6)
        a = time(6*tau)
        if kind == 'stone':
            wave = sum(np.sin(2*np.pi*a*f*r)*np.exp(-a*r*.31/tau)
                       for r in (1, 1.47, 2.8, 4.13))
            wave += rng.normal(size=len(a)) * .75
        elif kind == 'water':
            wave = np.sin(2*np.pi*f*a*(1+.08*a/tau)) + .29*rng.normal(size=len(a))
        else:
            wave = band(a, f*.38, min(f*1.6, 14000))
        add(result, start, u(.1, 1)**2 * wave * np.exp(-a/tau) * (1-np.exp(-a*3600)))
    return result / (np.std(result)+1e-9)


def write(name, y, loop=False):
    y = sosfilt(butter(2, [38, 10800], btype='bandpass', fs=SR, output='sos'), y)
    if loop:
        # Equal-power splice. The last sample precedes the first on the same take.
        n = SR
        w = np.linspace(0, np.pi/2, n)
        y[:n] = y[-n:]*np.cos(w) + y[:n]*np.sin(w)
        y = y[:-n]
    else:
        y[:160] *= np.linspace(0, 1, 160)
        n = min(SR//7, len(y)//3)
        y[-n:] *= np.linspace(1, 0, n)**2
    rms = np.sqrt(np.mean(y*y))
    assert np.isfinite(rms) and rms > 0, name
    y = .67*np.tanh(y / (rms*(4.8 if loop else 7)))
    wavfile.write(OUT / (name+'.wav'), SR, np.round(y*32767).astype('<i2'))


def ocean():
    # The extra second is the equal-power overlap in write(). Wrap each
    # envelope through it so a draining wave can cross the splice intact.
    period = 26
    t = time(period + 1)
    body, foam, drain = np.zeros((3, t.size))
    # Time of collapse (also used by DioramaRenderer), energy and spread.
    for arrival, strength, width in [
            (1.10, .94, 1.12), (3.62, .53, .83), (8.59, .78, 1.04),
            (12.38, 1.0, 1.18), (14.57, .48, .76), (19.28, .89, 1.05),
            (22.49, .64, .93)]:
        age = ((t - arrival + period/2) % period - period/2) / width

        def pulse(center, attack, release):
            d = age - center
            return np.exp(-.5 * (d / np.where(d < 0, attack, release))**2)

        body += strength * pulse(-.24, .69, .84)
        # A crest folds in patches along the beach. Shorter eddies lose
        # their top end first, leaving a longer, quieter return over sand.
        for offset in (-.18, .02, .21, .43):
            foam += strength * u(.17, .45) * pulse(offset + u(-.09, .09), u(.07, .19), u(.21, .61))
        drain += strength**.7 * pulse(u(1.05, 1.52), .49, u(.74, 1.3))

    roll = band(t, 82, 238) * (.17 + body)
    fold = band(t, 225, 635) * (.09 + .45*body + .32*foam)
    froth = band(t, 590, 1770) * (.05 + .44*foam + .17*drain)
    sand = band(t, 1280, 3310) * (.13*foam + .21*drain) * (.54 + plume(t, .09))
    # Dense, short pressure bursts, without the pitched chirps of the brook.
    fizz = grains(t, 480, 1220, .012, 'air') * (.135*foam + .074*drain)
    surf = roll + fold + froth + sand + fizz
    write('shore', sosfilt(butter(4, 3500, fs=SR, output='sos'), surf), True)

    # A slower, submerged layer. No impact envelope or shared loop length.
    t = time(24)
    eddy = plume(t, 2.9)
    flow = band(t, 60, 134) * (.66 + .37*eddy)
    flow += band(t, 134, 315) * (.18 + .18*plume(t, 1.4))
    flow += band(t, 310, 730) * (.045 + .08*eddy)
    write('current', flow, True)


for name, low, high, bright, step in [
    ('wind', 90, 560, 1600, 1.7), ('ridge', 53, 270, 720, 1.15),
    ('blizzard', 75, 415, 2300, .65),
    ('leaves', 460, 1700, 4800, .49), ('pine', 245, 1010, 2880, 1.18),
    ('palm', 230, 910, 3550, .36), ('grass', 680, 2480, 5650, .32)]:
    if name == 'leaves':
        rng = foley_stream(12838384)
    t = time(u(13, 19))
    gust = plume(t, step)
    body, breath = band(t, low, high), band(t, high, bright)
    y = body*(.23+gust) + breath*gust**2*.85
    if name in ('leaves', 'palm', 'grass', 'blizzard'):
        y += grains(t, 86, bright*.57, .032, 'rustle')*plume(t, .16)*gust
    if name in ('ridge', 'blizzard'):
        y += band(t, 358, 397)*plume(t, 1.6)**2*.65
    if name in ('wind', 'ridge'):
        # Stable pressure, softly wandering formant. Keep breakers out of air.
        air = body + (.16 if name == 'wind' else .32)*breath
        y = sosfilt(butter(4, [155, 810], fs=SR, btype='bandpass', output='sos'), air)
        if name == 'ridge':
            y += .22*sosfilt(butter(2, [360, 398], fs=SR, btype='bandpass', output='sos'), breath)
        y *= .94 + .10*gust
    elif name in ('leaves', 'pine', 'palm', 'grass'):
        # Sparse pairs of flexing blades. Woody resonances, no continuous bed.
        f = dict(leaves=810, pine=522, palm=394, grass=1220)[name]
        texture = sosfilt(butter(3, [f*.72, f*1.32], fs=SR, btype='bandpass', output='sos'), y)
        y = np.zeros_like(t)
        motion = np.random.default_rng(f)
        for start in np.arange(1.1, t[-1]-.85, 3.4):
            for delay in (0, .14, .36):
                a = time(motion.uniform(.09, .23))
                k = int((start + delay + motion.uniform(.0, .38))*SR)
                phase = 2*np.pi*f*motion.uniform(.79, 1.19)*a*(1-.56*a)
                blade = np.sin(phase) + .28*np.sin(1.82*phase)
                y[k:k+len(a)] += (texture[k:k+len(a)] + .36*blade)*np.sin(np.pi*a/a[-1])**2
    write(name, y, True)

for name, rate, freq, bed in [('drizzle', 55, 1700, .38), ('rain', 455, 1220, 1.5),
                               ('brook', 210, 670, .79), ('snow', 104, 3050, .6)]:
    t = time(u(14, 18))
    y = band(t, 210, 1430)*bed + grains(t, rate*2, 2510, .016, 'rustle')
    if name != 'snow':
        y += grains(t, rate, freq, .006, 'water')*(1 if name == 'brook' else .52)
    write(name, y*(.5+plume(t, .62)), True)

rng = np.random.default_rng(22026)
ocean()

rng = foley_stream(162198862)

for name in ('crack', 'rumble'):
    t = time(6.5)
    y = np.zeros_like(t)
    for i in range(40):
        a = time(u(.45, 2.6))
        start = u(0, 4.5)
        add(y, start, band(a, 42, u(88, 210))*np.sin(np.pi*a/a[-1])**2*np.exp(-.55*start))
    if name == 'crack':
        for delay in (.06, .074, .12, .18, .32, .53):
            a = time(.9)
            add(y, delay, (band(a, 74, 620)+.36*band(a, 510, 3500))*np.exp(-a*12-delay*4)*3)
    write(name, y)

# Air-column calls with breath, frequency inflection and independent harmonics.
for name, freq, curve, duration, starts in [
    ('bird', 2120, [.8, 1.2, .91, 1.07], .163, [.04, .28, .49, .98, 1.21]),
    ('gull', 850, [.74, 1.26, 1.17, 1, .65], .63, [.08, .84]),
    ('eagle', 1650, [.73, 1.15, 1.04, .97, .68], 1.11, [.03]),
    ('frog', 382, [.8, 1.1, .98, .84], .32, [.08, .49, 1.57]),
    ('insects', 4010, [.99, 1, 1.015], .32, np.arange(.01, 14, .72))]:
    y = np.zeros_like(time(starts[-1]+duration*1.4+.28))
    for start in starts:
        t = time(duration*u(.7, 1.2))
        f = freq*u(.88, 1.1)*np.interp(t/t[-1], np.linspace(0, 1, len(curve)), curve)
        phase = np.cumsum(f*(1+.014*np.sin(t*97)+.004*band(t, 14, 75)))*2*np.pi/SR
        rasp = .61 if name in ('frog', 'gull') else .125
        wave = np.sin(phase)+rasp*(np.sin(phase*2)+.55*np.sin(phase*3))
        wave += band(t, freq*.6, freq*1.7)*rasp*.42
        if name in ('frog', 'insects'):
            wave *= (.5+.5*np.sin(t*u(149, 238)))**2
        add(y, start+u(0, .12), wave*np.maximum(0, np.sin(t*np.pi/t[-1]))**1.5*u(.4, 1))
    write(name, y, name == 'insects')

for name, freq, rate, kind, length in [
    ('tectonic_shift', 97, 89, 'stone', 1.4), ('seismic_tremor', 266, 58, 'stone', 1.25),
    ('climate_shift', 430, 26, 'water', 1), ('ocean_current', 710, 96, 'water', .8),
    ('artificial_reclamation', 154, 178, 'stone', .8), ('dredge', 940, 173, 'water', 1),
    ('terrace', 470, 184, 'stone', .75), ('otter', 950, 117, 'air', 1.23),
    ('prevailing_wind', 620, 68, 'air', .79), ('front', 375, 98, 'air', 1.2),
    ('subsidence', 182, 75, 'air', .98)]:
    t = time(length)
    y = grains(t, rate, freq, .012, kind)
    y += band(t, 55, freq*1.32)*(.29 if kind == 'water' else 1.2)
    weight = .07 if kind == 'stone' else .3
    y *= np.sin(np.pi*(t/t[-1])**(.45+weight))**2
    if name == 'otter':
        # A double, breathy contact call. No bubble or liquid transients.
        phase = np.cumsum(2*np.pi*(715+163*np.sin(13*t)+34*np.sin(61*t))/SR)
        call = np.sin(phase) + .37*np.sin(2*phase) + .12*np.sin(3*phase)
        y = (call + .075*y)*(np.exp(-((t-.29)/.11)**2) + .74*np.exp(-((t-.76)/.16)**2))
    if name == 'terrace':
        y *= .56+.44*np.sin(34*t)
    write(name, y)

for name, tones in [('tap', [515]), ('step', [745, 993]), ('complete', [496, 743, 992, 1240])]:
    y = np.zeros_like(time(.23 if name == 'tap' else 1.6))
    for i, freq in enumerate(tones):
        t = time(.21 if name == 'tap' else .89)
        decay = 44 if name == 'tap' else 6
        ring = sum(np.sin(t*2*np.pi*freq*r)*np.exp(-t*r*decay)/r for r in (1, 2.69, 4.35))
        add(y, .01+.135*i, (ring+.4*band(t, 350, 1720)*np.exp(-t*132))*(1-np.exp(-t*530)))
    write(name, y)
