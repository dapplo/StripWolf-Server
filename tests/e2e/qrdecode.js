'use strict';
// A small QR decoder for the e2e run, written independently of the client's encoder: reads the pairing QR code from the SVG
// path the page renders, checks the format information (BCH), the Reed-Solomon codewords (all syndromes zero) and decodes the
// byte-mode text. Level M only (what the client makes).

const ECC_PER_BLOCK_M = [-1, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26, 30, 22, 22, 24, 24, 28, 28, 26, 26, 26, 26, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28];
const BLOCKS_M = [-1, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5, 5, 8, 9, 9, 10, 10, 11, 13, 14, 16, 17, 17, 18, 20, 21, 23, 25, 26, 28, 29, 31, 33, 35, 37, 38, 40, 43, 45, 47, 49];

const EXP = new Array(512);
const LOG = new Array(256);
(() => {
  let x = 1;
  for (let i = 0; i < 255; i++) {
    EXP[i] = x;
    LOG[x] = i;
    x <<= 1;
    if (x & 0x100) x ^= 0x11d;
  }
  for (let i = 255; i < 512; i++) EXP[i] = EXP[i - 255];
})();
const mul = (a, b) => (a === 0 || b === 0 ? 0 : EXP[LOG[a] + LOG[b]]);

/** The module matrix from the SVG path ("M x,y h w v1 h-w z" per run) */
function matrixFromPath(d, size, quiet = 4) {
  const m = Array.from({ length: size }, () => new Array(size).fill(false));
  const re = /M(\d+),(\d+)h(\d+)v1h-\d+z/g;
  let match;
  let consumed = 0;
  while ((match = re.exec(d)) !== null) {
    const x = +match[1] - quiet, y = +match[2] - quiet, w = +match[3];
    for (let i = 0; i < w; i++) m[y][x + i] = true;
    consumed += match[0].length;
  }
  if (consumed !== d.length) throw new Error('unexpected SVG path syntax');
  return m;
}

function functionMap(size, version) {
  const f = Array.from({ length: size }, () => new Array(size).fill(false));
  const mark = (x, y) => { if (x >= 0 && y >= 0 && x < size && y < size) f[y][x] = true; };
  for (let i = 0; i < size; i++) { mark(6, i); mark(i, 6); }
  for (const [cx, cy] of [[3, 3], [size - 4, 3], [3, size - 4]]) {
    for (let dy = -4; dy <= 4; dy++) for (let dx = -4; dx <= 4; dx++) mark(cx + dx, cy + dy);
  }
  if (version > 1) {
    const n = Math.floor(version / 7) + 2;
    const step = Math.floor((version * 8 + n * 3 + 5) / (n * 4 - 4)) * 2;
    const pos = [6];
    for (let i = n - 1, p = size - 7; i >= 1; i--, p -= step) pos[i] = p;
    for (let i = 0; i < n; i++) {
      for (let j = 0; j < n; j++) {
        if ((i === 0 && j === 0) || (i === 0 && j === n - 1) || (i === n - 1 && j === 0)) continue;
        for (let dy = -2; dy <= 2; dy++) for (let dx = -2; dx <= 2; dx++) mark(pos[i] + dx, pos[j] + dy);
      }
    }
  }
  for (let i = 0; i < 9; i++) { mark(8, i); mark(i, 8); }
  for (let i = 0; i < 8; i++) { mark(size - 1 - i, 8); mark(8, size - 1 - i); }
  if (version >= 7) {
    for (let i = 0; i < 18; i++) { mark(size - 11 + (i % 3), Math.floor(i / 3)); mark(Math.floor(i / 3), size - 11 + (i % 3)); }
  }
  return f;
}

function readFormat(m) {
  let bits = 0;
  const at = (x, y, i) => { if (m[y][x]) bits |= 1 << i; };
  for (let i = 0; i <= 5; i++) at(8, i, i);
  at(8, 7, 6); at(8, 8, 7); at(7, 8, 8);
  for (let i = 9; i < 15; i++) at(14 - i, 8, i);
  bits ^= 0x5412;
  const data = bits >> 10;
  let rem = data;
  for (let i = 0; i < 10; i++) rem = (rem << 1) ^ ((rem >> 9) * 0x537);
  if (((data << 10) | (rem & 0x3ff)) !== bits) throw new Error('format information fails its BCH check');
  return { ecc: data >> 3, mask: data & 7 };
}

const MASKS = [
  (x, y) => (x + y) % 2 === 0,
  (x, y) => y % 2 === 0,
  (x) => x % 3 === 0,
  (x, y) => (x + y) % 3 === 0,
  (x, y) => (Math.floor(x / 3) + Math.floor(y / 2)) % 2 === 0,
  (x, y) => ((x * y) % 2) + ((x * y) % 3) === 0,
  (x, y) => (((x * y) % 2) + ((x * y) % 3)) % 2 === 0,
  (x, y) => (((x + y) % 2) + ((x * y) % 3)) % 2 === 0,
];

/** Decodes a matrix (array of rows of booleans): { text, version, mask } */
function decode(m) {
  const size = m.length;
  const version = (size - 17) / 4;
  if (!Number.isInteger(version) || version < 1 || version > 40) throw new Error(`bad size ${size}`);
  const { ecc, mask } = readFormat(m);
  if (ecc !== 0) throw new Error('not error correction level M');
  const f = functionMap(size, version);

  // codewords in placement order
  const bits = [];
  for (let right = size - 1; right >= 1; right -= 2) {
    if (right === 6) right = 5;
    for (let v = 0; v < size; v++) {
      for (let j = 0; j < 2; j++) {
        const x = right - j;
        const y = ((right + 1) & 2) === 0 ? size - 1 - v : v;
        if (!f[y][x]) bits.push(m[y][x] !== MASKS[mask](x, y));
      }
    }
  }
  let rawModules = (16 * version + 128) * version + 64;
  if (version >= 2) {
    const n = Math.floor(version / 7) + 2;
    rawModules -= (25 * n - 10) * n - 55;
    if (version >= 7) rawModules -= 36;
  }
  if (bits.length !== rawModules) throw new Error(`expected ${rawModules} data modules, found ${bits.length}`);
  const raw = Math.floor(rawModules / 8);
  const codewords = [];
  for (let i = 0; i < raw; i++) {
    let b = 0;
    for (let k = 0; k < 8; k++) b = (b << 1) | (bits[i * 8 + k] ? 1 : 0);
    codewords.push(b);
  }

  // de-interleave into blocks, check each block's syndromes
  const blocks = BLOCKS_M[version], eccLen = ECC_PER_BLOCK_M[version];
  const shortBlocks = blocks - (raw % blocks), shortLen = Math.floor(raw / blocks);
  const lens = Array.from({ length: blocks }, (_, j) => shortLen + (j < shortBlocks ? 0 : 1));
  // interleaved: the data codewords of all blocks column by column, then the ECC codewords the same way
  const data = [];
  let pos = 0;
  const dataLens = lens.map((len) => len - eccLen);
  const blockData = dataLens.map(() => []);
  for (let i = 0; i < Math.max(...dataLens); i++) for (let j = 0; j < blocks; j++) if (i < dataLens[j]) blockData[j].push(codewords[pos++]);
  const blockEcc = dataLens.map(() => []);
  for (let i = 0; i < eccLen; i++) for (let j = 0; j < blocks; j++) blockEcc[j].push(codewords[pos++]);
  for (let j = 0; j < blocks; j++) {
    const all = blockData[j].concat(blockEcc[j]);
    for (let s = 0; s < eccLen; s++) {
      let syndrome = 0;
      for (const c of all) syndrome = mul(syndrome, EXP[s]) ^ c;
      if (syndrome !== 0) throw new Error(`Reed-Solomon check failed in block ${j}`);
    }
    data.push(...blockData[j]);
  }

  // byte mode
  const stream = data.flatMap((b) => Array.from({ length: 8 }, (_, i) => (b >> (7 - i)) & 1));
  let p = 0;
  const take = (n) => { let v = 0; for (let i = 0; i < n; i++) v = (v << 1) | stream[p++]; return v; };
  if (take(4) !== 0b0100) throw new Error('not byte mode');
  const count = take(version <= 9 ? 8 : 16);
  const bytes = Buffer.alloc(count);
  for (let i = 0; i < count; i++) bytes[i] = take(8);
  return { text: bytes.toString('utf8'), version, mask };
}

module.exports = { decode, matrixFromPath };
