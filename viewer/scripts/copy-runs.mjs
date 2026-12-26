// Copies the recorded reports listed in ../examples/index.json into public/runs/, with the
// index, so the viewer can load them as static files. npm runs this before `start` and
// `build`. public/runs/ is generated every time and stays out of Git.
import { copyFileSync, mkdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const viewer = join(dirname(fileURLToPath(import.meta.url)), '..');
const examples = join(viewer, '..', 'examples');
const runs = join(viewer, 'public', 'runs');

const index = JSON.parse(readFileSync(join(examples, 'index.json'), 'utf8'));
// Only plain report names, so an index entry can never point outside examples/.
const reportName = /^[a-z0-9][a-z0-9-]*\.json$/;

rmSync(runs, { recursive: true, force: true });
mkdirSync(runs, { recursive: true });
for (const entry of index) {
  if (!reportName.test(entry.file) || entry.file === 'index.json') {
    throw new Error(`Unexpected report file name in examples/index.json: ${entry.file}`);
  }
  copyFileSync(join(examples, entry.file), join(runs, entry.file));
}
writeFileSync(join(runs, 'index.json'), JSON.stringify(index, null, 2) + '\n');
console.log(`Copied ${index.length} recorded runs to public/runs/`);
