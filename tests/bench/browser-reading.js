// What a person in the browser feels: from clicking "Read" on a book page to the first page on screen, and from a key press to the
// next page on screen, measured inside the page (performance.now, checked every animation frame).
// Usage: node browser-reading.js <baseUrl> <email> <password> <libraryId> <seconds> [turns]
// Opens books of the library one after the other (SPA navigation, as a person does) until <seconds> have passed and prints one JSON
// line per measurement: {"kind": "open" | "turn", "ms": ...}. Needs the `playwright` package with its Chromium.
'use strict';
const { chromium } = require('playwright');

const [base, email, password, libraryId, seconds = '30', turnsArg = '8'] = process.argv.slice(2);
const turns = Number(turnsArg);
// bench.py ends a run early by creating this file
const stopFile = process.env.BROWSER_STOP_FILE;
// a page that never shows counts as a timeout (15 s), it does not hang the run
const report = (kind, ms) => console.log(JSON.stringify(ms === null ? { kind, timeout: true } : { kind, ms: Math.round(ms) }));
const stopped = () => stopFile && require('node:fs').existsSync(stopFile);

(async () => {
  const browser = await chromium.launch();
  const context = await browser.newContext({ viewport: { width: 1280, height: 800 }, baseURL: base });
  const page = await context.newPage();
  await page.goto('/login');
  await page.fill('#login-email', email);
  await page.fill('#login-password', password);
  await Promise.all([
    page.waitForResponse((r) => r.url().includes('/api/stripwolf/v1/users/me') && r.request().method() === 'GET'),
    page.click('button[type=submit]'),
  ]);
  await page.waitForURL((url) => !url.pathname.endsWith('/login'));
  const books = await page.evaluate(async (libraryId) => {
    const response = await fetch(`api/stripwolf/v1/books?library_id=${libraryId}&media_status=READY&size=500&sort=metadata.title,asc`);
    return (await response.json()).content.filter((b) => b.media.pagesCount > 12 && b.media.mediaType === 'application/zip').map((b) => ({ id: b.id, pages: b.media.pagesCount }));
  }, libraryId);
  if (books.length === 0) throw new Error('no ready CBZ book with more than 12 pages in the library');
  const end = Date.now() + Number(seconds) * 1000;
  for (let i = 0; Date.now() < end && !stopped(); i++) {
    const { id, pages } = books[(i * 7) % books.length];
    // to the book page inside the app (no reload), as from a series page
    await page.evaluate((id) => window.Blazor.navigateTo(`book/${id}`), id);
    await page.locator('a[href*="/read"]').first().waitFor({ timeout: 15000 });
    const open = await page.evaluate(() => new Promise((resolve) => {
      const shown = () => [...document.querySelectorAll('.viewport .page-img')]
        .some((img) => img.complete && img.naturalWidth > 0 && img.closest('.page')?.classList.contains('loaded'));
      const start = performance.now();
      document.querySelector('a[href*="/read"]').click();
      const poll = () => (shown() ? resolve(performance.now() - start)
        : performance.now() - start > 15000 ? resolve(null) : requestAnimationFrame(poll));
      requestAnimationFrame(poll);
    }));
    report('open', open);
    // the reader listens for keys once its module is loaded
    await page.locator('[data-keys="on"]').waitFor({ timeout: 15000 });
    // the reader resumes where the last visit stopped: never turn past the last page
    const first = await page.evaluate(() => Number(document.querySelector('.viewport .page-img')?.dataset.page || 1));
    for (let t = 0; t < Math.min(turns, pages - first) && Date.now() < end && !stopped(); t++) {
      const turn = await page.evaluate(() => new Promise((resolve) => {
        const current = Number(document.querySelector('.viewport .page-img')?.dataset.page || 0);
        const shown = () => [...document.querySelectorAll('.viewport .page-img')]
          .some((img) => Number(img.dataset.page) > current && img.complete && img.naturalWidth > 0 && img.closest('.page')?.classList.contains('loaded'));
        const start = performance.now();
        document.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowRight', bubbles: true }));
        const poll = () => (shown() ? resolve(performance.now() - start)
          : performance.now() - start > 15000 ? resolve(null) : requestAnimationFrame(poll));
        requestAnimationFrame(poll);
      }));
      report('turn', turn);
      await page.waitForTimeout(300);
    }
  }
  await browser.close();
})().catch((error) => {
  console.error(error);
  process.exit(1);
});
