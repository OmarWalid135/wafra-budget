#!/usr/bin/env node
/*
 * Generates Wafra Pro unlock codes: node tools/gen-pro-code.js [count=1]
 * Uses Core.makeProCode (FNV-1a check part from app/core.js), so it can never drift from validation.
 */
'use strict';
var path = require('path');
var crypto = require('crypto');
var Core = require(path.join(__dirname, '..', 'app', 'core.js'));

var count = process.argv[2] === undefined ? 1 : Number(process.argv[2]);
if (!(count % 1 === 0 && count >= 1 && count <= 10000)) {
  console.error('Usage: node tools/gen-pro-code.js [count 1-10000]');
  process.exit(1);
}
var ALPHABET = 'ABCDEFGHJKLMNPQRSTUVWXYZ23456789'; // no 0/O/1/I to avoid mistyping
var seen = {};
var out = [];
while (out.length < count) {
  var bytes = crypto.randomBytes(4), id = '';
  for (var i = 0; i < 4; i++) id += ALPHABET[bytes[i] % ALPHABET.length];
  if (seen[id]) { if (Object.keys(seen).length >= Math.pow(ALPHABET.length, 4)) break; continue; }
  seen[id] = 1;
  var code = Core.makeProCode(id);
  if (!Core.validateProCode(code)) throw new Error('generated an invalid code: ' + code);
  out.push(code);
}
process.stdout.write(out.join('\n') + '\n');
