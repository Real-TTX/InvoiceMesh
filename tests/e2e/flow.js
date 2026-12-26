// The way through InvoiceMesh in a real browser (Playwright's headless shell) against a running stack: setup or sign-in, the sample documents, a value changed, a line opened,
// a file uploaded, and then every page that can be reached by a link, each once.
// Fails on a page that does not answer 200, on a script error, on a page that scrolls sideways and when the sample documents are not what they should be.
//   cd tests/e2e && npm install && node flow.js http://localhost:2308            (SHOTS=<folder> keeps screenshots, MOBILE=1 for 390 px, TABLET=1 for 820 px)
// The administrator is admin@example.com / Start12345 (created on a fresh stack). The stack must be one for tests: the flow changes and adds documents.
const { chromium } = require('playwright-core');
const fs = require('fs');

const base = (process.argv[2] || 'http://localhost:2308').replace(/\/$/, '');
const shots = process.env.SHOTS;
const width = process.env.MOBILE === '1' ? 390 : process.env.TABLET === '1' ? 820 : 1440;
const email = 'admin@example.com';
const password = 'Start12345';
const samples = ['RE-2026-0815', 'FA-2026-117', 'CN-9001', '2026-10477', 'BD-3391', 'Notizen.docx', 'RE-2026-0816'];

function fail(message) {
  console.error('FAIL ' + message);
  process.exitCode = 1;
}

(async () => {
  if (shots) fs.mkdirSync(shots, { recursive: true });
  const browser = await chromium.launch({ ...__launchTarget(process.env.BROWSER), headless: true });
  const context = await browser.newContext({
    viewport: { width, height: width < 600 ? 844 : 1000 }, isMobile: width < 600, hasTouch: width < 1000, locale: 'de-DE', serviceWorkers: 'block',
  });
  const page = await context.newPage();
  page.setDefaultTimeout(15000);
  page.on('pageerror', e => fail(`script error on ${page.url()}: ${e.message}`));
  page.on('console', m => { if (m.type() === 'error') fail(`console on ${page.url()}: ${m.text()}`); });
  const open = async url => {
    const response = await page.goto(base + url, { waitUntil: 'load' });
    if (!response || response.status() !== 200) fail(`${url} answered ${response && response.status()}`);
  };
  const submit = async selector => { await Promise.all([page.waitForNavigation({ waitUntil: 'load' }), page.click(selector)]); };

  // first start: the setup page; afterwards the sign-in
  await page.goto(base + '/', { waitUntil: 'load' });
  if (page.url().includes('/Account/Setup')) {
    await page.fill('#Input_DisplayName', 'Anna Müller');
    await page.fill('#Input_Email', email);
    await page.fill('#Input_Password', password);
    await page.fill('#Input_PasswordRepeat', password);
    await submit('button[type=submit]');
  }
  if (page.url().includes('/Account/Login')) {
    await page.fill('#Input_Email', email);
    await page.fill('#Input_Password', password);
    await submit('button[type=submit]');
  }

  // the sample documents, once, from the start page of an empty installation
  await open('/');
  const demo = 'button:has-text("Beispielbelege anlegen")';
  if (await page.$(demo)) await submit(demo);

  // the processing runs in the background: wait until nothing waits any more (a scan takes some seconds)
  const waiting = async () => {
    await open('/Invoices?view=waiting');
    return (await page.$$('#invoice-table a')).length;
  };
  for (let i = 0; i < 60 && await waiting() > 0; i++) await page.waitForTimeout(1500);

  await open('/Invoices');
  const list = await page.textContent('main');
  for (const expected of [...samples, 'Nicht lesbar', 'Ungültig']) if (!list.includes(expected)) fail(`the list of documents lacks "${expected}"`);
  const idOf = async text => {
    await open('/Invoices?q=' + encodeURIComponent(text));
    return page.$eval('#invoice-table a', a => new URL(a.href).searchParams.get('id'));
  };

  // a value is changed on the page of the document and shown the German way
  const paper = await idOf('2026-10477');
  await open(`/Invoices/Details?id=${paper}&wert=BT-9`);
  await page.fill('main form [name="value"]', '31.12.2026');
  await submit('main form:has([name="value"]) button[type=submit]');
  if (!(await page.textContent('main')).includes('31.12.2026')) fail('the changed due date is not shown');

  // what was typed is not thrown away by a click beside it: the page asks first, and "Weiter bearbeiten" leaves everything as it was
  await open(`/Invoices/Details?id=${paper}&wert=BT-9`);
  await page.fill('main form [name="value"]', '30.11.2026');
  await page.click('main a[href*="/Invoices/Validation"]');
  await page.click('dialog[open] button:has-text("Weiter bearbeiten")');
  if (!page.url().includes('/Invoices/Details') || await page.inputValue('main form [name="value"]') !== '30.11.2026') fail('a click beside an open value throws away what was typed');
  await page.click('main a[href*="/Invoices/Validation"]');
  await Promise.all([page.waitForURL(/Validation/), page.click('dialog[open] button:has-text("Verwerfen")')]);

  // what is ticked is said, with its buttons in sight, however long the list is; a phone shows the tick boxes first
  await open('/Invoices');
  const choose = page.locator('[data-pick]');
  if (await choose.isVisible()) {
    await choose.click();
    await page.click('#invoice-table tbody tr:first-child td.mat-table__primary');
  } else {
    await page.check('#invoice-table tbody tr:first-child input');
  }
  const bar = page.locator('[data-bulk-bar]');
  if (!(await bar.innerText()).replace(/\s+/g, ' ').includes('1 ausgewählt')) fail('the list does not say what is ticked');
  const at = await bar.boundingBox();
  if (!at || at.y < 0 || at.y + at.height > page.viewportSize().height + 1) fail('the bar for what is ticked is out of sight: ' + JSON.stringify(at));

  // what is entered for an XRechnung is remembered with the supplier, who has a page to change it
  await open(`/Invoices/XRechnung?id=${paper}`);
  if (await page.$('[name="v:BT-41"]')) { // not any more when the flow was here before
    await page.fill('[name="v:BT-41"]', 'Anna Probe');
    await submit('.im-values__foot button[type=submit]');
  }
  await open('/Suppliers');
  if ((await page.$$('#supplier-table a')).length !== 1) fail('the supplier of an XRechnung is not remembered');
  await submit('#supplier-table a');
  if (await page.inputValue('[name="v:BT-41"]') !== 'Anna Probe') fail('the page of the supplier lacks what was entered');

  // a line has a page of its own
  await open(`/Invoices/Item?id=${paper}&group=BG-25&n=1`);
  if (!(await page.content()).includes('Kopierpapier')) fail('the page of the first line lacks its name');

  // a file goes in without a click on a button
  await open('/');
  await Promise.all([
    page.waitForNavigation({ waitUntil: 'load' }),
    page.setInputFiles('input[type=file]', { name: 'keine-rechnung.xml', mimeType: 'text/xml', buffer: Buffer.from('<Notiz>Milch kaufen</Notiz>') }),
  ]);
  if (!page.url().includes('/Invoices')) fail('an uploaded file does not lead to the documents: ' + page.url());

  // typing alone saves nothing: a name is written into a new profile and a new field, and the person leaves again
  const countOf = async (url, rows) => { await open(url); return (await page.$$(rows)).length; };
  for (const [list, rows, form, field] of [['/Exports/Profiles', 'main table tbody tr', '/Exports/Edit', '#Input_Name'], ['/Schemas/Edit?id=1', 'main [data-order] > li', '/Schemas/Field?id=1&group=invoice', '#Input_Label']]) {
    const before = await countOf(list, rows);
    await open(form);
    await page.fill(field, 'Nur getippt');
    await page.waitForTimeout(1200);
    if (await page.inputValue(field) !== 'Nur getippt') fail(`${form} loses what is typed`);
    const after = await countOf(list, rows);
    if (before === 0 || after !== before) fail(`typing on ${form} saved something: ${before} entries before, ${after} after`);
  }

  // a field gets two sources and a change by clicking, nothing is typed into the pickers and no page is loaded in between; saved, it still has them
  const pick = async (picker, choice, list, count) => {
    await page.click(`#${picker}-trigger`);
    await page.click(`.mat-picker__panel:visible [role=option]:has-text("${choice}")`);
    await page.waitForFunction(([s, n]) => document.querySelectorAll(s).length === n, [list, count], { timeout: 5000 }).catch(() => fail(`choosing "${choice}" does not add it`));
  };
  const chosen = selector => page.$$eval(selector, inputs => inputs.map(i => i.value).join(' '));
  await open('/Schemas/Field?id=1&group=invoice');
  await pick('Rule_NewSource', 'Verwendungszweck', '[name="Rule.Sources"]', 1);
  await pick('Rule_NewSource', 'Bestellnummer', '[name="Rule.Sources"]', 2);
  await page.click('#more-value > summary');
  await pick('Rule_NewStep', 'Text ersetzen', '[name="Rule.Steps.Index"]', 1);
  await page.fill('[name="Rule.Steps[0].Arg"]', 'RE-');
  await page.fill('#Input_Label', 'Geklickt');
  await submit('form[data-live-rule] button.mat-btn--primary');
  await submit('a[href*="group=invoice"]:has-text("Geklickt")');
  const kept = [await chosen('[name="Rule.Sources"]'), await chosen('[name="Rule.Steps[0].Op"]'), await chosen('[name="Rule.Steps[0].Arg"]')].join(' ');
  if (kept !== 'bt:BT-83 bt:BT-13 text RE-') fail(`the field that was clicked together has "${kept}" after saving`);
  await page.click('form[data-live-rule] button.mat-btn--danger');
  await submit('.mat-dialog:visible .mat-btn--danger');

  // a check leaves the form as it is: the password that was typed is still there when the target is saved afterwards
  await open('/Admin/Backup/Targets/Edit');
  for (const [field, value] of [['Name', 'Nicht da'], ['Host', '127.0.0.9'], ['Share', 'sicherung'], ['Password', 'Start12345']]) await page.fill('#Input_' + field, value);
  for (const button of ['button[formaction*="handler=Test"]', 'form[data-in-place] button.mat-btn--primary']) {
    await page.click(button);
    await page.waitForSelector('[data-check-result] .mat-alert--danger', { timeout: 20000 });
    if (await page.inputValue('#Input_Password') !== 'Start12345') fail('the check of a target empties its password');
    if (button.includes('Test')) await page.dispatchEvent('#Input_Name', 'input'); // the answer goes as soon as something is typed
  }

  const noSideways = async path => {
    const wide = await page.evaluate(() => { const m = document.querySelector('.mat-main') || document.scrollingElement; return m.scrollWidth - m.clientWidth; });
    if (wide > 1) fail(`${path} scrolls sideways by ${wide} px at ${width} px`);
  };

  // a key of the API: the page that shows it once, and the same page later
  await open('/Admin/ApiKeys/Edit');
  await page.fill('[name="Input.Name"]', 'Nur zum Test');
  await submit('form.mat-form button.mat-btn--primary');
  if (!/^im_/.test(await page.inputValue('#new-key').catch(() => ''))) fail('a new key is not shown');
  await noSideways('/Admin/ApiKeys/Edit with the new key');
  await page.reload({ waitUntil: 'load' });
  await noSideways('/Admin/ApiKeys/Edit of a key');
  await page.click('form.mat-form button.mat-btn--danger');
  await submit('.mat-dialog:visible .mat-btn--danger');

  // every page that can be reached by a link, one of each kind; the documents one by one
  const seen = new Map();
  const queue = ['/', '/Invoices', '/Invoices/Upload', '/Schemas', '/Mappings', '/Exports', '/Formats', '/Suppliers', '/About', '/Account/Profile', '/Admin/System'];
  for (const sample of samples) {
    const id = await idOf(sample);
    for (const tab of ['Details', 'Validation', 'Data', 'Files', 'History', 'Original', 'Share']) queue.push(`/Invoices/${tab}?id=${id}`);
  }

  // the names of the parameters, not their values: /Schemas/Edit?id=1 and ?id=2 are the same page
  const ofDocument = /^\/Invoices\/(Details|Validation|Data|Files|History|Original|Share|Item)$/;
  const kind = url => url.pathname + '?' + [...new Set(url.searchParams.keys())].sort().join('&') + (ofDocument.test(url.pathname) ? '#' + url.searchParams.get('id') : '');
  while (queue.length > 0) {
    const path = queue.shift();
    const url = new URL(path, base);
    if (seen.has(kind(url)) || /^\/(files|api|s|lib|css|js|img)\//i.test(url.pathname) || /Logout|handler=|external/i.test(path)) continue;
    seen.set(kind(url), path);
    await open(path);
    await noSideways(path);
    if (shots) {
      // the shell scrolls inside .mat-main: the viewport is made as tall as the content for a picture of the whole page
      const size = page.viewportSize();
      const height = await page.evaluate(() => Math.max(document.querySelector('.mat-main')?.scrollHeight || 0, document.documentElement.scrollHeight));
      await page.setViewportSize({ width: size.width, height: Math.min(Math.max(height, size.height), 7000) });
      await page.screenshot({ path: `${shots}/${String(seen.size).padStart(3, '0')}${path.replace(/[^A-Za-z0-9]+/g, '-').slice(0, 80)}.png` });
      await page.setViewportSize(size);
    }
    const links = await page.$$eval('a[href]', as => as.filter(a => !a.hasAttribute('download') && a.target !== '_blank').map(a => a.href));
    for (const href of links) {
      const link = new URL(href);
      if (link.origin === base && !ofDocument.test(link.pathname)) queue.push(link.pathname + link.search);
    }
  }

  console.log(process.exitCode ? 'flow failed' : `flow passed: ${seen.size} pages at ${width} px`);
  await browser.close();
})().catch(e => { console.error(e); process.exit(1); });

// Never Edge or Chrome on Windows: Playwright gives every launch a fresh profile, and each such start
// counts as a failed Windows sign-in (ten lock the account). There Playwright's own headless shell
// (npx playwright-core install chromium-headless-shell); elsewhere (CI on Linux) the channel stays as it was.
function __launchTarget(channel) {
  if (process.platform !== 'win32') return channel ? { channel } : {};
  const fs = process.getBuiltinModule('fs'), path = process.getBuiltinModule('path');
  const custom = process.env.PLAYWRIGHT_BROWSERS_PATH;
  const root = custom && custom !== '0' ? custom : path.join(process.env.LOCALAPPDATA || '', 'ms-playwright');
  const shells = fs.existsSync(root) ? fs.readdirSync(root).filter(d => d.startsWith('chromium_headless_shell-')) : [];
  shells.sort((a, b) => Number(b.split('-')[1]) - Number(a.split('-')[1]));
  for (const d of shells) {
    const exe = path.join(root, d, 'chrome-headless-shell-win64', 'chrome-headless-shell.exe');
    if (fs.existsSync(exe)) return { executablePath: exe };
  }
  throw new Error(`No Playwright headless shell under ${root}: run "npx playwright-core install chromium-headless-shell" (never Edge or Chrome on Windows).`);
}
