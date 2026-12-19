'use strict';

const path = require('node:path');

function modeFor(file) {
    switch (path.extname(file).toLowerCase()) {
        case '.md': case '.markdown': return 'markdown';
        case '.stl': case '.png': case '.jpeg': case '.jpg': case '.bmp': case '.gif': return 'inspect';
        default: return 'vi';
    }
}

// One little-endian header per changed strip. Assemble directly in an
// unpooled ArrayBuffer so no unused bytes cross the webview boundary.
function packets(onFrame) {
    const header = Buffer.alloc(12);
    let used = 0, packet;
    return chunk => {
        let start = 0;
        while (start < chunk.length) {
            if (!packet) {
                const n = Math.min(header.length - used, chunk.length - start);
                chunk.copy(header, used, start, start + n);
                used += n;
                start += n;
                if (used < header.length) return;
                const length = header.readUInt32LE(0);
                if (length > 72 * 1024 * 1024) throw new Error('Invalid T80 frame size.');
                packet = Buffer.allocUnsafeSlow(header.length + length);
                header.copy(packet);
            }
            const n = Math.min(packet.length - used, chunk.length - start);
            chunk.copy(packet, used, start, start + n);
            start += n;
            used += n;
            if (used === packet.length) {
                onFrame({type: 'frame', data: packet.buffer});
                packet = undefined;
                used = 0;
            }
        }
    };
}

module.exports = { packets, modeFor };
