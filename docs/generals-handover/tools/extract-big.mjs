#!/usr/bin/env node
// Extract files from C&C Generals / Zero Hour .big archives (BIGF format).
// Zero npm dependencies. Replaces the FinalBIG GUI dependency for scripted work.
//
// Usage:
//   node tools/extract-big.mjs --list <archive.big>
//   node tools/extract-big.mjs --list <archive.big> --filter "\.ini$"
//   node tools/extract-big.mjs <archive.big> --out <dir> [--filter <regex>]
//
// BIGF layout (all multi-byte ints in the index are BIG-endian except the
// archive size at offset 4, which is little-endian and unused here):
//   0x00  char[4]  "BIGF" or "BIG4"
//   0x04  uint32LE archive size
//   0x08  uint32BE number of entries
//   0x0C  uint32BE header/index size
//   0x10  entries: { uint32BE offset, uint32BE size, char* name (NUL-terminated) }
//
// Patch archives (Patch.big, PatchZH.big) contain override copies of files that
// also exist in the main archives. Extract them LAST so they win, exactly as the
// game's load order does.

import { openSync, readSync, closeSync, statSync, mkdirSync, writeFileSync } from 'node:fs';
import path from 'node:path';

const WIN_SEP = String.fromCharCode(92); // backslash, as stored inside the archive

export function readIndex(file) {
  const fd = openSync(file, 'r');
  try {
    const head = Buffer.alloc(16);
    readSync(fd, head, 0, 16, 0);
    const magic = head.toString('ascii', 0, 4);
    if (magic !== 'BIGF' && magic !== 'BIG4')
      throw new Error(`${file}: not a BIG archive (magic "${magic}")`);

    const count = head.readUInt32BE(8);
    const indexSize = head.readUInt32BE(12);
    const fileSize = statSync(file).size;

    const idx = Buffer.alloc(Math.min(indexSize, fileSize));
    readSync(fd, idx, 0, idx.length, 0);

    const entries = [];
    let p = 16;
    for (let i = 0; i < count; i++) {
      if (p + 8 > idx.length) throw new Error(`${file}: index truncated at entry ${i}`);
      const offset = idx.readUInt32BE(p); p += 4;
      const size = idx.readUInt32BE(p); p += 4;
      let end = p;
      while (end < idx.length && idx[end] !== 0) end++;
      entries.push({ name: idx.toString('latin1', p, end), size, offset });
      p = end + 1;
    }
    return entries;
  } finally {
    closeSync(fd);
  }
}

export function extract(file, entry) {
  const fd = openSync(file, 'r');
  try {
    const buf = Buffer.alloc(entry.size);
    if (entry.size > 0) readSync(fd, buf, 0, entry.size, entry.offset);
    return buf;
  } finally {
    closeSync(fd);
  }
}

function main() {
  const argv = process.argv.slice(2);
  if (argv.length === 0) {
    console.error('usage: node tools/extract-big.mjs [--list] <archive.big> [--out <dir>] [--filter <regex>]');
    process.exit(2);
  }

  const listOnly = argv.includes('--list');
  const outIdx = argv.indexOf('--out');
  const filterIdx = argv.indexOf('--filter');
  const outDir = outIdx >= 0 ? argv[outIdx + 1] : null;
  const filter = filterIdx >= 0 ? new RegExp(argv[filterIdx + 1], 'i') : null;

  const archive = argv.find((a, i) =>
    !a.startsWith('--') && argv[i - 1] !== '--out' && argv[i - 1] !== '--filter');
  if (!archive) { console.error('no archive given'); process.exit(2); }

  let entries = readIndex(archive);
  const total = entries.length;
  if (filter) entries = entries.filter((e) => filter.test(e.name));

  if (listOnly || !outDir) {
    for (const e of entries) console.log(`${String(e.size).padStart(10)}  ${e.name}`);
    console.error(`# ${entries.length} of ${total} entries in ${path.basename(archive)}`);
    return;
  }

  let written = 0, bytes = 0;
  for (const e of entries) {
    // archive paths use Windows separators; normalise and strip any drive/UNC weirdness
    const rel = e.name.split(WIN_SEP).join(path.sep).replace(/^[\\/]+/, '');
    const dest = path.join(outDir, rel);
    if (!path.resolve(dest).startsWith(path.resolve(outDir)))
      throw new Error(`refusing to write outside outDir: ${e.name}`);
    mkdirSync(path.dirname(dest), { recursive: true });
    writeFileSync(dest, extract(archive, e));
    written++; bytes += e.size;
  }
  console.error(`# wrote ${written} file(s), ${(bytes / 1048576).toFixed(1)} MB -> ${outDir}`);
}

if (import.meta.url === `file://${process.argv[1]}` || process.argv[1]?.endsWith('extract-big.mjs'))
  main();
