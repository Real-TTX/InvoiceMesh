// The pictures of the README, all in one go: node tools/screenshots.js http://localhost:2308 [folder, default docs/images]   (NODE_PATH=tests/e2e/node_modules)
// The stack must be an empty one for tests: the script makes the administrator (admin@example.com / Start12345), the sample documents and an example of everything that is shown.
const { chromium } = require('playwright-core');
const fs = require('fs');
const path = require('path');

const base = (process.argv[2] || 'http://localhost:2308').replace(/\/$/, '');
const out = path.resolve(process.argv[3] || path.join(__dirname, '..', 'docs', 'images'));

(async () => {
  fs.mkdirSync(out, { recursive: true });
  const browser = await chromium.launch({ ...__launchTarget(process.env.BROWSER), headless: true });
  const desktop = { viewport: { width: 1440, height: 900 }, locale: 'de-DE', serviceWorkers: 'block' };
  const context = await browser.newContext(desktop);
  const page = await context.newPage();
  page.setDefaultTimeout(15000);

  const open = (url, p = page) => p.goto(base + url, { waitUntil: 'networkidle' });
  const submit = async selector => { await Promise.all([page.waitForNavigation({ waitUntil: 'networkidle' }), page.click(selector)]); };
  const fill = async values => { for (const [id, value] of Object.entries(values)) await page.fill('#Input_' + id, value); };
  const shot = async (name, p = page) => { await p.waitForTimeout(300); await p.screenshot({ path: path.join(out, name + '.png') }); console.log(name); };
  const picture = async (name, url) => { await open(url); await shot(name); };

  await open('/');
  if (page.url().includes('/Account/Setup')) {
    await fill({ DisplayName: 'Anna Müller', Email: 'admin@example.com', Password: 'Start12345', PasswordRepeat: 'Start12345' });
    await submit('button[type=submit]');
  }
  if (page.url().includes('/Account/Login')) {
    await fill({ Email: 'admin@example.com', Password: 'Start12345' });
    await submit('button[type=submit]');
  }
  await open('/');
  if (await page.$('button:has-text("Beispielbelege anlegen")')) await submit('button:has-text("Beispielbelege anlegen")');
  for (let i = 0; i < 40; i++) {
    await open('/Invoices?view=waiting');
    if (await page.$$eval('#invoice-table a', a => a.length) === 0) break;
    await page.waitForTimeout(1500);
  }

  const idOf = async number => {
    await open('/Invoices?q=' + encodeURIComponent(number));
    const href = await page.getAttribute('#invoice-table a[href*="id="]', 'href');
    return href.match(/id=(\d+)/)[1];
  };
  const hybrid = await idOf('FA-2026-117');
  const scan = await idOf('2026-10477');
  const paper = await idOf('BD-3391');
  const wrong = await idOf('RE-2026-0816');
  const good = await idOf('RE-2026-0815');

  // an example of everything that is made by hand
  await open(`/Invoices/Share?id=${good}`);
  await fill({ RecipientName: 'Steuerbüro Lange', Message: 'Hier ist die Rechnung für den September.' });
  await submit('button:has-text("Link anlegen")');
  const shared = await page.evaluate(() => (document.documentElement.innerHTML.match(/\/s\/[0-9a-f-]{36}/) || [])[0]);
  await open('/Admin/Intake/Edit?kind=Folder');
  await fill({ Name: 'Scanner im Büro' });
  await submit('button[type=submit]:has-text("Verbinden")');
  await open('/Admin/Intake/Edit?kind=Mailbox');
  await page.fill('#Input_Address', 'rechnungen@example.com');
  await page.press('#Input_Address', 'Tab');
  await page.check('#Input_Files', { force: true });
  await page.evaluate(() => { document.activeElement.blur(); const main = document.querySelector('.mat-main'); main.scrollTop = main.scrollHeight; });
  await shot('intake-mail');
  await open('/Admin/ExportPlans/Edit');
  await fill({ Name: 'Buchhaltung, jeden Morgen' });
  await shot('exportplan');
  await submit('button[type=submit]:has-text("Speichern")');
  await open('/Admin/ApiKeys/Edit');
  await fill({ Name: 'Warenwirtschaft' });
  await submit('button:has-text("Schlüssel erzeugen")');
  await open('/Admin/Backup/Targets/Edit');
  await page.check('#Input_Kind-1', { force: true });
  await fill({ Name: 'NAS im Keller' });
  await submit('button[type=submit]:has-text("Speichern")');
  await open('/Admin/Backup/Plans/Edit');
  await fill({ Name: 'Jede Nacht' });
  await shot('backup-plan');
  await submit('button[type=submit]:has-text("Speichern")');
  await open('/Admin/Backup');
  const backup = await page.$('button:has-text("Jetzt sichern")');
  if (backup) { await backup.click(); await page.waitForTimeout(6000); }

  // the pages
  await picture('dashboard', '/');
  await picture('belege', '/Invoices');
  await picture('beleg', `/Invoices/Details?id=${paper}`);
  await picture('original-hybrid', `/Invoices/Details?id=${hybrid}`);
  await picture('scan-ocr', `/Invoices/Details?id=${scan}`);
  await picture('vergleich', `/Invoices/Data?id=${good}`);
  await picture('validierung', `/Invoices/Validation?id=${wrong}`);
  await picture('files', `/Invoices/Files?id=${good}`);
  await picture('schema', '/Schemas/Edit?id=1');
  await picture('mapping-regel', '/Schemas/Field?id=1&group=invoice&field=dueDate');
  await picture('mapping-vorschau', '/Schemas/Test?id=1');
  await picture('export', '/Exports');
  await picture('share', shared);
  await picture('intake', '/Admin/Intake');
  await picture('apikeys', '/Admin/ApiKeys');
  await picture('backup', '/Admin/Backup');

  // a value corrected on the page of the document: the field open, then the history that remembers it
  await open(`/Invoices/Details?id=${wrong}`);
  await page.click('.im-task:has-text("Gesamtbetrag mit USt") .mat-item__main');
  await page.waitForSelector('.im-edit input:not([type=hidden])');
  await shot('correct');
  await page.fill('.im-edit input:not([type=hidden])', '1243,50');
  await submit('.im-edit button[type=submit]');
  await picture('history', `/Invoices/History?id=${wrong}`);

  const signedIn = await context.storageState();
  const dark = await (await browser.newContext({ ...desktop, colorScheme: 'dark', storageState: signedIn })).newPage();
  await open(`/Invoices/Details?id=${scan}`, dark);
  await shot('dark-data', dark);
  const phone = await (await browser.newContext({ viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true, locale: 'de-DE', serviceWorkers: 'block', storageState: signedIn })).newPage();
  for (const [name, url] of [['mobile-invoices', '/Invoices'], ['mobil-beleg', `/Invoices/Details?id=${paper}`], ['mobile-rule', '/Schemas/Edit?id=1']]) {
    await open(url, phone);
    await shot(name, phone);
  }

  // what the scan leaves out for an XRechnung, entered once, and what is remembered of its supplier
  const choose = async (term, name) => {
    await page.click(`[id="v:${term}-trigger"]`);
    await page.click(`.mat-picker__panel:visible [role=option]:has-text("${name}")`);
  };
  await open(`/Invoices/XRechnung?id=${scan}`);
  await page.fill('[name="v:BT-10"]', 'Einkauf');
  await page.fill('[name="v:BT-41"]', 'Petra Müller');
  await page.fill('[name="v:BT-49"]', 'rechnungen@example.com');
  await choose('BT-49-scheme', 'E-Mail');
  await choose('BT-55', 'Deutschland');
  await page.evaluate(() => { document.activeElement.blur(); document.querySelectorAll('.mat-main, .im-values__scroll').forEach(e => { e.scrollTop = 0; }); });
  await shot('xrechnung');
  await submit('.im-values__foot button[type=submit]');
  await open('/Suppliers');
  await submit('#supplier-table a');
  await shot('supplier');
  await browser.close();
})().catch(e => { console.error(e); process.exit(1); });

// On Windows only the headless shell of Playwright: Edge and Chrome sign in to Windows with an empty password at every start, and ten of those lock the account.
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
