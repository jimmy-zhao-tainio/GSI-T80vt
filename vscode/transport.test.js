'use strict';

const { test } = require('node:test');
const assert = require('node:assert/strict');
const { modeFor, packets } = require('./transport');

test('choose the native view by extension, keeping Lisp in Vi', () => {
    assert.equal(modeFor('T80 Manual.MD'), 'markdown');
    assert.equal(modeFor('manual.markdown'), 'markdown');
    assert.equal(modeFor('gear.STL'), 'inspect');
    assert.equal(modeFor('screen.png'), 'inspect');
    assert.equal(modeFor('program.lisp'), 'vi');
    assert.equal(modeFor('Makefile'), 'vi');
});

test('decode split headers, partial strips and cursor-only updates', () => {
    const strip = Buffer.from([3,0,0,0, 0,4,0,3, 10,0,1,0, 4,5,6]);
    const cursor = Buffer.from([0,0,0,0, 0,4,0,3, 0,3,2,0]);
    const wire = Buffer.concat([strip, cursor, strip]);
    for (let step = 1; step <= wire.length; step++) {
        const frames = [];
        const receive = packets(frame => {
            assert.equal(frame.type, 'frame');
            assert.ok(frame.data instanceof ArrayBuffer);
            frames.push(Buffer.from(frame.data));
        });
        for (let i = 0; i < wire.length; i += step) receive(wire.subarray(i, i + step));
        assert.deepEqual(frames, [strip, cursor, strip]);
    }
});

test('reject an oversized payload before allocation', () => {
    assert.throws(() => packets(() => {})(Buffer.alloc(12, 255)), /frame size/);
});
