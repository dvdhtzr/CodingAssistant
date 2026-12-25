// What the palette actually measures, in both themes, on every route.
//
// The console was built to a brief that asked for readable contrast and for colour never
// to be the only channel. The second half is covered by accessibility.browser.test.mjs
// (every state carries a glyph). This is the first half, and it is measured rather than
// eyeballed: the real WCAG ratio, from computed styles, against the backdrop that is
// actually painted behind the element.
//
// Three notes on method, each of which hid a real failure the first time round:
//  - The backdrop is not the page colour. A node box sits on --dx-well inside a panel
//    inside the shell, so these walk up the ancestors to the first opaque background and
//    composite the translucent layers above it back down.
//  - An element's own border is painted on what is behind the element, not on its own
//    fill, so a border is measured against the parent's backdrop.
//  - textContent, not innerText: innerText is empty inside a closed <details> and in some
//    headless layouts. Anything with no box at all is genuinely not painted and is skipped.
//
// What is held to 3:1 here is the set of edges that carry a state and the box a control
// draws around itself, not every hairline. --line and --dx-rule are the faint separators
// between blocks and that is what they are for; where an edge is a second channel beside
// the glyph -- the step bars, the diagram's node boxes, the station and role rules -- it
// has to be seen, including in its neutral case, because the absence of a state colour is
// itself the message. A control's box is what says it is a control, so it is held to the
// same bar, unless the control's own fill already stands 3:1 clear of its surroundings.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { chromium } from 'playwright';
import { A, delivery, install, savedRun, serve } from '../scripts/ui-fixtures.mjs';

const ROUTES = [
  'home',
  'conversation',
  'planning',
  'engineering',
  'quality',
  'team',
  'activity',
  'floor',
  'knowledge',
  'mcp',
  'observatory',
  'coordination',
];

// Edges that mean something: the stylesheet varies each of these by state.
const STATE_EDGES =
  '.dx-node,.dx-flow-node,.dx-map .ef-station,.dx-roles li button,.flow-steps li,.ef-station';
// Anything a pointer or a reader treats as a control, however it is tagged.
const CONTROLS =
  'button,input,textarea,select,summary,[role="button"],[role="tab"],[role="switch"]';
// The seams where the shell's four regions meet. Not a state and not a control: these
// say which column or row you are in, and the shell is built to be read that way, so
// they are held to the same 3:1. The rules *inside* a panel -- .dx-head,
// .dx-session-head, the separators between blocks -- are decoration and stay faint.
const REGION_SEAMS = '.dx-region,.dx-session-region,.dx-console';

const FEATURES = {
  knowledgeEnabled: true,
  mcpFixtureEnabled: true,
  observatoryEnabled: true,
  observatoryRoleCoverageEnabled: false,
  observatoryProtectedCaptureEnabled: false,
  documentationFetchEnabled: true,
};

// Runs in the page. Returns one row per painted text run and per state-carrying edge.
function probe({ stateEdges, controls, seams }) {
  const px = (v) => parseFloat(v) || 0;
  const parse = (c) => {
    const m = String(c).match(/-?[\d.]+/g);
    if (!m) return null;
    const [r, g, b, a = 1] = m.map(Number);
    return { r, g, b, a: m.length > 3 ? a : 1 };
  };
  const over = (fg, bg) => ({
    r: fg.r * fg.a + bg.r * (1 - fg.a),
    g: fg.g * fg.a + bg.g * (1 - fg.a),
    b: fg.b * fg.a + bg.b * (1 - fg.a),
    a: 1,
  });
  const lum = (c) => {
    const f = (v) => {
      const s = v / 255;
      return s <= 0.03928 ? s / 12.92 : Math.pow((s + 0.055) / 1.055, 2.4);
    };
    return 0.2126 * f(c.r) + 0.7152 * f(c.g) + 0.0722 * f(c.b);
  };
  const ratio = (a, b) => {
    const [x, y] = [lum(a), lum(b)].sort((m, n) => n - m);
    return (x + 0.05) / (y + 0.05);
  };
  const backdrop = (el) => {
    const stack = [];
    for (let n = el; n; n = n.parentElement) {
      const c = parse(getComputedStyle(n).backgroundColor);
      if (c && c.a > 0) {
        stack.push(c);
        if (c.a === 1) break;
      }
    }
    const root = parse(getComputedStyle(document.documentElement).backgroundColor);
    let out =
      stack.length && stack[stack.length - 1].a === 1
        ? stack.pop()
        : root && root.a === 1
          ? root
          : { r: 255, g: 255, b: 255, a: 1 };
    while (stack.length) out = over(stack.pop(), out);
    return out;
  };
  const unpainted = (el) => {
    const r = el.getBoundingClientRect();
    if (r.width < 1 || r.height < 1) return true;
    for (let n = el; n; n = n.parentElement) {
      const s = getComputedStyle(n);
      if (s.visibility === 'hidden' || s.display === 'none' || px(s.opacity) === 0) return true;
    }
    return false;
  };
  // A disabled or faded control is exempt from the ratio, and its own fade is the point.
  const faded = (el) => {
    for (let n = el; n; n = n.parentElement) {
      const o = px(getComputedStyle(n).opacity);
      if (o > 0 && o < 1) return true;
      if (n.matches('[disabled],[aria-disabled="true"]')) return true;
    }
    return false;
  };
  const hex = (c) =>
    '#' + [c.r, c.g, c.b].map((v) => Math.round(v).toString(16).padStart(2, '0')).join('');
  const where = (el) => {
    const cls = (el.getAttribute('class') || '').trim().split(/\s+/).filter(Boolean).slice(0, 3);
    return el.tagName.toLowerCase() + (cls.length ? '.' + cls.join('.') : '');
  };

  const out = [];
  const seen = new Set();
  const add = (el, kind, fore, back, need, note) => {
    const key = [kind, where(el), hex(fore), hex(back), need, note].join('|');
    if (seen.has(key)) return;
    seen.add(key);
    out.push({
      kind,
      sel: where(el),
      text: (el.textContent || '').trim().replace(/\s+/g, ' ').slice(0, 36),
      fg: hex(fore),
      bg: hex(back),
      ratio: Math.round(ratio(fore, back) * 100) / 100,
      need,
      note,
    });
  };

  for (const el of document.querySelectorAll('body *')) {
    if (unpainted(el) || faded(el)) continue;
    const s = getComputedStyle(el);
    const back = backdrop(el);

    // Text this element paints itself, not text one of its children paints.
    if ([...el.childNodes].some((n) => n.nodeType === 3 && n.textContent.trim())) {
      const col = parse(s.color);
      if (col) {
        const size = px(s.fontSize);
        const weight = Number(s.fontWeight) || (s.fontWeight === 'bold' ? 700 : 400);
        const large = size >= 24 || (size >= 18.66 && weight >= 700);
        add(
          el,
          'text',
          col.a < 1 ? over(col, back) : col,
          back,
          large ? 3 : 4.5,
          Math.round(size) + 'px/' + weight,
        );
      }
    }

    const isEdge = el.matches(stateEdges);
    const isControl = el.matches(controls);
    const isSeam = el.matches(seams);
    if (!isEdge && !isControl && !isSeam) continue;

    // A border is painted on what is behind the element, not on the element's own fill.
    const behind = el.parentElement ? backdrop(el.parentElement) : back;
    const sides = [];
    for (const side of ['Top', 'Right', 'Bottom', 'Left']) {
      if (px(s['border' + side + 'Width']) < 1) continue;
      if (s['border' + side + 'Style'] === 'none') continue;
      const col = parse(s['border' + side + 'Color']);
      if (!col || col.a === 0) continue;
      sides.push({ side, col: col.a < 1 ? over(col, behind) : col });
    }

    if (isEdge)
      for (const { side, col } of sides)
        add(el, 'edge', col, behind, 3, 'border-' + side.toLowerCase());

    // A seam is only the border the region draws against its neighbour; a region with no
    // border on a given side simply has no seam there.
    if (isSeam)
      for (const { side, col } of sides)
        add(el, 'seam', col, behind, 3, 'border-' + side.toLowerCase());

    // A control that draws no box at all is identified by its text, which the text pass
    // already measured; one that draws a box has to let that box be seen.
    if (!isControl || !sides.length) continue;
    const own = parse(s.backgroundColor);
    const fill = own && own.a > 0 ? (own.a < 1 ? over(own, behind) : own) : null;
    // Either the fill or one of the edges has to carry it; the fill alone is enough.
    if (fill && ratio(fill, behind) >= 3) continue;
    const seenBest = sides.reduce((a, b) => (ratio(a.col, behind) > ratio(b.col, behind) ? a : b));
    add(
      el,
      'control',
      seenBest.col,
      behind,
      3,
      'border-' + seenBest.side.toLowerCase() + ', fill ' + (fill ? hex(fill) : 'none'),
    );
  }
  return out;
}

const report = (rows, label) =>
  label +
  ' falls short:\n' +
  rows
    .map(
      (r) =>
        `  ${r.ratio.toFixed(2)}:1 (needs ${r.need}) ${r.kind} ${r.sel} ${r.note}` +
        ` ${r.fg} on ${r.bg} — ${JSON.stringify(r.text)}`,
    )
    .join('\n');

async function sweep(run) {
  const { server, url } = await serve();
  const browser = await chromium.launch();
  try {
    for (const theme of ['dark', 'light']) {
      for (const route of ROUTES) {
        const page = await browser.newPage({ viewport: { width: 1600, height: 1000 } });
        await page.addInitScript((t) => localStorage.setItem('ca-v9-theme', t), theme);
        await install(page, { view: route, run: savedRun, delivery: delivery() }, () => undefined);
        await page.route('**/api/features', (r) => r.fulfill({ json: FEATURES }));
        await page.goto(url + '#project=' + A + '&view=' + route);
        await page.waitForLoadState('networkidle');
        assert.equal(
          await page.locator('html').getAttribute('data-theme'),
          theme,
          route + ' did not open in the ' + theme + ' theme',
        );
        await run(
          await page.evaluate(probe, {
            stateEdges: STATE_EDGES,
            controls: CONTROLS,
            seams: REGION_SEAMS,
          }),
          theme + ' ' + route,
        );
        await page.close();
      }
    }
  } finally {
    await browser.close();
    await new Promise((r) => server.close(r));
  }
}

test('every painted text run clears its threshold, in both themes, on every route', async () => {
  await sweep((rows, label) => {
    const text = rows.filter((r) => r.kind === 'text');
    // A page that rendered nothing would otherwise pass this without a word on it.
    assert.ok(text.length > 15, label + ' painted only ' + text.length + ' text runs');
    assert.equal(
      report(
        text.filter((r) => r.ratio < r.need),
        label,
      ),
      label + ' falls short:\n',
    );
  });
});

test('every edge that carries a state clears 3:1, in both themes, on every route', async () => {
  let edges = 0;
  await sweep((rows, label) => {
    const found = rows.filter((r) => r.kind === 'edge');
    edges += found.length;
    assert.equal(
      report(
        found.filter((r) => r.ratio < r.need),
        label,
      ),
      label + ' falls short:\n',
    );
  });
  // The step bars and the diagram's node boxes are on most routes; if the selectors stop
  // matching, this test would pass by measuring nothing at all.
  assert.ok(edges > 40, 'only ' + edges + ' state-carrying edges were measured');
});

test('the box a control draws around itself can be seen, in both themes', async () => {
  // A button, a select or a text field is a box on a surface within 1.3:1 of its own
  // fill, so the edge is the only thing that says it is a control at all.
  let boxes = 0;
  await sweep((rows, label) => {
    const found = rows.filter((r) => r.kind === 'control');
    boxes += found.length;
    assert.equal(
      report(
        found.filter((r) => r.ratio < r.need),
        label,
      ),
      label + ' falls short:\n',
    );
  });
  assert.ok(boxes > 60, 'only ' + boxes + ' control boxes were measured');
});

test('the seams between the shell’s regions can be seen, in both themes', async () => {
  // The inspector column's left edge, the session log's top edge and the console's own
  // top edge. These were the last measured shortfall of the first pass, at 1.36:1 to
  // 1.65:1, and the shell reads as four regions only if they are visible.
  let seams = 0;
  await sweep((rows, label) => {
    const found = rows.filter((r) => r.kind === 'seam');
    seams += found.length;
    assert.equal(
      report(
        found.filter((r) => r.ratio < r.need),
        label,
      ),
      label + ' falls short:\n',
    );
  });
  // Three regions on every route; if the selectors stop matching, this test would pass
  // by measuring nothing at all.
  assert.ok(seams > 20, 'only ' + seams + ' region seams were measured');
});

test('the standalone Observatory keeps its own palette readable', async () => {
  // This page is the other built bundle. It loads none of the product's tokens, so every
  // colour it paints is the fallback half of var(--product-token, #fallback) and nothing
  // in the shell's palette can fix it.
  const { server, url } = await serve();
  const browser = await chromium.launch();
  try {
    const page = await browser.newPage({ viewport: { width: 1500, height: 1000 } });
    await install(
      page,
      { view: 'observatory', run: savedRun, delivery: delivery() },
      () => undefined,
    );
    await page.goto(url + 'observatory/');
    await page.getByRole('heading', { name: 'Agent Observatory' }).waitFor();
    const rows = await page.evaluate(probe, {
      stateEdges: STATE_EDGES,
      controls: CONTROLS,
      seams: REGION_SEAMS,
    });
    const text = rows.filter((r) => r.kind === 'text');
    assert.ok(text.length > 10, 'the standalone page painted only ' + text.length + ' text runs');
    assert.equal(
      report(
        text.filter((r) => r.ratio < r.need),
        'standalone',
      ),
      'standalone falls short:\n',
    );
    // --obs-control-edge is the fallback half of its own token here. Nothing in the
    // shell's palette reaches this page, so this is the only place it is measured.
    const boxes = rows.filter((r) => r.kind === 'control');
    assert.ok(boxes.length > 3, 'the standalone page drew only ' + boxes.length + ' control boxes');
    assert.equal(
      report(
        boxes.filter((r) => r.ratio < r.need),
        'standalone controls',
      ),
      'standalone controls falls short:\n',
    );
    // The shell is not loaded here, so these are the literals, read back from the page.
    const pane = await page.evaluate(() => {
      const s = getComputedStyle(document.querySelector('.obs-pane'));
      return Object.fromEntries(
        ['--obs-bg', '--obs-surface', '--obs-panel', '--obs-text', '--obs-muted', '--obs-link'].map(
          (k) => [k, s.getPropertyValue(k).trim()],
        ),
      );
    });
    for (const [k, v] of Object.entries(pane)) assert.ok(v, 'the standalone page lost ' + k);
  } finally {
    await browser.close();
    await new Promise((r) => server.close(r));
  }
});
