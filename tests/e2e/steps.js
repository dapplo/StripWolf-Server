'use strict';
const { step, api, waitFor, signIn, shot, shotElement, newPage, allow, problems, timings, admin, reader, base, libraryRoot, kidsRoot, assert } = require('./e2e.js');
const qr = require('./qrdecode.js');

const shelfReader = { email: 'shelf@example.com', password: 'Shelf-password-1' };
const EXPECTED_BOOKS = 22; // 19 generated CBZ + CBR + CB7 + a PDF without pages
const state0 = {};

// opens one of the library editor's collapsible sections (details, files, scanning, speed) unless it is open already
async function openLibrarySection(dialog, section) {
  const toggle = dialog.getByTestId(`library-section-${section}-toggle`);
  if ((await toggle.getAttribute('aria-expanded')) !== 'true') {
    await toggle.click();
  }
  await dialog.locator(`#lib-section-${section}`).waitFor();
}

// The client asks GET /api/stripwolf/v1/users/me on start to learn whether it is signed in: 401 is the documented "no" answer
allow(401, /^\/api\/stripwolf\/v1\/users\/me$/);
// Komga answers 404 when a book has no previous or next book in its series (first and last book); the book page asks both
allow(404, /^\/api\/stripwolf\/v1\/books\/[^/]+\/(previous|next)$/);
// a book no barcode was found in, or the text recognition has nothing to say about: the admin's book page asks for both
allow(404, /^\/api\/stripwolf\/v1\/admin\/books\/[^/]+\/(barcode|ocr)$/);

/** On the Libraries page: from "New library", which opens the wizard, to the editor with every option */
async function openNewLibraryEditor(page) {
  await page.getByTestId('new-library').click();
  await page.getByTestId('setup-all-options').click();
  await page.locator('#lib-name').waitFor();
}

/** Opens the "⋯" menu at the end of a book or series page's action row */
async function openMore(page) {
  await page.getByTestId('more-actions').click();
  await page.getByRole('menu', { name: 'More' }).waitFor();
}

step('claim', async (state) => {
  const page = state.page = await newPage(state.browser, 'admin');
  await page.goto('/');
  await page.waitForURL('**/claim');
  // outside a container a new server first asks whether it is a server or a helper of another one
  await page.waitForLoadState('networkidle');
  const setupServer = page.getByTestId('setup-server');
  if (await setupServer.isVisible()) {
    await setupServer.click();
  }
  await page.fill('#claim-email', admin.email);
  await page.fill('#claim-password', admin.password);
  await page.fill('#claim-password2', admin.password);
  await page.click('button[type=submit]');
  await page.waitForURL('**/admin/setup');
  await page.getByRole('heading', { name: 'Welcome to your new server' }).waitFor();
});

step('setup-wizard', async (state) => {
  const page = state.page;
  const next = () => page.getByTestId('setup-next').click();
  const at = (name) => page.locator(`[data-testid=setup][data-step=${name}]`).waitFor();
  const mark = async () => (await api(page, 'GET', '/api/stripwolf/v1/admin/server/setup')).json;
  const wizardRoot = path.join(path.dirname(libraryRoot), 'wizard');
  const folder = path.join(wizardRoot, 'Album Shelf');
  const second = path.join(wizardRoot, 'Second Shelf');
  const extra = path.join(path.dirname(libraryRoot), 'wizard-write');
  fs.mkdirSync(folder, { recursive: true });
  fs.mkdirSync(second, { recursive: true });
  const named = async (name) => (await api(page, 'GET', '/api/stripwolf/v1/admin/libraries')).json.find((l) => l.name === name);

  // first the server. Left half way: the home page offers to go on, and does not open the wizard by itself again
  await page.goto('/');
  await page.getByTestId('setup-unfinished').getByRole('link', { name: 'Continue' }).click();
  await at('welcome');
  await shot(page, 'setup-1-welcome');
  await next();

  // a wrong number keeps the wizard here and says why
  await at('workload');
  await page.locator('#setting-CpuLimitPercent-on').check();
  await page.locator('#setting-CpuLimitPercent').fill('5');
  await next();
  await at('workload');
  await page.locator('#setting-CpuLimitPercent').fill('70');
  await shot(page, 'setup-2-workload');
  await next();

  await at('address');
  await page.locator('#setting-ServerName').fill('Not kept');
  await shot(page, 'setup-3-address');
  await page.getByTestId('setup-skip').click();
  await at('safety');
  const settings = (await api(page, 'GET', '/api/stripwolf/v1/admin/settings')).json.settings;
  assert.equal(settings.find((s) => s.key === 'CpuLimitPercent').value, '70');
  assert.notEqual(settings.find((s) => s.key === 'ServerName').value, 'Not kept');
  await page.getByTestId('setup-backup-folder').waitFor();
  await shot(page, 'setup-4-safety');
  await next();

  // then the library: the folder is needed, or the step skipped; the library is called like its folder
  await at('library');
  await next();
  await page.getByTestId('setup-error').getByText('Choose a folder').waitFor();
  await page.getByTestId('setup-root').fill(folder);
  assert.equal(await page.getByTestId('setup-name').inputValue(), 'Album Shelf');
  await page.getByTestId('setup-language-en').check();
  await shot(page, 'setup-5-library');
  await next();

  // back at its first step the library is changed, not made again; left there, the home page goes on in the library's part
  await at('files');
  await page.getByTestId('setup-back').click();
  await at('library');
  await waitFor(async () => (await page.getByTestId('setup-root').inputValue()) === folder, 'the library made before');
  assert.equal(await page.getByTestId('setup-language-en').isChecked(), true);
  await next();
  await at('files');
  assert.equal((await api(page, 'GET', '/api/stripwolf/v1/admin/libraries')).json.length, 1);
  await waitFor(async () => (await mark()).step === 'files', 'the step to be remembered');
  await page.goto('/');
  await page.getByTestId('setup-unfinished').getByRole('link', { name: 'Continue' }).click();

  // only reading is the default; a separate folder has to be named, and brings the conversion
  await at('files');
  assert.equal(await page.getByTestId('setup-files-readonly').isChecked(), true);
  assert.equal(await page.getByTestId('setup-convert').count(), 0);
  await page.getByTestId('setup-files-extra').check();
  await next();
  await page.getByTestId('setup-error').waitFor();
  await page.getByTestId('setup-write-path').fill(extra);
  assert.equal(await page.getByTestId('setup-convert').isChecked(), true);
  await shot(page, 'setup-6-files');
  await next();

  // the online lookup is proposed, and off until this step is saved
  await at('details');
  assert.equal(await page.getByTestId('setup-lookup').isChecked(), true);
  assert.equal(await page.getByTestId('setup-barcode').isChecked(), true);
  assert.equal(await page.getByTestId('setup-ocr').isChecked(), false);
  let library = await named('Album Shelf');
  assert.deepEqual([library.root, library.writePath, library.writable, library.convertToCbz, library.lookupIsbnMetadata, library.namingLanguages.join()],
    [folder, extra, false, true, false, 'en']);
  await shot(page, 'setup-7-details');
  assert.equal((await mark()).state, 'STARTED');
  await next();

  await at('finish');
  library = await named('Album Shelf');
  assert.deepEqual([library.lookupIsbnMetadata, library.importOcrIsbn], [true, false]);
  await page.getByTestId('setup-scans').getByText('Album Shelf').waitFor();
  await page.getByTestId('setup-users').getByText(admin.email).waitFor();
  await waitFor(async () => (await mark()).state === 'DONE', 'the wizard to be done');
  await shot(page, 'setup-8-finish');

  // another library from the last step; its files and details skipped, so nothing is looked up online
  await page.getByTestId('setup-add-library').click();
  await at('library');
  await page.getByTestId('setup-libraries').getByText('Album Shelf').waitFor();
  await page.getByTestId('setup-root').fill(second);
  await next();
  for (const name of ['files', 'details']) {
    await at(name);
    await page.getByTestId('setup-skip').click();
  }
  await at('finish');
  assert.equal((await named('Second Shelf')).lookupIsbnMetadata, false);
  await next();
  await page.getByTestId('customize-home').waitFor();
  assert.equal(await page.getByTestId('setup-unfinished').count(), 0);

  // opened again from the Settings page it is only about the server
  await page.goto('/admin/settings');
  await page.getByTestId('open-setup').click();
  for (const name of ['welcome', 'workload', 'address', 'safety']) {
    await at(name);
    await next();
  }
  await page.waitForURL('**/admin/settings');

  // "New library" on the Libraries page is the same wizard, without the end of a server's setup
  await api(page, 'DELETE', `/api/stripwolf/v1/admin/libraries/${(await named('Second Shelf')).id}`);
  await page.goto('/admin/libraries');
  await page.getByTestId('new-library').click();
  await at('library');
  assert.equal(await page.getByTestId('setup-skip').count(), 0);
  await page.getByTestId('setup-root').fill(second);
  await next();
  await at('files');
  await next();
  await at('details');
  await page.getByTestId('setup-lookup').uncheck();
  await next();
  await at('finish');
  assert.equal(await page.getByTestId('setup-users').count(), 0);
  await shot(page, 'setup-9-library-added');
  // going back shows the answer, not the proposal
  await page.getByTestId('setup-back').click();
  await at('details');
  assert.equal(await page.getByTestId('setup-lookup').isChecked(), false);
  await next();
  await at('finish');
  await next();
  await page.waitForURL('**/admin/libraries');
  await api(page, 'PUT', '/api/stripwolf/v1/admin/settings', { reset: ['CpuLimitPercent'] });
  for (const { id } of (await api(page, 'GET', '/api/stripwolf/v1/admin/libraries')).json) {
    await api(page, 'DELETE', `/api/stripwolf/v1/admin/libraries/${id}`);
  }
});

/** Opens a library's own page from the card of the Libraries page; answers the card with all its facts and actions */
async function openLibraryPage(page, name) {
  await page.goto('/admin/libraries');
  await page.getByTestId('library-card').getByRole('link', { name, exact: true }).click();
  await page.waitForURL(/\/admin\/libraries\/[^/?]+$/);
  await page.getByTestId('library-name').getByText(name, { exact: true }).waitFor();
  const card = page.getByTestId('library-card');
  await card.getByTestId('library-root').waitFor();
  return card;
}

step('sign-out-and-in', async (state) => {
  const page = state.page;
  await page.goto('/account');
  await page.getByRole('button', { name: 'Account', exact: true }).click();
  await page.getByRole('menuitem', { name: 'Sign out' }).click();
  await page.waitForURL('**/login**');
  // a wrong password is answered 401 and shown, without a browser login prompt
  const undo = allow(401, /^\/api\/stripwolf\/v1\/users\/me/);
  await page.fill('#login-email', admin.email);
  await page.fill('#login-password', 'wrong-password');
  await page.click('button[type=submit]');
  await page.locator('.form-error').waitFor();
  undo();
  await signIn(page, admin);
});

step('plain-http-hostname', async (state) => {
  // http://<host name>:<port> is not a secure context (no crypto.subtle, no navigator.clipboard), unlike 127.0.0.1 and localhost:
  // the client must still start, sign in and show that the connection is not encrypted
  const url = new URL(base);
  url.hostname = 'stripwolf.test';
  const insecureBase = url.toString().replace(/\/$/, '');
  const page = await newPage(state.browser, 'insecure', { width: 1280, height: 800 }, { baseURL: insecureBase });
  const [response] = await Promise.all([page.waitForResponse((r) => r.url().endsWith('/login')), page.goto('/login')]);
  assert.equal(await page.evaluate(() => window.isSecureContext), false);
  assert.equal(response.headers()['cross-origin-opener-policy'], undefined);
  await page.getByTestId('insecure-notice').waitFor();
  await shot(page, 'login-insecure');
  await signIn(page, admin);
  await page.getByRole('heading', { name: 'Libraries' }).or(page.locator('#main h1')).first().waitFor();
  await page.context().close();

  // over 127.0.0.1 (a secure context) the sign-in page has no such notice
  const local = await newPage(state.browser, 'loopback');
  await local.goto('/login');
  await local.locator('#login-email').waitFor();
  assert.equal(await local.evaluate(() => window.isSecureContext), true);
  await local.waitForTimeout(500);
  assert.equal(await local.getByTestId('insecure-notice').count(), 0);
  await local.context().close();
});

step('create-library-and-scan', async (state) => {
  const page = state.page;
  await page.goto('/admin/libraries');
  await openNewLibraryEditor(page);
  await page.fill('#lib-name', 'Comics');
  await page.fill('#lib-root', libraryRoot);
  // only the basics show at first: the other options wait in collapsed sections
  assert.equal(await page.getByRole('dialog').getByTestId('convert-switch').count(), 0, 'the conversion options start collapsed');
  await shot(page, 'library-editor-new');
  // a read-only library without a write folder: converting to CBZ says where the CBZs would go (only the cache) and what to do
  await openLibrarySection(page.getByRole('dialog'), 'files');
  const convert = page.getByRole('dialog').getByTestId('convert-switch');
  assert.equal(await convert.isChecked(), false, 'no place for CBZs: not converting by default');
  await convert.check();
  await page.getByRole('dialog').getByTestId('convert-place').getByText('Set a write folder above').waitFor();
  await convert.uncheck();
  // new libraries skip ComicInfo read lists (StoryArc); this run reads them to check the read list pages
  await openLibrarySection(page.getByRole('dialog'), 'details');
  const readLists = page.getByRole('dialog').getByLabel('ComicInfo: read lists (StoryArc, AlternateSeries)');
  assert.equal(await readLists.isChecked(), false, 'ComicInfo read lists are off for a new library');
  await readLists.check();
  // record what the scan progress shows while the scan runs (the panel under the library, the badge in the navigation)
  await page.evaluate(() => {
    const seen = window.__scanSeen = { phases: [], counts: [], badge: false };
    const look = () => {
      for (const panel of document.querySelectorAll('[data-testid=scan-progress]')) {
        const phase = panel.dataset.phase;
        if (seen.phases[seen.phases.length - 1] !== phase) seen.phases.push(phase);
        const count = panel.querySelector('[data-testid=scan-count]')?.textContent.trim();
        if (count && seen.counts[seen.counts.length - 1] !== count) seen.counts.push(count);
      }
      if (document.querySelector('[data-testid=scan-badge]')) seen.badge = true;
    };
    new MutationObserver(look).observe(document.body, { subtree: true, childList: true, attributes: true, characterData: true });
  });
  const started = Date.now();
  const [created] = await Promise.all([
    page.waitForResponse((r) => r.url().endsWith('/api/stripwolf/v1/admin/libraries') && r.request().method() === 'POST'),
    page.getByRole('button', { name: 'Create' }).click(),
  ]);
  assert.equal(created.status(), 200);
  state.libraryId = (await created.json()).id;
  // the PDF without pages has no cover: its thumbnails answer 404 (as Komga) and the client shows an empty cover
  // (the library card's link; the background work list links the scanning library too)
  await page.getByTestId('library-card').getByRole('link', { name: 'Comics', exact: true }).waitFor();
  // the creation queues a scan; wait until every book is analyzed
  await waitFor(async () => {
    const r = await api(page, 'GET', `/api/stripwolf/v1/books?library_id=${state.libraryId}&unpaged=true`);
    const books = r.json?.content ?? [];
    return books.length === EXPECTED_BOOKS && books.every((b) => !['UNKNOWN', 'OUTDATED'].includes(b.media.status)) && books;
  }, 'the scan', 120000);
  timings.scanMs = Date.now() - started;
  const books = (await api(page, 'GET', `/api/stripwolf/v1/books?library_id=${state.libraryId}&unpaged=true`)).json.content;
  const manual = books.find((b) => b.name === 'Manual');
  // (?v=N: the cover URL the client uses after a live update of that book or series)
  allow(404, new RegExp(`^/api/stripwolf/v1/(books/${manual.id}|series/${manual.seriesId})/thumbnail(\\?v=\\d+)?$`));
  const statuses = Object.fromEntries(books.map((b) => [b.name, b.media.status]));
  assert.equal(statuses['Manual'], 'ERROR'); // PDFium reads it: a PDF without pages
  assert.equal(statuses['Fixture 01'], 'READY');
  assert.equal(statuses['Fixture 02'], 'READY');
  assert.equal(books.filter((b) => b.media.status === 'READY').length, EXPECTED_BOOKS - 1);

  // the scan's progress: seen while it ran, and its result once it ended (live from StripWolfScanProgress)
  const panel = page.getByTestId('scan-progress');
  await panel.and(page.locator('[data-phase=DONE]')).waitFor({ timeout: 15000 });
  const seen = await page.evaluate(() => window.__scanSeen);
  // (this scan takes well under a second: the running view is checked in the step 'scan-progress')
  assert.equal(seen.phases[seen.phases.length - 1], 'DONE', JSON.stringify(seen));
  await page.getByTestId('library-last-scan').locator('dt').getByText(/^Last scan$/).waitFor();
  await panel.getByTestId('scan-kind').getByText(/^Scan$/).waitFor();
  await panel.getByTestId('scan-phase').getByText(/^Done in /).waitFor();
  await panel.getByTestId('scan-ended').getByText(/just now|min ago/).waitFor();
  const counts = await panel.getByTestId('scan-counts').innerText();
  assert.match(counts, new RegExp(`${EXPECTED_BOOKS} files found`));
  assert.match(counts, new RegExp(`${EXPECTED_BOOKS} new`));
  assert.match(counts, new RegExp(`${EXPECTED_BOOKS} books analyzed`));
  assert.match(counts, /1 error/); // the PDF without pages
  assert.equal(await page.getByTestId('scan-badge').count(), 0);
  const progress = (await api(page, 'GET', '/api/stripwolf/v1/admin/tasks/progress')).json;
  const scan = progress.scans.find((s) => s.libraryId === state.libraryId);
  assert.equal(scan.phase, 'DONE');
  assert.equal(scan.booksDone, EXPECTED_BOOKS);
  assert.equal(scan.booksAdded, EXPECTED_BOOKS);
  // the library card: labelled settings and the totals of GET /api/stripwolf/v1/admin/libraries/stats (reloaded when the scan ended)
  const card = await openLibraryPage(page, 'Comics');
  await card.getByTestId('stat-books').getByText(String(EXPECTED_BOOKS), { exact: true }).waitFor();
  const stats = (await api(page, 'GET', '/api/stripwolf/v1/admin/libraries/stats')).json.find((s) => s.libraryId === state.libraryId);
  assert.equal(stats.booksCount, EXPECTED_BOOKS);
  assert.equal(stats.booksErrorCount, 1); // the PDF without pages
  assert.equal(stats.fileSize, books.reduce((sum, b) => sum + b.sizeBytes, 0));
  assert.equal(await card.getByTestId('stat-series').innerText(), String(stats.seriesCount));
  assert.equal(await card.getByTestId('stat-pages').innerText(), stats.pagesCount.toLocaleString('en-US'));
  assert.equal(await card.getByTestId('library-root').innerText(), libraryRoot);
  assert.equal(await card.getByTestId('library-schedule').innerText(), 'Every 6 hours');
  assert.equal(await card.getByTestId('library-watch').innerText(), 'On, imports changes after 1 min of quiet');
  await card.getByTestId('library-access').getByText('Read-only').waitFor();
  assert.equal(await card.getByTestId('library-reading').innerText(), `0 read · 0 in progress · ${EXPECTED_BOOKS} unread`);
  await card.getByTestId('library-errors').getByRole('link', { name: '1 cannot be shown' }).waitFor();
  await shot(page, 'admin-libraries');

  // More > Refresh metadata queues the task
  await card.getByTestId('library-more').click();
  const [refreshed] = await Promise.all([
    page.waitForResponse((r) => r.request().method() === 'POST' && r.url().includes('/metadata/refresh')),
    card.getByTestId('library-refresh-metadata').click(),
  ]);
  assert.equal(refreshed.status(), 202);
});

const LONG = 'The Long Voyage of the Starship Wolfhound - Collected Edition';

async function seriesByTitle(page, title) {
  const r = await api(page, 'GET', '/api/stripwolf/v1/series?unpaged=true');
  return r.json.content.find((s) => s.metadata.title === title);
}

async function booksOf(page, seriesId) {
  return (await api(page, 'GET', `/api/stripwolf/v1/series/${seriesId}/books?unpaged=true&sort=metadata.numberSort,asc`)).json.content;
}

/** Every <img> on the page that should show something has loaded (natural size > 0); missing covers are marked and skipped */
async function imagesLoaded(page, selector) {
  return page.evaluate((selector) => {
    const inView = (img) => {
      const r = img.getBoundingClientRect();
      return r.width > 0 && r.right > 0 && r.bottom > 0 && r.left < innerWidth && r.top < innerHeight;
    };
    const images = [...document.querySelectorAll(selector)].filter((img) => !img.alt?.includes('Manual') && inView(img));
    // reader pages also lose their loading spinner (the .page gets .loaded)
    return images.length > 0 && images.every((img) => img.complete && img.naturalWidth > 0
      && (!img.classList.contains('page-img') || img.closest('.page')?.classList.contains('loaded')));
  }, selector);
}

/**
 * Every loaded cover or thumbnail matching the selector shows the whole image with its aspect ratio: the image drawn inside
 * the element's content box (object-fit contain/scale-down, or a box of the image's own shape) is never larger than the box.
 * The covers fanned out behind a series' front cover are decoration and left out; a 3D book is measured before it is turned.
 */
async function assertCoversWhole(page, selector, what, min = 1) {
  const bad = await page.evaluate((selector) => {
    const result = { checked: 0, problems: [] };
    for (const img of document.querySelectorAll(selector)) {
      if (!img.complete || !img.naturalWidth || img.classList.contains('img-missing') || img.closest('.stack-layer')) {
        continue;
      }
      const style = getComputedStyle(img);
      const turned = img.closest('.book-3d') !== null;
      const box = turned ? { width: img.offsetWidth, height: img.offsetHeight } : img.getBoundingClientRect();
      if (box.width === 0) {
        continue;
      }
      result.checked++;
      const natural = img.naturalWidth / img.naturalHeight;
      const fit = style.objectFit;
      const boxRatio = box.width / box.height;
      const sameShape = Math.abs(boxRatio - natural) * box.height <= 1.5; // within a pixel of rounding
      if (!(fit === 'contain' || fit === 'scale-down' || ((fit === 'fill' || fit === 'none') && sameShape))) {
        result.problems.push(`${img.src.replace(location.origin, '')}: object-fit ${fit}, image ${img.naturalWidth}x${img.naturalHeight}, box ${Math.round(box.width)}x${Math.round(box.height)}`);
      }
      // the drawn image fits inside its own element, and the element inside its tile (no ancestor clips it)
      const tile = img.closest('.cover');
      if (tile) {
        const t = tile.getBoundingClientRect();
        if (turned ? box.width > tile.clientWidth + 0.5 || box.height > tile.clientHeight + 0.5 : box.left < t.left - 0.5 || box.right > t.right + 0.5 || box.top < t.top - 0.5 || box.bottom > t.bottom + 0.5) {
          result.problems.push(`${img.src.replace(location.origin, '')}: larger than its tile`);
        }
      }
    }
    return result;
  }, selector);
  assert.ok(bad.checked >= min, `${what}: only ${bad.checked} cover(s) checked for ${selector}`);
  assert.deepEqual(bad.problems, [], `${what}: cropped covers`);
}

/** Nothing is wider than the viewport (no horizontal scrolling on phones) */
async function assertNoOverflow(page, what) {
  const r = await page.evaluate(() => ({ width: document.documentElement.scrollWidth, viewport: innerWidth }));
  assert.ok(r.width <= r.viewport, `${what} overflows horizontally: ${r.width} > ${r.viewport}`);
}

step('home-shelves', async (state) => {
  const page = state.page;
  await page.goto('/');
  await page.getByRole('heading', { name: 'Recently added books' }).waitFor();
  await page.getByRole('heading', { name: 'Recently added series' }).waitFor();
  const titles = await page.locator('.shelf').filter({ hasText: 'Recently added series' }).locator('.card-title').allTextContents();
  for (const t of [LONG, 'Moonlit Blade', 'Paper Kites', 'Quiet Harbor']) {
    assert.ok(titles.includes(t), `series shelf lacks ${t}: ${titles}`);
  }
  await waitFor(() => imagesLoaded(page, '.shelf .cover img'), 'shelf covers');
  await assertCoversWhole(page, '.shelf .cover img', 'home', 4);
  await shot(page, 'home');
});

step('home-series-link', async (state) => {
  const { page } = state;
  await page.goto('/');
  const card = page.locator('.shelf').filter({ hasText: 'Recently added books' }).locator('.card:not([aria-hidden])').first();
  const link = card.locator('a.card-sub');
  const series = (await link.textContent()).trim();
  assert.ok(series, 'a book card on Home names its series');
  await link.click();
  await page.waitForURL(/\/series\/[^/]+$/);
  await page.getByRole('heading', { name: series, exact: true }).first().waitFor();
});

step('home-customize', async (state) => {
  const { page } = state;
  const headings = () => page.locator('.shelf h2').allTextContents();
  await page.goto('/');
  await page.getByRole('heading', { name: 'Recently added books' }).waitFor();
  await page.getByTestId('customize-home').click();
  const dialog = page.getByRole('dialog');
  await dialog.getByTestId('recent-clear').waitFor();
  await shot(page, 'home-customize');

  // hide a row and move another one up: applied at once and kept after a reload
  await dialog.locator('[data-row="RecentlyAddedBooks"] input').uncheck();
  await dialog.getByRole('button', { name: 'Move up: Recently updated series' }).click();
  await waitFor(async () => !(await headings()).includes('Recently added books'), 'the hidden row to go');
  await page.reload();
  await page.getByRole('heading', { name: 'Recently added series' }).waitFor();
  const shown = await headings();
  assert.ok(!shown.includes('Recently added books'), `hidden row shown again: ${shown}`);
  if (shown.includes('Recently updated series')) {
    assert.ok(shown.indexOf('Recently updated series') < shown.indexOf('Recently added series'), `order not kept: ${shown}`);
  }
  await page.getByTestId('customize-home').click();
  await dialog.getByRole('button', { name: 'Reset to default' }).click();
  await waitFor(async () => (await headings()).includes('Recently added books'), 'the default rows');

  // the admin clears the recent lists for everyone, and brings them back
  await dialog.getByTestId('recent-clear').click();
  await waitFor(async () => !(await headings()).some((h) => h.startsWith('Recently')), 'the recent lists to be empty');
  await dialog.getByText('Only what is newer is shown.').waitFor();
  await shot(page, 'home-recent-cleared');
  await dialog.getByTestId('recent-restore').click();
  await waitFor(async () => (await headings()).includes('Recently added books'), 'the recent lists to be back');
  await dialog.getByRole('button', { name: 'Close' }).last().click();

  // the user marks the new comics as seen, which holds on another page too, and takes it back
  await page.getByTestId('mark-seen').click();
  await waitFor(async () => !(await headings()).some((h) => h.startsWith('Recently')), 'the seen rows to go');
  await shot(page, 'home-marked-seen');
  const other = await page.context().newPage();
  await other.goto('/');
  await other.getByText('Nothing to show here right now').waitFor();
  await other.close();
  await page.getByTestId('marked-seen').getByRole('button', { name: 'Undo' }).click();
  await waitFor(async () => (await headings()).some((h) => h.startsWith('Recently added books')), 'the recent rows to be back');
});

step('library-grid-filters-sort', async (state) => {
  const page = state.page;
  await page.goto(`/libraries/${state.libraryId}`);
  await page.locator('.result-count').waitFor();
  // 4 generated series, the fixture folder and the PDF one-shot
  assert.match(await page.locator('.result-count').textContent(), /^6 /);
  const titles = await page.locator('.grid .card-title').allTextContents();
  assert.deepEqual(titles, ['Manual', 'Moonlit Blade', 'Paper Kites', 'Quiet Harbor', 'StripWolf Test Series (2)', LONG]);
  await waitFor(() => imagesLoaded(page, '.grid .cover img'), 'grid covers');
  await assertCoversWhole(page, '.grid .cover img', 'library grid', 5);
  await shot(page, 'library');

  // sort by book count (most first), then flip the direction
  await page.selectOption('#browse-sort', 'books');
  await waitFor(async () => (await page.locator('.grid .card-title').first().textContent()) === 'Paper Kites', 'sorted by books');
  assert.deepEqual(await page.locator('.grid .card-sub').allTextContents(), ['6 books', '5 books', '4 books', '4 books', '2 books', '1 book']);
  await page.getByRole('button', { name: /Ascending|Descending/ }).click();
  await waitFor(async () => (await page.locator('.grid .card-title').first().textContent()) === 'Manual', 'fewest books first');
  assert.ok(page.url().includes('sort=books'), page.url());

  // filters: genre and publisher come from the referential endpoints scoped to the library
  await page.selectOption('#browse-sort', 'title');
  await page.getByRole('button', { name: /^Filters/ }).click();
  const genres = page.locator('fieldset.filter-group').filter({ hasText: 'Genre' });
  await genres.getByLabel('slice of life').check();
  await waitFor(async () => (await page.locator('.grid .card-title').allTextContents()).join('|') === 'Paper Kites', 'genre filter');
  await page.getByRole('button', { name: 'Clear filters' }).click();
  const publishers = page.locator('fieldset.filter-group').filter({ hasText: 'Publisher' });
  await publishers.getByLabel('Wolf Press').check();
  await waitFor(async () => (await page.locator('.grid .card-title').allTextContents()).join('|') === `Paper Kites|${LONG}`, 'publisher filter');
  const languages = page.locator('fieldset.filter-group').filter({ hasText: 'Language' });
  assert.deepEqual((await languages.locator('label').allTextContents()).map((t) => t.trim()).sort(), ['English', 'German', 'Japanese']);
  await page.getByRole('button', { name: 'Clear filters' }).click();
  await waitFor(async () => (await page.locator('.grid .card').count()) === 6, 'cleared filters');

  // "All libraries" offers the values of every library too
  await page.goto('/series');
  await page.getByRole('button', { name: /^Filters/ }).click();
  await genres.getByLabel('slice of life').waitFor();
  await publishers.getByLabel('Wolf Press').waitFor();
});

step('series-page', async (state) => {
  const page = state.page;
  const series = await seriesByTitle(page, LONG);
  state.longSeries = series;
  await page.goto(`/series/${series.id}`);
  await page.getByRole('heading', { name: LONG }).waitFor();
  // the collections of a series load after its details
  await page.locator('dl.meta').getByText('Wolf Universe').waitFor(); // collection from SeriesGroup
  const meta = await page.locator('dl.meta').textContent();
  assert.ok(meta.includes('Wolf Press'), meta);
  assert.ok(meta.includes('science fiction'), meta);
  assert.ok(meta.includes('Ada Long-Name'), meta);
  // the header shows while the books load (skeleton cards, aria-hidden); then the five books
  const bookCards = page.locator('section[aria-labelledby=books-head] .card:not([aria-hidden])');
  await waitFor(async () => (await bookCards.count()) === 5, 'the five books of the series');
  assert.equal(await page.locator('section[aria-labelledby=books-head] .card[aria-hidden]').count(), 0);
  await waitFor(() => imagesLoaded(page, '.detail .cover img, section[aria-labelledby=books-head] .cover img'), 'series covers');
  await assertCoversWhole(page, '.detail .cover img, section[aria-labelledby=books-head] .cover img', 'series page', 6);
  await shot(page, 'series');
  // opened directly (a link, a reload): the back arrow at the top leads to the series' library, and so does the floating back
  // button, which shows as soon as the page is scrolled at all
  const back = page.getByTestId('series-back');
  assert.equal(await back.getAttribute('href'), `libraries/${series.libraryId}`);
  const fab = page.getByTestId('fab-back');
  await page.setViewportSize({ width: 390, height: 844 });
  try {
    await page.evaluate(() => window.scrollTo(0, 0));
    await waitFor(async () => !(await fab.isVisible()), 'no floating back button at the top');
    await page.evaluate(() => window.scrollTo(0, 300));
    await fab.waitFor({ state: 'visible' });
    await shot(page, 'series-floating-back');
    await fab.click();
    await page.waitForURL((url) => url.pathname === `/libraries/${series.libraryId}`);
    // from the library, back to the series and back again: now the top arrow is the library the user came from
    await page.goBack();
    await page.getByRole('heading', { name: LONG }).waitFor();
    assert.equal(await back.getAttribute('href'), `libraries/${series.libraryId}`);
  } finally {
    await page.setViewportSize({ width: 1280, height: 800 });
  }
});

step('select-many', async (state) => {
  const page = state.page;
  const bar = page.locator('.selection-bar');
  const pinned = async () => Math.abs((await bar.boundingBox()).y - 56) <= 1; // right below the app bar
  const select = page.getByRole('button', { name: 'Select', exact: true });
  const cards = page.locator('.grid [data-select-id]');
  try {
    for (const size of [{ width: 1280, height: 500 }, { width: 390, height: 600 }]) {
      await page.setViewportSize(size);
      await page.goto(`/libraries/${state.libraryId}`);
      await waitFor(async () => (await cards.count()) === 6, 'the series cards');
      await waitFor(() => imagesLoaded(page, '.grid .cover img'), 'grid covers');
      assert.equal(await bar.count(), 0);
      // the actions open right below the "Select" button, before anything is ticked
      await select.click();
      await bar.waitFor();
      const button = await select.boundingBox();
      const opened = await bar.boundingBox();
      assert.ok(opened.y >= button.y + button.height && opened.y - (button.y + button.height) < 24, `bar at ${opened.y}, button ends at ${button.y + button.height}`);
      const actions = bar.locator('.selection-actions .btn');
      assert.deepEqual((await actions.allInnerTexts()).map((t) => t.trim()), ['Mark as read', 'Mark as unread', 'Want to read', 'Add to collection', 'Shelves', 'Automatic cover', 'Edit metadata']);
      assert.equal(await bar.locator('.selection-actions .btn:disabled').count(), 7);
      await shot(page, 'select-start');
      await cards.nth(0).click();
      await cards.nth(1).click();
      await bar.getByText('2 selected').waitFor();
      assert.equal(await bar.locator('.selection-actions .btn:disabled').count(), 0);
      // scrolled down, they stay in sight
      await page.evaluate(() => window.scrollTo(0, 400));
      await waitFor(pinned, 'the bar below the app bar');
      await shot(page, 'select-scrolled');
      await page.keyboard.press('Escape');
      await waitFor(async () => (await bar.count()) === 0, 'selection mode off');

      // a tick on a cover opens the bar above it without moving that cover, at the top of the page and further down
      for (const top of [0, 200]) {
        await page.evaluate((y) => window.scrollTo(0, y), top);
        await page.waitForTimeout(200);
        const card = cards.nth(top === 0 ? 0 : 5);
        await card.hover();
        const tick = card.locator('.select-tick');
        const before = (await tick.boundingBox()).y;
        const at = await tick.boundingBox();
        await page.mouse.click(at.x + at.width / 2, at.y + at.height / 2);
        await bar.getByText('1 selected').waitFor();
        await page.waitForTimeout(200);
        const after = (await tick.boundingBox()).y;
        assert.ok(Math.abs(after - before) <= 1, `${size.width} px wide, scrolled ${top}: the ticked cover moved from ${before} to ${after}`);
        await page.keyboard.press('Escape');
        await waitFor(async () => (await bar.count()) === 0, 'selection mode off');
      }
    }
  } finally {
    await page.setViewportSize({ width: 1280, height: 800 });
  }
});

step('move-to-series', async (state) => {
  const page = state.page;
  const inSeries = async () => {
    const found = {};
    for (const book of (await api(page, 'GET', `/api/stripwolf/v1/books?library_id=${state.libraryId}&unpaged=true`)).json.content) found[book.name] = book;
    return found;
  };
  const before = await inSeries();
  const book = before['Paper Kites 006'];
  const harbor = before['Quiet Harbor 001'].seriesId;
  const dialog = page.getByRole('dialog', { name: 'Move to another series' });
  const targets = dialog.getByTestId('move-target');

  // from the editor, where people look for it: the series title field there renames the series
  await page.goto(`/book/${book.id}`);
  await page.getByRole('button', { name: 'Edit details' }).click();
  await page.getByTestId('book-edit-move').click();
  await dialog.waitFor();
  await targets.first().waitFor();
  assert.equal(await targets.filter({ hasText: 'Paper Kites' }).count(), 0, 'its own series is not offered');
  const all = await targets.count();
  assert.ok(all >= 3);
  // a part of the name is enough
  await dialog.getByTestId('move-filter').pressSequentially('harb');
  await waitFor(async () => (await targets.count()) === 1, 'one series left');
  await shot(page, 'move-to-series');
  await page.setViewportSize({ width: 390, height: 844 });
  await shot(page, 'move-to-series-phone');
  await page.setViewportSize({ width: 1280, height: 800 });
  await dialog.getByRole('button', { name: 'Move to Quiet Harbor' }).click();
  await page.getByText('Book moved to Quiet Harbor.').waitFor();
  await waitFor(async () => (await page.getByTestId('book-series').textContent()).trim() === 'Quiet Harbor', 'the new series on the book page');
  assert.equal((await inSeries())[book.name].seriesId, harbor);

  // several at once from the series page, and all of them back
  await page.goto(`/series/${book.seriesId}`);
  await page.getByRole('button', { name: 'Select', exact: true }).click();
  const cards = page.locator('.grid [data-select-id]');
  await cards.nth(0).click();
  await cards.nth(1).click();
  await page.getByTestId('bulk-move').click();
  await dialog.getByRole('button', { name: 'Move to Quiet Harbor' }).click();
  await page.getByText('2 books moved to Quiet Harbor.').waitFor();
  await waitFor(async () => (await cards.count()) === 3, 'the books left in the series');
  await page.goto(`/series/${harbor}`);
  await page.getByRole('button', { name: 'Select', exact: true }).click();
  await waitFor(async () => (await cards.count()) === 7, 'the books in their new series');
  await page.locator('.selection-bar').getByRole('button', { name: /^Select all/ }).click();
  await shot(page, 'move-selected');
  await page.getByTestId('bulk-move').click();
  await dialog.getByTestId('move-back').click();
  await page.getByText('7 books are back in the series of their folders.').waitFor();
  await waitFor(async () => (await cards.count()) === 4, 'the moved books gone again');
  const after = await inSeries();
  for (const name of Object.keys(before)) assert.equal(after[name].seriesId, before[name].seriesId, name);
});

step('book-page', async (state) => {
  const page = state.page;
  const books = await booksOf(page, state.longSeries.id);
  state.longBooks = books;
  const book = books[2]; // the long chapter title
  await page.goto(`/book/${book.id}`);
  await page.getByRole('heading', { name: /Extraordinarily Long Chapter Title/ }).waitFor();
  const text = await page.locator('main, #main').first().textContent();
  assert.ok(text.includes('Summary of'), 'summary shown');
  assert.ok(text.includes('The Grand Crossover'), 'read list from StoryArc shown');
  // the series is named in the details, as a link
  const seriesRow = page.getByTestId('book-series').locator('a');
  assert.equal((await seriesRow.textContent()).trim(), state.longSeries.metadata.title);
  assert.equal(await seriesRow.getAttribute('href'), `series/${state.longSeries.id}`);
  // previous and next in the series
  assert.ok(await page.getByRole('link', { name: 'Previous book' }).isVisible());
  assert.ok(await page.getByRole('link', { name: 'Next book' }).isVisible());
  await waitFor(() => imagesLoaded(page, '.detail .cover img'), 'book cover');
  await assertCoversWhole(page, '.detail .cover img', 'book page', 1);
  await shot(page, 'book');
  // the actions are one row on a desktop and on a phone, the rest is in the menu at its end
  const row = page.locator('.detail .btn-row').first();
  const more = page.getByTestId('more-actions');
  const menu = page.getByRole('menu', { name: 'More' });
  for (const viewport of [{ width: 390, height: 844 }, { width: 1280, height: 800 }]) {
    await page.setViewportSize(viewport);
    assert.ok((await row.boundingBox()).height < 50, `one row of actions at ${viewport.width} px`);
    await openMore(page);
    const box = await menu.boundingBox();
    assert.ok(box.x >= 0 && box.x + box.width <= viewport.width, `the menu fits at ${viewport.width} px`);
    assert.equal(await menu.getByRole('menuitem', { name: 'Download', exact: true }).isVisible(), viewport.width < 640, 'the download is in the menu on a phone only');
    await shot(page, 'book-more');
    // Escape closes it and leaves the keyboard on the button
    await page.keyboard.press('Escape');
    assert.equal(await menu.count(), 0, 'Escape closes the menu');
    assert.ok(await more.evaluate((e) => e === document.activeElement), 'the focus is back on the button');
  }
  // a choice closes it too
  await openMore(page);
  await menu.getByRole('menuitem', { name: 'Change cover' }).click();
  await page.getByRole('dialog').waitFor();
  assert.equal(await menu.count(), 0, 'a choice closes the menu');
  await page.keyboard.press('Escape');
  await page.getByRole('dialog').waitFor({ state: 'detached' });
});

step('file-locations', async (state) => {
  // admins see where a series and a book are stored until they switch it off under Account (saved per user in the browser)
  const page = state.page;
  const book = state.longBooks[2];
  await page.goto(`/series/${state.longSeries.id}`);
  const folder = page.getByTestId('series-folder');
  await folder.waitFor();
  assert.equal((await folder.textContent()).trim(), state.longSeries.url);
  await shot(page, 'series-folder');
  await page.goto(`/book/${book.id}`);
  const file = page.getByTestId('book-file');
  await file.waitFor();
  assert.ok((await file.textContent()).includes(book.url), await file.textContent());
  await page.goto('/account');
  const toggle = page.getByTestId('show-file-locations');
  await toggle.waitFor();
  await waitFor(() => toggle.isChecked(), 'file locations on by default for an admin', 5000);
  await page.getByTestId('file-locations').scrollIntoViewIfNeeded();
  await shot(page, 'account-file-locations');
  await toggle.uncheck();
  await page.goto(`/book/${book.id}`);
  await page.getByRole('heading', { name: /Extraordinarily Long Chapter Title/ }).waitFor();
  await page.getByTestId('format').waitFor();
  assert.equal(await page.getByTestId('book-file').count(), 0, 'book file hidden once switched off');
  await page.goto(`/series/${state.longSeries.id}`);
  await page.getByRole('heading', { name: LONG }).waitFor();
  await page.locator('dl.meta').waitFor();
  assert.equal(await page.getByTestId('series-folder').count(), 0, 'series folder hidden once switched off');
  await page.goto('/account');
  await page.getByTestId('show-file-locations').check();
});

step('book-back', async (state) => {
  const page = state.page;
  // a book opened from the home page: the back arrow goes home again, the series has its own link
  await page.goto('/');
  const shelf = page.locator('.shelf').filter({ hasText: 'Recently added books' });
  // any book that can be read: the PDF without pages has no Read button
  await shelf.locator('.card:not([aria-hidden])').filter({ hasNotText: 'Manual' }).locator('a.card-link').first().click();
  await page.waitForURL(/\/book\/[^/]+$/);
  const back = page.getByRole('link', { name: 'Back', exact: true });
  await back.waitFor();
  const series = page.locator('a.series-link');
  assert.match(await series.getAttribute('href'), /^series\//);
  // the reader and its exit do not count as somewhere to go back to
  const bookUrl = page.url();
  await page.locator('.detail a.btn.primary').click(); // in the app: a reload would start a new page history
  await page.waitForSelector('[data-keys="on"]');
  await page.keyboard.press('Escape');
  await page.waitForURL(bookUrl);
  await back.click();
  await page.waitForURL((url) => url.pathname === '/');
  await page.getByRole('heading', { name: 'Recently added books' }).waitFor();
  // a book opened directly (a shared link, a reload) has nowhere to go back to: the arrow leads to its series
  await page.goto(bookUrl);
  await back.waitFor();
  assert.equal(await back.getAttribute('href'), await series.getAttribute('href'));
});

/** Average colour of an image URL (same origin), drawn into a small canvas */
async function averageColor(page, url) {
  return page.evaluate(async (url) => {
    const blob = await (await fetch(url)).blob();
    const bitmap = await createImageBitmap(blob);
    const canvas = new OffscreenCanvas(16, 16);
    const ctx = canvas.getContext('2d');
    ctx.drawImage(bitmap, 0, 0, 16, 16);
    const data = ctx.getImageData(0, 0, 16, 16).data;
    const sum = [0, 0, 0];
    for (let i = 0; i < data.length; i += 4) { sum[0] += data[i]; sum[1] += data[i + 1]; sum[2] += data[i + 2]; }
    return sum.map((v) => v / (data.length / 4));
  }, url);
}

const distance = (a, b) => Math.hypot(a[0] - b[0], a[1] - b[1], a[2] - b[2]);

step('comicinfo-book-details', async (state) => {
  const page = state.page;
  const harbor = await seriesByTitle(page, 'Quiet Harbor');
  const book = (await booksOf(page, harbor.id))[1];
  state.harborBook = book;
  // the pages endpoint carries ComicInfo's page data; page numbers stay aligned with the archive (Deleted page 7 is listed)
  const pages = (await api(page, 'GET', `/api/stripwolf/v1/books/${book.id}/pages`)).json;
  assert.equal(pages.length, 18);
  assert.equal(pages[0].type, 'InnerCover');
  assert.equal(pages[1].type, 'FrontCover');
  assert.equal(pages[3].type, 'Advertisement');
  assert.equal(pages[5].doublePage, true);
  assert.equal(pages[6].type, 'Deleted');
  assert.equal(pages[15].type, 'Letters Editorial');
  assert.deepEqual(pages.filter((p) => p.bookmark).map((p) => `${p.number}:${p.bookmark}`),
    ['2:Cover', '3:Chapter One: The Storm', '12:Chapter Two: Calm Water']);
  assert.equal(book.metadata.comicInfo.imprint, 'Nordlicht Noir');
  assert.deepEqual(book.metadata.comicInfo.characters, ['Ada Harbor', 'Old Fisher']);
  const other = (await booksOf(page, harbor.id))[0];
  assert.equal(other.metadata.comicInfo.imprint, null, 'a book without the extra elements still has a comicInfo block');
  // the cover is the FrontCover page (2), not the first image
  const cover = await averageColor(page, `/api/stripwolf/v1/books/${book.id}/thumbnail`);
  const first = await averageColor(page, `/api/stripwolf/v1/books/${book.id}/pages/1/thumbnail`);
  const second = await averageColor(page, `/api/stripwolf/v1/books/${book.id}/pages/2/thumbnail`);
  assert.ok(distance(cover, second) < distance(cover, first), `cover ${cover} should look like page 2 ${second}, not page 1 ${first}`);

  // the book page: a collapsed Details block with the ComicInfo values
  await page.goto(`/book/${book.id}`);
  await page.getByRole('heading', { name: book.metadata.title }).waitFor();
  const details = page.locator('details.details-block');
  assert.equal(await details.getAttribute('open'), null);
  await details.locator('summary').click();
  const text = await details.textContent();
  for (const expected of ['Ada Harbor', 'Harbor Watch', 'Nordhafen', 'Lighthouse Point', 'Nordlicht Noir', 'Trade Paperback', '4.5 / 5',
    'Tagged for the end-to-end run.', 'Generated, 800x1200', 'A quiet, moving story.']) {
    assert.ok(text.includes(expected), `details lack ${expected}: ${text}`);
  }
  await waitFor(() => imagesLoaded(page, '.detail .cover img'), 'book cover');
  await shot(page, 'book-details');
  // a character links to the books with that character
  await details.getByRole('link', { name: 'Old Fisher' }).click();
  await page.waitForURL('**/search?character=Old%20Fisher');
  await page.getByRole('heading', { name: /Books with the character .Old Fisher./ }).waitFor();
  await waitFor(async () => (await page.locator('.grid .card').count()) === 1, 'one book with Old Fisher');
  // and a location
  await page.goto('/search?location=Nordhafen');
  await waitFor(async () => (await page.locator('.grid .card').count()) === 1, 'one book in Nordhafen');
});

step('comicinfo-reader', async (state) => {
  const page = state.page;
  const book = state.harborBook;
  await page.goto(`/book/${book.id}/read?page=1`);
  await page.locator('.viewport .page-img').first().waitFor();
  await waitFor(() => imagesLoaded(page, '.viewport .page-img'), 'first page');
  await waitFor(async () => (await readerState(page)).label === '1 / 18', 'the reader listens for keys');
  // bookmarks: marks on the slider (positioned by reader.js) and a jump list
  assert.equal(await page.locator('.bm-mark').count(), 3);
  await waitFor(() => page.evaluate(() => [...document.querySelectorAll('.bm-mark')].every((m) => m.style.getPropertyValue('--pos') !== '')), 'marks placed');
  await page.keyboard.press('b');
  const list = page.getByRole('dialog', { name: 'Bookmarks' });
  assert.deepEqual((await list.locator('.bm-title').allTextContents()).map((t) => t.trim()), ['Cover', 'Chapter One: The Storm', 'Chapter Two: Calm Water']);
  await shot(page, 'reader-bookmarks');
  await list.getByRole('button', { name: /Chapter Two/ }).click();
  await waitFor(async () => (await readerState(page)).label === '12 / 18', 'jumped to bookmark page 12');
  // thumbnail labels for non-story types; the Deleted page and the skipped advertisement have no thumbnail
  if (await page.locator('.reader.chrome-hidden').count()) {
    await page.keyboard.press('m'); // shows the toolbars until the next toggle
  }
  await page.locator('.thumbs').waitFor();
  const labels = await page.locator('.thumbs .thumb-type').allTextContents();
  assert.deepEqual(labels, ['Inner cover', 'Cover', 'Letters', 'Back cover']);
  assert.equal(await page.locator('.thumbs button').count(), 16);
  await waitFor(() => imagesLoaded(page, '.viewport .page-img'), 'page 12 image');
  await shot(page, 'reader-thumb-labels');
  await assertCoversWhole(page, '.thumbs img', 'reader thumbnails', 3);
  // the bars hide by themselves, but not while the mouse is over the previews
  const hidden = page.locator('.reader.chrome-hidden');
  await page.mouse.move(640, 300);
  await page.goto(`/book/${book.id}/read?page=1`);
  await page.locator('.thumbs button').nth(2).hover();
  await page.waitForTimeout(5000); // longer than the 3.5 s after which the bars hide
  assert.equal(await hidden.count(), 0, 'the previews stay while the mouse is over them');
  await page.locator('.thumbs button').nth(2).click();
  await waitFor(async () => (await readerState(page)).label === '3 / 18', 'the clicked preview\'s page');
  await page.mouse.move(640, 300);
  await hidden.waitFor({ state: 'attached', timeout: 8000 });
  // nor while it is over the top bar
  await page.goto(`/book/${book.id}/read?page=1`);
  await page.locator('.reader-top .reader-title').hover();
  await page.waitForTimeout(5000);
  assert.equal(await hidden.count(), 0, 'the top bar stays while the mouse is over it');
  await page.mouse.move(640, 300);
  await hidden.waitFor({ state: 'attached', timeout: 8000 });
  // the Deleted page 7 is skipped
  await page.goto(`/book/${book.id}/read?page=6`);
  await waitFor(async () => (await readerState(page)).label === '6 / 18', 'page 6');
  await page.keyboard.press('ArrowRight');
  await waitFor(async () => (await readerState(page)).label === '8 / 18', 'skipped deleted page 7');
  // double page: the declared double page 6 stands alone (it is portrait), pairs continue after the skipped page
  await page.keyboard.press('d');
  await page.waitForTimeout(300); // the mode is saved to localStorage
  await page.goto(`/book/${book.id}/read?page=5`);
  await waitFor(async () => JSON.stringify((await readerState(page)).visible) === '[5]', 'page 5 alone between the skipped ad and a double page');
  await page.keyboard.press('ArrowRight');
  await waitFor(async () => JSON.stringify((await readerState(page)).visible) === '[6]', 'declared double page 6 alone');
  await page.keyboard.press('ArrowRight');
  await waitFor(async () => JSON.stringify((await readerState(page)).visible) === '[8,9]', 'pages 8-9 after the deleted page');
  await page.keyboard.press('ArrowRight');
  await waitFor(async () => JSON.stringify((await readerState(page)).visible) === '[10]', 'landscape page 10 alone');
  await page.keyboard.press('d');
  await page.waitForTimeout(300);
  // skip advertisements (on by default): page 4 is skipped until it is turned off
  await page.goto(`/book/${book.id}/read?page=3`);
  await waitFor(async () => (await readerState(page)).label === '3 / 18', 'page 3');
  await page.keyboard.press('ArrowRight');
  await waitFor(async () => (await readerState(page)).label === '5 / 18', 'the ad is skipped by default');
  await page.keyboard.press('ArrowLeft');
  await waitFor(async () => (await readerState(page)).label === '3 / 18', 'back over the skipped ad');
  await page.getByRole('button', { name: 'Settings' }).click();
  await page.getByLabel('Skip advertisements').uncheck();
  await page.keyboard.press('Escape');
  await page.keyboard.press('ArrowRight');
  await waitFor(async () => (await readerState(page)).label === '4 / 18', 'the ad is shown when it is off');
  await page.getByRole('button', { name: 'Settings' }).click();
  await page.getByLabel('Skip advertisements').check();
  await page.keyboard.press('Escape');
  await waitFor(async () => (await readerState(page)).label === '5 / 18', 'the ad page is left');

  // the same screens on a phone
  const mobile = await newPage(state.browser, 'mobile-comicinfo', { width: 390, height: 844 });
  await signIn(mobile, admin);
  await mobile.goto(`/book/${book.id}`);
  await mobile.getByRole('heading', { name: book.metadata.title }).waitFor();
  await mobile.locator('details.details-block summary').click();
  await waitFor(() => imagesLoaded(mobile, '.detail .cover img'), 'mobile book cover');
  await mobile.locator('details.details-block').scrollIntoViewIfNeeded();
  await shot(mobile, 'book-details');
  await assertNoOverflow(mobile, 'book details');
  await mobile.goto(`/book/${book.id}/read?page=2`);
  await mobile.locator('.viewport .page-img').first().waitFor();
  await waitFor(() => imagesLoaded(mobile, '.viewport .page-img'), 'mobile reader');
  await mobile.keyboard.press('b');
  await mobile.getByRole('dialog', { name: 'Bookmarks' }).waitFor();
  await shot(mobile, 'reader-bookmarks');
  await mobile.context().close();
});

step('want-to-read-and-history', async (state) => {
  const { page } = state;
  const V1 = '/api/stripwolf/v1/';
  const series = (await api(page, 'GET', V1 + 'series?size=100')).json.content.find((s) => s.metadata.title === 'Quiet Harbor');
  const book = (await api(page, 'GET', `${V1}series/${series.id}/books`)).json.content[0];
  await api(page, 'DELETE', `${V1}books/${book.id}/read-progress`);
  await api(page, 'DELETE', V1 + 'reading-history');
  const star = page.getByTestId('want-to-read');
  for (const path of [`/book/${book.id}`, `/series/${series.id}`]) {
    await page.goto(path);
    await star.click();
    await page.locator('[data-testid="want-to-read"][aria-pressed="true"]').waitFor();
  }
  await shot(page, 'want-to-read-series');
  const row = (title) => page.locator('.shelf').filter({ has: page.getByRole('heading', { name: title }) });
  await page.goto('/');
  await waitFor(async () => await row('Want to read').locator('.card').count() === 2, 'the book and the series on the home page');
  await shot(page, 'home-want-to-read');
  await row('Want to read').getByRole('link', { name: 'Want to read' }).click();
  const list = page.getByTestId('want-to-read-list');
  await list.locator('.card').nth(1).waitFor();
  await shot(page, 'want-to-read');
  await list.getByRole('button', { name: `Remove from “Want to read”: ${series.metadata.title}` }).click();
  await waitFor(async () => await list.locator('.card').count() === 1, 'the series to leave the list');

  // set aside: gone from "Keep reading", back with Undo, gone again and back by the series page
  await api(page, 'PATCH', `${V1}books/${book.id}/read-progress`, { page: 2 });
  await page.goto('/');
  const reading = row('Keep reading').locator('.card').filter({ hasText: 'Quiet Harbor' });
  const aside = reading.getByTestId('card-dismiss');
  await reading.first().hover();
  await shot(page, 'home-set-aside');
  await aside.first().click();
  await page.getByTestId('set-aside-notice').waitFor();
  await waitFor(async () => await reading.count() === 0, 'the series to leave "Keep reading"');
  await shot(page, 'home-set-aside-notice');
  await page.getByTestId('set-aside-notice').getByRole('button', { name: 'Undo' }).click();
  await reading.first().waitFor();
  await page.goto(`/series/${series.id}`);
  for (const name of ['Set series aside', 'Take the series up again']) {
    await openMore(page);
    await shot(page, 'series-set-aside-menu');
    await page.getByRole('menuitem', { name }).click();
    await page.getByRole('menu', { name: 'More' }).waitFor({ state: 'detached' });
  }

  // finishing the book takes it off the list; the history has it
  await api(page, 'PATCH', `${V1}books/${book.id}/read-progress`, { page: book.media.pagesCount });
  await page.goto('/want-to-read');
  await page.getByText('Nothing here yet').waitFor();
  await page.getByRole('link', { name: 'Reading history' }).first().click();
  const entry = page.getByTestId('history-entry');
  await entry.getByText('Finished').waitFor();
  await page.getByRole('heading', { name: 'Today' }).waitFor();
  assert.equal(await entry.count(), 1);
  await shot(page, 'reading-history');
  await page.getByTestId('clear-history').click();
  await page.getByRole('dialog').getByRole('button', { name: 'Clear history' }).click();
  await page.getByText('From now on, this page shows').waitFor();
  await api(page, 'DELETE', `${V1}books/${book.id}/read-progress`);
});

step('own-bookmarks', async (state) => {
  // the reader's own bookmarks: set, note, jump, the book page, the "My bookmarks" page, and removed again
  const page = state.page;
  const book = state.harborBook;
  const label = async () => (await readerState(page)).label;
  await page.goto(`/book/${book.id}/read?page=3`);
  await waitFor(async () => (await label()) === '3 / 18', 'page 3');
  await waitFor(() => imagesLoaded(page, '.viewport .page-img'), 'page 3 image');
  await page.keyboard.press('b');
  const panel = page.getByRole('dialog', { name: 'Bookmarks' });
  await panel.getByRole('button', { name: 'Bookmark page 3' }).click();
  await panel.getByRole('button', { name: 'Note for page 3' }).click();
  await panel.getByRole('textbox', { name: 'Note for page 3' }).fill('The harbor at night');
  await page.keyboard.press('Enter');
  const own = panel.getByTestId('own-bookmarks').locator('li');
  await waitFor(async () => (await own.locator('.bm-title').allTextContents()).join() === 'The harbor at night', 'the note is shown');
  assert.equal(await page.locator('.bm-mark.own').count(), 1);
  // by key, on another page: a message instead of the panel
  await page.keyboard.press('b');
  await page.keyboard.press('End');
  await waitFor(async () => (await label()) === '18 / 18', 'last page');
  await page.keyboard.press('Shift+B');
  await page.getByText('Page 18 bookmarked').waitFor();
  await page.keyboard.press('b');
  await waitFor(async () => (await own.count()) === 2, 'both bookmarks');
  await waitFor(() => imagesLoaded(page, '[data-testid=own-bookmarks] img'), 'bookmark pictures');
  await shot(page, 'reader-own-bookmarks');
  await own.first().getByRole('button', { name: /The harbor at night/ }).click();
  await waitFor(async () => (await label()) === '3 / 18', 'jumped to the bookmark');

  const strip = page.getByTestId('bookmark-strip');
  await page.goto(`/book/${book.id}`);
  await strip.locator('li').nth(1).waitFor();
  await strip.scrollIntoViewIfNeeded();
  await waitFor(() => imagesLoaded(page, '[data-testid=bookmark-strip] img'), 'bookmark strip');
  await shot(page, 'book-own-bookmarks');
  await page.getByRole('link', { name: 'My bookmarks' }).first().click();
  await page.getByRole('heading', { name: 'My bookmarks', level: 1 }).waitFor();
  await page.getByTestId('bookmarked-book').waitFor();
  await waitFor(() => imagesLoaded(page, '[data-testid=bookmark-strip] img'), 'bookmarks page');
  await shot(page, 'my-bookmarks');

  const mobile = await newPage(state.browser, 'mobile-bookmarks', { width: 390, height: 844 });
  await signIn(mobile, admin);
  await mobile.goto('/bookmarks');
  await mobile.getByTestId('bookmarked-book').waitFor();
  await waitFor(() => imagesLoaded(mobile, '[data-testid=bookmark-strip] img'), 'bookmarks page on a phone');
  await shot(mobile, 'my-bookmarks');
  await assertNoOverflow(mobile, 'bookmarks page');
  await mobile.getByRole('link', { name: /Page 3/ }).click();
  await waitFor(async () => (await readerState(mobile)).label === '3 / 18', 'opened at the bookmark');
  await waitFor(() => imagesLoaded(mobile, '.viewport .page-img'), 'mobile reader');
  await mobile.keyboard.press('b');
  await mobile.getByTestId('own-bookmarks').waitFor();
  await waitFor(() => imagesLoaded(mobile, '[data-testid=own-bookmarks] img'), 'bookmark pictures on a phone');
  await shot(mobile, 'reader-own-bookmarks');
  await assertNoOverflow(mobile, 'reader with bookmarks');
  await mobile.context().close();

  await page.goto(`/book/${book.id}/read?page=18`);
  await waitFor(async () => (await label()) === '18 / 18', 'last page again');
  await page.keyboard.press('b');
  await waitFor(async () => (await own.count()) === 2, 'bookmarks loaded');
  await panel.getByTestId('bookmark-page').click(); // the page on screen has one: removes it
  await waitFor(async () => (await own.count()) === 1, 'one left');
  await own.first().getByRole('button', { name: 'Remove the bookmark from page 3' }).click();
  await waitFor(async () => (await own.count()) === 0, 'none left');
  await page.goto('/bookmarks');
  await page.getByText('You have no bookmarks yet').waitFor();
});

async function readerState(page) {
  return page.evaluate(() => {
    // nothing until the reader listens for keys, so every wait for pages or a label also waits for that (the first page may be on
    // screen before: a key pressed then would be lost)
    const keys = document.querySelector('[data-keys="on"]') !== null;
    const visible = keys ? [...document.querySelectorAll('.viewport .page-img')].map((img) => Number(img.dataset.page)) : [];
    const label = keys ? document.querySelector('.page-no')?.textContent?.trim() : undefined;
    return { visible, label };
  });
}

step('cover-while-loading', async (state) => {
  // the full-size cover opens at once from the thumbnail, as large as the page will be, and turns over before the pages are there
  // (without the service worker: page.route does not see the requests that go through it)
  const page = await newPage(state.browser, 'cover-loading', { width: 1280, height: 800 }, { serviceWorkers: 'block' });
  await signIn(page, admin);
  const book = state.harborBook;
  await page.goto(`/book/${book.id}`);
  await waitFor(() => imagesLoaded(page, '.detail .cover img'), 'book cover');
  const holds = { list: Promise.withResolvers(), images: Promise.withResolvers() };
  const pages = new RegExp(`/books/${book.id}/pages`);
  await page.route(pages, async (route) => {
    await (new URL(route.request().url()).pathname.endsWith('/pages') ? holds.list : holds.images).promise;
    await route.continue();
  });
  await page.getByTestId('cover-zoom').click();
  const front = page.locator('.viewer-book .book-front');
  await waitFor(() => imagesLoaded(page, '.viewer-book .book-front'), 'the thumbnail in the full-size view');
  const small = await front.evaluate((img) => ({ width: img.offsetWidth, height: img.offsetHeight, natural: img.naturalHeight, src: img.src }));
  assert.ok(small.height > small.natural * 1.2, `the thumbnail is enlarged (${small.height} px from ${small.natural})`);
  await page.getByTestId('image-viewer-loading').waitFor();
  await page.getByTestId('viewer-turn').click();
  await page.waitForTimeout(1000);
  assert.equal(await page.getByTestId('viewer-back').locator('img').count(), 0, 'a plain back while the pages are not known');
  await shot(page, 'cover-loading-plain-back');
  holds.list.resolve();
  await page.getByTestId('viewer-back').locator('img').first().waitFor({ state: 'attached' });
  assert.equal(await page.getByTestId('viewer-turn').getAttribute('aria-pressed'), 'true', 'the book stays turned when its pages are known');
  holds.images.resolve();
  await page.getByTestId('viewer-back').locator('img:not(.arriving):not([src*="thumbnail"])').waitFor();
  await page.getByTestId('image-viewer-loading').waitFor({ state: 'detached' });
  await shot(page, 'cover-loaded-back');
  await page.getByTestId('viewer-turn').click();
  await waitFor(() => front.evaluate((img, src) => img.complete && img.src !== src, small.src), 'the page in place of the thumbnail');
  const large = await front.evaluate((img) => ({ width: img.offsetWidth, height: img.offsetHeight }));
  assert.ok(Math.abs(large.width - small.width) <= 3 && Math.abs(large.height - small.height) <= 3, `no jump: ${JSON.stringify({ small, large })}`);
  await page.waitForTimeout(1000);
  await shot(page, 'cover-loaded-front');
  await page.keyboard.press('Escape');
  await page.context().close();
});

step('advertisement-page', async (state) => {
  // a scanner's page at the end of a comic, marked as an advertisement in the panel editor: the reader and the back of the 3D book
  // leave it out at once
  const page = state.page;
  const books = (await api(page, 'GET', `/api/stripwolf/v1/series/${state.harborBook.seriesId}/books?unpaged=true`)).json.content;
  const book = books.find((b) => b.id !== state.harborBook.id);
  const last = book.media.pagesCount;
  const backOf = async () => {
    await page.goto(`/book/${book.id}`);
    await page.getByTestId('cover-zoom').click();
    await page.getByTestId('viewer-turn').click();
    const back = page.getByRole('img', { name: `Back cover of ${book.metadata.title}` }).locator('img:not(.arriving)[src*="/pages/"]:not([src*="thumbnail"])');
    await back.waitFor();
    const src = await back.getAttribute('src');
    return Number(/\/pages\/(\d+)/.exec(src)[1]);
  };
  assert.equal(await backOf(), last, 'the last page is the back cover');
  await page.goto(`/book/${book.id}/panels?page=${last}`);
  const type = page.getByTestId('pe-page-type');
  const saveType = async (value) => {
    const saved = page.waitForResponse((r) => r.url().endsWith(`/pages/${last}/type`) && r.status() === 204);
    await type.selectOption(value);
    await saved;
  };
  await saveType('Advertisement');
  assert.equal(await backOf(), last - 1, 'the page before the advertisement is the back cover');
  await shot(page, 'advertisement-back-cover');
  await page.goto(`/book/${book.id}/read?page=${last - 1}`);
  await waitFor(async () => (await readerState(page)).label === `${last - 1} / ${last}`, 'the page before the advertisement');
  await page.keyboard.press('ArrowRight');
  await page.getByRole('dialog', { name: 'You finished this book.' }).waitFor();
  // turned off on the account page, the advertisement is a page like any other
  await page.goto('/account');
  await page.getByTestId('skip-ads').uncheck();
  assert.equal(await backOf(), last, 'the advertisement is the back cover when they are not skipped');
  await page.goto('/account');
  await page.getByTestId('skip-ads').check();
  await page.getByTestId('reading').scrollIntoViewIfNeeded();
  await shot(page, 'account-skip-ads');
  await page.goto(`/book/${book.id}/panels?page=${last}`);
  await saveType('');
  await api(page, 'DELETE', `/api/stripwolf/v1/books/${book.id}/read-progress`);
});

step('reader-single', async (state) => {
  const page = state.page;
  const book = state.longBooks[0];
  await page.goto(`/book/${book.id}/read`);
  await page.locator('.viewport .page-img').first().waitFor();
  await waitFor(() => imagesLoaded(page, '.viewport .page-img'), 'first page');
  let s = await readerState(page);
  assert.deepEqual(s.visible, [1]);
  const count = book.media.pagesCount;
  assert.equal(s.label, `1 / ${count}`);
  // keyboard
  await page.keyboard.press('ArrowRight');
  await waitFor(async () => (await readerState(page)).label === `2 / ${count}`, 'ArrowRight');
  await page.keyboard.press('Space');
  await waitFor(async () => (await readerState(page)).label === `3 / ${count}`, 'Space');
  await page.keyboard.press('ArrowLeft');
  await waitFor(async () => (await readerState(page)).label === `2 / ${count}`, 'ArrowLeft');
  // click zones: right third = next, left third = previous
  const box = await page.locator('.viewport').boundingBox();
  await page.mouse.click(box.x + box.width * 0.9, box.y + box.height / 2);
  await waitFor(async () => (await readerState(page)).label === `3 / ${count}`, 'click right');
  await page.mouse.click(box.x + box.width * 0.1, box.y + box.height / 2);
  await waitFor(async () => (await readerState(page)).label === `2 / ${count}`, 'click left');
  await page.keyboard.press('ArrowRight');
  await page.keyboard.press('ArrowRight');
  await page.keyboard.press('ArrowRight');
  await waitFor(async () => (await readerState(page)).label === `5 / ${count}`, 'page 5');
  await waitFor(() => imagesLoaded(page, '.viewport .page-img'), 'page 5 image');
  await shot(page, 'reader-single');
  // progress is saved (debounced) and resumed after a reload
  await waitFor(async () => {
    const b = (await api(page, 'GET', `/api/stripwolf/v1/books/${book.id}`)).json;
    return b.readProgress?.page === 5;
  }, 'progress saved', 15000);
  await page.reload();
  await page.locator('.viewport .page-img').first().waitFor();
  await waitFor(async () => (await readerState(page)).label === `5 / ${count}`, 'resumed at page 5');
});

// a server that can go away: the browser talks to it through this proxy, which refuses, hangs or answers 502 when told to
async function switchableProxy() {
  const target = new URL(base);
  const http = require('node:http');
  const proxy = { mode: 'on', sockets: new Set() };
  const listener = http.createServer(async (request, response) => {
    if (proxy.mode === 'gateway') {
      response.writeHead(502).end();
      return;
    }
    if (proxy.mode === 'hang') {
      return;
    }
    // the background downloads take their time
    if (proxy.mode === 'slow' && request.headers['x-stripwolf-refresh']) {
      await new Promise((resolve) => setTimeout(resolve, 400));
    }
    const upstream = http.request({ host: target.hostname, port: target.port, path: request.url, method: request.method, headers: request.headers }, (answer) => {
      response.writeHead(answer.statusCode, answer.headers);
      answer.pipe(response);
    });
    upstream.on('error', () => response.destroy());
    response.on('close', () => upstream.destroy());
    request.pipe(upstream);
  });
  listener.on('connection', (socket) => {
    if (proxy.mode === 'refuse') {
      socket.destroy();
      return;
    }
    proxy.sockets.add(socket);
    socket.on('close', () => proxy.sockets.delete(socket));
  });
  await new Promise((resolve) => listener.listen(0, '127.0.0.1', resolve));
  proxy.url = `http://127.0.0.1:${listener.address().port}`;
  proxy.set = (mode) => {
    proxy.mode = mode;
    for (const socket of proxy.sockets) {
      socket.destroy();
    }
  };
  proxy.close = () => {
    proxy.set('refuse');
    listener.close();
  };
  return proxy;
}

// Reading offline: the open book goes on without the server, also after a reload, and the progress reaches the server afterwards
step('reader-offline', async (state) => {
  const [book, other] = state.longBooks;
  const count = book.media.pagesCount;
  const proxy = await switchableProxy();
  const context = await state.browser.newContext({ viewport: { width: 1280, height: 800 }, baseURL: proxy.url });
  // not watched: failed requests are what this step is about; errors of the page itself still count
  const page = await context.newPage();
  page.on('pageerror', (error) => problems.push(`[offline] page error: ${error.message}`));
  const label = async () => (await readerState(page)).label;
  const open = async (id, query = '') => {
    await page.goto(`/book/${id}/read${query}`);
    await page.locator('.viewport .page-img').first().waitFor();
    await waitFor(() => imagesLoaded(page, '.viewport .page-img'), 'the page image');
  };
  const kept = (id) => page.evaluate(async (bookId) => {
    await import('/js/offline-store.js');
    return self.offlineStore.book(bookId);
  }, id);
  const whole = (id) => waitFor(async () => (await kept(id))?.complete, `all of book ${id} on this device`);
  const saved = async (id) => (await api(state.page, 'GET', `/api/stripwolf/v1/books/${id}`)).json.readProgress;
  try {
    await signIn(page, admin);
    await open(book.id, '?page=1');
    await whole(book.id);
    const answers = await page.evaluate(async () => (await (await caches.open((await caches.keys()).find((n) => n.startsWith('stripwolf-shell-')))).keys()).length);
    assert.ok(answers > 50, `only ${answers} files of the client kept`);

    // the server goes away while reading: every page is there, and so is the book after a reload
    proxy.set('refuse');
    await page.keyboard.press('End');
    await waitFor(async () => (await label()) === `${count} / ${count}`, 'the last page');
    await waitFor(() => imagesLoaded(page, '.viewport .page-img'), 'the last page image offline');
    await page.keyboard.press('ArrowRight');
    await page.getByText('The server cannot be reached to look for another book.').waitFor();
    await page.keyboard.press('Escape');
    await page.keyboard.press('ArrowLeft');
    await waitFor(async () => (await label()) === `${count - 1} / ${count}`, 'one page back');
    await page.waitForTimeout(1500); // the progress is saved a second after the page turn
    await open(book.id);
    assert.equal(await label(), `${count - 1} / ${count}`, 'goes on where the reading stopped');
    await waitFor(() => page.evaluate(() => [...document.querySelectorAll('.thumbs img')].filter((i) => i.complete && i.naturalWidth > 0).length > 3), 'previews offline');
    assert.equal(await page.locator('.thumb-stored').count(), count, 'every page marked as stored');
    await shot(page, 'reader-offline');
    assert.notEqual((await saved(book.id))?.page, count - 1);

    // leaving the reader leads to the book's page, which shows what is known of it
    await page.keyboard.press('Escape');
    await page.waitForURL(`**/book/${book.id}`);
    await page.getByRole('heading', { name: book.metadata.title }).waitFor();

    // a book that was never opened says why it does not open
    await page.goto(`/book/${other.id}/read`);
    await page.getByText('this comic is not stored on this device').waitFor();
    await shot(page, 'reader-offline-not-kept');

    // a server that does not answer, and a proxy without its server
    for (const mode of ['hang', 'gateway']) {
      proxy.set(mode);
      await page.waitForTimeout(10500); // the worker tries the server again 10 s after it was out of reach
      const started = Date.now();
      await open(book.id);
      timings[`offline open (${mode})`] = Date.now() - started;
      assert.equal(await label(), `${count - 1} / ${count}`, mode);
    }

    // back online: the progress is sent, and newer reading on another device wins over an older kept one
    proxy.set('on');
    await page.waitForTimeout(100);
    await page.goto('/');
    await waitFor(async () => (await saved(book.id))?.page === count - 1, 'the offline progress on the server', 40000);
    await api(state.page, 'PATCH', `/api/stripwolf/v1/books/${book.id}/read-progress`, { page: 2 });
    await waitFor(async () => { await open(book.id); return (await label()) === `2 / ${count}`; }, 'the progress of the other device', 40000);

    // the limit is a choice of the account; "off" removes everything, and so does signing out
    proxy.set('slow');
    await open(other.id, '?page=1');
    const marks = page.locator('.thumb-stored');
    await page.locator('.reader-bar').first().hover(); // the bars stay while the mouse is there
    await waitFor(async () => (await marks.count()) > 0, 'the first pages marked as stored', 40000);
    assert.ok((await marks.count()) < other.media.pagesCount, 'only the stored pages are marked');
    await shot(page, 'reader-storing');
    await whole(other.id);
    await waitFor(async () => (await marks.count()) === other.media.pagesCount, 'the marks following the download');
    proxy.set('on');
    assert.ok(await kept(book.id), 'more than one book is kept');
    await page.goto('/account');
    await page.getByTestId('offline-reading').selectOption('0');
    await waitFor(async () => !(await kept(book.id)) && !(await kept(other.id)), 'nothing kept');
    await page.getByTestId('offline-reading').selectOption('1024');
    await page.getByTestId('reading').scrollIntoViewIfNeeded();
    await shot(page, 'account-offline');
    await open(book.id, '?page=1');
    await whole(book.id);
    await page.goto('/');
    await page.getByRole('button', { name: 'Account', exact: true }).click();
    await page.getByRole('menuitem', { name: 'Sign out' }).click();
    await page.waitForURL('**/login**');
    assert.equal(await kept(book.id), undefined);
    assert.deepEqual(await page.evaluate(async () => (await (await caches.open('stripwolf-books')).keys()).map((r) => r.url)), []);
  } finally {
    proxy.close();
    await context.close();
  }
});

step('offline-downloads', async (state) => {
  const [book] = state.longBooks;
  const proxy = await switchableProxy();
  const context = await state.browser.newContext({ viewport: { width: 1280, height: 800 }, baseURL: proxy.url });
  // not watched, as in reader-offline
  const page = await context.newPage();
  page.on('pageerror', (error) => problems.push(`[downloads] page error: ${error.message}`));
  const list = () => page.evaluate(async () => JSON.parse(await (await import('/js/offline.js')).list()));
  const rows = page.getByTestId('offline-books').locator('li');
  const covers = () => page.evaluate(() => [...document.querySelectorAll('.offline-book img')].every((i) => i.complete && i.naturalWidth > 0));
  const stored = (count) => waitFor(async () => (await list()).filter((b) => b.pinned && b.complete).length === count, `${count} kept comics stored`, 60000);
  try {
    await signIn(page, admin);
    await page.goto('/downloads');
    await page.getByText('No comics on this device yet').waitFor();

    // one book from its page, and back again
    await page.goto(`/book/${book.id}`);
    await page.getByTestId('keep-offline').click();
    await stored(1);
    await page.getByText('On this device · ').waitFor();
    assert.equal(await page.getByTestId('keep-offline').count(), 0);
    await shot(page, 'book-kept-offline');
    await page.getByTestId('remove-offline').click();
    await page.getByTestId('keep-offline').waitFor();
    assert.deepEqual(await list(), []);

    // a forced reload (Ctrl+F5) leaves the page without the service worker
    await (await context.newCDPSession(page)).send('Page.reload', { ignoreCache: true });
    await page.waitForTimeout(1000);
    await page.getByTestId('keep-offline').waitFor();
    assert.equal(await page.evaluate(() => navigator.serviceWorker.controller), null, 'a page without the worker');
    await page.getByTestId('keep-offline').click();
    await stored(1);
    await page.getByTestId('remove-offline').click();
    await page.getByTestId('keep-offline').waitFor();

    // a whole series; the download goes on on other pages, after a reload, and next to opening a book
    await page.goto(`/series/${book.seriesId}`);
    await page.getByTestId('keep-offline').click();
    await page.getByTestId('keep-all').waitFor();
    await shot(page, 'series-keep-offline');
    await page.getByTestId('keep-all').click();
    await waitFor(async () => (await list()).length > 1, 'the chosen books on the list');
    const count = (await list()).length;
    await page.goto(`/book/${book.id}/read?page=2`);
    await page.locator('.viewport .page-img').first().waitFor();
    await page.goto('/downloads');
    await rows.nth(count - 1).waitFor();
    await stored(count);
    await waitFor(covers, 'the covers');
    await waitFor(async () => (await page.getByText('On this device · ').count()) === count, 'every row complete');
    await shot(page, 'downloads');

    // the opened comics' limit does not touch the chosen ones
    await page.goto('/account');
    await page.getByTestId('offline-reading').selectOption('0');
    await page.waitForTimeout(500);
    assert.equal((await list()).length, count);

    // without the server the site opens with them, and leads from one to the next
    for (const mode of ['refuse', 'gateway']) {
      proxy.set(mode);
      await page.goto('/');
      await page.getByTestId('home-offline').waitFor();
      await rows.nth(count - 1).waitFor();
      await waitFor(covers, `the covers (${mode})`);
      await shot(page, `home-${mode}`);
    }
    assert.equal(await page.locator('.toast').count(), 0, 'no pile of error messages');
    const kept = await list();
    const inOrder = kept.sort((a, b) => a.numberSort - b.numberSort);
    await page.locator(`.offline-book[data-book-id="${inOrder[0].id}"] a`).click();
    await page.locator('.viewport .page-img').first().waitFor();
    await waitFor(() => imagesLoaded(page, '.viewport .page-img'), 'a page never opened before');
    await page.keyboard.press('End');
    await waitFor(async () => (await readerState(page)).label === `${inOrder[0].pages} / ${inOrder[0].pages}`, 'the last page');
    await page.keyboard.press('ArrowRight');
    await page.getByText(inOrder[1].title).first().waitFor();
    await page.keyboard.press('ArrowRight');
    await page.waitForURL(`**/book/${inOrder[1].id}/read**`);
    await waitFor(() => imagesLoaded(page, '.viewport .page-img'), 'the next book offline');

    // the server is back: the home page shows the libraries again
    await page.goto('/');
    await page.getByTestId('home-offline').waitFor();
    proxy.set('on');
    await waitFor(async () => {
      const retry = page.getByTestId('home-offline').getByRole('button');
      if (await retry.count()) await retry.click({ timeout: 1000 }).catch(() => { });
      return (await page.locator('.shelf').count()) > 0;
    }, 'the shelves', 40000);

    // on a phone, and removed one by one or all at once
    await page.goto('/downloads');
    await rows.nth(count - 1).waitFor();
    await page.setViewportSize({ width: 390, height: 844 });
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), 'no sideways scrolling');
    await shot(page, 'downloads');
    await rows.first().getByRole('button', { name: /^Remove / }).click();
    await waitFor(async () => (await rows.count()) === count - 1, 'one less');
    await page.getByTestId('remove-all-offline').click();
    await page.getByRole('dialog').getByRole('button', { name: 'Remove', exact: true }).click();
    await page.getByText('No comics on this device yet').waitFor();
    const left = await page.evaluate(async () => (await (await caches.open('stripwolf-books')).keys()).map((r) => new URL(r.url).pathname));
    assert.deepEqual(left.sort(), ['/api/stripwolf/v1/libraries', '/api/stripwolf/v1/users/me']);
  } finally {
    proxy.close();
    await context.close();
  }
});

step('reader-shortcuts', async (state) => {
  // the help lists every key with what it does next to it, inside the panel, in every language and on every screen
  const book = state.longBooks[0];
  const assertHelpFits = async (page, what) => {
    const help = page.locator('.reader-help');
    await help.waitFor();
    const r = await help.evaluate((panel) => {
      const box = panel.getBoundingClientRect();
      const texts = [...panel.querySelectorAll('dt, dd')];
      return {
        sideways: panel.scrollWidth - panel.clientWidth,
        rows: panel.querySelectorAll('dt').length,
        outside: texts.filter((e) => {
          const b = e.getBoundingClientRect();
          return b.left < box.left || b.right > box.right || e.scrollWidth > e.clientWidth;
        }).map((e) => e.textContent),
        narrow: texts.filter((e) => e.tagName === 'DD' && e.clientWidth < box.width / 3).map((e) => e.textContent),
      };
    });
    assert.ok(r.rows >= 17, `${what}: ${r.rows} shortcuts`);
    assert.ok(r.sideways <= 0, `${what}: the help scrolls sideways by ${r.sideways} px`);
    assert.deepEqual(r.outside, [], `${what}: texts outside the panel`);
    assert.deepEqual(r.narrow, [], `${what}: explanations without room`);
  };
  for (const locale of ['en-US', 'de-DE', 'nl-NL']) {
    const other = await newPage(state.browser, `shortcuts-${locale}`, { width: 820, height: 1180 }, { locale });
    await signIn(other, admin);
    await other.goto(`/book/${book.id}/read?page=1`);
    await waitFor(async () => (await readerState(other)).label?.startsWith('1 / '), `${locale} reader`);
    await other.keyboard.press('?');
    for (const size of [{ width: 820, height: 1180 }, { width: 1280, height: 800 }, { width: 390, height: 844 }, { width: 320, height: 568 }]) {
      await other.setViewportSize(size);
      await assertHelpFits(other, `${locale} ${size.width}x${size.height}`);
      await shot(other, `reader-shortcuts-${locale.slice(0, 2)}`);
    }
    await other.context().close();
  }

  // and the keys do what it says (arrows, Space, + - 0, B and P are pressed in the other reader steps)
  const page = state.page;
  const count = book.media.pagesCount;
  const at = (n, what) => waitFor(async () => (await readerState(page)).label === `${n} / ${count}`, what);
  const appears = (selector, what) => waitFor(async () => (await page.locator(selector).count()) === 1, what);
  const gone = (selector, what) => waitFor(async () => (await page.locator(selector).count()) === 0, what);
  await page.goto(`/book/${book.id}/read?page=1`);
  await at(1, 'page 1');
  await page.keyboard.press('PageDown');
  await at(2, 'PageDown');
  await page.keyboard.press('PageUp');
  await at(1, 'PageUp');
  await page.keyboard.press('End');
  await at(count, 'End');
  await page.keyboard.press('Shift+Space');
  await at(count - 1, 'Shift+Space');
  await page.keyboard.press('Home');
  await at(1, 'Home');
  await page.keyboard.press('h');
  await appears('.reader-help', 'H opens the help');
  await page.keyboard.press('Escape');
  await gone('.reader-help', 'Esc closes the help');
  await page.keyboard.press('g');
  await page.getByRole('dialog', { name: 'Go to page' }).waitFor();
  await page.keyboard.press('Escape');
  await gone('.reader-panel', 'Esc closes "Go to page"');
  const hidden = await page.locator('.reader.chrome-hidden').count();
  await page.keyboard.press('m');
  await waitFor(async () => (await page.locator('.reader.chrome-hidden').count()) !== hidden, 'M shows or hides the toolbar');
  for (const fit of ['fit-width', 'fit-height', 'fit-original', 'fit-screen']) {
    await page.keyboard.press('w');
    await appears(`.reader.${fit}`, `W changes to ${fit}`);
  }
  await page.keyboard.press('c');
  await appears('.reader.continuous', 'C scrolls continuously');
  await page.keyboard.press('c');
  await appears('.reader.paged', 'C again shows pages');
  await page.keyboard.press('Home');
  await at(1, 'page 1 again');
  await page.keyboard.press('ArrowRight');
  await at(2, 'ArrowRight');
  await page.keyboard.press('d');
  await waitFor(async () => (await readerState(page)).visible.length === 2, 'D shows two pages');
  await page.keyboard.press('d');
  await waitFor(async () => (await readerState(page)).visible.length === 1, 'D again shows one page');
  await page.keyboard.press('Home');
  await at(1, 'page 1 before R');
  await page.keyboard.press('r');
  await page.keyboard.press('ArrowLeft');
  await at(2, 'R turns the arrows around');
  await page.keyboard.press('r');
  await page.keyboard.press('r');
  await page.keyboard.press('ArrowLeft');
  await at(1, 'R twice more reads left to right again');
  await page.keyboard.press('f');
  await waitFor(() => page.evaluate(() => document.fullscreenElement !== null), 'F shows it full screen');
  await page.keyboard.press('f');
  await waitFor(() => page.evaluate(() => document.fullscreenElement === null), 'F again leaves full screen');
  await page.keyboard.press('Escape');
  await page.waitForURL((url) => !url.pathname.endsWith('/read'));
  await api(page, 'DELETE', `/api/stripwolf/v1/books/${book.id}/read-progress`);
});

// Full screen may not even end for a moment: the browser only gives it back after another key or tap
async function enterFullscreen(page) {
  await page.locator('.reader[data-keys="on"]').waitFor();
  await page.keyboard.press('f');
  await waitFor(() => page.evaluate(() => document.fullscreenElement !== null), 'full screen');
  await page.evaluate(() => {
    window.fullscreenEnds = 0;
    document.addEventListener('fullscreenchange', () => { if (!document.fullscreenElement) window.fullscreenEnds++; });
  });
}

async function assertStillFullscreen(page, when) {
  assert.deepEqual(await page.evaluate(() => [document.fullscreenElement !== null, window.fullscreenEnds]), [true, 0], `full screen ${when}`);
}

// Pan and zoom in the paged modes: Ctrl+wheel, the wheel and dragging while zoomed, double click, keys; on a phone a pinch,
// one-finger panning and a swipe at the page's edge (touches sent with the DevTools protocol: Playwright has no multi-touch)
async function zoomState(page) {
  return page.evaluate(() => {
    const spread = document.querySelector('.viewport .spread');
    const m = /translate\(([-\d.e]+)px, ([-\d.e]+)px\) scale\(([\d.e]+)\)/.exec(spread?.style.transform || '');
    return {
      zoomed: document.querySelector('.reader[data-zoom]') !== null,
      x: m ? Number(m[1]) : 0, y: m ? Number(m[2]) : 0, s: m ? Number(m[3]) : 1,
      badge: document.querySelector('[data-testid="zoom-badge"] span')?.textContent?.trim() ?? null,
      label: document.querySelector('.page-no')?.textContent?.trim(),
    };
  });
}

step('reader-zoom', async (state) => {
  const page = state.page;
  const book = state.longBooks[0];
  const count = book.media.pagesCount;
  await page.goto(`/book/${book.id}/read?page=2`);
  await waitFor(async () => (await readerState(page)).label === `2 / ${count}`, 'reader on page 2');
  await waitFor(() => imagesLoaded(page, '.viewport .page-img'), 'page 2 image');
  const box = await page.locator('.viewport').boundingBox();
  const cx = box.x + box.width / 2, cy = box.y + box.height / 2;
  // Ctrl+wheel zooms at the pointer
  await page.mouse.move(cx + 100, cy - 100);
  await page.keyboard.down('Control');
  for (let i = 0; i < 3; i++) await page.mouse.wheel(0, -100);
  await page.keyboard.up('Control');
  await waitFor(async () => (await zoomState(page)).badge === '283 %', 'Ctrl+wheel zoom badge');
  let z = await zoomState(page);
  assert.ok(z.zoomed && z.s > 2.8, 'zoomed by Ctrl+wheel: ' + JSON.stringify(z));
  // the wheel pans instead of turning the page
  await page.mouse.wheel(0, 300);
  await page.waitForTimeout(500);
  let z2 = await zoomState(page);
  assert.equal(z2.label, `2 / ${count}`, 'the wheel did not turn the zoomed page');
  assert.ok(z2.y < z.y - 100, 'the wheel moved the page up: ' + JSON.stringify([z, z2]));
  // dragging moves it; the click that ends the drag is no tap
  await page.mouse.move(cx, cy);
  await page.mouse.down();
  await page.mouse.move(cx + 120, cy + 80, { steps: 6 });
  await page.mouse.up();
  await page.waitForTimeout(500);
  const z3 = await zoomState(page);
  assert.ok(Math.abs(z3.x - z2.x - 120) < 2 && Math.abs(z3.y - z2.y - 80) < 2, 'dragged: ' + JSON.stringify([z2, z3]));
  assert.equal(z3.label, `2 / ${count}`, 'the drag did not turn the page');
  await shot(page, 'reader-zoom');
  // the badge brings back the whole page
  await page.getByTestId('zoom-badge').click();
  await waitFor(async () => !(await zoomState(page)).zoomed, 'badge resets the zoom');
  assert.equal(await page.getByTestId('zoom-badge').count(), 0);
  // a single click in the right third still turns the page (after the double-click wait)
  await page.mouse.click(box.x + box.width * 0.9, cy);
  await waitFor(async () => (await readerState(page)).label === `3 / ${count}`, 'click right after zooming');
  await waitFor(() => imagesLoaded(page, '.viewport .page-img'), 'page 3 image');
  // a double click zooms in there, another one zooms out
  await page.mouse.dblclick(box.x + box.width * 0.2, cy);
  await waitFor(async () => (await zoomState(page)).badge === '250 %', 'double click zooms in');
  await page.waitForTimeout(400);
  assert.equal((await zoomState(page)).label, `3 / ${count}`, 'the double click turned no page');
  await page.mouse.dblclick(cx, cy);
  await waitFor(async () => !(await zoomState(page)).zoomed, 'double click zooms out');
  await page.waitForTimeout(400);
  assert.equal((await zoomState(page)).label, `3 / ${count}`, 'the second double click turned no page');
  // keys: + zooms, Space moves down through the page and then turns it, the new page is not zoomed
  await page.keyboard.press('+');
  await page.keyboard.press('+');
  await waitFor(async () => (await zoomState(page)).badge === '156 %', '+ twice');
  for (let i = 0; i < 6 && (await zoomState(page)).label === `3 / ${count}`; i++) {
    await page.keyboard.press('Space');
    await page.waitForTimeout(300);
  }
  await waitFor(async () => (await readerState(page)).label === `4 / ${count}`, 'Space turned the page at its end');
  await waitFor(async () => !(await zoomState(page)).zoomed, 'the next page is not zoomed');
  await page.keyboard.press('+');
  await waitFor(async () => (await zoomState(page)).zoomed, '+ again');
  await page.keyboard.press('0');
  await waitFor(async () => !(await zoomState(page)).zoomed, '0 resets');
  await page.keyboard.press('ArrowRight');
  await waitFor(async () => (await readerState(page)).label === `5 / ${count}`, 'ArrowRight still turns the page');

  // a phone: pinch, pan with one finger, double tap, swipe at the edge
  const phone = await newPage(state.browser, 'mobile-zoom', { width: 390, height: 844 }, { hasTouch: true, isMobile: true, deviceScaleFactor: 2 });
  await signIn(phone, admin);
  await phone.goto(`/book/${book.id}/read?page=2`);
  await waitFor(async () => (await readerState(phone)).label === `2 / ${count}`, 'phone reader');
  await waitFor(() => imagesLoaded(phone, '.viewport .page-img'), 'phone page image');
  const cdp = await phone.context().newCDPSession(phone);
  const touch = (type, points) => cdp.send('Input.dispatchTouchEvent', { type, touchPoints: points.map(([x, y], id) => ({ x, y, id })) });
  // pinch out around the middle of the screen
  await touch('touchStart', [[170, 420], [220, 420]]);
  for (let i = 1; i <= 8; i++) {
    await touch('touchMove', [[170 - i * 6, 420], [220 + i * 6, 420]]);
  }
  await touch('touchEnd', []);
  await waitFor(async () => (await zoomState(phone)).zoomed, 'pinch zooms');
  const p1 = await zoomState(phone);
  assert.ok(p1.s > 2.5 && p1.s < 3.5, 'pinch scale: ' + JSON.stringify(p1));
  await waitFor(async () => (await zoomState(phone)).badge !== null, 'phone zoom badge');
  // one finger pans (no page turn: the page's left edge is off screen)
  await touch('touchStart', [[200, 500]]);
  for (let i = 1; i <= 5; i++) await touch('touchMove', [[200 + i * 20, 500 - i * 20]]);
  await touch('touchEnd', []);
  await phone.waitForTimeout(400);
  const p2 = await zoomState(phone);
  assert.ok(p2.x > p1.x + 50 && p2.y < p1.y - 50, 'one finger pans: ' + JSON.stringify([p1, p2]));
  assert.equal(p2.label, `2 / ${count}`, 'panning turned no page');
  await shot(phone, 'reader-zoom-phone');
  // keep swiping right until the left edge is on screen: the swipe that starts there goes back a page
  for (let i = 0; i < 6 && (await zoomState(phone)).label === `2 / ${count}`; i++) {
    await touch('touchStart', [[60, 400]]);
    for (let j = 1; j <= 5; j++) await touch('touchMove', [[60 + j * 50, 400]]);
    await touch('touchEnd', []);
    await phone.waitForTimeout(300);
  }
  await waitFor(async () => (await readerState(phone)).label === `1 / ${count}`, 'a swipe at the edge turned the page');
  await waitFor(async () => !(await zoomState(phone)).zoomed, 'page 1 is not zoomed');
  // a double tap zooms in, a pinch back in returns to the whole page
  await phone.touchscreen.tap(195, 420);
  await phone.waitForTimeout(80);
  await phone.touchscreen.tap(195, 420);
  await waitFor(async () => (await zoomState(phone)).badge === '250 %', 'double tap zooms in');
  assert.equal((await zoomState(phone)).label, `1 / ${count}`, 'the double tap turned no page');
  await touch('touchStart', [[60, 420], [330, 420]]);
  for (let i = 1; i <= 8; i++) await touch('touchMove', [[60 + i * 16, 420], [330 - i * 16, 420]]);
  await touch('touchEnd', []);
  await waitFor(async () => !(await zoomState(phone)).zoomed, 'pinch in to the whole page');
  // not zoomed, a swipe turns the page as before
  await touch('touchStart', [[300, 400]]);
  for (let j = 1; j <= 5; j++) await touch('touchMove', [[300 - j * 40, 400]]);
  await touch('touchEnd', []);
  await waitFor(async () => (await readerState(phone)).label === `2 / ${count}`, 'swipe left without zoom');
  // a finger moving over the previews scrolls them and leaves the page alone, also while the page is zoomed
  const thumbs = phone.locator('.thumbs');
  if (!(await thumbs.isVisible())) await phone.touchscreen.tap(195, 420);
  await thumbs.waitFor();
  const swipeThumbs = async (what) => {
    await (await thumbs.elementHandle()).waitForElementState('stable'); // the bar slides in
    const strip = await thumbs.boundingBox();
    const y = strip.y + strip.height / 2;
    const before = { left: await thumbs.evaluate((el) => (el.scrollLeft = 0)), zoom: await zoomState(phone) };
    await touch('touchStart', [[340, y]]);
    for (let j = 1; j <= 10; j++) await touch('touchMove', [[340 - j * 25, y]]);
    await touch('touchEnd', []);
    await phone.waitForTimeout(500);
    const after = await zoomState(phone);
    assert.ok(await thumbs.evaluate((el) => el.scrollLeft) > before.left + 50, `${what}: the previews scrolled`);
    assert.deepEqual(after, before.zoom, `${what}: the page did not turn or move`);
  };
  await swipeThumbs('whole page');
  await phone.touchscreen.tap(195, 420);
  await phone.waitForTimeout(80);
  await phone.touchscreen.tap(195, 420);
  await waitFor(async () => (await zoomState(phone)).badge === '250 %', 'double tap zooms in again');
  await swipeThumbs('zoomed page');
  await cdp.detach();
  await phone.context().close();
});

// Covers and pages are versioned (?v= thumbnailId, ?v= page version) and immutable: navigating away and back fetches none of
// them again, not even as a revalidation (304), and a book or series without a cover asks for none. Counted with the DevTools
// protocol (Playwright's routing would disable the cache); images loaded lazily for the first time on the way back do not count.
async function networkImageCounter(page) {
  const cdp = await page.context().newCDPSession(page);
  await cdp.send('Network.enable');
  const urls = new Map();
  const cached = new Set();
  const network = [];
  const loaded = new Set(); // images that reached the browser before: only those may not come from the network again
  cdp.on('Network.requestWillBeSent', (e) => urls.set(e.requestId, e.request.url));
  cdp.on('Network.requestServedFromCache', (e) => cached.add(e.requestId));
  cdp.on('Network.responseReceived', (e) => {
    const url = urls.get(e.requestId) || e.response.url;
    if (!/\/thumbnail|\/pages\/\d+/.test(url) || cached.has(e.requestId) || e.response.fromDiskCache || e.response.fromMemoryCache) {
      return;
    }
    const path = new URL(url).pathname + new URL(url).search;
    if (loaded.has(path)) {
      network.push(`${e.response.status} ${path}`);
    }
    loaded.add(path);
  });
  return { network, reset: () => network.splice(0), detach: () => cdp.detach() };
}

step('cover-caching', async (state) => {
  const page = state.page;
  const counter = await networkImageCounter(page);
  try {
    const libraryLink = page.locator(`a.nav-item[href="libraries/${state.libraryId}"]`);
    const homeLink = page.locator('a.nav-item[href=""]');
    await page.goto(`/libraries/${state.libraryId}`);
    await waitFor(async () => (await page.locator('.grid .card').count()) === 6, 'library grid');
    await waitFor(() => imagesLoaded(page, '.grid .cover img'), 'grid covers');
    const versioned = await page.locator('.grid .cover img').evaluateAll((imgs) => imgs.map((img) => img.getAttribute('src')));
    assert.ok(versioned.some((src) => /\/thumbnail\?v=[0-9A-Z]{13}$/.test(src)), 'versioned covers: ' + versioned.join(' '));
    await homeLink.click();
    await page.getByRole('heading', { name: 'Recently added series' }).waitFor();
    await waitFor(() => imagesLoaded(page, '.shelf .cover img'), 'shelf covers');
    // the first visit loaded what it showed; from now on nothing that was shown before may be fetched again
    await page.waitForTimeout(300);
    counter.reset();
    await libraryLink.click();
    await waitFor(async () => (await page.locator('.grid .card').count()) === 6, 'library grid again');
    await waitFor(() => imagesLoaded(page, '.grid .cover img'), 'grid covers again');
    await homeLink.click();
    await page.getByRole('heading', { name: 'Recently added series' }).waitFor();
    await waitFor(() => imagesLoaded(page, '.shelf .cover img'), 'shelf covers again');
    await libraryLink.click();
    await waitFor(() => imagesLoaded(page, '.grid .cover img'), 'grid covers a third time');
    await page.waitForTimeout(300);
    assert.deepEqual(counter.network, [], 'covers fetched again after navigating back');

    // reader pages: open a book, leave, come back to the same page
    const book = state.longBooks[1];
    await page.goto(`/book/${book.id}/read?page=1`);
    await waitFor(() => imagesLoaded(page, '.viewport .page-img'), 'reader page');
    await page.waitForTimeout(500);
    counter.reset();
    await page.goto(`/book/${book.id}`);
    await page.locator('h1').first().waitFor();
    await page.goto(`/book/${book.id}/read?page=1`);
    await waitFor(() => imagesLoaded(page, '.viewport .page-img'), 'reader page again');
    await page.waitForTimeout(300);
    assert.deepEqual(counter.network.filter((r) => /\/pages\/1(\?|$)/.test(r.split(' ')[1])), [], 'page 1 fetched again');
  } finally {
    await counter.detach();
  }
});

step('reader-white-borders', async (state) => {
  // hiding the empty light border around a page: the rules (borders.js, the same cases as the app's tests) and what the reader shows
  // a browser of its own without the service worker, which would load the pages past the ones this step puts in their place
  const page = await newPage(state.browser, 'desktop-borders', undefined, { serviceWorkers: 'block' });
  await signIn(page, admin);
  const book = state.longBooks[0];
  const count = book.media.pagesCount;
  const found = await page.evaluate(async () => {
    const { findBorders } = await import('/js/borders.js');
    const width = 200, height = 300;
    const sheet = (paper, left, top, right, bottom, drawing = 60) => {
      const s = new Uint8Array(width * height).fill(paper);
      for (let y = top; y < bottom; y++) s.fill(drawing, y * width + left, y * width + right);
      return s;
    };
    const find = (s) => { const b = findBorders(s, width, height); return [b.x, b.y, b.w, b.h].map((v) => Math.round(v * 1000) / 1000); };
    const numbered = sheet(255, 20, 30, 180, 240);
    for (let y = 270; y < 276; y++) numbered.fill(0, y * width + 96, y * width + 104);
    numbered[5 * width + 5] = 0;
    return {
      white: find(sheet(255, 20, 30, 170, 270)), yellow: find(sheet(215, 20, 30, 170, 270)), dark: find(sheet(20, 20, 30, 180, 270, 200)),
      empty: find(sheet(255, 0, 0, 0, 0)), toTheEdge: find(sheet(255, 0, 30, 180, 300)), small: find(sheet(255, 90, 140, 110, 160)), numbered: find(numbered),
    };
  });
  assert.deepEqual(found, {
    white: [0.095, 0.095, 0.76, 0.81], yellow: [0.095, 0.095, 0.76, 0.81], dark: [0, 0, 1, 1],
    empty: [0, 0, 1, 1], toTheEdge: [0, 0.095, 0.905, 0.905], small: [0.2, 0.2, 0.6, 0.6], numbered: [0.095, 0.095, 0.81, 0.83],
  });

  // scans of 1000 x 1500: page 2 with a border of 100 on the left, 50 on the right and 150 above and below, page 3 without one,
  // page 4 with wide borders at the sides only
  const drawings = { 2: [100, 150, 850, 1200], 3: [0, 0, 1000, 1500], 4: [150, 0, 700, 1500] };
  const scans = {};
  for (const [n, drawing] of Object.entries(drawings)) {
    const url = await page.evaluate(([n, [x, y, w, h]]) => {
      const canvas = document.createElement('canvas');
      canvas.width = 1000;
      canvas.height = 1500;
      const c = canvas.getContext('2d');
      c.fillStyle = '#fbfaf5';
      c.fillRect(0, 0, 1000, 1500);
      c.fillStyle = `hsl(${n * 80} 60% 40%)`;
      c.fillRect(x, y, w, h);
      c.fillStyle = '#fff';
      c.font = '400px sans-serif';
      c.fillText(n, x + w / 2 - 110, y + h / 2 + 140);
      return canvas.toDataURL('image/png');
    }, [n, drawing]);
    scans[n] = Buffer.from(url.split(',')[1], 'base64');
  }
  const pages = new RegExp(`/books/${book.id}/pages/[234]\\?`);
  const serve = (target) => target.route(pages, (route) => route.fulfill({ contentType: 'image/png', body: scans[/pages\/(\d)/.exec(route.request().url())[1]] }));
  // the shown part of each page and the whole image behind it, on the screen
  const shown = (target) => target.evaluate(() => [...document.querySelectorAll('.spread .page')].map((p) => {
    const box = (e) => { const r = e.getBoundingClientRect(); return { x: r.x, y: r.y, w: r.width, h: r.height }; };
    const img = p.querySelector('.page-img');
    const cropped = p.classList.contains('cropped');
    return { n: Number(p.dataset.page), cropped, part: box(cropped ? p.querySelector('.page-view') : img), img: box(img) };
  }));
  const near = (actual, expected, what, slack = 1.5) => assert.ok(Math.abs(actual - expected) <= slack, `${what}: ${actual}, expected ${expected}`);
  const open = async (target, n) => {
    await target.goto(`/book/${book.id}/read?page=${n}`);
    await waitFor(async () => (await readerState(target)).visible.includes(n), `page ${n}`);
    await waitFor(() => imagesLoaded(target, '.viewport .page-img'), `page ${n} image`);
  };
  // page 2 shows 0.095 to 0.955 of its width and 0.095 to 0.905 of its height
  const assertPage2 = ({ part, img }, what) => {
    near(img.w / img.h, 1000 / 1500, `${what}: not distorted`, 0.005);
    near((part.x - img.x) / img.w, 0.095, `${what}: left`, 0.004);
    near((part.x + part.w - img.x) / img.w, 0.955, `${what}: right`, 0.004);
    near((part.y - img.y) / img.h, 0.095, `${what}: top`, 0.004);
    near((part.y + part.h - img.y) / img.h, 0.905, `${what}: bottom`, 0.004);
  };

  await serve(page);
  await open(page, 2);
  const before = (await shown(page))[0];
  assert.equal(before.cropped, false, 'off by default');
  near(before.part.h, 800, 'the whole page fills the height');
  await shot(page, 'reader-white-borders-off');
  await page.getByRole('button', { name: 'Settings' }).click();
  await page.getByTestId('hide-borders').check();
  await waitFor(async () => (await shown(page))[0].cropped, 'the borders go');
  await shot(page, 'reader-white-borders-setting');
  await page.keyboard.press('Escape');
  let [two] = await shown(page);
  assertPage2(two, 'fit screen');
  near(two.part.h, 800, 'the part inside the borders fills the height');
  near(two.part.x + two.part.w / 2, 640, 'in the middle');
  // zooming and the page's edges use the shown part
  await page.keyboard.press('+');
  await waitFor(async () => (await zoomState(page)).zoomed, '+ zooms');
  await waitFor(async () => Math.abs((await shown(page))[0].part.h - 1000) < 2, 'zoomed after the animation');
  await page.keyboard.press('0');
  await waitFor(async () => !(await zoomState(page)).zoomed, '0 resets');
  for (const [fit, check] of [
    ['fit-width', (p) => near(p.part.w, 1280, 'fit width', 20)],
    ['fit-height', (p) => near(p.part.h, 800, 'fit height')],
    ['fit-original', (p) => near(p.part.w, 860, 'original size', 4)],
  ]) {
    await page.keyboard.press('w');
    await page.locator(`.reader.${fit}`).waitFor();
    [two] = await shown(page);
    assertPage2(two, fit);
    check(two);
  }
  await page.keyboard.press('w');
  await page.locator('.reader.fit-screen').waitFor();
  // a page without a border is shown as before; turning back keeps the crop; a reload remembers it
  await page.keyboard.press('ArrowRight');
  await waitFor(async () => (await readerState(page)).visible.join() === '3' && await imagesLoaded(page, '.viewport .page-img'), 'page 3');
  assert.equal((await shown(page))[0].cropped, false, 'page 3 has no border');
  await page.keyboard.press('ArrowLeft');
  await waitFor(async () => (await readerState(page)).visible.join() === '2' && await imagesLoaded(page, '.viewport .page-img'), 'page 2 again');
  assertPage2((await shown(page))[0], 'turned back');
  await open(page, 4);
  await waitFor(async () => (await shown(page))[0].cropped, 'remembered');
  // two pages side by side: equally high, next to each other, no wider than the screen, whatever each of them loses
  await page.keyboard.press('d');
  await waitFor(async () => (await readerState(page)).visible.length === 2, 'two pages');
  for (const size of [{ width: 1280, height: 800 }, { width: 700, height: 900 }]) {
    await page.setViewportSize(size);
    await open(page, 2);
    const [left, right] = await shown(page);
    assert.deepEqual([left.n, right.n, left.cropped, right.cropped], [2, 3, true, true]);
    assertPage2(left, `two pages at ${size.width}`);
    near(left.part.h, right.part.h, 'equally high');
    near(left.part.x + left.part.w, right.part.x, 'next to each other');
    near(Math.max(left.part.h / size.height, (left.part.w + right.part.w) / size.width), 1, 'as large as fits', 0.01);
    await shot(page, 'reader-white-borders-double');
  }
  for (const fit of ['fit-width', 'fit-height', 'fit-original', 'fit-screen']) {
    await page.keyboard.press('w');
    await page.locator(`.reader.${fit}`).waitFor();
    const [left, right] = await shown(page);
    assertPage2(left, `two pages, ${fit}`);
    if (fit !== 'fit-original') near(left.part.h, right.part.h, `${fit}: equally high`);
  }
  await page.setViewportSize({ width: 1280, height: 800 });
  // one page again: page 2 stays on the screen and gets all the room; T brings the borders back; continuous scroll never hides them
  await page.keyboard.press('d');
  await waitFor(async () => (await readerState(page)).visible.length === 1, 'one page');
  near((await shown(page))[0].part.h, 800, 'alone again');
  await page.keyboard.press('t');
  await waitFor(async () => !(await shown(page))[0].cropped, 'T shows the borders');
  assert.deepEqual((await shown(page))[0].img, before.img, 'as before');
  await page.keyboard.press('t');
  await waitFor(async () => (await shown(page))[0].cropped, 'T hides them again');
  await page.keyboard.press('c');
  await page.locator('.reader.continuous').waitFor();
  assert.equal(await page.locator('.page.cropped').count(), 0, 'continuous scroll shows whole pages');
  await page.keyboard.press('c');
  await page.locator('.reader.paged').waitFor();
  await waitFor(async () => (await shown(page))[0]?.cropped, 'paged again');
  await page.keyboard.press('t');
  await waitFor(async () => !(await shown(page))[0].cropped, 'off');
  await page.context().close();

  const phone = await newPage(state.browser, 'mobile-borders', { width: 390, height: 844 }, { serviceWorkers: 'block', hasTouch: true, isMobile: true, deviceScaleFactor: 2 });
  await signIn(phone, admin);
  await serve(phone);
  await open(phone, 2);
  await shot(phone, 'reader-white-borders-off');
  await phone.keyboard.press('t');
  await waitFor(async () => (await shown(phone))[0].cropped, 'phone: the borders go');
  [two] = await shown(phone);
  assertPage2(two, 'phone');
  near(two.part.w, 390, 'phone: the part inside the borders fills the width');
  await shot(phone, 'reader-white-borders-on');
  await assertNoOverflow(phone, 'reader without white borders');
  await phone.context().close();
  await api(state.page, 'DELETE', `/api/stripwolf/v1/books/${book.id}/read-progress`);
});

step('reader-double-and-end', async (state) => {
  const page = state.page;
  const kites = await seriesByTitle(page, 'Paper Kites');
  const books = await booksOf(page, kites.id);
  state.kitesBooks = books;
  const book = books[0];
  await page.goto(`/book/${book.id}/read?page=1`);
  await page.locator('.viewport .page-img').first().waitFor();
  await page.keyboard.press('d');
  await waitFor(async () => (await page.locator('.spread.two').count()) === 1 || (await readerState(page)).visible.length === 1, 'double mode');
  // cover alone, then pairs; page 5 is a landscape spread and stands alone
  await page.keyboard.press('ArrowRight');
  await waitFor(async () => JSON.stringify((await readerState(page)).visible) === '[2,3]', 'pages 2-3');
  await waitFor(() => imagesLoaded(page, '.viewport .page-img'), 'double images');
  await shot(page, 'reader-double');
  await page.keyboard.press('ArrowRight');
  await waitFor(async () => JSON.stringify((await readerState(page)).visible) === '[4]', 'page 4 alone before the spread');
  await page.keyboard.press('ArrowRight');
  await waitFor(async () => JSON.stringify((await readerState(page)).visible) === '[5]', 'wide page 5 alone');
  // End jumps to the last spread; one more page turn shows the end-of-book card with the next book
  await page.keyboard.press('End');
  await page.keyboard.press('ArrowRight');
  await page.getByRole('dialog').getByText('You finished this book.').waitFor();
  await page.getByRole('dialog').getByText(books[1].metadata.title).waitFor();
  // Close leaves the reader for the book's details
  await page.getByRole('dialog').getByRole('link', { name: 'Close' }).click();
  await page.waitForURL((url) => url.pathname.endsWith(`/book/${book.id}`));
  await page.goto(`/book/${book.id}/read?page=1`);
  await page.locator('.viewport .page-img').first().waitFor();
  await enterFullscreen(page);
  await page.keyboard.press('End');
  await page.keyboard.press('ArrowRight');
  await page.getByRole('dialog').getByText(books[1].metadata.title).waitFor();
  await page.getByRole('button', { name: 'Read next' }).click();
  await page.waitForURL(`**/book/${books[1].id}/read**`);
  await page.locator('.viewport .page-img').first().waitFor();
  await assertStillFullscreen(page, 'in the next book');
  // the finished book is complete
  await waitFor(async () => (await api(page, 'GET', `/api/stripwolf/v1/books/${book.id}`)).json.readProgress?.completed === true, 'book completed', 15000);
  await page.keyboard.press('d'); // back to single for later steps
});

step('reader-rtl-and-continuous', async (state) => {
  const page = state.page;
  const manga = await seriesByTitle(page, 'Moonlit Blade');
  assert.equal(manga.metadata.readingDirection, 'RIGHT_TO_LEFT');
  const book = (await booksOf(page, manga.id))[0];
  await page.goto(`/book/${book.id}/read?page=1`);
  await page.locator('.viewport .page-img').first().waitFor();
  // right to left: ArrowLeft goes forward, a click on the left third too
  await page.keyboard.press('ArrowLeft');
  await waitFor(async () => (await readerState(page)).label?.startsWith('2 /'), 'RTL ArrowLeft forward');
  const box = await page.locator('.viewport').boundingBox();
  await page.mouse.click(box.x + box.width * 0.1, box.y + box.height / 2);
  await waitFor(async () => (await readerState(page)).label?.startsWith('3 /'), 'RTL click left forward');
  await page.keyboard.press('ArrowRight');
  await waitFor(async () => (await readerState(page)).label?.startsWith('2 /'), 'RTL ArrowRight back');
  await shot(page, 'reader-rtl');
  // continuous: every page in one strip, scrolling updates the page number
  await page.keyboard.press('c');
  await page.locator('.strip').waitFor();
  const pages = await page.locator('.strip .page-img').count();
  assert.equal(pages, book.media.pagesCount);
  await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2);
  for (let i = 0; i < 12; i++) {
    await page.mouse.wheel(0, 1200);
    await page.waitForTimeout(100);
  }
  await waitFor(async () => {
    const label = (await readerState(page)).label || '';
    return Number(label.split('/')[0]) > 3;
  }, 'continuous scroll advances the page');
  await shot(page, 'reader-continuous');
  await page.keyboard.press('c');
});

step('search', async (state) => {
  const page = state.page;
  await page.goto('/');
  // the suggestions list under the search box
  await page.fill('#app-search', 'kites');
  await page.locator('#search-suggestions').getByText('Paper Kites').first().waitFor();
  await waitFor(() => imagesLoaded(page, '#search-suggestions img'), 'suggestion thumbnails');
  await assertCoversWhole(page, '#search-suggestions img', 'search suggestions', 1);
  await page.keyboard.press('Enter');
  await page.waitForURL('**/search?q=kites');
  await page.getByRole('heading', { name: /kites/ }).waitFor();
  // each section fills in when its own search answers: wait for the series section to have its results
  const seriesSection = page.locator('section:not([aria-busy])').filter({ has: page.getByRole('heading', { name: /^Series/ }) });
  await seriesSection.locator('.card-title').first().waitFor();
  const series = await seriesSection.locator('.card-title').allTextContents();
  assert.deepEqual(series, ['Paper Kites']);
  // books and read lists match too
  await page.goto('/search?q=crossover');
  await page.locator('section').filter({ has: page.getByRole('heading', { name: /^Read lists/ }) }).getByText('The Grand Crossover').waitFor();
  await page.goto('/search?q=nothing-matches-this');
  await page.getByText('No results.').waitFor();
});

step('book-search', async (state) => {
  const page = state.page;
  const count = async (condition) =>
    (await api(page, 'POST', '/api/stripwolf/v1/books/list?size=1', { condition: { allOf: [{ deleted: { operator: 'isFalse' } }, condition] } })).json.totalElements;
  await page.goto('/');
  await page.locator('#nav').getByRole('link', { name: 'Find books' }).click();
  await page.waitForURL('**/books/search');
  await page.getByRole('heading', { name: 'Find books' }).waitFor();
  const all = await count({ allOf: [] });
  await page.getByTestId('book-search-count').getByText(`${all} books`).waitFor();
  assert.ok(all > 1);

  // the everyday form: no technical filters; books added today (the browser's day), and none before
  assert.equal(await page.getByTestId('bs-format').count(), 0);
  assert.equal(await page.getByTestId('preset-no-isbn').count(), 0);
  await shot(page, 'book-search-basic');
  await page.getByTestId('preset-added-7').click();
  await page.waitForURL('**/books/search?added=7');
  await page.getByTestId('book-search-count').getByText(`${all} books`).waitFor();
  const today = await page.evaluate(() => { const d = new Date(); return [d.getFullYear(), d.getMonth() + 1, d.getDate()].map((n) => String(n).padStart(2, '0')).join('-'); });
  await page.getByTestId('bs-added').selectOption('');
  await page.waitForURL('**/books/search');
  await page.getByTestId('bs-addedFrom').fill(today);
  await page.getByTestId('bs-addedTo').fill(today);
  await page.getByTestId('book-search-submit').click();
  await page.waitForURL(`**/books/search?addedFrom=${today}&addedTo=${today}`);
  await page.getByTestId('book-search-count').getByText(`${all} books`).waitFor();
  await page.goto('/books/search?addedTo=2020-01-01');
  await page.getByTestId('book-search-count').getByText('0 books').waitFor();

  // "Expert filters" is remembered in this browser
  await page.goto('/books/search');
  await page.getByTestId('book-search-expert').check();
  await page.getByTestId('bs-format').waitFor();
  await page.reload();
  await page.getByTestId('bs-format').waitFor();

  // the preset "Without ISBN" goes into the address; the server's count of books without an ISBN is shown
  await page.getByTestId('preset-no-isbn').click();
  await page.waitForURL('**/books/search?isbn=no');
  const noIsbn = await count({ isbn: { operator: 'isNull' } });
  await page.getByTestId('book-search-count').getByText(noIsbn === 1 ? '1 book' : `${noIsbn} books`).waitFor();
  await shot(page, 'book-search');

  // combined filters from the form: ComicInfo yes, at least 4 pages, sorted by pages descending
  await page.getByTestId('bs-comicInfo').selectOption('yes');
  await page.waitForURL('**/books/search?isbn=no&comicInfo=yes');
  await page.getByTestId('bs-pagesMin').fill('4');
  await page.getByTestId('book-search-submit').click();
  await page.waitForURL('**/books/search?isbn=no&comicInfo=yes&pagesMin=4');
  const expected = await count({ allOf: [{ isbn: { operator: 'isNull' } }, { comicInfo: { operator: 'isTrue' } }, { pageCount: { operator: 'greaterThan', value: 4 } }] });
  await page.getByTestId('book-search-count').getByText(expected === 1 ? '1 book' : `${expected} books`).waitFor();
  await page.getByTestId('book-search-table').getByRole('button', { name: 'Pages' }).click();
  await page.waitForURL('**/books/search?isbn=no&comicInfo=yes&pagesMin=4&sort=pages');
  await page.getByTestId('book-search-table').getByRole('button', { name: 'Pages' }).click();
  await page.waitForURL('**/books/search?isbn=no&comicInfo=yes&pagesMin=4&sort=pages&dir=desc');
  await page.locator('th[aria-sort="descending"]').waitFor();
  const pages = (await page.locator('.book-search-table tbody td:nth-child(5)').allTextContents()).map(t => Number(t.replace(/^\D*/, '').split(' ')[0]));
  assert.ok(pages.length > 0 && pages.every(p => p >= 4), `pages ${pages}`);
  assert.deepEqual(pages, [...pages].sort((a, b) => b - a));

  // a shared link opens the same search; the format filter finds the CBR fixture
  await page.goto('/books/search?format=CBR');
  await page.getByTestId('book-search-count').getByText(`${await count({ fileFormat: { operator: 'is', value: 'CBR' } })} book`).waitFor();
  // a link shows its results first; the form, opened, holds the link's filters
  assert.equal(await page.getByTestId('bs-format').count(), 0);
  await page.getByTestId('book-search-filters-toggle').click();
  assert.equal(await page.getByTestId('bs-format').inputValue(), 'CBR');
  // turning the expert filters off takes them out of the search; a link with one shows them anyway
  await page.getByTestId('book-search-expert').uncheck();
  await page.waitForURL('**/books/search');
  await page.getByTestId('book-search-count').getByText(`${all} books`).waitFor();
  assert.equal(await page.getByTestId('bs-format').count(), 0);
  await page.goto('/books/search?format=CBR');
  await page.getByTestId('book-search-table').waitFor();
  assert.ok(await page.getByTestId('book-search-expert').isChecked());
  // a file-name search, case and accents ignored
  await page.goto('/books/search?file=CBZ');
  await page.getByTestId('book-search-count').getByText(`${await count({ fileName: { operator: 'endsWith', value: '.cbz' } })} books`).waitFor();
  await page.goto('/books/search?isbn=no');
  await page.getByTestId('book-search-table').waitFor();
  await shot(page, 'book-search-results');
  const mobile = await newPage(state.browser, 'mobile-book-search', { width: 390, height: 844 });
  await signIn(mobile, admin);
  await mobile.goto('/books/search?isbn=no&sort=pages&dir=desc');
  await mobile.getByTestId('book-search-table').waitFor();
  await shot(mobile, 'book-search');
  await assertNoOverflow(mobile, 'book search on a phone');
  await mobile.context().close();
});

step('compare', async (state) => {
  const page = state.page;
  const [first, second] = state.longBooks;
  const left = page.getByTestId('compare-left');
  const right = page.getByTestId('compare-right');
  const numbers = async () => [await left.getByTestId('compare-page').innerText(), await right.getByTestId('compare-page').innerText()];
  const showing = (l, r) => waitFor(async () => {
    const [a, b] = await numbers();
    return a.startsWith(l) && b.startsWith(r);
  }, `pages "${l}" and "${r}" side by side`);
  const loaded = () => waitFor(() => imagesLoaded(page, '.compare-sheet img'), 'both pages');
  const ready = () => page.locator('.compare[data-keys=on]').waitFor();
  const transforms = () => page.evaluate(() => [...document.querySelectorAll('.compare-sheet')].map((sheet) => sheet.style.transform));
  const progress = async () => (await api(page, 'GET', `/api/stripwolf/v1/books/${second.id}`)).json.readProgress;
  const before = await progress();

  // two books ticked in a list
  await page.goto(`/series/${first.seriesId}`);
  await page.getByRole('button', { name: 'Select', exact: true }).click();
  const compare = page.getByTestId('bulk-compare');
  const cards = page.locator('[data-select-id]');
  await cards.nth(0).click();
  assert.ok(await compare.isDisabled(), 'one book is not enough');
  await cards.nth(1).click();
  await compare.click();
  await page.waitForURL('**/compare/**');
  await ready();
  await loaded();
  await showing('Page 1', 'Page 1');

  // both turn together; one side alone is shifted and stays so, also after a reload
  await page.keyboard.press('ArrowRight');
  await showing('Page 2', 'Page 2');
  await right.getByTestId('compare-on-one').click();
  await showing('Page 2', 'Page 3');
  await page.getByTestId('compare-next').click();
  await showing('Page 3', 'Page 4');
  await page.reload();
  await ready();
  await showing('Page 3', 'Page 4');
  await loaded();

  // both zoom and move together
  const pane = await left.locator('.compare-pane').boundingBox();
  await page.mouse.move(pane.x + pane.width / 2, pane.y + pane.height / 2);
  await page.mouse.wheel(0, -400);
  await waitFor(async () => (await page.getByTestId('compare-zoom').innerText()) !== '100%', 'zoomed in');
  const zoomed = await transforms();
  await page.mouse.down();
  await page.mouse.move(pane.x + pane.width / 2 - 40, pane.y + pane.height / 2 - 60, { steps: 4 });
  await page.mouse.up();
  const moved = await transforms();
  assert.equal(zoomed[0], zoomed[1]);
  assert.equal(moved[0], moved[1]);
  assert.notEqual(moved[0], zoomed[0]);
  await shot(page, 'compare-zoomed');
  await page.keyboard.press('0');
  await waitFor(async () => (await page.getByTestId('compare-zoom').innerText()) === '100%', 'the whole pages');
  await shot(page, 'compare');

  await page.getByTestId('compare-swap').click();
  await showing('Page 4', 'Page 3');

  // after a reload there is no page to go back to: Escape opens the left book; nothing counts as read
  await page.keyboard.press('Escape');
  await page.waitForURL(`**/book/${second.id}`);
  assert.deepEqual(await progress(), before);

  // from the book page, with a search
  await page.goto(`/book/${first.id}`);
  await openMore(page);
  await page.getByTestId('compare-with').click();
  await page.getByTestId('compare-search').fill(second.metadata.title);
  await waitFor(async () => (await page.locator(`a[data-testid=compare-pick][href*="${second.id}"]`).count()) === 1, 'the other book');
  assert.equal(await page.locator(`a[data-testid=compare-pick][href$="/${first.id}"]`).count(), 0, 'not the book itself');
  await shot(page, 'compare-with');
  await page.locator(`a[data-testid=compare-pick][href*="${second.id}"]`).click();
  await ready();
  await loaded();
  // back leads to where the comparison was started, past its own pages
  await page.keyboard.press('ArrowRight');
  await showing('Page 2', 'Page 2');
  await page.keyboard.press('Escape');
  await page.waitForURL(`**/book/${first.id}`);

  // a phone is too small to judge a scan: nothing offers it there, held upright or sideways
  try {
    await page.goto(`/compare/${first.id}/${second.id}`);
    for (const size of [{ width: 390, height: 844 }, { width: 844, height: 390 }]) {
      await page.setViewportSize(size);
      await page.getByText('This screen is too small to compare two comics').waitFor();
      assert.equal(await left.isVisible(), false);
    }
    await page.goto(`/book/${first.id}`);
    await page.getByTestId('format').waitFor();
    await openMore(page);
    assert.equal(await page.getByTestId('compare-with').isVisible(), false);
  } finally {
    await page.setViewportSize({ width: 1280, height: 800 });
  }
});

step('collections-crud', async (state) => {
  const page = state.page;
  // the collection created from ComicInfo SeriesGroup
  await page.goto('/collections');
  await page.locator('.grid .card-title', { hasText: 'Wolf Universe' }).waitFor();
  // add a series to a new collection from the series page
  const kites = await seriesByTitle(page, 'Paper Kites');
  await page.goto(`/series/${kites.id}`);
  await openMore(page);
  await page.getByRole('menuitem', { name: 'Add to collection' }).click();
  await page.fill('#new-collection', 'E2E Favourites');
  await page.getByRole('button', { name: 'Create and add' }).click();
  await page.locator('dl.meta').getByRole('link', { name: 'E2E Favourites' }).waitFor();
  // add a second series to the existing collection
  const harbor = await seriesByTitle(page, 'Quiet Harbor');
  await page.goto(`/series/${harbor.id}`);
  await openMore(page);
  await page.getByRole('menuitem', { name: 'Add to collection' }).click();
  await page.getByRole('dialog').locator('li', { hasText: 'E2E Favourites' }).getByRole('button', { name: 'Add to collection' }).click();
  await page.locator('dl.meta').getByRole('link', { name: 'E2E Favourites' }).click();
  await page.getByRole('heading', { name: 'E2E Favourites' }).waitFor();
  await waitFor(async () => (await page.locator('.grid .card').count()) === 2, 'two series in the collection');
  await waitFor(() => imagesLoaded(page, '.grid .cover img'), 'collection covers');
  // edit: rename, order, remove one
  await page.getByRole('button', { name: 'Edit' }).click();
  await page.fill('#col-name', 'E2E Picks');
  await page.getByLabel('Manual order').check();
  await page.getByRole('button', { name: 'Remove: Quiet Harbor' }).click();
  await page.getByRole('button', { name: 'Save' }).click();
  await page.getByRole('heading', { name: 'E2E Picks' }).waitFor();
  await waitFor(async () => (await page.locator('.grid .card-title').allTextContents()).join('|') === 'Paper Kites', 'one series left');
  // the mosaic thumbnail of the collection list
  await page.goto('/collections');
  await waitFor(() => imagesLoaded(page, '.grid .cover img'), 'collection mosaics');
  await assertCoversWhole(page, '.grid .cover img', 'collections', 1);
  await shot(page, 'collections');
  // a new, empty collection from the collections page, then delete both
  await page.getByRole('button', { name: 'New collection' }).click();
  await page.fill('#nc-name', 'E2E Empty');
  await page.getByRole('dialog').getByRole('button', { name: 'Create' }).click();
  await page.getByRole('heading', { name: 'E2E Empty' }).waitFor();
  for (const name of ['E2E Empty', 'E2E Picks']) {
    await page.goto('/collections');
    await page.locator('.grid .card-title', { hasText: name }).click();
    await page.getByRole('heading', { name }).waitFor();
    await page.getByRole('button', { name: 'Edit' }).click();
    await page.getByRole('button', { name: 'Delete' }).click();
    await page.getByRole('dialog').getByRole('button', { name: 'Delete' }).click();
    await page.waitForURL((url) => url.pathname === '/collections');
  }
  const left = (await api(page, 'GET', '/api/stripwolf/v1/collections?unpaged=true')).json.content.map((c) => c.name);
  assert.deepEqual(left, ['Wolf Universe']);
});

step('readlists-crud', async (state) => {
  const page = state.page;
  await page.goto('/readlists');
  await page.locator('.grid .card-title', { hasText: 'The Grand Crossover' }).click();
  await page.getByRole('heading', { name: 'The Grand Crossover' }).waitFor();
  await waitFor(() => imagesLoaded(page, '.grid .cover img'), 'read list covers');
  // add a book to a new read list from the book page
  const book = state.kitesBooks[2];
  await page.goto(`/book/${book.id}`);
  await openMore(page);
  await page.getByRole('menuitem', { name: 'Add to read list' }).click();
  await page.fill('#new-readlist', 'E2E Tonight');
  await page.getByRole('button', { name: 'Create and add' }).click();
  await page.getByRole('link', { name: 'E2E Tonight' }).waitFor();
  // and a second book to it
  const other = state.longBooks[1];
  await page.goto(`/book/${other.id}`);
  await openMore(page);
  await page.getByRole('menuitem', { name: 'Add to read list' }).click();
  await page.getByRole('dialog').locator('li', { hasText: 'E2E Tonight' }).getByRole('button', { name: 'Add to read list' }).click();
  await page.getByRole('link', { name: 'E2E Tonight' }).click();
  await page.getByRole('heading', { name: 'E2E Tonight' }).waitFor();
  await waitFor(async () => (await page.locator('.grid .card').count()) === 2, 'two books in the read list');
  // edit: rename, add a summary, remove one book; then delete
  await page.getByRole('button', { name: 'Edit' }).click();
  await page.fill('#rl-name', 'E2E Later');
  await page.fill('#rl-summary', 'Books for later.');
  await page.getByRole('button', { name: `Remove: ${other.metadata.title}` }).click();
  await page.getByRole('button', { name: 'Save' }).click();
  await page.getByRole('heading', { name: 'E2E Later' }).waitFor();
  await waitFor(async () => (await page.locator('.grid .card').count()) === 1, 'one book left');
  await page.getByRole('button', { name: 'Edit' }).click();
  await page.getByRole('button', { name: 'Delete' }).click();
  await page.getByRole('dialog').getByRole('button', { name: 'Delete' }).click();
  await page.waitForURL((url) => url.pathname === '/readlists');
  const left = (await api(page, 'GET', '/api/stripwolf/v1/readlists?unpaged=true')).json.content.map((c) => c.name);
  assert.deepEqual(left, ['The Grand Crossover']);
});

step('metadata-edit', async (state) => {
  const page = state.page;
  const harbor = await seriesByTitle(page, 'Quiet Harbor');
  await page.goto(`/series/${harbor.id}`);
  await page.getByRole('button', { name: 'Edit metadata' }).click();
  await page.fill('#se-publisher', 'Harbor House');
  await page.selectOption('#se-status', 'ENDED');
  // genres as pills: the genres in use on other series are offered, the series' own "drama" is not offered again
  const dialog = page.getByRole('dialog');
  const genres = page.locator('#se-genres');
  await genres.click();
  const options = page.getByRole('listbox', { name: 'Genres' });
  await options.getByRole('option', { name: 'science fiction' }).waitFor();
  assert.equal(await options.getByRole('option', { name: 'drama', exact: true }).count(), 0);
  await dialog.getByRole('listitem').filter({ hasText: 'drama' }).getByRole('button', { name: 'Remove drama' }).waitFor();
  // typing narrows the list; Enter picks the first match instead of saving the form
  await genres.pressSequentially('adv');
  await options.getByRole('option', { name: 'adventure' }).waitFor();
  await shot(page, 'series-edit-genre-picker');
  await genres.press('Enter');
  await dialog.getByRole('button', { name: 'Remove adventure' }).click();
  // a new genre: offered as new, added with Enter; a comma adds too, Backspace in the empty box takes the last pill away
  await genres.pressSequentially('mystery');
  await options.getByRole('option', { name: 'Add “mystery” as new' }).waitFor();
  await genres.press('Enter');
  await genres.pressSequentially('kids,');
  await dialog.getByRole('button', { name: 'Remove kids' }).waitFor();
  await genres.press('Backspace');
  await waitFor(async () => (await dialog.getByRole('button', { name: 'Remove kids' }).count()) === 0, 'Backspace removed the last pill');
  // a pasted "noir, pulp" adds "noir" and keeps "pulp" in the box, still being typed
  await genres.fill('noir, pulp');
  await dialog.getByRole('button', { name: 'Remove noir' }).waitFor();
  assert.equal(await genres.inputValue(), 'pulp');
  await genres.fill('');
  // a pasted "pulp," leaves an empty box behind
  await genres.fill('pulp,');
  await dialog.getByRole('button', { name: 'Remove pulp' }).waitFor();
  await waitFor(async () => (await genres.inputValue()) === '', 'the box is empty after "pulp,"');
  await dialog.getByRole('button', { name: 'Remove pulp' }).click();
  // the x pressed with the keyboard leaves the focus in the box, inside the dialog
  await dialog.getByRole('button', { name: 'Remove noir' }).focus();
  await page.keyboard.press('Enter');
  await waitFor(async () => (await dialog.getByRole('button', { name: 'Remove noir' }).count()) === 0, 'noir removed');
  assert.equal(await page.evaluate(() => document.activeElement?.id), 'se-genres');
  // Escape closes the list, not the dialog
  await genres.press('ArrowDown');
  await options.waitFor();
  await genres.press('Escape');
  await options.waitFor({ state: 'detached' });
  assert.ok(await dialog.isVisible(), 'Escape in the pill list keeps the dialog open');
  await shot(page, 'series-edit');
  await page.getByRole('dialog').getByRole('button', { name: 'Save' }).click();
  await page.getByRole('dialog').waitFor({ state: 'detached' });
  await page.locator('dl.meta').getByRole('link', { name: 'Harbor House' }).waitFor();
  const series = (await api(page, 'GET', `/api/stripwolf/v1/series/${harbor.id}`)).json.metadata;
  assert.equal(series.publisher, 'Harbor House');
  assert.equal(series.publisherLock, true);
  assert.deepEqual([...series.genres].sort(), ['drama', 'mystery']);
  assert.equal(series.status, 'ENDED');

  const book = (await booksOf(page, harbor.id))[0];
  await page.goto(`/book/${book.id}`);
  await page.getByRole('button', { name: 'Edit details' }).click();
  await page.fill('#be-title', 'Harbor Lights');
  const credits = page.getByRole('group', { name: 'Authors' });
  while (await credits.getByRole('button', { name: /^Remove/ }).count()) await credits.getByRole('button', { name: /^Remove/ }).first().click();
  for (const [name, role] of [['Mira Writer', 'writer'], ['Otto Inker', 'inker']]) {
    await credits.getByTestId('credit-add').click();
    await credits.getByTestId('credit-name').last().fill(name);
    await credits.getByLabel('Role', { exact: true }).last().selectOption(role);
  }
  await page.fill('#be-publisher', 'Lantern Press');
  // a pasted address names its service
  await page.getByTestId('link-add').click();
  await page.getByTestId('link-address').last().fill('https://www.comics.org/issue/1/');
  await page.getByTestId('link-address').last().press('Tab');
  await page.locator('#be-tags').pressSequentially('signed edition');
  await page.locator('#be-tags').press('Enter');
  await page.getByRole('dialog').getByRole('button', { name: 'Remove signed edition' }).waitFor();
  await page.getByRole('dialog').getByRole('button', { name: 'Save' }).click();
  await page.getByRole('dialog').waitFor({ state: 'detached' });
  await page.getByRole('heading', { name: 'Harbor Lights' }).waitFor();
  const meta = (await api(page, 'GET', `/api/stripwolf/v1/books/${book.id}`)).json.metadata;
  assert.equal(meta.title, 'Harbor Lights');
  assert.equal(meta.titleLock, true);
  assert.deepEqual(meta.authors.map((a) => `${a.name}/${a.role}`).sort(), ['Mira Writer/writer', 'Otto Inker/inker']);
  assert.ok(meta.tags.includes('signed edition'), `book tags: ${meta.tags}`);
  assert.equal(meta.tagsLock, true);
  assert.equal(meta.publisher, 'Lantern Press');
  assert.deepEqual(meta.links.at(-1), { label: 'Grand Comics Database', url: 'https://www.comics.org/issue/1/' });

  // every name links to all books of that person, the publisher to all of its books
  await page.getByTestId('book-publisher').getByRole('link', { name: 'Lantern Press' }).waitFor();
  await shot(page, 'book-credits');
  await page.getByTestId('credit-inker').getByRole('link', { name: 'Otto Inker' }).click();
  await page.getByTestId('active-person').waitFor();
  await page.getByTestId('person-roles').getByText('Inker').waitFor();
  assert.equal(await page.getByTestId('book-search-table').locator('tbody tr').count(), 1);
  await shot(page, 'person-books');
  await page.goto('/books/search?publisher=lantern%20press');
  await page.getByTestId('book-search-table').getByRole('link', { name: 'Harbor Lights' }).waitFor();
  assert.equal(await page.getByTestId('book-search-table').locator('tbody tr').count(), 1);
});

step('account', async (state) => {
  const page = state.page;
  await page.goto('/account');
  await page.getByRole('heading', { name: 'Change password' }).waitFor();
  const newPassword = 'Admin-password-2';
  // the current password is asked again: a wrong one changes nothing
  const undo403 = allow(403, /^\/api\/stripwolf\/v1\/users\/me\/password$/);
  await page.fill('#acc-pw-current', 'not-the-password');
  await page.fill('#acc-pw', newPassword);
  await page.fill('#acc-pw2', newPassword);
  await page.locator('form').filter({ has: page.locator('#acc-pw') }).getByRole('button', { name: 'Change password' }).click();
  await page.getByTestId('pw-error').getByText('The current password is wrong.').waitFor();
  undo403();
  await page.fill('#acc-pw-current', admin.password);
  await page.fill('#acc-pw', newPassword);
  await page.fill('#acc-pw2', newPassword);
  await page.locator('form').filter({ has: page.locator('#acc-pw') }).getByRole('button', { name: 'Change password' }).click();
  await page.locator('.toast', { hasText: 'Password changed.' }).waitFor();
  admin.password = newPassword;
  // API key: shown once, listed by its comment, usable with X-API-Key
  await page.fill('#key-comment', 'e2e smoke');
  await page.getByRole('button', { name: 'Create API key' }).click();
  const key = (await page.locator('.key-box code').textContent()).trim();
  assert.ok(key.length >= 32, key);
  await page.locator('table').getByText('e2e smoke').waitFor();
  await shot(page, 'account');
  const ctx = await state.browser.newContext();
  const r = await ctx.request.get(`${page.url().replace(/\/account.*$/, '')}/api/stripwolf/v1/users/me`, { headers: { 'X-API-Key': key } });
  assert.equal(r.status(), 200);
  assert.equal((await r.json()).email, admin.email);
  await ctx.close();
  state.apiKey = key;
  // signing in again uses the new password
  await page.getByRole('button', { name: 'Account', exact: true }).click();
  await page.getByRole('menuitem', { name: 'Sign out' }).click();
  await page.waitForURL('**/login**');
  await signIn(page, admin);
});

step('ui-language', async (state) => {
  // a browser that prefers German gets the German UI (Blazor's applicationCulture from js/language.js), numbers included
  // in Berlin, whatever the time zone of the machine that runs the server
  const page = await newPage(state.browser, 'german', { width: 1280, height: 800 }, { locale: 'de-DE', timezoneId: 'Europe/Berlin' });
  await signIn(page, admin);
  await page.goto('/');
  assert.equal(await page.locator('html').getAttribute('lang'), 'de');
  await page.locator('#nav').waitFor();
  assert.equal(await page.locator('#nav').getAttribute('aria-label'), 'Bibliotheken');
  await page.goto('/admin/libraries');
  await page.locator('#main h1', { hasText: 'Bibliotheken' }).waitFor();
  // times are shown in the browser's time zone (js/time.js), not in UTC: the WebAssembly runtime itself only knows UTC
  const ended = (await api(page, 'GET', '/api/stripwolf/v1/admin/tasks/progress')).json.scans.find((s) => s.libraryId === state.libraryId).endedAt;
  const berlin = new Intl.DateTimeFormat('sv-SE', { timeZone: 'Europe/Berlin', year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', hourCycle: 'h23' })
    .format(new Date(ended));
  const endedTitle = page.locator('section.library-card', { has: page.getByRole('link', { name: 'Comics' }) }).getByTestId('scan-ended');
  await endedTitle.waitFor();
  assert.equal(await endedTitle.getAttribute('title'), berlin, `scan ended ${ended} UTC`);
  await shot(page, 'ui-language-de-libraries');
  // Account › Sprache: Dutch for this browser, kept across reloads; back to the browser's language
  await page.goto('/account');
  const select = page.getByTestId('ui-language-select');
  await select.waitFor();
  await shot(page, 'ui-language-de-account');
  await Promise.all([page.waitForEvent('load'), select.selectOption('nl')]);
  await page.getByRole('heading', { name: 'Wachtwoord wijzigen' }).waitFor();
  assert.equal(await page.locator('html').getAttribute('lang'), 'nl');
  await page.reload();
  await page.getByRole('heading', { name: 'Taal' }).waitFor();
  await shot(page, 'ui-language-nl-account');
  await page.goto('/admin/libraries');
  await page.locator('#main h1', { hasText: 'Bibliotheken' }).waitFor();
  await shot(page, 'ui-language-nl-libraries');
  await Promise.all([page.waitForEvent('load'), page.goto('/account').then(() => page.getByTestId('ui-language-select').selectOption(''))]);
  await page.getByRole('heading', { name: 'Passwort ändern' }).waitFor();
  await page.context().close();
});

/** Reads the pairing QR code the page shows (SVG path) and decodes it */
async function readPairingQr(page, testId = 'pairing-qr') {
  const svg = page.getByTestId(testId);
  await svg.waitFor();
  const size = Number(await svg.getAttribute('data-modules'));
  const d = await svg.locator('path').getAttribute('d');
  return qr.decode(qr.matrixFromPath(d, size));
}

step('pairing', async (state) => {
  const page = state.page;
  await page.goto('/account');
  const panel = page.getByTestId('pairing-panel');
  await panel.getByRole('heading', { name: 'Connect the StripWolf app' }).waitFor();
  // the address is prefilled with the browser's; a loopback http address gets both warnings
  assert.equal(await page.inputValue('#pair-url'), base);
  await panel.getByTestId('warning-LOCALHOST').waitFor();
  await panel.getByTestId('warning-PLAIN_HTTP').waitFor();
  // an invalid address cannot be used
  await page.fill('#pair-url', 'ftp://example.org');
  await panel.getByRole('alert').waitFor();
  assert.ok(await panel.getByTestId('show-qr').isDisabled());
  await page.fill('#pair-url', base);
  await page.fill('#pair-device', 'E2E phone');
  const [created] = await Promise.all([
    page.waitForResponse((r) => r.url().endsWith('/api/stripwolf/v1/pairing') && r.request().method() === 'POST'),
    panel.getByTestId('show-qr').click(),
  ]);
  assert.equal(created.status(), 201);
  const pairing = await created.json();
  // the QR code holds exactly the pairing link, and no long-lived secret
  const decoded = await readPairingQr(page);
  // a web link (camera apps do not open stripwolf: links); the code is in the fragment, never sent to the server
  assert.equal(decoded.text, `${base}/pair.html#${pairing.code}`);
  const link = new URL(pairing.uri);
  assert.equal(link.protocol, 'stripwolf:');
  assert.equal(link.searchParams.get('url'), base);
  assert.equal(link.searchParams.get('code'), pairing.code);
  // that page (public, no sign-in) offers exactly the app link and removes the code from the address bar
  const landing = await newPage(state.browser, 'pair-landing', { width: 390, height: 844 });
  // the page also tries to open the app link at once, which a browser without the app leaves pending: wait only for the response
  await landing.goto(decoded.text, { waitUntil: 'commit' });
  await landing.getByTestId('pair-open').waitFor();
  assert.equal(await landing.getByTestId('pair-open').getAttribute('href'), pairing.uri);
  assert.equal(new URL(landing.url()).hash, '');
  await shot(landing, 'pair-landing');
  await landing.context().close();
  const invalid = await newPage(state.browser, 'pair-invalid');
  await invalid.goto(`${base}/pair.html#not-a-code`, { waitUntil: 'commit' });
  await invalid.getByTestId('pair-invalid').waitFor();
  await invalid.context().close();
  assert.equal((await panel.getByTestId('short-code').textContent()).trim(), pairing.shortCode);
  assert.match(await panel.getByTestId('pairing-countdown').textContent(), /Expires in [45]:\d\d/);
  await panel.getByTestId('pairing-code').scrollIntoViewIfNeeded();
  await shot(page, 'pairing');

  const mobile = await newPage(state.browser, 'pairing-mobile', { width: 390, height: 844 });
  await signIn(mobile, admin);
  await mobile.goto('/account');
  await mobile.getByTestId('show-qr').click();
  const mobileDecoded = await readPairingQr(mobile);
  assert.ok(mobileDecoded.text.startsWith(`${base}/pair.html#`));
  await mobile.getByTestId('pairing-qr').scrollIntoViewIfNeeded();
  await shot(mobile, 'pairing');
  await assertNoOverflow(mobile, 'pairing');
  await mobile.context().close();

  // the app redeems the code (anonymous, JSON) and gets an API key of this account
  const redeem = await fetch(`${base}/api/stripwolf/v1/pairing/redeem`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ code: link.searchParams.get('code'), deviceName: 'E2E phone' }),
  });
  assert.equal(redeem.status, 200);
  const result = await redeem.json();
  assert.equal(result.baseUrl, base);
  assert.equal(result.user.email, admin.email);
  const me = await fetch(`${base}/api/stripwolf/v1/users/me`, { headers: { 'X-API-Key': result.apiKey } });
  assert.equal(me.status, 200);
  // a second redeem is refused like an unknown code
  const again = await fetch(`${base}/api/stripwolf/v1/pairing/redeem`, {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ code: pairing.code }),
  });
  assert.equal(again.status, 400);

  // the page notices, and the key is listed for revocation
  await panel.getByTestId('pairing-connected').getByText('Connected: StripWolf on E2E phone').waitFor({ timeout: 10000 });
  const row = page.getByTestId('api-key-row').filter({ hasText: 'StripWolf on E2E phone' });
  await row.waitFor();
  await panel.getByTestId('pairing-connected').scrollIntoViewIfNeeded();
  await shot(page, 'pairing-connected');
  await row.getByRole('button', { name: /Delete/ }).click();
  await page.getByRole('dialog').getByRole('button', { name: /Delete|OK|Confirm/ }).click();
  await row.waitFor({ state: 'detached' });
  const revoked = await fetch(`${base}/api/stripwolf/v1/users/me`, { headers: { 'X-API-Key': result.apiKey } });
  assert.equal(revoked.status, 401);
});

step('browser-sign-in-code', async (state) => {
  // a signed-in user signs in a tablet (no app, plain http on a host name, as a NAS at home) with a QR code, and a phone with the
  // short code; "Sign out everywhere" ends both
  const page = state.page;
  const url = new URL(base);
  url.hostname = 'stripwolf.test';
  const insecureBase = url.toString().replace(/\/$/, '');
  await page.goto('/account');
  const panel = page.getByTestId('sign-in-panel');
  await panel.getByRole('heading', { name: 'Sign in on another device' }).waitFor();
  assert.equal(await page.inputValue('#signin-url'), base);
  await page.fill('#signin-url', insecureBase);
  await panel.getByTestId('warning-PLAIN_HTTP').waitFor();
  await page.fill('#signin-device', 'E2E tablet');
  const [created] = await Promise.all([
    page.waitForResponse((r) => r.url().endsWith('/api/stripwolf/v1/pairing') && r.request().method() === 'POST'),
    panel.getByTestId('show-sign-in-qr').click(),
  ]);
  assert.equal(created.status(), 201);
  const pairing = await created.json();
  assert.equal(pairing.purpose, 'browser');
  // the QR code is a web link to this server's /code page, with the one-time code in the fragment
  const decoded = await readPairingQr(page, 'sign-in-qr');
  assert.equal(decoded.text, `${insecureBase}/code#${pairing.code}`);
  assert.equal((await panel.getByTestId('short-code').textContent()).trim(), pairing.shortCode);
  await panel.getByText(`Or open ${insecureBase}/code there and type:`).waitFor();
  await panel.getByTestId('pairing-code').scrollIntoViewIfNeeded();
  await shot(page, 'sign-in-code');

  // the tablet opens the link: the code never reaches the server (fragment) and leaves the address bar at once
  const tablet = await newPage(state.browser, 'tablet', { width: 820, height: 1180 }, { baseURL: insecureBase });
  const requested = [];
  tablet.on('request', (r) => requested.push(r.url()));
  await tablet.goto(decoded.text);
  await tablet.getByTestId('code-from-qr').waitFor();
  assert.equal(new URL(tablet.url()).hash, '');
  assert.ok(requested.every((u) => !u.includes(pairing.code)), 'the code was sent in a URL');
  assert.equal(await tablet.evaluate(() => window.isSecureContext), false);
  await shot(tablet, 'sign-in-code-tablet');
  const [signedIn] = await Promise.all([
    tablet.waitForResponse((r) => r.url().endsWith('/api/stripwolf/v1/pairing/sign-in')),
    tablet.getByRole('button', { name: 'Sign in' }).click(),
  ]);
  assert.equal(signedIn.status(), 200);
  await tablet.waitForURL((u) => !u.pathname.endsWith('/code'));
  await tablet.locator('#main h1').first().waitFor();
  const cookie = (await tablet.context().cookies()).find((c) => c.name === 'stripwolf_session');
  assert.ok(cookie && cookie.httpOnly && cookie.expires > Date.now() / 1000 + 86400, 'persistent HttpOnly session cookie');
  await shot(tablet, 'sign-in-code-tablet-home');

  // the account page notices
  await panel.getByTestId('pairing-connected').getByText('Signed in on E2E tablet').waitFor({ timeout: 10000 });
  await panel.getByTestId('pairing-connected').scrollIntoViewIfNeeded();
  await shot(page, 'sign-in-code-done');

  // a used QR link is refused and the page offers typing the code instead
  const reused = await newPage(state.browser, 'reused', { width: 820, height: 1180 }, { baseURL: insecureBase });
  const undo = allow(400, /^\/api\/stripwolf\/v1\/pairing\/sign-in$/);
  await reused.goto(decoded.text);
  await reused.getByRole('button', { name: 'Sign in' }).click();
  await reused.getByRole('alert').getByText(/already used or has expired/).waitFor();
  await reused.locator('#code-short').waitFor();
  undo();
  await reused.context().close();

  // the phone types the short code on the page linked from the sign-in page
  await panel.getByTestId('show-sign-in-qr').click();
  const shortCode = (await panel.getByTestId('short-code').textContent()).trim();
  const phone = await newPage(state.browser, 'phone', { width: 390, height: 844 }, { baseURL: insecureBase });
  await phone.goto('/login');
  await phone.getByTestId('sign-in-with-code').click();
  await phone.waitForURL('**/code');
  await phone.fill('#code-short', shortCode.toLowerCase().replace('-', ' '));
  await shot(phone, 'sign-in-code-phone');
  await assertNoOverflow(phone, 'sign-in-code-phone');
  await phone.getByRole('button', { name: 'Sign in' }).click();
  await phone.waitForURL((u) => !u.pathname.endsWith('/code'));
  await phone.locator('#main h1').first().waitFor();

  // "Sign out everywhere" ends every session, the tablet's and the phone's too (covers the phone's open home page still asks for
  // answer 401 until it is back on the sign-in page)
  const undoCovers = allow(401, /^\/api\/stripwolf\/v1\/(books|series)\/[^/]+\/thumbnail(\?v=\w+)?$/);
  await page.getByTestId('sign-out-everywhere').getByRole('button', { name: 'Sign out everywhere' }).click();
  await page.getByRole('dialog').getByRole('button', { name: 'Sign out everywhere' }).click();
  await page.waitForURL('**/login**');
  for (const device of [tablet, phone]) {
    await device.reload();
    await device.waitForURL('**/login**');
    await device.context().close();
  }
  undoCovers();
  await signIn(page, admin);
});

step('restricted-user', async (state) => {
  const page = state.page;
  // a second library the child may see
  await page.goto('/admin/libraries');
  await openNewLibraryEditor(page);
  await page.fill('#lib-name', 'Kids');
  await page.fill('#lib-root', kidsRoot);
  const [created] = await Promise.all([
    page.waitForResponse((r) => r.url().endsWith('/api/stripwolf/v1/admin/libraries') && r.request().method() === 'POST'),
    page.getByRole('button', { name: 'Create' }).click(),
  ]);
  const kidsLibrary = state.kidsLibrary = (await created.json()).id;
  await waitFor(async () => {
    const books = (await api(page, 'GET', `/api/stripwolf/v1/books?library_id=${kidsLibrary}&unpaged=true`)).json?.content ?? [];
    return books.length === 2 && books.every((b) => b.media.status === 'READY');
  }, 'the kids scan', 60000);
  await page.reload();
  await page.getByTestId('library-card').getByRole('heading', { name: 'Kids' }).waitFor();
  await shot(page, 'admin-libraries');
  // the series poster next to the books became the selected SIDECAR cover
  const littleWolf = (await api(page, 'GET', `/api/stripwolf/v1/series?library_id=${kidsLibrary}&unpaged=true`)).json.content[0];
  const posters = (await api(page, 'GET', `/api/stripwolf/v1/series/${littleWolf.id}/thumbnails`)).json;
  assert.deepEqual(posters.map((t) => [t.type, t.selected]), [['SIDECAR', true]], JSON.stringify(posters));

  await page.goto('/admin/users');
  await page.getByRole('button', { name: 'New user' }).click();
  await page.fill('#u-email', reader.email);
  await page.fill('#u-pw', reader.password);
  const dialog = page.getByRole('dialog');
  await dialog.getByLabel('All libraries (including future ones)').uncheck();
  await dialog.getByLabel('Kids').check();
  // replacing books is a right of its own, off for a new user
  assert.equal(await dialog.getByLabel('Replace books').isChecked(), false, 'Replace books is not granted by default');
  await dialog.getByRole('button', { name: 'Create' }).click();
  await page.getByRole('dialog').waitFor({ state: 'detached' });
  await page.locator('table tr', { hasText: reader.email }).getByText('Kids').waitFor();
  await shot(page, 'admin-users');

  // the child sees only the Kids library, and nothing of the other one
  const kidPage = await newPage(state.browser, 'kid');
  await signIn(kidPage, reader);
  await kidPage.goto('/series');
  await kidPage.locator('.result-count').waitFor();
  assert.deepEqual(await kidPage.locator('.grid .card-title').allTextContents(), ['Little Wolf']);
  const nav = await kidPage.locator('#nav').textContent();
  assert.ok(nav.includes('Kids') && !nav.includes('Comics'), nav);
  assert.equal(await kidPage.locator('#nav a[href="admin/libraries"]').count(), 0, 'no admin links: ' + nav);
  const libs = (await api(kidPage, 'GET', '/api/stripwolf/v1/libraries')).json.map((l) => l.name);
  assert.deepEqual(libs, ['Kids']);
  const kites = state.kitesBooks[0];
  const undo = allow(404, new RegExp(`^/api/stripwolf/v1/books/${kites.id}`));
  const undo403 = allow(403, /^\/api\/stripwolf\/v1\/admin\/users$/);
  assert.equal((await api(kidPage, 'GET', `/api/stripwolf/v1/books/${kites.id}`)).status, 404);
  assert.equal((await api(kidPage, 'GET', `/api/stripwolf/v1/books/${kites.id}/pages/1`)).status, 404);
  assert.equal((await api(kidPage, 'GET', '/api/stripwolf/v1/admin/users')).status, 403);
  await kidPage.goto(`/book/${kites.id}`);
  await kidPage.getByText(/does not exist/).first().waitFor();
  undo(); undo403();
  // the child can read their own books
  const little = (await api(kidPage, 'GET', '/api/stripwolf/v1/books?unpaged=true')).json.content;
  assert.equal(little.length, 2);
  // without FILE_DOWNLOAD the book page offers no download (the server would answer 403)
  await kidPage.goto(`/book/${little[0].id}`);
  await kidPage.locator('.btn-row a.btn.primary').first().waitFor();
  assert.equal(await kidPage.getByRole('link', { name: 'Download', exact: true }).count(), 0, 'no download link without FILE_DOWNLOAD');
  assert.equal(await kidPage.getByTestId('book-file').count(), 0, 'file locations are off by default for a non-admin');
  await kidPage.goto(`/book/${little[0].id}/read?page=1`);
  await kidPage.locator('.viewport .page-img').first().waitFor();
  await waitFor(() => imagesLoaded(kidPage, '.viewport .page-img'), 'kid reader page');
  // and signs out
  await kidPage.goto('/');
  await kidPage.getByRole('button', { name: 'Account', exact: true }).click();
  await kidPage.getByRole('menuitem', { name: 'Sign out' }).click();
  await kidPage.waitForURL('**/login**');
  await kidPage.context().close();
});

step('home-libraries', async (state) => {
  // the home page narrowed to some libraries, in every row, kept after a reload
  const { page } = state;
  const books = () => page.locator('.shelf').filter({ hasText: 'Recently added books' }).locator('.card').allTextContents();
  const kidsOnly = async () => {
    const cards = await books();
    return cards.length === 2 && cards.every((card) => card.includes('Little Wolf'));
  };
  await page.goto('/');
  await page.getByRole('heading', { name: 'Recently added books' }).waitFor();
  assert.ok((await books()).length > 2, 'the books of every library at first');
  const picker = page.getByTestId('home-libraries');
  assert.equal((await picker.textContent()).trim(), 'All libraries');
  await picker.click();
  const list = page.getByTestId('home-libraries-list');
  await list.getByRole('button', { name: 'Show only Kids' }).click();
  await waitFor(kidsOnly, 'only the books of Kids');
  assert.equal((await picker.textContent()).trim(), 'Kids');
  assert.ok(await list.getByLabel('Kids', { exact: true }).isDisabled(), 'the last library stays ticked');
  await waitFor(() => imagesLoaded(page, '.shelf .cover img'), 'covers of Kids');
  await shot(page, 'home-libraries');
  await page.keyboard.press('Escape');
  await list.waitFor({ state: 'detached' });
  await page.reload();
  await waitFor(kidsOnly, 'only the books of Kids after a reload');

  // the same browser on a phone's screen: the list stays inside it
  const size = page.viewportSize();
  await page.setViewportSize({ width: 390, height: 844 });
  await picker.click();
  const box = await list.boundingBox();
  assert.ok(box.x >= 0 && box.x + box.width <= 390 && box.y >= 0 && box.y + box.height <= 844, `the list runs off the screen: ${JSON.stringify(box)}`);
  await assertNoOverflow(page, 'home libraries');
  await shot(page, 'home-libraries');
  await page.setViewportSize(size);

  await page.getByTestId('home-libraries-all').click();
  await waitFor(async () => (await books()).length > 2, 'the books of every library again');
  assert.equal((await picker.textContent()).trim(), 'All libraries');
  await page.keyboard.press('Escape');
});

step('shelves', async (state) => {
  const page = state.page;
  // put a series on a new shelf from its page: the shelf is made with its name as label
  const kites = await seriesByTitle(page, 'Paper Kites');
  await page.goto(`/series/${kites.id}`);
  await openMore(page);
  await page.getByRole('menuitem', { name: 'Shelves', exact: true }).click();
  const dialog = page.getByRole('dialog', { name: 'Shelves' });
  await dialog.locator('#new-shelf').fill('Bedtime');
  await dialog.getByRole('button', { name: 'Create and add' }).click();
  await waitFor(async () => dialog.getByLabel(/Bedtime/).isChecked(), 'the series on the new shelf');
  await dialog.getByRole('button', { name: 'Close' }).click();
  await page.locator('dl.meta').getByRole('link', { name: 'bedtime' }).waitFor();
  // the Shelves page shows it
  await page.locator('#nav').getByRole('link', { name: 'Shelves' }).click();
  await page.getByRole('heading', { name: 'Shelves', level: 1 }).waitFor();
  await page.locator('.card-title', { hasText: 'Paper Kites' }).waitFor();
  await waitFor(() => imagesLoaded(page, '#main img'), 'shelf covers');
  await shot(page, 'shelves');
  // the shelf's own page; nothing of it is gone from disk
  await page.getByRole('link', { name: 'Show all 1' }).click();
  await page.getByRole('heading', { name: 'Bedtime', level: 1 }).waitFor();
  await page.locator('.grid .card-title', { hasText: 'Paper Kites' }).waitFor();
  const gone = (await api(page, 'GET', `/api/stripwolf/v1/admin/shelves/${page.url().split('/').pop()}/gone`)).json;
  assert.deepEqual(gone, []);
  assert.equal(await page.getByTestId('gone-list').count(), 0);

  // a shelf filled by genres: any of adventure or fantasy, but never action (leaving out wins, so Moonlit Blade stays off)
  await page.locator('#nav').getByRole('link', { name: 'Shelves' }).click();
  await page.getByRole('button', { name: 'New shelf' }).click();
  const shelfEditor = page.getByRole('dialog');
  await shelfEditor.locator('#sh-name').fill('Adventures');
  // genres as pills: picked from the genres in use, a comma adds what was typed
  const genresAny = shelfEditor.locator('#sh-genres-any');
  await genresAny.click();
  await page.getByRole('listbox', { name: 'Genres' }).getByRole('option', { name: 'adventure' }).click();
  await genresAny.pressSequentially('fantasy,');
  await shelfEditor.getByRole('button', { name: 'Remove fantasy' }).waitFor();
  const genresNone = shelfEditor.locator('#sh-genres-none');
  await genresNone.pressSequentially('action');
  await page.getByRole('listbox', { name: 'Genres' }).getByRole('option', { name: 'action' }).waitFor();
  await genresNone.press('Enter');
  await shelfEditor.getByRole('button', { name: 'Remove action' }).waitFor();
  assert.ok(await shelfEditor.isVisible(), 'Enter in a pill list picks, it does not save the shelf');
  await shotElement(shelfEditor, 'shelf-editor-genres');
  await shelfEditor.getByRole('button', { name: 'Create' }).click();
  await page.getByRole('dialog').waitFor({ state: 'detached' });
  const adventures = (await api(page, 'GET', '/api/stripwolf/v1/shelves')).json.find((x) => x.name === 'Adventures');
  assert.deepEqual([adventures.labelsAny, adventures.genresAny, adventures.genresNone], [[], ['adventure', 'fantasy'], ['action']]);
  const onAdventures = (await api(page, 'GET', `/api/stripwolf/v1/shelves/${adventures.id}/series?unpaged=true`)).json.content.map((x) => x.metadata.title);
  assert.deepEqual(onAdventures, ['The Long Voyage of the Starship Wolfhound - Collected Edition']);
  await page.goto(`/shelves/${adventures.id}`);
  await page.getByRole('heading', { name: 'Adventures', level: 1 }).waitFor();
  await page.getByText('Shows genres adventure, fantasy, but never genres action.').waitFor();
  await page.locator('.grid .card-title', { hasText: 'Starship Wolfhound' }).waitFor();
  assert.equal(await page.getByRole('button', { name: 'Take off the shelf' }).count(), 0, 'nothing to take off a shelf without labels');
  await waitFor(() => imagesLoaded(page, '#main img'), 'genre shelf covers');
  await shot(page, 'shelf-genres');

  // the search in the app bar, limited to a shelf or a library: the choices are the libraries and shelves the user can see
  const bedtime = (await api(page, 'GET', '/api/stripwolf/v1/shelves')).json.find((x) => x.name === 'Bedtime');
  await page.goto('/');
  const scope = page.locator('select.search-scope');
  const libraryNames = (await api(page, 'GET', '/api/stripwolf/v1/libraries')).json.map((l) => l.name).sort((a, b) => a.localeCompare(b, undefined, { sensitivity: 'base' }));
  const shelfNames = (await api(page, 'GET', '/api/stripwolf/v1/shelves')).json.map((x) => x.name).sort((a, b) => a.localeCompare(b, undefined, { sensitivity: 'base' }));
  await waitFor(async () => (await scope.locator('option').count()) === 1 + libraryNames.length + shelfNames.length, 'the search scope choices');
  assert.deepEqual(await scope.locator('option').allTextContents(), ['Everywhere', ...libraryNames, ...shelfNames]);
  await scope.selectOption({ label: 'Adventures' });
  assert.equal(await page.locator('#app-search').getAttribute('placeholder'), 'Search in Adventures');
  await page.fill('#app-search', 'kites');
  await page.keyboard.press('Enter');
  await page.waitForURL(`**/search?q=kites&shelf=${adventures.id}`);
  await page.getByRole('heading', { name: 'Results for “kites” in Adventures' }).waitFor();
  await page.getByText('No results.').waitFor();
  // a new choice on the results page searches again
  await scope.selectOption({ label: 'Bedtime' });
  await page.waitForURL(`**/search?q=kites&shelf=${bedtime.id}`);
  await page.getByRole('heading', { name: 'Results for “kites” in Bedtime' }).waitFor();
  const scopedSeries = page.locator('section:not([aria-busy])').filter({ has: page.getByRole('heading', { name: /^Series/ }) });
  await scopedSeries.locator('.card-title').first().waitFor();
  assert.deepEqual(await scopedSeries.locator('.card-title').allTextContents(), ['Paper Kites']);
  await waitFor(() => imagesLoaded(page, '#main img'), 'scoped search covers');
  await shot(page, 'search-scope-shelf');
  // a library without kites; the suggestions follow the choice too
  await scope.selectOption({ label: 'Kids' });
  await page.waitForURL('**/search?q=kites&library=*');
  await page.getByRole('heading', { name: 'Results for “kites” in Kids' }).waitFor();
  await page.getByText('No results.').waitFor();
  await scope.selectOption({ label: 'Comics' });
  await page.locator('#app-search').focus();
  await page.locator('#search-suggestions').getByText('Paper Kites').first().waitFor();
  await waitFor(() => imagesLoaded(page, '#search-suggestions img'), 'scoped suggestion thumbnails');
  await shot(page, 'search-scope-suggestions');
  await scope.selectOption({ label: 'Everywhere' });
  await page.waitForURL('**/search?q=kites');

  // a user who sees only that shelf, in every library
  await page.goto('/admin/users');
  await page.getByRole('button', { name: 'New user' }).click();
  await page.fill('#u-email', shelfReader.email);
  await page.fill('#u-pw', shelfReader.password);
  const editor = page.getByRole('dialog');
  await editor.getByLabel('Only these shelves').check();
  await editor.getByLabel('Bedtime').check();
  await shotElement(editor, 'user-shelves');
  await editor.getByRole('button', { name: 'Create' }).click();
  await page.getByRole('dialog').waitFor({ state: 'detached' });
  const users = (await api(page, 'GET', '/api/stripwolf/v1/admin/users')).json;
  const shelfUser = users.find((u) => u.email === shelfReader.email);
  const shelves = (await api(page, 'GET', '/api/stripwolf/v1/shelves')).json;
  assert.deepEqual((await api(page, 'GET', `/api/stripwolf/v1/admin/users/${shelfUser.id}/shelves`)).json.shelfIds, [shelves.find((x) => x.name === 'Bedtime').id]);

  const shelfPage = await newPage(state.browser, 'shelf-reader');
  await signIn(shelfPage, shelfReader);
  await shelfPage.goto('/series');
  await shelfPage.locator('.result-count').waitFor();
  assert.deepEqual(await shelfPage.locator('.grid .card-title').allTextContents(), ['Paper Kites']);
  // the search offers only what this user sees: their one library is no choice, their one shelf is
  const readerScope = shelfPage.locator('select.search-scope');
  await waitFor(async () => (await readerScope.count()) === 1 && (await readerScope.locator('option').count()) === 2, 'the shelf reader\'s search scope');
  assert.deepEqual(await readerScope.locator('option').allTextContents(), ['Everywhere', 'Bedtime']);
  await shot(shelfPage, 'search-scope-shelf-reader');
  // a library without anything on the shelf is not listed
  const libs = (await api(shelfPage, 'GET', '/api/stripwolf/v1/libraries')).json.map((l) => l.name);
  assert.deepEqual(libs, ['Comics']);
  const harbor = state.harborId ?? (await seriesByTitle(page, 'Quiet Harbor')).id;
  const undo = allow(404, new RegExp(`^/api/stripwolf/v1/series/${harbor}`));
  assert.equal((await api(shelfPage, 'GET', `/api/stripwolf/v1/series/${harbor}`)).status, 404);
  undo();
  await shelfPage.locator('#nav').getByRole('link', { name: 'Shelves' }).click();
  await shelfPage.locator('.card-title', { hasText: 'Paper Kites' }).waitFor();
  assert.equal(await shelfPage.getByRole('button', { name: 'New shelf' }).count(), 0, 'no shelf editing for a reader');
  await shelfPage.context().close();
});

step('mobile-screens', async (state) => {
  const page = await newPage(state.browser, 'mobile', { width: 390, height: 844 });
  await signIn(page, admin);
  await page.goto('/');
  await page.getByRole('heading', { name: 'Recently added series' }).waitFor();
  await waitFor(() => imagesLoaded(page, '.shelf .cover img'), 'mobile shelf covers');
  await shot(page, 'home');
  await assertNoOverflow(page, 'home');
  await page.goto(`/libraries/${state.libraryId}`);
  await page.locator('.result-count').waitFor();
  await waitFor(() => imagesLoaded(page, '.grid .cover img'), 'mobile grid covers');
  await assertCoversWhole(page, '.grid .cover img', 'mobile library grid', 3);
  await shot(page, 'library');
  await assertNoOverflow(page, 'library');
  await page.goto(`/series/${state.longSeries.id}`);
  await page.getByRole('heading', { name: LONG }).waitFor();
  await waitFor(() => imagesLoaded(page, '.detail .cover img'), 'mobile series cover');
  await assertCoversWhole(page, '.detail .cover img', 'mobile series page', 1);
  await shot(page, 'series');
  await assertNoOverflow(page, 'series');
  await page.goto(`/book/${state.longBooks[2].id}`);
  await page.getByRole('heading', { name: /Extraordinarily Long Chapter Title/ }).waitFor();
  await shot(page, 'book');
  await assertNoOverflow(page, 'book');
  await page.goto(`/book/${state.longBooks[0].id}/read?page=2`);
  await page.locator('.viewport .page-img').first().waitFor();
  await waitFor(() => imagesLoaded(page, '.viewport .page-img'), 'mobile reader');
  await shot(page, 'reader-single');
  await page.goto(`/book/${state.kitesBooks[0].id}/read?page=2`);
  await page.locator('.viewport .page-img').first().waitFor();
  await page.keyboard.press('d');
  await page.waitForTimeout(300);
  await waitFor(() => imagesLoaded(page, '.viewport .page-img'), 'mobile double');
  await shot(page, 'reader-double');
  await page.keyboard.press('d');
  await page.goto('/admin/libraries');
  await page.getByRole('heading', { name: 'Libraries' }).waitFor();
  await shot(page, 'admin-libraries');
  await assertNoOverflow(page, 'admin-libraries');
  // the drawer opens and closes on small screens
  await page.context().close();
});

const path = require('node:path');
const fs = require('node:fs');
const uploadSource = path.join(path.dirname(path.resolve(libraryRoot)), 'upload-src');
const uploadRoot = path.join(path.dirname(path.resolve(libraryRoot)), 'uploads');

/** The queue entry of a file on the upload page */
const queueItem = (page, name) => page.locator('.upload-item', { has: page.locator('.upload-name', { hasText: name }) });

step('uploads', async (state) => {
  const page = state.page;
  // a writable library: the server creates its folder (the parent is an allowed root)
  assert.ok(!fs.existsSync(uploadRoot), 'start with no uploads folder');
  await page.goto('/admin/libraries');
  await openNewLibraryEditor(page);
  await page.fill('#lib-name', 'Uploads');
  await page.fill('#lib-root', uploadRoot);
  await openLibrarySection(page.getByRole('dialog'), 'files');
  await page.getByLabel('Root is writable').check();
  const [created] = await Promise.all([
    page.waitForResponse((r) => r.url().endsWith('/api/stripwolf/v1/admin/libraries') && r.request().method() === 'POST'),
    page.getByRole('button', { name: 'Create' }).click(),
  ]);
  assert.equal(created.status(), 200);
  const uploads = await created.json();
  assert.equal(uploads.writable, true);
  state.uploadsLibrary = uploads.id;
  assert.ok(fs.statSync(uploadRoot).isDirectory(), 'the server created the writable folder');
  // read-only libraries show a lock, the writable one says so
  await (await openLibraryPage(page, 'Comics')).getByTestId('library-access').getByText('Read-only').waitFor();
  await (await openLibraryPage(page, 'Uploads')).getByTestId('library-access').getByText('Writable').waitFor();

  // the Upload role is editable in the users admin
  await page.goto('/admin/users');
  await page.locator('table tr', { hasText: reader.email }).getByRole('button', { name: /Edit/ }).click();
  await page.getByRole('dialog').getByLabel('Upload comics').check();
  assert.equal(await page.getByRole('dialog').getByLabel('Replace books').isChecked(), false, 'uploading does not imply replacing');
  await page.getByRole('dialog').getByRole('button', { name: 'Save' }).click();
  await page.getByRole('dialog').waitFor({ state: 'detached' });
  await page.locator('table tr', { hasText: reader.email }).getByText('Upload comics').waitFor();
  assert.equal(await page.locator('table tr', { hasText: reader.email }).getByText('Replace books').count(), 0);

  // the upload page, through the navigation entry
  await page.goto('/');
  await page.locator('#nav').getByRole('link', { name: 'Upload', exact: true }).click();
  await page.getByRole('heading', { name: 'Upload comics' }).waitFor();
  // the libraries come with the capabilities, after the page shows
  await page.locator('#upload-library option').first().waitFor({ state: 'attached' });
  assert.equal(await page.locator('#upload-library option').count(), 1, 'only the writable library is offered');
  // the server places a book itself unless a series is chosen
  assert.ok(await page.locator('#upload-series').isDisabled(), 'no series to type while the server places the books');
  await page.getByTestId('upload-placement-SERIES').check();
  await page.fill('#upload-series', 'E2E Uploads');

  // chunks are slowed down so pausing can be seen; the content-sniffed "comic" is refused by the server (415 on complete)
  const undo415 = allow(415, /^\/api\/stripwolf\/v1\/uploads\/[^/]+\/complete$/);
  await page.route('**/api/stripwolf/v1/uploads/*?offset=*', async (route) => {
    await new Promise((r) => setTimeout(r, 400));
    await route.continue().catch(() => { });
  });
  const big = path.join(uploadSource, 'Big Upload 01.cbz');
  await page.setInputFiles('#upload-files', [big, path.join(uploadSource, 'notes.txt'), path.join(uploadSource, 'not-a-comic.cbz')]);
  const bigItem = queueItem(page, 'Big Upload 01.cbz');
  // the text file is refused before a byte is sent
  await queueItem(page, 'notes.txt').getByText('Unsupported format').waitFor();
  // pause after the first chunk, then resume from the server's offset
  await waitFor(async () => Number(await bigItem.locator('progress').getAttribute('value')) > 0, 'the first chunk');
  await bigItem.getByRole('button', { name: 'Pause' }).click();
  await bigItem.getByText('Paused').waitFor();
  const pausedAt = Number(await bigItem.locator('progress').getAttribute('value'));
  const session = (await api(page, 'GET', '/api/stripwolf/v1/capabilities')).json.uploads;
  assert.ok(session.libraryIds.includes(uploads.id), 'capabilities list the writable library');
  await page.unroute('**/api/stripwolf/v1/uploads/*?offset=*');
  await shot(page, 'upload-paused');
  await bigItem.getByRole('button', { name: 'Resume' }).click();
  await bigItem.getByRole('link', { name: 'Open book' }).waitFor({ timeout: 120000 });
  assert.ok(pausedAt < fs.statSync(big).size, 'paused before the end');
  await queueItem(page, 'not-a-comic.cbz').getByText(/Unsupported format/).waitFor({ timeout: 60000 });
  undo415();
  await shot(page, 'upload');

  // the stored book: in the writable library, in the chosen series folder, analyzed
  const href = await bigItem.getByRole('link', { name: 'Open book' }).getAttribute('href');
  const bookId = href.split('/').pop();
  const book = await waitFor(async () => {
    const b = (await api(page, 'GET', `/api/stripwolf/v1/books/${bookId}`)).json;
    return b?.media?.status === 'READY' && b;
  }, 'the uploaded book analyzed', 60000);
  assert.equal(book.libraryId, uploads.id);
  assert.equal(book.seriesTitle, 'E2E Uploads');
  assert.equal(book.sizeBytes, fs.statSync(big).size);
  assert.ok(fs.existsSync(path.join(uploadRoot, 'E2E Uploads', 'Big Upload 01.cbz')), 'the file is on disk');
  assert.ok(!fs.readdirSync(uploadRoot).some((n) => n.startsWith('.')), 'no temp files left in the library');

  // replace the book of the writable library: a new book in its place (the name clash with the original is covered by
  // UploadTests); the original file stays unchanged, only hidden
  const bigPath = path.join(uploadRoot, 'E2E Uploads', 'Big Upload 01.cbz');
  const bigBefore = fs.statSync(bigPath);
  await page.goto(`/book/${bookId}`);
  await page.getByRole('button', { name: 'Edit details' }).waitFor();
  await openMore(page);
  await page.getByRole('menuitem', { name: 'Replace with another file…' }).click();
  await page.getByText('with another file').first().waitFor();
  await page.getByTestId('replace-explained').getByText('never changed or deleted').waitFor();
  await page.setInputFiles('#upload-files', path.join(uploadSource, 'replacement.cbz'));
  await page.getByRole('dialog').getByText('Deleting the new file brings the original back').waitFor();
  await page.getByRole('dialog').getByRole('button', { name: 'Replace' }).click();
  const replacingLink = queueItem(page, 'replacement.cbz').getByRole('link', { name: 'Open book' });
  await replacingLink.waitFor({ timeout: 60000 });
  const replacingId = (await replacingLink.getAttribute('href')).split('/').pop();
  assert.notEqual(replacingId, bookId, 'a replacement is a new book');
  const replacing = await waitFor(async () => {
    const b = (await api(page, 'GET', `/api/stripwolf/v1/books/${replacingId}`)).json;
    return b?.media?.status === 'READY' && b.media.pagesCount === 4 && b;
  }, 'the replacement analyzed', 60000);
  assert.equal(replacing.seriesId, book.seriesId, 'in the original\'s series');
  assert.ok(fs.existsSync(path.join(uploadRoot, 'E2E Uploads', 'replacement.cbz')), 'stored as a file of its own in the original\'s folder');
  const bigAfter = fs.statSync(bigPath);
  assert.equal(bigAfter.size, bigBefore.size, 'the original file is unchanged');
  assert.equal(bigAfter.mtimeMs, bigBefore.mtimeMs, 'the original file is unchanged');
  assert.deepEqual((await booksOf(page, book.seriesId)).map((b) => b.id), [replacingId], 'the original is hidden');
  await page.goto(`/book/${replacingId}`);
  await page.getByTestId('supersedes-note').getByRole('link').first().click();
  await page.waitForURL(`**/book/${bookId}`);
  await page.getByTestId('superseded-note').waitFor();
  // deleting the new file brings the original back
  await page.goto(`/book/${replacingId}`);
  await openMore(page);
  await page.getByRole('menuitem', { name: 'Delete file' }).click();
  await page.getByRole('dialog').getByRole('button', { name: 'Delete file' }).click();
  await page.waitForURL(`**/libraries/${uploads.id}`);
  assert.deepEqual((await booksOf(page, book.seriesId)).map((b) => b.id), [bookId], 'the original is back');
  assert.ok(!fs.existsSync(path.join(uploadRoot, 'E2E Uploads', 'replacement.cbz')));
  assert.ok(fs.existsSync(bigPath));

  // supersede a book of the read-only library: the original stays on disk and is hidden while the replacement exists
  const kites = (await booksOf(page, state.kitesBooks[0].seriesId));
  const original = kites[1];
  const originalFile = (await api(page, 'GET', `/api/stripwolf/v1/books/${original.id}/file-state`)).json;
  assert.equal(originalFile.writable, false);
  assert.equal(originalFile.canDelete, false);
  await page.goto(`/book/${original.id}`);
  await openMore(page);
  assert.equal(await page.getByRole('menuitem', { name: 'Delete file' }).count(), 0, 'no delete for read-only files');
  await page.keyboard.press('Escape');
  await openMore(page);
  await page.getByRole('menuitem', { name: 'Replace with another file…' }).click();
  await page.getByText('with another file').first().waitFor();
  await page.setInputFiles('#upload-files', path.join(uploadSource, 'replacement.cbz'));
  await page.getByRole('dialog').getByText('never changed or deleted').waitFor();
  await page.getByRole('dialog').getByRole('button', { name: 'Replace' }).click();
  const supersedingLink = queueItem(page, 'replacement.cbz').last().getByRole('link', { name: 'Open book' });
  await supersedingLink.waitFor({ timeout: 60000 });
  const supersedingId = (await supersedingLink.getAttribute('href')).split('/').pop();
  assert.notEqual(supersedingId, original.id);
  const after = await booksOf(page, state.kitesBooks[0].seriesId);
  assert.equal(after.length, kites.length - 1, 'the original is hidden from its series');
  await page.goto(`/book/${supersedingId}`);
  await page.getByTestId('supersedes-note').getByRole('link').first().click();
  await page.getByTestId('superseded-note').waitFor();

  // delete the superseding file: the original comes back
  await page.goto(`/book/${supersedingId}`);
  await openMore(page);
  await page.getByRole('menuitem', { name: 'Delete file' }).click();
  await page.getByRole('dialog').getByRole('button', { name: 'Delete file' }).click();
  await page.waitForURL(`**/libraries/${uploads.id}`);
  assert.equal((await booksOf(page, state.kitesBooks[0].seriesId)).length, kites.length, 'the original is back');

  // delete the uploaded book: file and book are gone
  await page.goto(`/book/${bookId}`);
  await openMore(page);
  await page.getByRole('menuitem', { name: 'Delete file' }).click();
  await page.getByRole('dialog').getByText('cannot be undone').waitFor();
  await page.getByRole('dialog').getByRole('button', { name: 'Delete file' }).click();
  await page.waitForURL(`**/libraries/${uploads.id}`);
  const undo404 = allow(404, new RegExp(`^/api/stripwolf/v1/books/${bookId}$`));
  assert.equal((await api(page, 'GET', `/api/stripwolf/v1/books/${bookId}`)).status, 404);
  undo404();
  assert.ok(!fs.existsSync(path.join(uploadRoot, 'E2E Uploads')), 'the file and its empty folder are gone');
  // the original read-only file was never touched
  assert.ok(fs.existsSync(path.join(libraryRoot, 'Paper Kites')), 'read-only files stay');

  // the upload page on a phone
  const mobile = await newPage(state.browser, 'mobile-upload', { width: 390, height: 844 });
  await signIn(mobile, admin);
  await mobile.goto('/upload');
  await mobile.getByRole('heading', { name: 'Upload comics' }).waitFor();
  await mobile.getByTestId('upload-placement-SERIES').check();
  await mobile.fill('#upload-series', 'Phone Uploads');
  await mobile.setInputFiles('#upload-files', [path.join(uploadSource, 'replacement.cbz'), path.join(uploadSource, 'notes.txt')]);
  await queueItem(mobile, 'replacement.cbz').getByRole('link', { name: 'Open book' }).waitFor({ timeout: 60000 });
  await shot(mobile, 'upload');
  await assertNoOverflow(mobile, 'upload');
  await mobile.context().close();
});

const docsRoot = path.join(path.dirname(path.resolve(libraryRoot)), 'docs');
const docsWriteRoot = path.join(path.dirname(path.resolve(libraryRoot)), 'docs-write');

/** One entry of a ZIP file (from its central directory; stored or deflated) */
function zipEntry(zip, name) {
  for (let i = zip.lastIndexOf(Buffer.from('PK\u0001\u0002', 'latin1')); i >= 0; i = zip.lastIndexOf(Buffer.from('PK\u0001\u0002', 'latin1'), i - 1)) {
    const nameLength = zip.readUInt16LE(i + 28);
    if (zip.toString('utf8', i + 46, i + 46 + nameLength) !== name) {
      continue;
    }
    const method = zip.readUInt16LE(i + 10);
    const size = zip.readUInt32LE(i + 20);
    const local = zip.readUInt32LE(i + 42);
    const start = local + 30 + zip.readUInt16LE(local + 26) + zip.readUInt16LE(local + 28);
    const data = zip.subarray(start, start + size);
    return method === 8 ? require('node:zlib').inflateRawSync(data) : data;
  }
  throw new Error(`${name} is not in the ZIP`);
}

step('documents', async (state) => {
  const page = state.page;
  await page.goto('/admin/libraries');
  await openNewLibraryEditor(page);
  await page.fill('#lib-name', 'Documents');
  await page.fill('#lib-root', docsRoot);
  // no write folder yet: this library converts ahead of time into the cache, not into a folder (other libraries are no place for its CBZs)
  await openLibrarySection(page.getByRole('dialog'), 'files');
  const convertSwitch = page.getByRole('dialog').getByTestId('convert-switch');
  assert.equal(await convertSwitch.isChecked(), false);
  const [created] = await Promise.all([
    page.waitForResponse((r) => r.url().endsWith('/api/stripwolf/v1/admin/libraries') && r.request().method() === 'POST'),
    page.getByRole('button', { name: 'Create' }).click(),
  ]);
  assert.equal(created.status(), 200);
  const library = state.docsLibrary = (await created.json()).id;
  // text books are not part of the catalogue: only the comic PDF and the comic EPUB are listed
  const comics = await waitFor(async () => {
    const r = await api(page, 'GET', `/api/stripwolf/v1/books?library_id=${library}&unpaged=true`);
    const list = r.json?.content ?? [];
    const ignored = (await api(page, 'GET', `/api/stripwolf/v1/admin/ignored?library_id=${library}&reason=TEXT_BOOK`)).json?.content ?? [];
    return list.length === 2 && ignored.length === 2 && list.every((b) => !['UNKNOWN', 'OUTDATED'].includes(b.media.status)) && list;
  }, 'the document scan', 60000);
  assert.deepEqual(comics.map((b) => b.name).sort(), ['Paper Planes 01', 'Paper Planes 02']);
  const search = (await api(page, 'POST', '/api/stripwolf/v1/books/list', { fullTextSearch: 'Night Train' })).json;
  assert.equal(search.content.length, 0, 'an ignored text book is not found by search');

  // the Ignored files page lists them; "Treat as comic" brings them into the catalogue
  await page.goto(`/admin/ignored?library=${state.docsLibrary}`);
  const table = page.getByTestId('ignored-table');
  const novelRow = table.locator('tr[data-path="Reading/Night Train.epub"]');
  const guideRow = table.locator('tr[data-path="Reading/Field Guide.pdf"]');
  await novelRow.waitFor();
  await guideRow.waitFor();
  await novelRow.getByText('Text book').waitFor();
  await page.getByTestId('reason-TEXT_BOOK').click();
  await waitFor(async () => (await table.locator('tbody tr').count()) === 2, 'the text book filter');
  await page.getByTestId('reason-TEXT_BOOK').click();
  await shot(page, 'ignored-files');
  const mobile = await newPage(state.browser, 'ignored-mobile', { width: 390, height: 844 });
  await signIn(mobile, admin);
  await mobile.goto(`/admin/ignored?library=${library}`);
  await mobile.getByTestId('ignored-table').locator('tr[data-path="Reading/Night Train.epub"]').waitFor();
  await shot(mobile, 'ignored-files');
  await assertNoOverflow(mobile, 'ignored files');
  await mobile.context().close();
  // a tablet in portrait keeps the side menu: the list must not squeeze the file names to a few letters
  const tablet = await newPage(state.browser, 'ignored-tablet', { width: 1000, height: 1400 });
  await signIn(tablet, admin);
  await tablet.goto(`/admin/ignored?library=${library}`);
  const tabletRow = tablet.getByTestId('ignored-table').locator('tr[data-path="Reading/Night Train.epub"]');
  await tabletRow.waitFor();
  const nameWidth = await tabletRow.locator('.file-name').evaluate((e) => e.getBoundingClientRect().width);
  assert.ok(nameWidth >= 300, `the file name column on a tablet is only ${nameWidth}px wide`);
  await shot(tablet, 'ignored-files');
  await assertNoOverflow(tablet, 'ignored files on a tablet');
  await tablet.context().close();
  // a file with pages can be looked at right from the list: a cover, its name linking to the book page, "Look" opening the reader
  // (the text PDF is kept out of the catalogue, so is its series of text books only: the reader's series lookup is a 404)
  const listedGuide = (await api(page, 'GET', `/api/stripwolf/v1/admin/ignored?library_id=${library}&search=Field`)).json.content[0];
  assert.ok(listedGuide.pagesCount > 0, 'the text PDF has pages');
  await guideRow.locator('.file-thumb img').waitFor();
  assert.equal(await guideRow.getByTestId('open-book').getAttribute('href'), `book/${listedGuide.id}`);
  const novelPages = (await api(page, 'GET', `/api/stripwolf/v1/admin/ignored?library_id=${library}&search=Night`)).json.content[0].pagesCount;
  assert.equal(await novelRow.getByTestId('look').count(), novelPages > 0 ? 1 : 0, 'only files with pages get a Look button');
  const listedGuideBook = (await api(page, 'GET', `/api/stripwolf/v1/books/${listedGuide.id}`)).json;
  const undoSeries404 = allow(404, new RegExp(`^/api/stripwolf/v1/series/${listedGuideBook.seriesId}$`));
  await guideRow.getByTestId('look').click();
  await page.waitForURL(new RegExp(`/book/${listedGuide.id}/read`));
  await page.locator('img.page-img[data-page="1"]').waitFor();
  await waitFor(() => page.locator('img.page-img[data-page="1"]').evaluate((img) => img.complete && img.naturalWidth > 0), 'the first page of the text PDF');
  await shot(page, 'ignored-look-reader');
  await page.goBack();
  await guideRow.waitFor();
  undoSeries404();
  // the download link of an ignored file works for admins
  const novelId = (await api(page, 'GET', `/api/stripwolf/v1/admin/ignored?library_id=${library}&search=Night`)).json.content[0].id;
  const href = await novelRow.getByRole('link', { name: /Download/ }).getAttribute('href');
  const fileStatus = await page.evaluate(async (url) => (await fetch(url)).status, href);
  assert.equal(fileStatus, 200);
  await novelRow.getByTestId('include').click();
  await novelRow.getByText('Treated as comic').waitFor();
  await guideRow.getByTestId('include').click();
  await guideRow.getByText('Treated as comic').waitFor();
  const books = await waitFor(async () => {
    const list = (await api(page, 'GET', `/api/stripwolf/v1/books?library_id=${library}&unpaged=true`)).json?.content ?? [];
    return list.length === 4 && list;
  }, 'the included text books');
  assert.ok(books.some((b) => b.id === novelId));
  const media = Object.fromEntries(books.map((b) => [b.name, [b.media.status, b.media.mediaProfile, b.media.contentKind, b.media.pagesCount]]));
  assert.deepEqual(media['Paper Planes 01'], ['READY', 'PDF', 'COMIC', 8]);
  assert.deepEqual(media['Paper Planes 02'], ['READY', 'EPUB', 'COMIC', 6]);
  assert.deepEqual(media['Field Guide'], ['READY', 'PDF', 'TEXT', 6]);
  assert.deepEqual(media['Night Train'], ['UNSUPPORTED', 'EPUB', 'TEXT', 0]);
  const pdf = books.find((b) => b.name === 'Paper Planes 01');
  const epub = books.find((b) => b.name === 'Paper Planes 02');
  const novel = books.find((b) => b.name === 'Night Train');
  const guide = books.find((b) => b.name === 'Field Guide');
  // EPUB metadata: the series from calibre:series, the number from its index
  assert.equal(epub.seriesTitle, 'Paper Planes');
  assert.equal(epub.metadata.number, '2');

  // the comic PDF: label, reader, pages passed through
  await page.goto(`/book/${pdf.id}`);
  await page.getByTestId('format').getByText('PDF (comic)').waitFor();
  await page.getByRole('link', { name: 'Read', exact: true }).click();
  await page.locator('.viewport .page-img').first().waitFor();
  await waitFor(() => imagesLoaded(page, '.viewport .page-img'), 'the first PDF page');
  assert.equal((await readerState(page)).label, '1 / 8');
  await page.keyboard.press('ArrowRight');
  await waitFor(async () => (await readerState(page)).label === '2 / 8', 'PDF page 2');
  await waitFor(() => imagesLoaded(page, '.viewport .page-img'), 'PDF page 2 image');
  await shot(page, 'reader-pdf');
  const firstPage = await page.evaluate(async (id) => {
    const r = await fetch(`/api/stripwolf/v1/books/${id}/pages/1`);
    return { status: r.status, type: r.headers.get('content-type'), size: (await r.arrayBuffer()).byteLength };
  }, pdf.id);
  assert.equal(firstPage.status, 200);
  assert.equal(firstPage.type, 'image/jpeg');

  // the comic EPUB in the reader
  await page.goto(`/book/${epub.id}`);
  await page.getByTestId('format').getByText('EPUB (comic)').waitFor();
  await page.goto(`/book/${epub.id}/read`);
  await page.locator('.viewport .page-img').first().waitFor();
  await waitFor(() => imagesLoaded(page, '.viewport .page-img'), 'the first EPUB page');
  assert.equal((await readerState(page)).label, '1 / 6');
  await page.keyboard.press('ArrowRight');
  await waitFor(async () => (await readerState(page)).label === '2 / 6', 'EPUB page 2');
  await waitFor(() => imagesLoaded(page, '.viewport .page-img'), 'EPUB page 2 image');
  await shot(page, 'reader-epub');

  // the text EPUB: download only, with a note
  await page.goto(`/book/${novel.id}`);
  await page.getByTestId('text-book').getByText('This is a text book; download it to read.').waitFor();
  await page.getByTestId('format').getByText('Book (text)').waitFor();
  assert.equal(await page.getByRole('link', { name: 'Read', exact: true }).count(), 0, 'a text EPUB has no reader');
  await openMore(page);
  assert.equal(await page.getByTestId('prepare-cbz').count(), 0, 'a text EPUB is never converted');
  await page.keyboard.press('Escape');
  await page.getByRole('link', { name: 'Download', exact: true }).waitFor();
  await shot(page, 'book-text-epub');

  // the text PDF: readable, labelled
  await page.goto(`/book/${guide.id}`);
  await page.getByTestId('format').getByText('PDF (text)').waitFor();
  await page.getByText('This PDF is mostly text.').waitFor();

  // undo: the text books leave the catalogue again
  await page.goto(`/admin/ignored?library=${state.docsLibrary}`);
  for (const path of ['Reading/Night Train.epub', 'Reading/Field Guide.pdf']) {
    const row = page.getByTestId('ignored-table').locator(`tr[data-path="${path}"]`);
    await row.getByTestId('undo').click();
    await row.getByText('Text book', { exact: true }).waitFor();
  }
  await waitFor(async () => (await api(page, 'GET', `/api/stripwolf/v1/books?library_id=${library}&unpaged=true`)).json.content.length === 2, 'the text books gone again');
  const undo404 = allow(404, new RegExp(`^/api/stripwolf/v1/books/${novel.id}$`));
  await page.goto('/');
  await page.waitForTimeout(200);
  undo404();

  // download as CBZ: prepared on request (or already, because the reader opened the PDF), then a real download
  await page.goto(`/book/${pdf.id}`);
  await page.getByTestId('format').waitFor();
  if (await page.getByTestId('download-cbz').count() === 0 && await page.getByTestId('cbz-progress').count() === 0) {
    await openMore(page);
    await page.getByTestId('prepare-cbz').click();
  }
  await page.getByTestId('download-cbz').waitFor({ timeout: 60000 });
  await shot(page, 'book-pdf');
  const [download] = await Promise.all([page.waitForEvent('download'), page.getByTestId('download-cbz').click()]);
  assert.equal(download.suggestedFilename(), 'Paper Planes 01.cbz');
  const cbz = fs.readFileSync(await download.path());
  assert.equal(cbz.subarray(0, 4).toString('latin1'), 'PK\u0003\u0004');
  const comicInfo = zipEntry(cbz, 'ComicInfo.xml').toString('utf8');
  assert.ok(comicInfo.includes('Bookmark="Clouds"'), 'the outline became bookmarks');
  assert.ok(comicInfo.includes('<Title>Paper Planes: Take-off</Title>'), 'the PDF title is used');
  assert.ok(zipEntry(cbz, '0001.jpg').length > 1000, 'pages are named in order');
  // the book's own file stays one click away; the default download is the original too, as this CBZ is only in the conversion cache
  await openMore(page);
  await page.getByTestId('download-original').waitFor();
  await page.keyboard.press('Escape');
  const original = await page.evaluate(async (id) => {
    const r = await fetch(`/api/stripwolf/v1/books/${id}/file`);
    const bytes = new Uint8Array(await r.arrayBuffer());
    return { status: r.status, size: bytes.length, head: String.fromCharCode(...bytes.slice(0, 5)) };
  }, pdf.id);
  assert.deepEqual(original, { status: 200, size: fs.statSync(path.join(docsRoot, 'Paper Planes', 'Paper Planes 01.pdf')).size, head: '%PDF-' });
  // the comic EPUB as CBZ through the API: 202 while it is made, then 200
  const epubCbz = await waitFor(async () => {
    const r = await page.evaluate(async (id) => {
      const response = await fetch(`/api/stripwolf/v1/books/${id}/file?format=cbz`);
      return { status: response.status, size: (await response.arrayBuffer()).byteLength };
    }, epub.id);
    return r.status === 200 && r;
  }, 'the EPUB as CBZ', 60000);
  assert.ok(epubCbz.size > 1000);
});

step('conversions', async (state) => {
  const page = state.page;
  // the comic PDF and EPUB of Documents were converted ahead of time (StripWolf:ConvertOnScan), into the cache
  const overview = await waitFor(async () => {
    const o = (await api(page, 'GET', '/api/stripwolf/v1/admin/conversions')).json;
    return o && o.waiting === 0 && o.current === null && o.pinnedBytes > 0 && o;
  }, 'the conversions ahead of time', 120000);
  assert.equal(overview.convertOnScan, true);
  assert.equal(overview.notPreConverted, 0);
  assert.deepEqual(overview.failures, []);
  for (const name of ['Paper Planes 01', 'Paper Planes 02']) {
    const book = (await api(page, 'GET', `/api/stripwolf/v1/books?library_id=${state.docsLibrary}&unpaged=true`)).json.content.find((b) => b.name === name);
    assert.equal((await api(page, 'GET', `/api/stripwolf/v1/books/${book.id}/conversion`)).json.state, 'ready', name);
  }
  // a text book that cannot be converted is refused by "convert now"
  const ignored = (await api(page, 'GET', `/api/stripwolf/v1/admin/ignored?library_id=${state.docsLibrary}&search=Night`)).json.content[0];
  const undo409 = allow(409, /^\/api\/stripwolf\/v1\/admin\/conversions\/[^/]+$/);
  assert.equal((await api(page, 'POST', `/api/stripwolf/v1/admin/conversions/${ignored.id}`)).status, 409);
  undo409();

  await page.goto(`/admin/conversions?library=${state.docsLibrary}`);
  await page.getByTestId('conversion-current').getByText('No book is being converted right now.').waitFor();
  await page.getByText('No conversion failed.').waitFor();
  await page.getByTestId('conversion-waiting').getByText('No book is waiting.').waitFor();
  await shot(page, 'conversions');
  const mobile = await newPage(state.browser, 'conversions-mobile', { width: 390, height: 844 });
  await signIn(mobile, admin);
  await mobile.goto(`/admin/conversions?library=${state.docsLibrary}`);
  await mobile.getByTestId('conversion-current').waitFor();
  await shot(mobile, 'conversions');
  await assertNoOverflow(mobile, 'conversions');
  await mobile.context().close();
});

const solidRoot = path.join(path.dirname(path.resolve(libraryRoot)), 'solid');

step('solid-archives', async (state) => {
  const page = state.page;
  // a library of a solid CB7 and a solid CBR: detected at analysis and converted ahead of time into the cache
  await page.goto('/admin/libraries');
  await openNewLibraryEditor(page);
  await page.fill('#lib-name', 'Solid');
  await page.fill('#lib-root', solidRoot);
  const dialog = page.getByRole('dialog');
  // no write folder: nothing is stored, the conversions go into the cache
  await openLibrarySection(dialog, 'files');
  assert.equal(await dialog.getByTestId('convert-switch').isChecked(), false);
  assert.ok(await dialog.getByTestId('convert-solid-switch').isChecked(), 'solid archives are converted by default');
  const [created] = await Promise.all([
    page.waitForResponse((r) => r.url().endsWith('/api/stripwolf/v1/admin/libraries') && r.request().method() === 'POST'),
    dialog.getByRole('button', { name: 'Create' }).click(),
  ]);
  assert.equal(created.status(), 200);
  const library = (await created.json()).id;
  assert.equal((await created.json()).convertSolidArchives, true);
  const books = await waitFor(async () => {
    const list = (await api(page, 'GET', `/api/stripwolf/v1/books?library_id=${library}&unpaged=true`)).json?.content ?? [];
    return list.length === 2 && list.every((b) => b.media.status === 'READY') && list;
  }, 'the solid archive scan', 60000);
  assert.ok(books.every((b) => b.media.solid === true), 'both archives are solid');
  for (const book of books) {
    await waitFor(async () => (await api(page, 'GET', `/api/stripwolf/v1/books/${book.id}/conversion`)).json?.state === 'ready',
      `the conversion of ${book.name}`, 60000);
  }
  const overview = (await api(page, 'GET', '/api/stripwolf/v1/admin/conversions')).json;
  assert.deepEqual(overview.failures, []);

  // the book page says so; the reader shows its pages (now read from the CBZ)
  const book = books.find((b) => b.name === 'Solid Saga 01');
  await page.goto(`/book/${book.id}`);
  await page.getByTestId('format').getByText('Solid archive (converted)').waitFor();
  await page.getByTestId('download-cbz').waitFor();
  await shot(page, 'book-solid');
  await page.goto(`/book/${book.id}/read`);
  await page.locator('.viewport .page-img').first().waitFor();
  await waitFor(() => imagesLoaded(page, '.viewport .page-img'), 'first page of the solid archive');
  assert.equal((await readerState(page)).label, `1 / ${book.media.pagesCount}`);
  await page.keyboard.press('End');
  await waitFor(async () => (await readerState(page)).label === `${book.media.pagesCount} / ${book.media.pagesCount}`, 'the last page');
  await waitFor(() => imagesLoaded(page, '.viewport .page-img'), 'last page of the solid archive');

  // the library editor shows the switch with its hint
  const panel = await openLibraryPage(page, 'Solid');
  await panel.getByRole('button', { name: 'Edit' }).click();
  await openLibrarySection(page.getByRole('dialog'), 'files');
  await page.getByRole('dialog').getByTestId('convert-solid-switch').waitFor();
  await page.getByRole('dialog').getByText('Solid RAR and 7z archives must be unpacked').waitFor();
  await shot(page, 'library-editor-solid');
  await page.getByRole('dialog').getByRole('button', { name: 'Cancel' }).click();
});

step('library-convert', async (state) => {
  const page = state.page;
  // the read-only Documents library gets a write folder: the CBZs are stored there for the same books, which stay where they are
  const panel = await openLibraryPage(page, 'Documents');
  const before = (await api(page, 'GET', `/api/stripwolf/v1/books?library_id=${state.docsLibrary}&unpaged=true`)).json.content
    .filter((b) => b.name.startsWith('Paper Planes'));
  assert.equal(before.length, 2);
  await panel.getByRole('button', { name: 'Edit' }).click();
  const dialog = page.getByRole('dialog');
  await openLibrarySection(dialog, 'files');
  await dialog.getByTestId('convert-switch').check();
  await dialog.getByTestId('convert-place').getByText('Set a write folder above').waitFor();
  await dialog.getByTestId('write-path').fill(docsWriteRoot);
  await dialog.getByTestId('convert-place').getByText(`The CBZ files are stored in ${docsWriteRoot}/.stripwolf-converted.`).waitFor();
  assert.equal(await dialog.getByTestId('writable-switch').isChecked(), false, 'the root stays read-only');
  await shot(page, 'library-convert');
  await dialog.getByRole('button', { name: 'Save' }).click();
  await dialog.waitFor({ state: 'detached' });
  const library = (await api(page, 'GET', `/api/stripwolf/v1/admin/libraries/${state.docsLibrary}`)).json;
  assert.equal(library.convertToCbz, true);
  assert.equal(library.writable, false);
  assert.equal(library.writePath, docsWriteRoot);
  assert.ok(fs.statSync(docsWriteRoot).isDirectory(), 'the server created the write folder');
  await panel.getByTestId('library-write-folder').waitFor();
  await panel.getByTestId('library-conversion').getByText(`to CBZ, stored in ${docsWriteRoot} for the same books`).waitFor();
  await shot(page, 'library-write-folder');
  // the comic PDF and EPUB get a CBZ in the write folder; the books keep their ids and stay in Documents
  const stored = (name) => path.join(docsWriteRoot, '.stripwolf-converted', 'Paper Planes', name);
  await waitFor(async () => fs.existsSync(stored('Paper Planes 01.cbz')) && fs.existsSync(stored('Paper Planes 02.cbz')),
    'the library conversion', 120000);
  const pdf = before.find((b) => b.name === 'Paper Planes 01');
  await waitFor(async () => (await api(page, 'GET', `/api/stripwolf/v1/books/${pdf.id}/file-state`)).json?.converted === true, 'the stored CBZ recorded', 30000);
  assert.ok(fs.existsSync(path.join(docsRoot, 'Paper Planes', 'Paper Planes 01.pdf')), 'the original stays');
  const after = (await api(page, 'GET', `/api/stripwolf/v1/books?library_id=${state.docsLibrary}&unpaged=true`)).json.content
    .filter((b) => b.name.startsWith('Paper Planes'));
  assert.deepEqual(after.map((b) => b.id).sort(), before.map((b) => b.id).sort(), 'the same books, no copies');
  const uploads = (await api(page, 'GET', `/api/stripwolf/v1/books?library_id=${state.uploadsLibrary}&unpaged=true`)).json.content;
  assert.ok(!uploads.some((b) => b.name.startsWith('Paper Planes')), 'nothing lands in another library');
  await page.goto(`/book/${pdf.id}`);
  await page.getByText("stored it in the library's write folder").waitFor();
  await shot(page, 'book-converted-in-write-folder');
  // a rescan converts nothing twice
  const mtime = fs.statSync(stored('Paper Planes 01.cbz')).mtimeMs;
  await api(page, 'POST', `/api/stripwolf/v1/admin/libraries/${state.docsLibrary}/scan`);
  await page.waitForTimeout(3000);
  assert.equal(fs.statSync(stored('Paper Planes 01.cbz')).mtimeMs, mtime);
  const again = (await api(page, 'GET', `/api/stripwolf/v1/books?library_id=${state.docsLibrary}&unpaged=true`)).json.content
    .filter((b) => b.name.startsWith('Paper Planes'));
  assert.deepEqual(again.map((b) => b.id).sort(), before.map((b) => b.id).sort());
});

step('live-updates', async (state) => {
  // a book that appears during a session shows up without a reload: for the admin and for the child who may see the library
  const page = state.page;
  const series = (await api(page, 'GET', `/api/stripwolf/v1/series?library_id=${state.kidsLibrary}&unpaged=true`)).json.content[0];
  const books = 'section[aria-labelledby=books-head] .card:not([aria-hidden])';
  const opened = [];
  const kidPage = await newPage(state.browser, 'kid-live');
  await signIn(kidPage, reader);
  for (const p of [page, kidPage]) {
    const stream = p.waitForResponse((r) => r.url().endsWith('/api/stripwolf/v1/events') && r.status() === 200);
    await p.goto(`/series/${series.id}`);
    await stream;
    await p.locator(books).nth(1).waitFor();
    assert.equal(await p.locator(books).count(), 2);
    await p.evaluate(() => { window.__noReload = true; });
    opened.push(p);
  }
  const file = path.join(kidsRoot, 'Little Wolf', 'Little Wolf 03.cbz');
  fs.copyFileSync(path.join(kidsRoot, 'Little Wolf', 'Little Wolf 02.cbz'), file);
  const started = Date.now();
  assert.equal((await api(page, 'POST', `/api/stripwolf/v1/admin/libraries/${state.kidsLibrary}/scan`)).status, 202);
  for (const p of opened) {
    await waitFor(async () => (await p.locator(books).count()) === 3, 'the new book on the open series page', 30000);
    assert.equal(await p.evaluate(() => window.__noReload), true, 'the page was not reloaded');
  }
  timings.liveUpdateMs = Date.now() - started;
  await waitFor(() => imagesLoaded(page, `${books} .cover img`), 'the new book\'s cover');
  await shot(page, 'live-update');
  // and gone again when the file goes and the trash is emptied (a scan only marks the book deleted, as Komga)
  fs.unlinkSync(file);
  await api(page, 'POST', `/api/stripwolf/v1/admin/libraries/${state.kidsLibrary}/scan`);
  await waitFor(async () => (await api(page, 'GET', `/api/stripwolf/v1/series/${series.id}/books?unpaged=true`)).json.content.some((b) => b.deleted), 'the book marked deleted');
  await api(page, 'POST', `/api/stripwolf/v1/admin/libraries/${state.kidsLibrary}/empty-trash`);
  await waitFor(async () => (await page.locator(books).count()) === 2, 'the removed book gone from the open series page', 30000);
  await kidPage.context().close();
});

step('watch-for-changes', async (state) => {
  // the kids library watches its folder (on by default); a short settle time makes the test quick
  const page = state.page;
  const card = await openLibraryPage(page, 'Kids');
  await card.getByTestId('library-watch').getByText('On, imports changes after 1 min of quiet').waitFor();
  await card.getByRole('button', { name: 'Edit' }).click();
  const dialog = page.getByRole('dialog');
  // the settle time is in the Scanning section and only there while watching is on
  await openLibrarySection(dialog, 'scanning');
  const watch = dialog.getByTestId('watch-switch');
  assert.equal(await watch.isChecked(), true);
  await watch.uncheck();
  assert.equal(await dialog.getByTestId('watch-settle').count(), 0);
  await watch.check();
  await dialog.getByTestId('watch-settle').fill('2');
  const [saved] = await Promise.all([
    page.waitForResponse((r) => r.url().endsWith(`/api/stripwolf/v1/admin/libraries/${state.kidsLibrary}`) && r.request().method() === 'PATCH'),
    dialog.getByRole('button', { name: 'Save' }).click(),
  ]);
  assert.equal(saved.status(), 204);
  await card.getByTestId('library-watch').getByText('On, imports changes after 2 s of quiet').waitFor();
  const library = (await api(page, 'GET', `/api/stripwolf/v1/admin/libraries/${state.kidsLibrary}`)).json;
  assert.equal(library.watchForChanges, true);
  assert.equal(library.watchSettleSeconds, 2);
  // saving queued a scan; let it end (and the watcher restart with the new settle time)
  await waitFor(async () => (await api(page, 'GET', '/api/stripwolf/v1/admin/tasks/progress')).json.tasksPending === 0, 'the scan after saving');
  await page.waitForTimeout(1500);

  const byUrl = async (file) => {
    const books = (await api(page, 'GET', `/api/stripwolf/v1/books?library_id=${state.kidsLibrary}&unpaged=true`)).json.content;
    return books.find((b) => b.url === file);
  };
  // a new series folder copied in (first under a temporary name, as copy tools do): no "Scan" pressed
  const folder = path.join(kidsRoot, 'Wolf Pack');
  fs.mkdirSync(folder);
  const source = path.join(kidsRoot, 'Little Wolf', 'Little Wolf 02.cbz');
  const file = path.join(folder, 'Wolf Pack 01.cbz');
  fs.copyFileSync(source, file + '.part');
  fs.renameSync(file + '.part', file);
  const copied = Date.now();
  const added = await waitFor(async () => {
    const book = await byUrl(file);
    return book && book.media.status === 'READY' && book;
  }, 'the copied book imported by the watcher', 30000);
  timings.watchImportMs = Date.now() - copied;
  assert.ok(timings.watchImportMs >= 1800, `imported after ${timings.watchImportMs} ms, before the settle time`);
  // a series of its own (named after the folder; its title comes from the book's ComicInfo)
  assert.equal((await api(page, 'GET', `/api/stripwolf/v1/series/${added.seriesId}`)).json.name, 'Wolf Pack');
  // the scan of the changed folder is tracked like a scan
  const progress = (await api(page, 'GET', '/api/stripwolf/v1/admin/tasks/progress')).json.scans.find((s) => s.libraryId === state.kidsLibrary);
  assert.equal(progress.kind, 'CHANGES', JSON.stringify(progress));
  await card.getByTestId('scan-progress').getByText(/scan of changed folders/i).waitFor();
  await shot(page, 'watch-for-changes');

  // a rename keeps the book
  const renamed = path.join(folder, 'Wolf Pack 1.cbz');
  fs.renameSync(file, renamed);
  const after = await waitFor(async () => byUrl(renamed), 'the renamed book', 30000);
  assert.equal(after.id, added.id);
  assert.equal(after.deleted, false);

  // deleting the folder removes the book and the series
  fs.rmSync(folder, { recursive: true });
  await waitFor(async () => (await byUrl(renamed))?.deleted === true, 'the deleted book marked deleted', 30000);
  await api(page, 'POST', `/api/stripwolf/v1/admin/libraries/${state.kidsLibrary}/empty-trash`);
  await waitFor(async () => (await byUrl(renamed)) === undefined, 'the trash emptied');
});

step('scan-progress', async (state) => {
  // a scan large enough to watch: 900 books (hard links of the generated comics, so no disk space), while a child reads
  // (one book at a time this takes about ten seconds here)
  const page = state.page;
  const bulkRoot = path.join(path.dirname(path.resolve(libraryRoot)), 'bulk');
  const sources = fs.readdirSync(libraryRoot, { recursive: true }).filter((f) => f.endsWith('.cbz')).map((f) => path.join(libraryRoot, f));
  const total = 900;
  for (let i = 0; i < total; i++) {
    const folder = path.join(bulkRoot, `Bulk ${String(Math.floor(i / 20) + 1).padStart(2, '0')}`);
    fs.mkdirSync(folder, { recursive: true });
    fs.linkSync(sources[i % sources.length], path.join(folder, `Bulk ${String(i + 1).padStart(3, '0')}.cbz`));
  }
  // and the PDFs, EPUBs and solid archives of the earlier steps: two comics and two solid archives to convert, two text books to ignore
  const extras = [
    path.join(docsRoot, 'Paper Planes', 'Paper Planes 01.pdf'), path.join(docsRoot, 'Paper Planes', 'Paper Planes 02.epub'),
    path.join(docsRoot, 'Reading', 'Field Guide.pdf'), path.join(docsRoot, 'Reading', 'Night Train.epub'),
    path.join(solidRoot, 'Solid Saga', 'Solid Saga 01.cb7'), path.join(solidRoot, 'Solid Saga', 'Solid Saga 02.cbr'),
  ];
  fs.mkdirSync(path.join(bulkRoot, 'Bulk Docs'), { recursive: true });
  for (const file of extras) {
    fs.linkSync(file, path.join(bulkRoot, 'Bulk Docs', path.basename(file)));
  }
  const all = total + extras.length;
  const kidPage = await newPage(state.browser, 'kid-reading');
  await signIn(kidPage, reader);
  await page.goto('/admin/libraries');
  await page.getByRole('heading', { name: 'Libraries', level: 1 }).waitFor();

  // reading: one request after another keeps the server interactive, so the scan analyzes one book at a time
  let reading = true;
  const readLoop = (async () => {
    while (reading) {
      await api(kidPage, 'GET', '/api/stripwolf/v1/books?size=1', undefined, { asReader: true }).catch(() => {});
      await kidPage.waitForTimeout(150).catch(() => {});
    }
  })();
  try {
    // into the conversion cache (not the writable library of the upload steps)
    const created = await api(page, 'POST', '/api/stripwolf/v1/admin/libraries', { name: 'Bulk', root: bulkRoot, convertToCbz: false });
    assert.equal(created.status, 200);
    state.bulkLibrary = created.json.id;
    // the card's link: the list of running tasks above the cards links to the library too
    await page.locator(`#lib-${state.bulkLibrary}`).getByRole('link', { name: 'Bulk' }).waitFor();
    const panel = page.locator('section', { has: page.getByRole('link', { name: 'Bulk' }) }).getByTestId('scan-progress');
    await panel.and(page.locator('[data-phase=ANALYZING]')).waitFor({ timeout: 30000 });
    await page.locator('section', { has: page.getByRole('link', { name: 'Bulk' }) }).getByTestId('library-last-scan').locator('dt').getByText('Scanning now').waitFor();
    await panel.getByTestId('scan-count').getByText(new RegExp(`of ${all} books`)).waitFor();
    await panel.getByTestId('scan-throttled').getByText('Slowed down while someone reads').waitFor({ timeout: 10000 });
    // the endpoint agrees (asked while the panel shows the analysis, so the scan still runs)
    const running = (await api(page, 'GET', '/api/stripwolf/v1/admin/tasks/progress')).json.scans.find((s) => s.libraryId === state.bulkLibrary);
    assert.equal(running.running, true, JSON.stringify(running));
    assert.equal(running.booksTotal, all);
    assert.equal(running.throttled, true, JSON.stringify(running));
    await panel.getByTestId('scan-speed').getByText(/books\/s/).waitFor({ timeout: 10000 });
    await panel.getByTestId('scan-eta').getByText(/left|almost done/).waitFor({ timeout: 10000 });
    assert.match(await panel.getByTestId('scan-counts').innerText(), new RegExp(`${all} files found`));
    assert.match(await panel.getByTestId('scan-counts').innerText(), new RegExp(`${all} new`));
    // the navigation carries the percentage instead of the task count
    await page.getByTestId('scan-badge').getByText(/^\d+%$/).waitFor();
    const value = Number(await panel.locator('progress').getAttribute('value'));
    assert.ok(value >= 0 && value < total, `the bar: ${value}`);
    await shot(page, 'scan-progress');
  } finally {
    reading = false;
    await readLoop;
  }
  // without the reader it speeds up and ends; the panel keeps the result
  const panel = page.locator('section', { has: page.getByRole('link', { name: 'Bulk' }) }).getByTestId('scan-progress');
  await panel.and(page.locator('[data-phase=DONE]')).waitFor({ timeout: 120000 });
  await panel.getByTestId('scan-phase').getByText(/^Done in /).waitFor();
  const counts = await panel.getByTestId('scan-counts').innerText();
  assert.match(counts, new RegExp(`${all} files found`));
  assert.match(counts, new RegExp(`${all} new`));
  assert.match(counts, new RegExp(`${all} books analyzed`));
  assert.doesNotMatch(counts, /error/);
  assert.equal(await panel.getByTestId('scan-throttled').count(), 0);
  await waitFor(async () => (await page.getByTestId('scan-badge').count()) === 0, 'the navigation badge gone');
  // the two text books the scan kept out of the catalogue, and the conversions it queued, live until all four are done
  await panel.getByTestId('scan-ignored').getByText('2 ignored').waitFor();
  await panel.getByTestId('scan-converted').getByText('4 converted to CBZ').waitFor({ timeout: 120000 });
  // the library's totals, kept when no scan runs, link to the Conversions page and the ignored files list
  const section = await openLibraryPage(page, 'Bulk');
  await section.getByTestId('library-converted').getByText('4 converted, none left').waitFor({ timeout: 15000 });
  await section.getByTestId('library-ignored-count').getByText('2 kept out of the catalogue').waitFor();
  // the totals leave the ignored text books out
  await section.getByTestId('stat-books').getByText((all - 2).toLocaleString('en-US'), { exact: true }).waitFor({ timeout: 15000 });
  const done = (await api(page, 'GET', '/api/stripwolf/v1/admin/tasks/progress?libraries=true')).json;
  const scanned = done.scans.find((s) => s.libraryId === state.bulkLibrary);
  assert.deepEqual([scanned.booksIgnored, scanned.conversionsWaiting, scanned.conversionsRunning, scanned.conversionsDone, scanned.conversionsFailed], [2, 0, 0, 4, 0], JSON.stringify(scanned));
  const totals = done.libraries.find((l) => l.libraryId === state.bulkLibrary);
  assert.deepEqual([totals.convertible, totals.converted, totals.ignored], [4, 4, 2], JSON.stringify(totals));
  await shot(page, 'scan-progress-done');
  await section.getByTestId('library-ignored').getByRole('link', { name: 'Ignored files' }).click();
  await page.waitForURL(/admin\/libraries\/[^/]+\?tab=ignored$/);
  assert.equal(await page.getByTestId('library-name').innerText(), 'Bulk');
  await page.locator('tr[data-path="Bulk Docs/Field Guide.pdf"]').waitFor();
  // only the files of that library
  assert.equal(await page.locator('tr[data-path="Reading/Field Guide.pdf"]').count(), 0);
  await page.goto('/admin/libraries');
  await page.getByRole('heading', { name: 'Libraries', level: 1 }).waitFor();

  await kidPage.context().close();
  assert.equal((await api(page, 'DELETE', `/api/stripwolf/v1/admin/libraries/${state.bulkLibrary}`)).status, 204);
  fs.rmSync(bulkRoot, { recursive: true, force: true });
});

const barcodeRoot = path.join(path.dirname(path.resolve(libraryRoot)), 'barcodes');
const BARCODE_ISBN = '9783551712349';

step('barcodes-and-duplicates', async (state) => {
  const page = state.page;
  // a library whose first book has an ISBN barcode on its last page and no GTIN, plus an identical copy of it, another file with
  // the same ISBN in its ComicInfo and a book without any barcode; "ISBN from the barcode on the back cover" is on by default
  await page.goto('/admin/libraries');
  await openNewLibraryEditor(page);
  await page.fill('#lib-name', 'Back Covers');
  await page.fill('#lib-root', barcodeRoot);
  const dialog = page.getByRole('dialog');
  await openLibrarySection(dialog, 'details');
  await openLibrarySection(dialog, 'files');
  assert.ok(await dialog.getByTestId('import-barcode-isbn').isChecked(), 'barcode ISBNs are read by default (as Komga)');
  const convertSwitch = dialog.getByTestId('convert-switch');
  if (await convertSwitch.isChecked()) {
    await convertSwitch.uncheck();
  }
  const [created] = await Promise.all([
    page.waitForResponse((r) => r.url().endsWith('/api/stripwolf/v1/admin/libraries') && r.request().method() === 'POST'),
    dialog.getByRole('button', { name: 'Create' }).click(),
  ]);
  assert.equal(created.status(), 200);
  const library = (await created.json()).id;
  assert.equal((await created.json()).importBarcodeIsbn, true);

  // the background search runs after the scan: the original and its copy get the ISBN from the barcode
  const books = await waitFor(async () => {
    const list = (await api(page, 'GET', `/api/stripwolf/v1/books?library_id=${library}&unpaged=true`)).json?.content ?? [];
    const copies = list.filter((b) => b.name.startsWith('Back Covers 001'));
    return list.length === 4 && copies.length === 2 && copies.every((b) => b.metadata.isbn === BARCODE_ISBN) && list;
  }, 'the ISBNs read from the back covers', 60000);
  const byName = Object.fromEntries(books.map((b) => [b.name, b]));
  assert.equal(byName['Back Covers 001'].metadata.isbnSource, 'BARCODE');
  assert.equal(byName['Back Covers 001 (copy)'].metadata.isbnSource, 'BARCODE');
  assert.deepEqual([byName['Back Covers 002'].metadata.isbn, byName['Back Covers 002'].metadata.isbnSource], [BARCODE_ISBN, 'COMICINFO']);
  assert.deepEqual([byName['Back Covers 003'].metadata.isbn, byName['Back Covers 003'].metadata.isbnSource], ['', null]);

  // the book page shows the ISBN with its source, and it finds the other books with that ISBN
  await page.goto(`/book/${byName['Back Covers 001'].id}`);
  await page.getByTestId('book-isbn').getByText(BARCODE_ISBN).waitFor();
  assert.match(await page.getByTestId('book-isbn-source').innerText(), /from a printed barcode/);
  await page.goto(`/search?q=${encodeURIComponent('978-3-551-71234-9')}`);
  await page.getByRole('heading', { name: 'Books (3)' }).waitFor();
  const results = page.locator('#main .card-title'); // with the book's number in front
  assert.equal(await results.filter({ hasText: 'Back Covers 2' }).count(), 1, 'the book with the ISBN in its ComicInfo');
  assert.equal(await results.filter({ hasText: 'Back Covers 3' }).count(), 0, 'not the book without an ISBN');

  // the library card counts the identified books and links its duplicates
  const hd = await newPage(state.browser, 'admin-hidpi', { width: 1280, height: 800 }, { deviceScaleFactor: 2 });
  await signIn(hd, admin);
  const card = await openLibraryPage(hd, 'Back Covers');
  // the counts once every back cover was read (no "still to read" left)
  await waitFor(async () => (await card.getByTestId('library-identified').innerText()) === '3 of 4 books (75 %)',
    'the identified books on the library card', 60000);
  await card.getByTestId('scan-barcodes-read').getByText('3 books read').waitFor();
  await card.getByTestId('scan-barcodes-found').getByText('2 ISBNs found').waitFor();
  const chip = card.getByTestId('library-duplicates');
  await chip.getByText('2 groups of duplicates').waitFor();
  await card.scrollIntoViewIfNeeded();
  await shotElement(card, 'library-card-isbn@2x');
  // "How?" opens the statistics: how each book was identified
  await card.getByTestId('library-identified-how').click();
  await hd.waitForURL(/\/statistics$/);
  const identification = hd.getByTestId('details-identification');
  await identification.getByTestId('details-identified').getByText('3 of 4 books identified').waitFor();
  assert.equal(await identification.getByTestId('details-identified-share').innerText(), '75 %');
  assert.equal(await identification.locator('[data-way=ISBN-BARCODE] td').innerText(), '2 50 %');
  assert.equal(await identification.locator('[data-way=ISBN-COMICINFO] td').innerText(), '1 25 %');
  assert.equal(await identification.getByTestId('details-unidentified').locator('td').innerText(), '1 25 %');
  await shotElement(identification, 'library-identification@2x');
  // the number of books not identified opens them in "Find books"
  await identification.getByTestId('details-unidentified-link').click();
  await hd.waitForURL(/\/books\/search\?library=[^&]+&identified=no$/);
  await waitFor(async () => (await hd.locator('[data-testid=book-search-table] tbody tr').count()) === 1, 'the one book that is not identified');
  await hd.locator('[data-testid=book-search-table] .book-title', { hasText: 'Back Covers 3' }).waitFor();
  await hd.goBack();
  await identification.waitFor();
  await hd.goBack();
  await chip.getByRole('link').click();
  await hd.waitForURL(/libraries\/[^/]+\?tab=duplicates$/);
  const groups = hd.getByTestId('dup-group');
  await waitFor(async () => (await groups.count()) === 2, 'two groups of duplicates');
  const file = hd.locator('[data-testid=dup-group][data-reason=FILE]');
  const isbn = hd.locator(`[data-testid=dup-group][data-reason=ISBN][data-key="${BARCODE_ISBN}"]`);
  assert.deepEqual((await file.getByTestId('dup-path').allInnerTexts()).sort(),
    ['Back Covers: Back Covers/Back Covers 001 (copy).cbz', 'Back Covers: Back Covers/Back Covers 001.cbz']);
  assert.equal(await isbn.getByTestId('dup-book').count(), 3);
  assert.equal(await hd.locator(`[data-testid=dup-book][data-book="${byName['Back Covers 003'].id}"]`).count(), 0);
  await hd.getByTestId('dup-reason-ISBN').click();
  await waitFor(async () => (await groups.count()) === 1 && (await isbn.count()) === 1, 'only the ISBN group');
  await hd.getByTestId('dup-reason-ALL').click();
  await waitFor(async () => (await groups.count()) === 2, 'both groups again');
  await shot(hd, 'duplicates@2x');
  // the others are compared with the first book of the group
  assert.equal(await isbn.getByTestId('dup-compare').count(), 2);
  await file.getByTestId('dup-compare').click();
  await hd.waitForURL(/\/compare\//);
  await waitFor(() => imagesLoaded(hd, '.compare-sheet img'), 'both copies');
  await hd.keyboard.press('Escape');
  await hd.waitForURL(/tab=duplicates/);
  // each book links to its page
  await file.getByRole('link', { name: 'Back Covers 1' }).first().click();
  await hd.waitForURL(/\/book\//);
  await hd.context().close();

  // the card of the list leads straight to what waits; the tabs of the library's page say how much, and the back button keeps to them
  await page.goto('/admin/libraries');
  const listed = page.locator(`[data-testid=library-card][data-library="${library}"]`);
  await listed.locator('[data-testid=library-waiting-view][data-view=duplicates]').getByRole('link').click();
  await page.waitForURL(new RegExp(`admin/libraries/${library}\\?tab=duplicates$`));
  const tab = (key) => page.locator(`[data-testid=library-tab][data-tab=${key}]`);
  await tab('cleanup').getByTestId('library-tab-count').waitFor();
  await tab('series').click();
  await page.waitForURL(new RegExp(`admin/libraries/${library}\\?tab=loose-books$`));
  await tab('import').click();
  await page.getByTestId('import-no-folders').waitFor();
  await page.goBack();
  await page.goBack();
  await page.locator('[data-testid=library-view][data-view=duplicates]').waitFor();
  // the earlier addresses lead to the same place; without a library the Libraries page asks for it
  for (const earlier of [`/admin/duplicates?library=${library}`, `/admin/libraries?tab=duplicates&library=${library}`]) {
    await page.goto(earlier);
    await page.waitForURL(new RegExp(`admin/libraries/${library}\\?tab=duplicates$`));
  }
  await page.goto('/admin/duplicates');
  await page.getByTestId('library-choice').filter({ hasText: 'Back Covers' }).click();
  await page.waitForURL(new RegExp(`admin/libraries/${library}\\?tab=duplicates$`));
  // what belongs to no single library stays on the Libraries page
  await page.goto('/admin/libraries');
  await page.locator('[data-testid=libraries-tab][data-tab=sync]').click();
  await page.getByTestId('sync-empty').waitFor();
  // a library that does not exist says so, and the library's series lead to its page
  await page.goto('/admin/libraries/NOSUCH');
  await page.getByTestId('library-gone').waitFor();
  await page.goto(`/libraries/${library}`);
  await page.getByTestId('browse-manage').click();
  await page.waitForURL(new RegExp(`admin/libraries/${library}$`));
  await page.goto('/admin/libraries');
  assert.equal((await api(page, 'DELETE', `/api/stripwolf/v1/admin/libraries/${library}`)).status, 204);
});

const imprintRoot = path.join(path.dirname(path.resolve(libraryRoot)), 'imprints');
const IMPRINT_ISBN = '9783161484100';

step('ocr-imprint-isbn', async (state) => {
  const page = state.page;
  // a library with "ISBN from the imprint page (text recognition)" switched on (off by default): a book whose fourth page is an
  // imprint page with "ISBN: 978-3-16-148410-0" and no barcode, and a book without one
  await page.goto('/admin/libraries');
  await openNewLibraryEditor(page);
  await page.fill('#lib-name', 'Imprints');
  await page.fill('#lib-root', imprintRoot);
  const dialog = page.getByRole('dialog');
  await openLibrarySection(dialog, 'details');
  await openLibrarySection(dialog, 'files');
  const ocr = dialog.getByTestId('import-ocr-isbn');
  assert.ok(!(await ocr.isChecked()), 'OCR is off by default');
  await ocr.check();
  const convertSwitch = dialog.getByTestId('convert-switch');
  if (await convertSwitch.isChecked()) {
    await convertSwitch.uncheck();
  }
  await ocr.scrollIntoViewIfNeeded();
  await shot(page, 'library-editor-ocr');
  const [created] = await Promise.all([
    page.waitForResponse((r) => r.url().endsWith('/api/stripwolf/v1/admin/libraries') && r.request().method() === 'POST'),
    dialog.getByRole('button', { name: 'Create' }).click(),
  ]);
  assert.equal(created.status(), 200);
  const library = (await created.json()).id;
  assert.equal((await created.json()).importOcrIsbn, true);

  // after the scan and the barcode search, the imprint page is read
  const books = await waitFor(async () => {
    const list = (await api(page, 'GET', `/api/stripwolf/v1/books?library_id=${library}&unpaged=true`)).json?.content ?? [];
    return list.length === 2 && list.some((b) => b.metadata.isbn === IMPRINT_ISBN) && list;
  }, 'the ISBN read from the imprint page', 90000);
  const byName = Object.fromEntries(books.map((b) => [b.name, b]));
  assert.equal(byName['Harbor Tales 001'].metadata.isbnSource, 'OCR');
  assert.deepEqual([byName['Harbor Tales 002'].metadata.isbn, byName['Harbor Tales 002'].metadata.isbnSource], ['', null]);

  // the book page shows the ISBN with its source
  await page.goto(`/book/${byName['Harbor Tales 001'].id}`);
  await page.getByTestId('book-isbn').getByText(IMPRINT_ISBN).waitFor();
  assert.match(await page.getByTestId('book-isbn-source').innerText(), /read by text recognition on the imprint page/);
  await shot(page, 'book-isbn-ocr');

  // the library card counts it and shows the OCR search
  const hd = await newPage(state.browser, 'admin-hidpi-ocr', { width: 1280, height: 800 }, { deviceScaleFactor: 2 });
  await signIn(hd, admin);
  const card = await openLibraryPage(hd, 'Imprints');
  await waitFor(async () => (await card.getByTestId('library-identified').innerText()) === '1 of 2 books (50 %)',
    'the identified books on the library card', 60000);
  await card.getByTestId('scan-ocr-read').getByText('imprint pages of 2 books read').waitFor();
  await card.getByTestId('scan-ocr-found').getByText('1 ISBN found').waitFor();
  await card.scrollIntoViewIfNeeded();
  await shotElement(card, 'library-card-ocr@2x');
  await hd.context().close();

  // "Find books" lists it by its ISBN source
  await page.goto('/books/search?isbnSource=OCR');
  await page.locator('#main').getByText('Harbor Tales 1', { exact: true }).waitFor();
  await shot(page, 'find-books-ocr');
  assert.equal((await api(page, 'DELETE', `/api/stripwolf/v1/admin/libraries/${library}`)).status, 204);
});

const repairRoot = path.join(path.dirname(path.resolve(libraryRoot)), 'repair');

step('check-again', async (state) => {
  const page = state.page;
  // a damaged comic that is later repaired in place with the same size and modification time (as a copy that keeps the
  // dates would): a scan does not notice that, "Check again" on the ignored files list reads just that file again
  const good = fs.readFileSync(fs.readdirSync(libraryRoot, { recursive: true })
    .map((name) => path.join(libraryRoot, name)).find((file) => file.endsWith('.cbz')));
  const file = path.join(repairRoot, 'Repair Me', 'Repair Me 01.cbz');
  const time = new Date('2026-01-02T03:04:05Z');
  fs.mkdirSync(path.dirname(file), { recursive: true });
  // the archive's directory at its end is overwritten: a damaged ZIP
  fs.writeFileSync(file, Buffer.concat([good.subarray(0, good.length - 256), Buffer.alloc(256)]));
  fs.utimesSync(file, time, time);
  const created = await api(page, 'POST', '/api/stripwolf/v1/admin/libraries', { name: 'Repair', root: repairRoot, convertToCbz: false });
  assert.equal(created.status, 200);
  const library = created.json.id;
  const listed = async () => (await api(page, 'GET', `/api/stripwolf/v1/admin/ignored?library_id=${library}`)).json?.content ?? [];
  await waitFor(async () => (await listed()).some((f) => f.reason === 'UNREADABLE'), 'the damaged file on the ignored files list', 30000);

  // "Check again" on the still damaged file runs at once, also while the background work is paused: the row says so with its time
  await page.goto(`/admin/ignored?library=${library}`);
  const row = page.getByTestId('ignored-table').locator('tr[data-path="Repair Me/Repair Me 01.cbz"]');
  await row.getByText('Unreadable').waitFor();
  await row.getByTestId('last-read').waitFor();
  assert.equal((await api(page, 'POST', '/api/stripwolf/v1/admin/tasks/pause')).status, 204);
  try {
    await row.getByTestId('check-again').click();
    await row.locator('[data-testid="check-state"][data-state="STILL_FAILING"]').waitFor({ timeout: 20000 });
  } finally {
    assert.equal((await api(page, 'POST', '/api/stripwolf/v1/admin/tasks/resume')).status, 204);
  }
  assert.match(await row.getByTestId('check-state').innerText(), /^Checked again \d{4}-\d\d-\d\d \d\d:\d\d: still failing$/);
  assert.ok(!(await row.getByTestId('check-again').isDisabled()), 'the button is back once the check ran');
  await shot(page, 'ignored-check-still-failing');

  // the repair keeps size and time: a scan leaves the file as it is
  fs.writeFileSync(file, good);
  fs.utimesSync(file, time, time);
  assert.equal((await api(page, 'POST', `/api/stripwolf/v1/admin/libraries/${library}/scan`)).status, 202);
  await waitFor(async () => (await api(page, 'GET', '/api/stripwolf/v1/admin/tasks/progress')).json.tasksPending === 0, 'the scan of the repaired file', 30000);
  assert.equal((await listed())[0]?.reason, 'UNREADABLE', 'a scan does not read a file with the same size and time again');

  // "Check again" reads it again: the row goes with a note, and the book is readable
  await page.goto(`/admin/ignored?library=${library}`);
  await row.getByText('Unreadable').waitFor();
  await shot(page, 'ignored-check-again');
  await row.getByTestId('check-again').click();
  await row.waitFor({ state: 'detached', timeout: 20000 });
  await page.getByText('Repair Me 01 can be read now and is back in the catalogue.').waitFor({ timeout: 10000 });
  await page.getByText('No ignored files').or(page.getByText('Nothing matches these filters.')).first().waitFor();
  const books = (await api(page, 'GET', `/api/stripwolf/v1/books?library_id=${library}&unpaged=true`)).json.content;
  assert.equal(books.length, 1);
  assert.equal(books[0].media.status, 'READY', JSON.stringify(books[0].media));
});

const recheckRoot = path.join(path.dirname(path.resolve(libraryRoot)), 'recheck');

step('check-all-again', async (state) => {
  const page = state.page;
  // a PDF the server cannot classify and two text PDFs (written by libgen): "Check again" is offered on all three, and
  // "Check all again" reads every listed file again with today's rules (here they stay as they are)
  const created = await api(page, 'POST', '/api/stripwolf/v1/admin/libraries', { name: 'Recheck', root: recheckRoot, convertToCbz: false });
  assert.equal(created.status, 200);
  const library = created.json.id;
  const listed = async () => (await api(page, 'GET', `/api/stripwolf/v1/admin/ignored?library_id=${library}`)).json?.content ?? [];
  await waitFor(async () => (await listed()).length === 3, 'the three PDFs on the ignored files list', 30000);

  await page.goto(`/admin/ignored?library=${library}`);
  const table = page.getByTestId('ignored-table');
  const shapes = table.locator('tr[data-path="Odd Shapes/Odd Shapes 01.pdf"]');
  const notes = table.locator('tr[data-path="Notes/Field Notes.pdf"]');
  await shapes.getByText('Needs a look').waitFor();
  await notes.getByTestId('check-again').waitFor();
  assert.ok(await shapes.getByTestId('check-again').isVisible(), '"Check again" on a file that needs a look');
  // all reasons: the button does not know the number; one reason chosen: it does
  await page.getByTestId('check-all-again').waitFor();
  await page.getByTestId('reason-TEXT_BOOK').click();
  await page.getByTestId('check-all-again').getByText('Check all 2 again').waitFor();
  await page.getByTestId('reason-TEXT_BOOK').click();
  await page.getByTestId('check-all-again').getByText('Check all again').waitFor();
  await shot(page, 'ignored-check-all-again');

  assert.equal((await api(page, 'POST', '/api/stripwolf/v1/admin/tasks/pause')).status, 204);
  try {
    await page.getByTestId('check-all-again').click();
    await page.getByRole('dialog').getByText('every listed file').waitFor();
    await shot(page, 'ignored-check-all-confirm');
    await page.getByRole('dialog').getByRole('button', { name: 'Check all again' }).click();
    await page.getByText('3 files queued to be read again.').waitFor({ timeout: 10000 });
    for (const row of [shapes, notes]) {
      await row.locator('[data-testid="check-state"][data-state="PAUSED"]').waitFor({ timeout: 10000 });
    }
    assert.ok((await listed()).every((f) => f.check === 'PAUSED'), 'every file waits for the paused background work');
    await shot(page, 'ignored-check-all-queued');
  } finally {
    assert.equal((await api(page, 'POST', '/api/stripwolf/v1/admin/tasks/resume')).status, 204);
  }
  for (const row of [shapes, notes]) {
    await row.locator('[data-testid="check-state"][data-state="STILL_FAILING"]').waitFor({ timeout: 30000 });
  }
  assert.match(await shapes.getByTestId('check-state').innerText(), /^Checked again \d{4}-\d\d-\d\d \d\d:\d\d: no change$/);
  await shot(page, 'ignored-check-all-done');
  assert.equal((await api(page, 'DELETE', `/api/stripwolf/v1/admin/libraries/${library}`)).status, 204);
});

const letteredRoot = path.join(path.dirname(path.resolve(libraryRoot)), 'lettered');

step('needs-a-look-why', async (state) => {
  const page = state.page;
  // a digital comic lettered as text over its art is a comic; its extras with running text over pictures need a look, and the
  // ignored files list says why (both written by libgen)
  const created = await api(page, 'POST', '/api/stripwolf/v1/admin/libraries', { name: 'Lettered', root: letteredRoot, convertToCbz: false });
  assert.equal(created.status, 200);
  const library = created.json.id;
  const books = await waitFor(async () => {
    const list = (await api(page, 'GET', `/api/stripwolf/v1/books?library_id=${library}&unpaged=true`)).json?.content ?? [];
    return list.length === 2 && list.every((b) => b.media.status === 'READY') && list;
  }, 'the lettered library scan', 30000);
  const comic = books.find((b) => b.name === 'Night Shift 01');
  assert.equal(comic.media.contentKind, 'COMIC', 'the lettered comic is a comic');
  const file = await waitFor(async () => {
    const list = (await api(page, 'GET', `/api/stripwolf/v1/admin/ignored?library_id=${library}`)).json?.content ?? [];
    return list.length === 1 && list[0].samples && list[0];
  }, 'only the extras on the ignored files list', 30000);
  assert.equal(file.path, 'Night Shift/Night Shift Extras.pdf');
  assert.equal(file.reason, 'NEEDS_A_LOOK');
  assert.deepEqual(file.samples.map((s) => [s.page, s.kind, s.pictures, s.wideLines]),
    [[1, 'COMIC', 100, 0], [2, 'COMIC', 100, 0], [3, 'TEXT', 100, 8], [4, 'COMIC', 100, 0], [5, 'TEXT', 100, 12], [6, 'COMIC', 100, 0]]);

  await page.goto(`/admin/ignored?library=${library}`);
  const row = page.getByTestId('ignored-table').locator('tr[data-path="Night Shift/Night Shift Extras.pdf"]');
  const samples = row.getByTestId('samples');
  await samples.getByText('Looked at 6 pages: 4 comic, 2 text, 0 unclear. A comic needs 5 comic pages.').waitFor();
  await samples.getByText('Pages looked at').click();
  const items = samples.locator('li');
  assert.match(await items.nth(0).innerText(), /^Page 1\s*comic page\s*lettering: \d+ characters in short lines$/);
  assert.match(await items.nth(2).innerText(), /^Page 3\s*text page\s*8 lines of running text \(\d+ characters\) on a full-page picture$/);
  assert.equal(await items.nth(2).getByRole('link').getAttribute('href'), `book/${file.id}/read?page=3`);
  await shot(page, 'ignored-needs-a-look-why');

  const mobile = await newPage(state.browser, 'needs-a-look-why-phone', { width: 390, height: 844 });
  try {
    await signIn(mobile, admin);
    await mobile.goto(`/admin/ignored?library=${library}`);
    const phoneSamples = mobile.getByTestId('samples');
    await phoneSamples.getByText('Pages looked at').click();
    await phoneSamples.locator('li').nth(5).waitFor();
    await assertNoOverflow(mobile, 'the ignored files list with the sampled pages on a phone');
    await shot(mobile, 'ignored-needs-a-look-why');
  } finally {
    await mobile.context().close();
  }

  await items.nth(2).getByRole('link').click();
  await waitFor(async () => (await readerState(page)).label?.startsWith('3 / 6'), 'the reader on page 3');
  // away from the reader first: it still loads pages, which are gone with the library
  await page.goto('/admin/libraries');
  assert.equal((await api(page, 'DELETE', `/api/stripwolf/v1/admin/libraries/${library}`)).status, 204);
});

const panelsRoot = path.join(path.dirname(path.resolve(libraryRoot)), 'panels');

step('reader-panels', async (state) => {
  const page = state.page;
  // a comic with an ACBF document: its frames are the panels of pages 1 (two) and 3 (one), page 2 has none
  const created = await api(page, 'POST', '/api/stripwolf/v1/admin/libraries', { name: 'Panels', root: panelsRoot, convertToCbz: false });
  assert.equal(created.status, 200);
  const library = created.json.id;
  const book = await waitFor(async () => {
    const list = (await api(page, 'GET', `/api/stripwolf/v1/books?library_id=${library}&unpaged=true`)).json?.content ?? [];
    return list.length === 1 && list[0].media.status === 'READY' && list[0];
  }, 'the panels library scan', 30000);
  const panels = (await api(page, 'GET', `/api/stripwolf/v1/books/${book.id}/panels`)).json;
  assert.deepEqual(panels.pages.map((p) => [p.number, p.source, p.panels.length]), [[1, 'ACBF', 2], [3, 'ACBF', 1]]);
  const found = (await api(page, 'POST', '/api/stripwolf/v1/books/list?unpaged=true', { condition: { panels: { operator: 'is', value: 'REVIEWED' } } })).json;
  assert.deepEqual(found.content.map((b) => b.id), [book.id]);

  const panelState = () => page.evaluate(() => ({
    on: document.querySelector('.reader[data-panel]') !== null,
    masks: document.querySelectorAll('.panel-mask').length,
    shaped: document.querySelectorAll('.panel-mask.shaped .panel-outline path').length,
    label: document.querySelector('.page-no')?.textContent?.replace(/\s+/g, ' ').trim(),
  }));
  await page.goto(`/book/${book.id}/read`);
  await waitFor(async () => (await readerState(page)).label?.startsWith('1 / 3'), 'reader on page 1');
  await waitFor(() => imagesLoaded(page, '.viewport .page-img'), 'page 1 image');
  await page.getByTestId('panel-view').waitFor();
  assert.equal((await panelState()).on, false, 'panel by panel is off until chosen');
  await page.keyboard.press('p');
  await waitFor(async () => { const s = await panelState(); return s.on && s.masks === 1 && s.shaped === 0 && s.label === '1 / 3 · 1/2'; }, 'the first panel (a box)');
  await waitFor(async () => (await zoomState(page)).s > 1.5, 'zoomed onto the first panel');
  await page.waitForTimeout(400);
  await shot(page, 'reader-panels');
  // the next panel, then the next page without panels (whole, not zoomed), then the panel of page 3
  await page.keyboard.press('ArrowRight');
  await waitFor(async () => (await panelState()).label === '1 / 3 · 2/2', 'the second panel');
  await page.keyboard.press('ArrowRight');
  await waitFor(async () => { const s = await panelState(); return s.label === '2 / 3' && s.masks === 0; }, 'page 2 whole');
  await waitFor(async () => (await zoomState(page)).s === 1, 'page 2 not zoomed');
  await page.keyboard.press('ArrowRight');
  // page 3's frame is slanted: the darkening follows its outline
  await waitFor(async () => { const s = await panelState(); return s.label === '3 / 3 · 1/1' && s.masks === 1 && s.shaped === 1; }, 'the slanted panel of page 3');
  await page.waitForTimeout(400);
  await shot(page, 'reader-panels-outline');
  // back: page 2, then the last panel of page 1; a click in the left third goes back too
  await page.keyboard.press('ArrowLeft');
  await waitFor(async () => (await panelState()).label === '2 / 3', 'back to page 2');
  await page.keyboard.press('ArrowLeft');
  await waitFor(async () => (await panelState()).label === '1 / 3 · 2/2', 'back to the last panel of page 1');
  const box = await page.locator('.viewport').boundingBox();
  await page.mouse.click(box.x + box.width * 0.1, box.y + box.height / 2);
  await waitFor(async () => (await panelState()).label === '1 / 3 · 1/2', 'a click in the left third');
  // off again: the whole page
  await page.getByTestId('panel-view').click();
  await waitFor(async () => { const s = await panelState(); return !s.on && s.masks === 0 && s.label === '1 / 3'; }, 'panel by panel off');
  await waitFor(async () => !(await zoomState(page)).zoomed, 'the whole page again');
});

step('panel-editor', async (state) => {
  const page = state.page;
  // the panel editor on the book of reader-panels: page 2 has no panels, page 3 one slanted ACBF frame
  const library = (await api(page, 'GET', '/api/stripwolf/v1/libraries')).json.find((l) => l.name === 'Panels').id;
  const book = (await api(page, 'GET', `/api/stripwolf/v1/books?library_id=${library}&unpaged=true`)).json.content[0];
  await page.goto(`/book/${book.id}`);
  await openMore(page);
  await page.getByTestId('edit-panels').click();
  await page.waitForURL(`**/book/${book.id}/panels`);
  await page.locator('[data-keys="on"]').waitFor();
  const shown = () => page.evaluate(() => ({
    panels: document.querySelectorAll('.pe-svg .pe-panel').length,
    polygons: document.querySelectorAll('.pe-svg polygon.pe-panel').length,
    page: document.querySelector('[data-testid="pe-page"]')?.textContent?.trim(),
    status: document.querySelector('[data-testid="pe-status"]')?.textContent?.trim(),
  }));
  await waitFor(async () => (await shown()).panels === 2, 'the two ACBF panels of page 1');
  await page.keyboard.press('n');
  await waitFor(async () => { const s = await shown(); return s.page === 'Page 2 of 3' && s.panels === 0; }, 'page 2 without panels');
  await waitFor(() => imagesLoaded(page, '.pe-img'), 'page 2 image');
  // draw two panels: the top and the bottom half
  const box = await page.locator('.pe-img').boundingBox();
  const drag = async (x1, y1, x2, y2) => {
    await page.mouse.move(box.x + box.width * x1, box.y + box.height * y1);
    await page.mouse.down();
    await page.mouse.move(box.x + box.width * x2, box.y + box.height * y2, { steps: 5 });
    await page.mouse.up();
  };
  await drag(0.05, 0.55, 0.95, 0.95);
  await drag(0.05, 0.05, 0.95, 0.45);
  await waitFor(async () => (await shown()).panels === 2, 'two panels drawn');
  // O sorts them into reading order: the top one first
  await page.keyboard.press('o');
  await waitFor(async () => {
    const p = (await api(page, 'GET', `/api/stripwolf/v1/books/${book.id}/panels`)).json.pages.find((x) => x.number === 2);
    return p && p.source === 'EDITED' && !p.reviewed && p.panels.length === 2 && p.panels[0].y < 0.1;
  }, 'saved in reading order, not checked yet', 10000);
  await shot(page, 'panel-editor');
  // Enter: checked and the next page
  await page.keyboard.press('Enter');
  await waitFor(async () => { const s = await shown(); return s.page === 'Page 3 of 3' && s.polygons === 1; }, 'page 3 with its slanted ACBF panel');
  const page2 = (await api(page, 'GET', `/api/stripwolf/v1/books/${book.id}/panels`)).json.pages.find((x) => x.number === 2);
  assert.equal(page2.reviewed, true);
  // S makes it one whole-page panel, Ctrl+Z brings the outline back
  await page.keyboard.press('s');
  await waitFor(async () => { const s = await shown(); return s.panels === 1 && s.polygons === 0; }, 'one whole-page panel');
  await page.keyboard.press('Control+z');
  await waitFor(async () => (await shown()).polygons === 1, 'undo');
  await waitFor(async () => /^Saved/.test((await shown()).status ?? ''), 'saved after the undo', 10000);
  // the polygon tool: four clicks below the slanted panel, a click on the first corner closes the outline
  await waitFor(() => imagesLoaded(page, '.pe-img'), 'page 3 image');
  const box3 = await page.locator('.pe-img').boundingBox();
  const at = (x, y) => [box3.x + box3.width * x, box3.y + box3.height * y];
  const page3 = async () => (await api(page, 'GET', `/api/stripwolf/v1/books/${book.id}/panels`)).json.pages.find((x) => x.number === 3);
  await page.keyboard.press('t');
  await waitFor(async () => (await page.getByTestId('pe-polygon-tool').getAttribute('aria-pressed')) === 'true', 'the polygon tool on');
  for (const [x, y] of [[0.1, 0.86], [0.9, 0.86], [0.9, 0.98], [0.1, 0.98]]) await page.mouse.click(...at(x, y));
  await waitFor(() => page.evaluate(() => document.querySelectorAll('.pe-svg .pe-draft-point').length === 4), 'four corners placed');
  await shot(page, 'panel-editor-polygon');
  await page.mouse.click(...at(0.1, 0.86));
  await waitFor(async () => { const s = await shown(); return s.panels === 2 && s.polygons === 2; }, 'the outline closed into a panel');
  await waitFor(async () => (await page3())?.panels[1]?.points?.length === 4, 'the outline saved with its 4 corners', 10000);
  // a double click on its top edge adds a corner, Alt+click on a corner removes one
  await page.mouse.dblclick(...at(0.5, 0.88));
  await waitFor(async () => (await page3())?.panels[1]?.points?.length === 5, 'a corner added on the edge', 10000);
  await page.keyboard.down('Alt');
  await page.mouse.click(...at(0.9, 0.98));
  await page.keyboard.up('Alt');
  await waitFor(async () => (await page3())?.panels[1]?.points?.length === 4, 'a corner removed', 10000);
  await page.keyboard.press('t');
  // undo the three changes: the page is as before
  for (let i = 0; i < 3; i++) await page.keyboard.press('Control+z');
  await waitFor(async () => { const s = await shown(); return s.panels === 1 && s.polygons === 1; }, 'undone');
  await waitFor(async () => (await page3())?.panels.length === 1, 'the undo saved', 10000);
  // the reader reads the drawn panels of page 2
  await page.goto(`/book/${book.id}/read?page=2`);
  await page.getByTestId('panel-view').click();
  await waitFor(async () => (await readerState(page)).label?.startsWith('2 / 3'), 'reader on page 2');
  await waitFor(async () => (await page.getByTestId('panel-no').textContent()).trim() === '· 1/2', 'the first drawn panel');
  await page.getByTestId('panel-view').click();

  // page 3 is the back cover, set in the side bar and saved at once
  await page.goto(`/book/${book.id}/panels?page=3`);
  await page.getByTestId('pe-page-type').selectOption('BackCover');
  await waitFor(async () => (await api(page, 'GET', `/api/stripwolf/v1/books/${book.id}/pages`)).json[2].type === 'BackCover', 'the page type saved');

  // from the reader into the editor on the page on screen, and back: the page marked as an advertisement is passed over
  await page.goto(`/book/${book.id}/read?page=1`);
  await waitFor(async () => (await readerState(page)).label?.startsWith('1 / 3'), 'reader on page 1');
  await page.locator('.reader[data-keys="on"]').waitFor();
  await page.keyboard.press('ArrowRight');
  await waitFor(async () => (await readerState(page)).label?.startsWith('2 / 3'), 'reader on page 2');
  await waitFor(() => imagesLoaded(page, '.viewport .page-img'), 'page 2 image');
  await page.keyboard.press('m');
  await page.keyboard.press('m');
  if (await page.locator('.reader.chrome-hidden').count()) await page.keyboard.press('m');
  await shot(page, 'reader-edit-button');
  await enterFullscreen(page);
  await page.getByTestId('edit-page').click();
  await waitFor(async () => (await shown()).page === 'Page 2 of 3', 'the editor on the page that was being read');
  await waitFor(() => imagesLoaded(page, '.pe-img'), 'page 2 image in the editor');
  await shot(page, 'panel-editor-from-reader');
  // another page is edited on the way, the way back still leads to page 2; a change made just before leaving is stored
  await page.locator('.panel-editor[data-keys="on"]').waitFor();
  await page.keyboard.press('n');
  await waitFor(async () => (await shown()).page === 'Page 3 of 3', 'page 3 in the editor');
  await page.keyboard.press('s');
  await waitFor(async () => (await shown()).polygons === 0, 'page 3 as one panel');
  await page.getByTestId('pe-back-to-reading').click();
  await waitFor(async () => (await readerState(page)).label?.startsWith('2 / 3'), 'back on page 2');
  await assertStillFullscreen(page, 'after editing a page');
  await page.locator('.reader-bar, .reader').getByRole('button', { name: 'Fullscreen' }).locator('path[d^="M5 16h3"]').waitFor({ state: 'attached' });
  assert.equal((await page3()).panels[0].points?.length ?? 0, 0, 'the change was stored before the reader opened');
  // key E, marked as an advertisement, the browser's Back
  await page.locator('.reader[data-keys="on"]').waitFor();
  await page.keyboard.press('e');
  await page.getByTestId('pe-page-type').selectOption('Advertisement');
  await page.goBack();
  await waitFor(async () => (await readerState(page)).label?.startsWith('3 / 3'), 'the advertisement is passed over');
  assert.equal((await api(page, 'GET', `/api/stripwolf/v1/books/${book.id}/pages`)).json[1].type, 'Advertisement');
  await assertStillFullscreen(page, 'after the browser\'s Back');
  // leaving the reader ends it
  await page.locator('.reader[data-keys="on"]').waitFor();
  await page.keyboard.press('Escape');
  await page.waitForURL((url) => !url.pathname.endsWith('/read'));
  await waitFor(() => page.evaluate(() => document.fullscreenElement === null), 'no full screen outside the reader');
  // as before for the steps below
  assert.equal((await api(page, 'PUT', `/api/stripwolf/v1/books/${book.id}/pages/2/type`, { type: null, doublePage: false })).status < 300, true);

  // saving into the file: the library is read-only, so the editor only says so; once writable, the checked pages go into the CBZ
  await page.goto(`/book/${book.id}/panels`);
  await page.getByTestId('pe-file-state').waitFor();
  assert.match(await page.getByTestId('pe-file-state').innerText(), /read-only/);
  assert.equal((await api(page, 'PATCH', `/api/stripwolf/v1/admin/libraries/${library}`, { writable: true })).status, 204);
  const before = (await api(page, 'GET', `/api/stripwolf/v1/books/${book.id}`)).json;
  await page.reload();
  await page.getByTestId('pe-write-file').click();
  await page.getByRole('dialog').getByRole('button', { name: 'Save panels into the file' }).click();
  await waitFor(async () => /^Saved the panels of 3 pages into Panel Patrol 01\.acbf\./.test((await shown()).status ?? ''), 'saved into the file', 20000);
  await shot(page, 'panel-file');
  // the file on disk changed, the book is still the same one (its file hash, by which the app notices a replaced book) with the same panels
  const written = (await api(page, 'GET', `/api/stripwolf/v1/books/${book.id}`)).json;
  assert.notEqual(written.sizeBytes, before.sizeBytes, 'the file was written');
  assert.equal(written.fileHash, before.fileHash, 'writing into the file keeps the file hash');
  const after = (await api(page, 'GET', `/api/stripwolf/v1/books/${book.id}/panels`)).json.pages;
  assert.equal(after.find((x) => x.number === 2).panels.length, 2);
  assert.equal((await api(page, 'PATCH', `/api/stripwolf/v1/admin/libraries/${library}`, { writable: false })).status, 204);
});

step('backups', async (state) => {
  const page = state.page;
  // a backup by hand: it appears with what it holds
  await page.goto('/admin/backups');
  await page.getByTestId('backup-summary').waitFor();
  await page.getByTestId('backup-now').click();
  const row = page.getByTestId('backup-row').filter({ has: page.getByTestId('backup-reason').getByText('made by hand') }).first();
  await row.waitFor({ timeout: 60000 });
  await row.getByTestId('backup-counts').waitFor();
  assert.match(await row.getByTestId('backup-counts').innerText(), /books in .* series/);
  await page.getByTestId('backup-same-disk').waitFor();
  await shot(page, 'backups');
  const phone = await newPage(state.browser, 'phone backups', { width: 390, height: 844 });
  await signIn(phone, admin);
  await phone.goto('/admin/backups');
  await phone.getByTestId('backup-row').first().waitFor();
  await shot(phone, 'backups');
  await phone.context().close();

  // a collection made after the backup is gone once the backup is restored; the server restarts in its process
  const name = (await api(page, 'GET', '/api/stripwolf/v1/admin/backups')).json.backups.find((b) => b.reason === 'manual').name;
  const series = (await api(page, 'GET', '/api/stripwolf/v1/series?unpaged=true')).json.content[0].id;
  assert.equal((await api(page, 'POST', '/api/stripwolf/v1/collections', { name: 'E2E after the backup', ordered: false, seriesIds: [series] })).status, 200);
  const before = problems.length;
  // while the server restarts: the page asks whether the recovery page answers (404 signed in, 401 signed out from the normal server: it is back)
  const undos = [allow(404, /^\/api\/stripwolf\/v1\/recovery\/status$/), allow(401, /^\/api\/stripwolf\/v1\/recovery\/status$/)];
  await page.locator(`tr[data-name="${name}"]`).getByTestId('backup-restore').click();
  await page.getByRole('dialog').getByRole('button', { name: 'Restore' }).click();
  await page.getByTestId('backup-restarting').waitFor();
  await shot(page, 'backups-restoring');
  await page.getByTestId('backup-restored').waitFor({ timeout: 120000 });
  undos.forEach((undo) => undo());
  // the server was away for a moment: the event stream and the polls of the page could not connect then (expected)
  for (let i = problems.length - 1; i >= before; i--) {
    if (/request failed: .*net::ERR_(CONNECTION_REFUSED|EMPTY_RESPONSE|CONNECTION_RESET|INCOMPLETE_CHUNKED_ENCODING|CONNECTION_CLOSED)/.test(problems[i])) {
      problems.splice(i, 1);
    }
  }
  await shot(page, 'backups-restored');
  const collections = (await api(page, 'GET', '/api/stripwolf/v1/collections?unpaged=true')).json.content.map((c) => c.name);
  assert.ok(!collections.includes('E2E after the backup'), collections.join(', '));
  const overview = (await api(page, 'GET', '/api/stripwolf/v1/admin/backups')).json;
  assert.equal(overview.lastRestore.backupName, name);
  assert.ok(overview.backups.some((b) => b.reason === 'before-restore'));
});

// a number that means "off" is a checkbox; a wrong number says what is allowed and why, and nothing is sent until it is right
step('settings', async (state) => {
  const page = state.page;
  await page.goto('/admin/settings?tab=server');
  const setting = (key) => page.locator(`[data-testid="setting"][data-key="${key}"]`);
  const saved = async (key) => (await api(page, 'GET', '/api/stripwolf/v1/admin/settings')).json.settings.find((s) => s.key === key);
  const cpu = setting('CpuLimitPercent');
  await cpu.getByTestId('setting-value-off').waitFor();
  assert.equal(await cpu.getByTestId('setting-value').count(), 0);
  await cpu.getByTestId('setting-value-on').check();
  assert.equal(await cpu.getByTestId('setting-value').inputValue(), '80');
  await cpu.getByTestId('setting-value').fill('5');
  await cpu.getByTestId('setting-value-problem').getByText('Allowed is 10 to 99 %. Below 10 % background work would hardly get anywhere').waitFor();
  // slowing down from a higher temperature on than pausing makes no sense
  await setting('HeatSlowCelsius').getByTestId('setting-value-on').check();
  await setting('HeatSlowCelsius').getByTestId('setting-value').fill('90');
  await setting('HeatPauseCelsius').getByTestId('setting-value-on').check();
  await setting('HeatSlowCelsius').getByTestId('setting-value-problem').getByText('Must not be higher than').waitFor();
  await page.getByTestId('settings-to-correct').getByText('2 values').waitFor();
  await shot(page, 'settings-wrong-values');
  // saving from another tab leads to the first wrong value
  await page.getByRole('tab', { name: 'Accounts and apps' }).click();
  await page.getByTestId('settings-save').click();
  await page.waitForFunction(() => document.activeElement?.id === 'setting-CpuLimitPercent');
  assert.equal((await saved('CpuLimitPercent')).source, 'default');
  await cpu.getByTestId('setting-value').fill('70');
  await setting('HeatSlowCelsius').getByTestId('setting-value').fill('70');
  await page.getByTestId('settings-save').click();
  await cpu.getByTestId('setting-reset').waitFor();
  assert.deepEqual([(await saved('CpuLimitPercent')).value, (await saved('HeatSlowCelsius')).value, (await saved('HeatPauseCelsius')).value], ['70', '70', '85']);
  await shot(page, 'settings-saved');
  // what needs the temperature guard cannot be changed without it
  await setting('HeatGuard').getByRole('checkbox').uncheck();
  assert.ok(await setting('HeatPauseCelsius').getByTestId('setting-value').isDisabled());
  await setting('HeatGuard').getByRole('checkbox').check();
  for (const key of ['CpuLimitPercent', 'HeatSlowCelsius', 'HeatPauseCelsius']) {
    await setting(key).getByTestId('setting-reset').click();
    await setting(key).getByTestId('setting-value-off').waitFor();
  }
  assert.equal((await saved('CpuLimitPercent')).value, '100');
});

step('sign-out', async (state) => {
  const page = state.page;
  await page.goto('/');
  await page.getByRole('button', { name: 'Account', exact: true }).click();
  await page.getByRole('menuitem', { name: 'Sign out' }).click();
  await page.waitForURL('**/login**');
  // the session is gone on the server, too
  const undo = allow(401, /^\/api\/stripwolf\/v1\/libraries$/);
  assert.equal((await api(page, 'GET', '/api/stripwolf/v1/libraries')).status, 401);
  undo();
});
