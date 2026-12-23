// Captures the built product UI as PNG files from fixture data, for a before-and-after
// comparison when the pages are redesigned. It starts no real Host, reads no real project
// and writes only into the folder it is given.
//
//   node scripts/capture-ui.mjs ../../artifacts/ux/before
//
// Run `npm run build` first: this serves the built product from the Host's wwwroot.
import { mkdir } from 'node:fs/promises';
import { join } from 'node:path';
import { chromium } from 'playwright';
import { A, install, journeyStates, serve, states, unhandled, watch } from './ui-fixtures.mjs';

const sizes = [
  { name: '1920', width: 1920, height: 1080 },
  { name: '1366', width: 1366, height: 768 },
];
const schemes = ['light', 'dark'];
const pages = ['home', 'conversation', 'team', 'engineering', 'quality', 'activity'];

async function main() {
  const out = process.argv[2];
  if (!out) throw new Error('Give the output folder, for example ../../artifacts/ux/before');
  await mkdir(out, { recursive: true });
  const { server, url } = await serve();
  const browser = await chromium.launch();
  let shots = 0;
  try {
    // Every page, in the state where a review has findings: the busiest the pages get.
    for (const size of sizes) {
      for (const scheme of schemes) {
        const context = await browser.newContext({
          viewport: { width: size.width, height: size.height },
          colorScheme: scheme,
        });
        const page = await context.newPage();
        watch(page);
        await install(page, states.findings);
        for (const view of pages) {
          await page.goto(url + '#project=' + A + '&view=' + view);
          await page.waitForLoadState('networkidle');
          await page.waitForTimeout(400);
          await page.screenshot({
            path: join(out, `page-${view}-${size.name}-${scheme}.png`),
            fullPage: true,
          });
          shots++;
        }
        await context.close();
      }
    }
    // The pages up to the written code, and Quality & Delivery, in each saved state.
    for (const [label, state] of Object.entries({ ...journeyStates, ...states })) {
      const view = state.view ?? 'quality';
      for (const [size, scheme] of [
        [sizes[0], 'light'],
        [sizes[1], 'dark'],
      ]) {
        const context = await browser.newContext({
          viewport: { width: size.width, height: size.height },
          colorScheme: scheme,
        });
        const page = await context.newPage();
        watch(page);
        await install(page, state);
        await page.goto(url + '#project=' + A + '&view=' + view);
        await page.waitForLoadState('networkidle');
        await page.waitForTimeout(500);
        await page.screenshot({
          path: join(out, `${view}-${label}-${size.name}-${scheme}.png`),
          fullPage: true,
        });
        shots++;
        await context.close();
      }
    }
  } finally {
    await browser.close();
    await new Promise((resolve) => server.close(resolve));
  }
  console.log('Captured ' + shots + ' screenshots into ' + out);
  if (unhandled.size)
    console.log('Endpoints the fixture does not answer: ' + [...unhandled].join(', '));
}

await main();
