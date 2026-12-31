#!/usr/bin/env node
// Pull one unit's complete art source out of the Generals / Zero Hour BIG archives: its.w3d model plus every texture the model references. Stage 1 of
// the render pipeline in roster/MEGAPLAN-art-pipeline.md. Texture names are read OUT OF THE MODEL rather than guessed from the unit name. A W3D file
// stores them as NUL-terminated ASCII inside W3D_CHUNK_TEXTURE_NAME, so scanning the file for printable runs ending in.tga/.dds finds them all
// without a full chunk parser. Names are matched case-insensitively because the archives are inconsistent (`avcrusader.W3D` and `avcrusader.tga`
// reference `avcrusader.dds`). Usage: node tools/extract-w3d-unit.mjs --unit avcrusader --out <dir> node tools/extract-w3d-unit.mjs --unit avcrusader
// --list node tools/extract-w3d-unit.mjs --unit avcrusader --out <dir> --variants --variants also pulls damage/state models (_d, _d1, _s,...), which
// are separate sprites in OpenRA and are usually wanted eventually, but are noise for a first test.

import { readdirSync, statSync, mkdirSync, writeFileSync, existsSync, readFileSync } from 'node:fs';
import path from 'node:path';
import { readIndex, extract } from './extract-big.mjs';

const INSTALLS = (process.env.GENERALS_INSTALLS || '<set this: GENERALS_INSTALLS>');

// Later archives win on a name collision, matching the game's own load order:
// Zero Hour overrides the base game.
const ARCHIVE_ORDER = [
  'Command and Conquer Generals',
  'Command & Conquer Generals Zero Hour',
];

function findArchives() {
  const out = [];
  for (const sub of ARCHIVE_ORDER) {
    const dir = path.join(INSTALLS, sub);
    if (!existsSync(dir)) continue;
    for (const f of readdirSync(dir))
      if (f.toLowerCase().endsWith('.big')) out.push(path.join(dir, f));
  }
  return out;
}

// basename (lowercased) -> {archive, entry}. Later archives overwrite earlier.
function buildIndex(archives) {
  const map = new Map();
  for (const a of archives) {
    let entries;
    try { entries = readIndex(a); } catch { continue; }  // launcher stubs are not BIGF
    for (const e of entries) {
      const base = e.name.split(/[\\/]/).pop().toLowerCase();
      map.set(base, { archive: a, entry: e });
    }
  }
  return map;
}

// Printable ASCII runs ending in a texture extension. The W3D texture-name chunk is
// plain NUL-terminated ASCII, so this finds them without parsing the chunk tree.
function texturesReferencedBy(buf) {
  const s = buf.toString('latin1');
  const found = new Set();
  for (const m of s.matchAll(/[\x20-\x7e]{3,}?\.(tga|dds|jpg)/gi)) {
    const name = m[0].replace(/^[^A-Za-z0-9_]+/, '');
    if (name.length > 4) found.add(name.toLowerCase());
  }
  return [...found];
}

function main() {
  const argv = process.argv.slice(2);
  const get = (flag) => { const i = argv.indexOf(flag); return i >= 0 ? argv[i + 1] : null; };
  let unit = (get('--unit') || '').toLowerCase();
  const outDir = get('--out');
  const listOnly = argv.includes('--list');
  const variants = argv.includes('--variants');
  const objectName = get('--object');
  const withAnims = argv.includes('--animations');

  // Extra .w3d files this unit needs beside its model. A SKINNED model (`X_SKN`)
  // carries no bones: io_mesh_w3d refuses the import with "hierarchy file not
  // found" unless `X_SKL.w3d` sits FLAT in the same directory. Every animation
  // clip is a separate archive entry too, named after the clip rather than the
  // skeleton (`NICNSC_SKL.NICNSC_STA` is the file `nicnsc_sta.w3d`).
  const extraStems = new Set();
  for (const s of (get('--skeleton') || '').split(',')) if (s.trim()) extraStems.add(s.trim().toLowerCase());
  for (const s of (get('--anims') || '').split(',')) if (s.trim()) extraStems.add(s.trim().toLowerCase());

  // --object reads the answer out of the manifest instead of guessing it. The
  // skeleton is NOT `X_SKN` with the suffix swapped: the Saboteur (UISabotr_SKN)
  // is posed by the Worker's UIWRKR_SKL and the MiniGunner (NICNSCI_SKN) by the
  // Red Guard's NICNSC_SKL. The manifest takes it from the animation clip prefix,
  // which is what the game itself uses.
  if (objectName) {
    const manifestPath = path.join(process.cwd(), 'roster', 'generals-objects.json');
    if (!existsSync(manifestPath)) {
      console.error(`--object needs ${manifestPath}; run parse-generals-objects.py --json first`);
      process.exit(2);
    }
    const manifest = JSON.parse(readFileSync(manifestPath, 'utf8'));
    const key = Object.keys(manifest.objects).find(k => k.toLowerCase() === objectName.toLowerCase());
    if (!key) { console.error(`no retail object named "${objectName}"`); process.exit(1); }
    const obj = manifest.objects[key];
    if (!obj.primaryModel) { console.error(`object "${key}" draws no model`); process.exit(1); }
    unit = obj.primaryModel.toLowerCase();
    if (obj.skeleton) extraStems.add(obj.skeleton.toLowerCase());
    if (withAnims) for (const a of obj.animations) extraStems.add(a.split('.').pop().toLowerCase());
    console.log(`object ${key} -> model ${obj.primaryModel}` +
      (obj.skeleton ? `, skeleton ${obj.skeleton}` : '') +
      (withAnims ? `, ${obj.animations.length} animation clip(s)` : ''));
  }

  if (!unit) {
    console.error('usage: node tools/extract-w3d-unit.mjs (--unit <stem> | --object <RetailObject>) (--out <dir> | --list) [--variants] [--animations]');
    process.exit(2);
  }

  const index = buildIndex(findArchives());

  // The base model is `<unit>.w3d`. Variants share the stem plus a state suffix.
  const wanted = [];
  for (const [base, rec] of index) {
    if (!base.endsWith('.w3d')) continue;
    const stem = base.slice(0, -4);
    if (stem === unit) wanted.push({ base, rec, kind: 'base' });
    else if (extraStems.has(stem)) wanted.push({ base, rec, kind: stem.endsWith('_skl') ? 'skeleton' : 'animation' });
    else if (variants && stem.startsWith(unit + '_')) wanted.push({ base, rec, kind: 'variant' });
  }
  for (const stem of extraStems)
    if (!wanted.some(w => w.base === stem + '.w3d'))
      console.log(`   NOTE: no archive entry for ${stem}.w3d`);
  if (wanted.length === 0) {
    console.error(`no model named "${unit}.w3d" in any archive`);
    console.error('check roster/generals-source-inventory.json for the exact stem');
    process.exit(1);
  }
  wanted.sort((a, b) => (a.kind === 'base' ? -1 : 1) - (b.kind === 'base' ? -1 : 1) || a.base.localeCompare(b.base));

  // Collect textures from every model being taken, so variants bring their own.
  const models = [];
  const textures = new Map();
  for (const w of wanted) {
    const buf = extract(w.rec.archive, w.rec.entry);
    models.push({ ...w, buf });
    for (const t of texturesReferencedBy(buf)) {
      if (textures.has(t)) continue;
      const hit = index.get(t)
        // Models frequently name a .tga that ships as a compressed .dds.
        || index.get(t.replace(/\.tga$/i, '.dds'))
        || index.get(t.replace(/\.dds$/i, '.tga'));
      textures.set(t, hit || null);
    }
  }

  const missing = [...textures.entries()].filter(([, v]) => !v).map(([k]) => k);

  console.log(`unit: ${unit}`);
  console.log(`models: ${models.length}`);
  for (const m of models)
    console.log(`   ${m.base.padEnd(34)} ${String(m.rec.entry.size).padStart(8)}B  [${path.basename(m.rec.archive)}] ${m.kind}`);
  console.log(`textures referenced: ${textures.size}, resolved: ${textures.size - missing.length}`);
  for (const [name, rec] of textures) {
    if (!rec) { console.log(`   ${name.padEnd(34)} MISSING`); continue; }
    console.log(`   ${name.padEnd(34)} ${String(rec.entry.size).padStart(8)}B  [${path.basename(rec.archive)}] -> ${rec.entry.name.split(/[\\/]/).pop()}`);
  }

  if (listOnly || !outDir) return missing.length ? 1 : 0;

  // FLAT, deliberately. The OpenSAGE Blender plugin resolves a model's textures by
  // looking in the SAME DIRECTORY as the .w3d ("Make sure it is right next to the
  // file you are importing!"). A tidy models/ + textures/ split silently imports an
  // untextured model, which then renders as flat grey and looks like a plugin fault.
  mkdirSync(outDir, { recursive: true });
  for (const m of models)
    writeFileSync(path.join(outDir, m.base), m.buf);
  let wrote = 0;
  for (const [, rec] of textures) {
    if (!rec) continue;
    const base = rec.entry.name.split(/[\\/]/).pop();
    writeFileSync(path.join(outDir, base), extract(rec.archive, rec.entry));
    wrote++;
  }
  console.log(`\nwrote ${models.length} model(s) and ${wrote} texture(s) to ${outDir}`);
  if (missing.length) console.log(`WARNING: ${missing.length} texture(s) unresolved: ${missing.join(', ')}`);
  return 0;
}

process.exit(main() || 0);
