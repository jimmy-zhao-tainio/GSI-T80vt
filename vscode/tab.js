'use strict';

const api = acquireVsCodeApi();
const screen = document.querySelector('canvas');
const ctx = screen.getContext('2d', {alpha: false});
const send = message => api.postMessage(message);

function resize() {
    if (document.hidden || !innerWidth || !innerHeight) return;
    const ratio = Math.min(devicePixelRatio, 8192 / innerWidth, 8192 / innerHeight,
        Math.sqrt(16777216 / (innerWidth * innerHeight)));
    send({type: 'size', x: Math.max(1, Math.floor(innerWidth * ratio)),
        y: Math.max(1, Math.floor(innerHeight * ratio)), code: Math.max(1, Math.round(ratio))});
}

window.addEventListener('message', async event => {
    const message = event.data;
    if (message.type === 'show') {
        resize();
        if (message.focus) screen.focus();
        return;
    }
    if (message.type !== 'frame') return;
    try {
        const data = message.data;
        const frame = new DataView(data);
        const width = frame.getUint16(4, true), height = frame.getUint16(6, true);
        if (width !== screen.width || height !== screen.height) {
            screen.width = width;
            screen.height = height;
        }
        screen.style.cursor = ['default', 'text', 'pointer', 'crosshair'][frame.getUint8(10)];
        if (data.byteLength > 12) {
            const blob = new Blob([new Uint8Array(data, 12)], {type:'image/png'});
            const rows = await createImageBitmap(blob);
            ctx.drawImage(rows, 0, frame.getUint16(8, true));
            rows.close();
        }
        send({type:'ack'});
    } catch { send({type:'error'}); }
});

function modifiers(e) {
    return (e.shiftKey ? 1 : 0) | (e.ctrlKey ? 2 : 0) | (e.altKey ? 4 : 0);
}

window.addEventListener('keydown', e => {
    if (e.isComposing || e.key === 'Dead' || e.key === 'Process' ||
        ['Shift', 'Control', 'Alt', 'Meta', 'AltGraph'].includes(e.key)) return;
    // Leave workbench navigation and the command palette with VS Code.
    if (e.metaKey || (e.ctrlKey && (['Tab','PageUp','PageDown'].includes(e.key) || ['p','\x60'].includes(e.key.toLowerCase()))) ||
        (e.altKey && e.key === 'F4') || e.key === 'F1') return;
    e.preventDefault();
    e.stopPropagation();
    const altGr = e.getModifierState('AltGraph') || (e.ctrlKey && e.altKey && e.key.length === 1);
    const text = [...e.key].length === 1 && (!e.ctrlKey || altGr) ? e.key : '';
    // Chromium on Windows supplies the Win32 virtual key. Text follows the
    // selected keyboard layout, independently of the physical key.
    send({type:'key', code:e.keyCode, mods:altGr ? 0 : modifiers(e), text, repeat:e.repeat});
}, true);
window.addEventListener('compositionend', e => {
    for (const text of e.data) send({type:'key', code:0, text});
});

function position(e) {
    return {x:Math.floor(e.clientX * screen.width / innerWidth),
        y:Math.floor(e.clientY * screen.height / innerHeight), mods:modifiers(e)};
}
let down;
screen.addEventListener('mousedown', e => {
    if (e.button !== 0 && e.button !== 2) return;
    screen.focus();
    e.preventDefault();
    down = e.button;
    send({type:'down', ...position(e), clicks:e.detail, button:e.button});
});
window.addEventListener('mousemove', e => {
    send({type:'move', ...position(e), button:down ?? 0});
});
window.addEventListener('mouseup', e => {
    if (down === undefined) return;
    send({type:'up', ...position(e), button:down});
    down = undefined;
});
screen.addEventListener('pointerdown', e => screen.setPointerCapture(e.pointerId));
screen.addEventListener('contextmenu', e => e.preventDefault());
let rx=0, ry=0;
screen.addEventListener('wheel', e => {
    e.preventDefault();
    const unit = e.deltaMode === 1 ? 40 : e.deltaMode === 2 ? 600 : 1.2;
    rx += e.deltaX * unit;
    ry += e.deltaY * unit;
    const dx = Math.trunc(rx), dy = Math.trunc(ry);
    rx -= dx;
    ry -= dy;
    if (dx || dy) send({type:'wheel', ...position(e), dx, dy});
}, {passive:false});

window.addEventListener('resize', resize);
document.addEventListener('visibilitychange', () => document.hidden ? send({type:'hide'}) : resize());
window.addEventListener('blur', () => { down = undefined; send({type:'blur'}); });
window.addEventListener('focus', () => send({type:'focus'}));
resize();
screen.focus();
send({type:document.hasFocus() ? 'focus' : 'blur'});
