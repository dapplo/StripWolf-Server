// End-to-end run of the real browser client against a running StripWolf Server.
// Usage: node e2e.js <baseUrl> <libraryRoot> <kidsRoot> [screenshotDir]
// Needs the preinstalled `playwright` package (require('playwright')) and a fresh, unclaimed server. See README.md.
'use strict';
const { chromium } = require('playwright');
const assert = require('node:assert/strict');

const base = (process.argv[2] || 'http://127.0.0.1:5280').replace(/\/$/, '');
const libraryRoot = process.argv[3] || '/tmp/e2e-lib/comics';
const kidsRoot = process.argv[4] || '/tmp/e2e-lib/kids';
const shots = process.argv[5] || '';
const only = (process.env.E2E_STEPS || '').split(',').filter(Boolean);

const failFast = process.env.E2E_FAIL_FAST === '1';

const admin = { email: 'admin@example.com', password: 'Admin-password-1' };
const reader = { email: 'kid@example.com', password: 'Kid-password-12' };

const problems = [];      // console errors, CSP violations, failed requests, unexpected HTTP errors
const allowedErrors = []; // [{ status, path regex }] of deliberately provoked errors
const timings = {};

function allow(status, pattern) {
  const entry = { status, pattern };
  allowedErrors.push(entry);
  return () => allowedErrors.splice(allowedErrors.indexOf(entry), 1);
}

function watch(page, label) {
  page.on('console', (msg) => {
    const text = msg.text();
    if (msg.type() === 'error' || /Content.Security.Policy|Refused to/i.test(text)) {
      // the browser logs failed resource loads as console errors; those are reported through 'response' below
      if (/Failed to load resource: the server responded with a status of (\d+)/.test(text)) {
        return;
      }
      problems.push(`[${label}] console ${msg.type()}: ${text}`);
    }
  });
  page.on('pageerror', (error) => problems.push(`[${label}] page error: ${error.message}`));
  page.on('requestfailed', (request) => {
    const failure = request.failure()?.errorText || '';
    // navigations and image loads cancelled by the page itself are not failures
    if (/ERR_ABORTED|NS_BINDING_ABORTED|cancelled/i.test(failure)) {
      return;
    }
    problems.push(`[${label}] request failed: ${request.method()} ${request.url()} ${failure}`);
  });
  page.on('response', (response) => {
    const status = response.status();
    if (status < 400) {
      return;
    }
    const url = new URL(response.url());
    const path = url.pathname + url.search;
    if (allowedErrors.some((a) => a.status === status && a.pattern.test(path))) {
      return;
    }
    problems.push(`[${label}] HTTP ${status} ${response.request().method()} ${path}`);
  });
}

async function newPage(browser, label, viewport = { width: 1280, height: 800 }, options = {}) {
  const context = await browser.newContext({ viewport, baseURL: base, ...options });
  await context.addInitScript(() => {
    document.addEventListener('securitypolicyviolation', (e) => {
      console.error(`CSP violation: ${e.violatedDirective} ${e.blockedURI}`);
    });
  });
  const page = await context.newPage();
  watch(page, label);
  return page;
}

async function shot(page, name) {
  if (!shots) {
    return;
  }
  const size = page.viewportSize();
  await page.waitForTimeout(400);
  await page.screenshot({ path: `${shots}/${name}-${size.width}x${size.height}.png` });
}

async function shotElement(locator, name) {
  if (!shots) {
    return;
  }
  await locator.page().waitForTimeout(400);
  await locator.screenshot({ path: `${shots}/${name}.png` });
}

// The run's own reads are marked as refreshes nobody waits for: polled like a reader's requests, they would hold up the background
// work (scan, barcode and text recognition searches) the run waits for. `asReader` leaves the mark out.
async function api(page, method, path, body, { asReader = false } = {}) {
  return page.evaluate(async ({ method, path, body, asReader }) => {
    const response = await fetch(path, {
      method,
      headers: { 'X-Requested-With': 'XMLHttpRequest', ...(asReader ? {} : { 'X-StripWolf-Refresh': 'live' }), ...(body ? { 'Content-Type': 'application/json' } : {}) },
      body: body ? JSON.stringify(body) : undefined,
    });
    const text = await response.text();
    let json = null;
    try { json = JSON.parse(text); } catch { /* not JSON */ }
    return { status: response.status, json, text };
  }, { method, path, body, asReader });
}

async function waitFor(fn, what, timeout = 30000) {
  const end = Date.now() + timeout;
  let last;
  while (Date.now() < end) {
    try {
      last = await fn();
      if (last) {
        return last;
      }
    } catch (e) {
      last = e;
    }
    await new Promise((r) => setTimeout(r, 250));
  }
  throw new Error(`Timed out waiting for ${what} (last: ${last})`);
}

async function signIn(page, user) {
  await page.goto('/login');
  await page.fill('#login-email', user.email);
  await page.fill('#login-password', user.password);
  await Promise.all([
    page.waitForResponse((r) => r.url().includes('/api/stripwolf/v1/users/me') && r.request().method() === 'GET'),
    page.click('button[type=submit]'),
  ]);
  await page.waitForURL((url) => !url.pathname.endsWith('/login'));
}

const steps = [];
function step(name, fn) {
  steps.push({ name, fn });
}

module.exports = { step, steps, api, waitFor, signIn, shot, shotElement, newPage, allow, problems, timings, admin, reader, base, libraryRoot, kidsRoot, assert };

require('./steps.js');

(async () => {
  // stripwolf.test resolves to this machine: the plain-http-hostname step opens the client on an insecure origin (not localhost)
  const browser = await chromium.launch({ args: ['--host-resolver-rules=MAP stripwolf.test 127.0.0.1'] });
  const state = { browser };
  const passed = [];
  const failed = [];
  for (const { name, fn } of steps) {
    if (only.length && !only.includes(name)) {
      continue;
    }
    const started = Date.now();
    try {
      await fn(state);
      console.log(`ok   ${name} (${Date.now() - started} ms)`);
      passed.push(name);
    } catch (error) {
      console.log(`FAIL ${name}: ${error.stack || error}`);
      failed.push(name);
      if (state.page) {
        await state.page.screenshot({ path: `/tmp/e2e-fail-${name}.png` }).catch(() => {});
      }
      // the other steps still run, so one stale step does not hide the rest; without a claimed server there is nothing to test
      if (failFast || name === 'claim') {
        break;
      }
    }
  }
  await browser.close();
  if (problems.length) {
    console.log(`\n${problems.length} problem(s):`);
    for (const p of problems) {
      console.log('  ' + p);
    }
  }
  console.log('\ntimings:', JSON.stringify(timings));
  console.log(`\n${passed.length} passed, ${failed.length} failed${failed.length ? ': ' + failed.join(', ') : ''}`);
  process.exit(failed.length || problems.length ? 1 : 0);
})();
