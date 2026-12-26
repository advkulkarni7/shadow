# Shadow viewer

A read-only Angular viewer over the reports recorded in `../examples`. It has no backend: the
reports are static JSON files, and routing uses the URL hash, so any static host can serve it.

```sh
npm ci
npm start        # copies the recorded runs into public/runs/, then serves on http://localhost:4200
npm run build    # copies the runs, then builds into dist/shadow-viewer/browser
npm test         # unit tests with Vitest
```

`npm start` and `npm run build` first run `scripts/copy-runs.mjs`, which copies the reports
listed in `../examples/index.json` into `public/runs/`. That folder is generated, so it stays
out of Git. To change which runs appear, record them again with the runner's `record` command.
