// Fills the "contents" field of redux_mods.json: what every archive has inside
// ("redux", "gunpack", "sounds"). The app shows it on the cards and uses it for the catalog filter.
//
//   node tools/catalog-contents.mjs            check every entry, rewrite redux_mods.json
//   node tools/catalog-contents.mjs --dry      only print what would change
//   node tools/catalog-contents.mjs --report broken.md
//                                              also write the list of dead links to a file
//                                              (the file is not created when every link works)
//
// It runs every day on GitHub (.github/workflows/catalog.yml).
//
// Nothing is downloaded in full: for a .zip only its file list is read (a few hundred KB from the
// end of the file). RAR / 7z archives and links that do not allow partial downloads are skipped —
// write their "contents" by hand.
//
// Tags are only ever added, never taken away: what is written by hand stays. A GunPack that is baked
// into update.rpf cannot be seen in the file list — add "gunpack" to such an entry yourself.
//
// The rules mirror ReduxInstaller/Services/ModParts.cs:
//   …/dlcpacks/…          → gunpack   (weapon models; also a bare "<pack>/dlc.rpf")
//   …/audio/… , …/sfx/…   → sounds
//   any other *.rpf       → redux

import fs from 'fs';
import path from 'path';
import { fileURLToPath } from 'url';

const file = path.join(path.dirname(fileURLToPath(import.meta.url)), '..', 'redux_mods.json');
const dry = process.argv.includes('--dry');
const reportAt = process.argv.indexOf('--report');
const reportFile = reportAt >= 0 ? process.argv[reportAt + 1] : null;
const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
const UA = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0 Safari/537.36';
const ORDER = ['redux', 'gunpack', 'sounds'];
const TIMEOUT = 60_000;               // per request: a stalled host must not hang the daily run
const MAX_DIRECTORY = 64 << 20;       // a file list bigger than this is not a file list

const request = (url, spec) => fetch(url, {
  headers: { Range: 'bytes=' + spec, 'User-Agent': UA },
  redirect: 'follow',
  signal: AbortSignal.timeout(TIMEOUT),
});

/** Drops a response without reading it: a host that ignores "Range" would send the whole file. */
const discard = response => response.body?.cancel().catch(() => {});

async function range(url, spec) {
  const response = await request(url, spec);
  const total = Number((response.headers.get('content-range') || '').split('/')[1]);
  if (response.status !== 206 || !(total > 0)) {
    await discard(response);
    return { ok: false, total: 0, data: Buffer.alloc(0) };
  }

  return { ok: true, total, data: Buffer.from(await response.arrayBuffer()) };
}

/**
 * Is the download link alive? Returns null when it is, otherwise what is wrong with it.
 * A link is tried three times, so a hiccup of the file host does not count.
 */
async function checkLink(url) {
  let problem = 'no answer';
  for (let attempt = 0; attempt < 3; attempt++) {
    if (attempt > 0) await sleep(5000 * attempt);
    try {
      const response = await request(url, '0-3');
      const type = (response.headers.get('content-type') || '').toLowerCase();
      await discard(response);
      if (response.status === 404 || response.status === 410) return `the file is gone (HTTP ${response.status})`;
      if (response.status >= 400) { problem = `HTTP ${response.status}`; continue; }
      if (type.startsWith('text/html')) { problem = 'a web page is returned instead of the file'; continue; }
      return null;
    } catch (error) {
      problem = error.cause?.code || error.message;
    }
  }
  return problem;
}

/** File names of a remote .zip, or null when it is not a zip / cannot be read in pieces. */
async function listZip(url) {
  const head = await range(url, '0-3');
  if (!head.ok || head.data.subarray(0, 2).toString('latin1') !== 'PK') return null;

  const total = head.total;
  const tailLength = Math.min(total, 1 << 20);
  const tailStart = total - tailLength;
  const tailPart = await range(url, `${tailStart}-${total - 1}`);
  if (!tailPart.ok) return null;
  const tail = tailPart.data;

  const end = tail.lastIndexOf(Buffer.from([0x50, 0x4b, 5, 6]));
  if (end < 0 || end + 22 > tail.length) return null;
  let size = tail.readUInt32LE(end + 12);
  let offset = tail.readUInt32LE(end + 16);

  // zip64 (archives over 4 GB): its locator sits right before the end record
  const locator = end - 20;
  if (locator >= 0 && tail.readUInt32LE(locator) === 0x07064b50) {
    const at = Number(tail.readBigUInt64LE(locator + 8)) - tailStart;
    if (at >= 0 && at + 56 <= tail.length && tail.readUInt32LE(at) === 0x06064b50) {
      size = Number(tail.readBigUInt64LE(at + 40));
      offset = Number(tail.readBigUInt64LE(at + 48));
    }
  }

  if (size <= 0 || size > MAX_DIRECTORY || offset < 0 || offset + size > total) return null;

  let directory;
  if (offset >= tailStart) {
    directory = tail.subarray(offset - tailStart, offset - tailStart + size);
  } else {
    const part = await range(url, `${offset}-${offset + size - 1}`);
    if (!part.ok) return null;
    directory = part.data;
  }

  const names = [];
  for (let p = 0; p + 46 <= directory.length && directory.readUInt32LE(p) === 0x02014b50;) {
    const nameLength = directory.readUInt16LE(p + 28);
    const name = directory.subarray(p + 46, p + 46 + nameLength).toString('utf8');
    if (!name.endsWith('/')) names.push(name);
    p += 46 + nameLength + directory.readUInt16LE(p + 30) + directory.readUInt16LE(p + 32);
  }
  return names;
}

function tagsOf(names) {
  let redux = false, gunpack = false, sounds = false;
  for (const name of names) {
    const segments = name.toLowerCase().split(/[\\/]/).filter(Boolean);
    if (segments.length === 0) continue;
    const folders = segments.slice(0, -1);
    const last = segments[segments.length - 1];
    if (folders.includes('audio') || folders.includes('sfx')) sounds = true;
    else if (folders.includes('dlcpacks') || (folders.length > 0 && /^dlc\d*\.rpf$/.test(last))) gunpack = true;
    else if (last.endsWith('.rpf')) redux = true;
  }
  return [redux && 'redux', gunpack && 'gunpack', sounds && 'sounds'].filter(Boolean);
}

const mods = JSON.parse(fs.readFileSync(file, 'utf8'));
if (!Array.isArray(mods)) throw new Error('redux_mods.json must be a list of mods');
let changed = 0;
const broken = [];

for (const mod of mods) {
  const problem = await checkLink(mod.download_url);
  if (problem) {
    broken.push({ mod, problem });
    console.log(`! ${mod.title}: ${problem}`);
    continue;
  }

  try {
    const names = await listZip(mod.download_url);
    if (!names) {
      console.log(`? ${mod.title}: not a zip or no partial downloads — left as is (${JSON.stringify(mod.contents ?? null)})`);
      continue;
    }

    // What was found is added to what is written already (see the note about hand-written tags above).
    const found = tagsOf(names);
    const written = Array.isArray(mod.contents) ? mod.contents.filter(tag => typeof tag === 'string') : [];
    const merged = [...ORDER.filter(tag => found.includes(tag) || written.includes(tag)), ...written.filter(tag => !ORDER.includes(tag))];
    const differs = JSON.stringify(merged) !== JSON.stringify(mod.contents ?? []);
    console.log(`${differs ? '*' : ' '} ${mod.title}: ${merged.join(', ') || '(nothing recognised)'}  [${names.length} files]`);
    if (differs && merged.length > 0) {
      mod.contents = merged;
      changed++;
    }
  } catch (error) {
    console.log(`! ${mod.title}: ${error.cause?.code || error.message} — left as is`);
  }
}

if (reportFile) {
  if (broken.length > 0) {
    const lines = broken.map(({ mod, problem }) => `- **${mod.title}**${mod.author ? ` (${mod.author})` : ''} — ${problem}\n  ${mod.download_url}`);
    fs.writeFileSync(reportFile, `Automatic catalog check: ${broken.length} of ${mods.length} download links do not work.\n\n${lines.join('\n')}\n\nFix the link in \`redux_mods.json\` or remove the entry. This issue closes by itself once every link works again.\n`);
  } else if (fs.existsSync(reportFile)) {
    fs.rmSync(reportFile);
  }
}

console.log(`\n${mods.length - broken.length} of ${mods.length} links work.`);

if (changed === 0) {
  console.log('Nothing to change.');
} else if (dry) {
  console.log(`${changed} entr${changed === 1 ? 'y' : 'ies'} would change (dry run).`);
} else {
  // Keep "contents" next to "size", where a person editing the file expects it.
  const ordered = mods.map(mod => {
    const out = {};
    for (const [key, value] of Object.entries(mod)) {
      if (key === 'contents') continue;
      out[key] = value;
      if (key === 'size' && mod.contents) out.contents = mod.contents;
    }
    if (mod.contents && !('contents' in out)) out.contents = mod.contents;
    return out;
  });
  const text = JSON.stringify(ordered, null, 2).replace(/"contents": \[\s+([^\]]+?)\s+\]/g, (_, inner) => `"contents": [${inner.replace(/\s*\n\s*/g, ' ')}]`);
  fs.writeFileSync(file, text + '\n');
  console.log(`redux_mods.json updated (${changed} entr${changed === 1 ? 'y' : 'ies'}).`);
}
