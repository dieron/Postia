// End-to-end test: loads dist/chrome into Chromium and drives the settings page and the panel
// against a test page. Run `npm test` (which builds first).
//
// By default it starts a fake Postia API. To test against a real server, set POSTIA_URL and
// POSTIA_TOKEN; the server's LLM must then suggest replacing "teh" with "the".
//
// Needs playwright-core and its Chromium: `npm install` and `npx playwright-core install chromium`.
// To reuse a playwright-core installed elsewhere, set PLAYWRIGHT_CORE to its folder.
// Set HEADED=1 to watch, and SCREENSHOTS to a folder to keep pictures of the settings page and the panel.
import assert from 'node:assert/strict';
import { cp, mkdtemp, readFile, rm, writeFile } from 'node:fs/promises';
import { createServer } from 'node:http';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';

const here = (path) => fileURLToPath(new URL(path, import.meta.url));
const { chromium } = await import(process.env.PLAYWRIGHT_CORE
	? pathToFileURL(join(process.env.PLAYWRIGHT_CORE, 'index.mjs')).href
	: 'playwright-core');

const fake = !process.env.POSTIA_URL;
const TOKEN = process.env.POSTIA_TOKEN ?? 'postia_test';
const requests = [];

const steps = [];
async function step(name, fn) {
	process.stdout.write(`- ${name} … `);
	await fn();
	steps.push(name);
	console.log('ok');
}

// --- Servers -------------------------------------------------------------------------------------

function listen(handler) {
	return new Promise((resolve) => {
		const server = createServer(handler);
		server.listen(0, '127.0.0.1', () => resolve(server));
	});
}

function json(res, status, body) {
	res.writeHead(status, { 'Content-Type': status >= 400 ? 'application/problem+json' : 'application/json' });
	res.end(JSON.stringify(body));
}

// Just enough of Postia's /api/v1 to drive the extension. Suggestions depend on the text sent.
const api = !fake ? null : await listen(async (req, res) => {
	if (req.headers.authorization !== `Bearer ${TOKEN}`) {
		return json(res, 401, { title: 'Unauthorized', status: 401, detail: 'The API token is not valid. It may have been revoked.' });
	}
	if (req.method === 'GET' && req.url === '/api/v1/me') {
		return json(res, 200, { authEnabled: true, email: 'test@example.com', tokenName: 'E2E' });
	}
	if (req.method === 'GET' && req.url === '/api/v1/intents') {
		return json(res, 200, [
			{ intent: 'BlogPost', label: 'Blog Post', description: '' },
			{ intent: 'Email', label: 'Email', description: '' },
			{ intent: 'ShortMessage', label: 'Short Message', description: '' },
		]);
	}
	if (req.method === 'POST' && req.url === '/api/v1/feedback') {
		let raw = '';
		for await (const chunk of req) raw += chunk;
		const body = JSON.parse(raw);
		requests.push(body);
		const items = [];
		const suggest = (type, summary, originalText, replacementText) => items.push({
			id: crypto.randomUUID(), type, summary, details: `Details for ${summary}.`, importance: 0.8,
			sourceAgent: `${type}Agent`, originalText, replacementText, span: null,
		});
		if (body.text.includes('teh')) suggest('Style', 'Fix the typo', 'teh', 'the');
		if (body.text.includes('the quick reply')) suggest('General', 'Warmer thanks', 'the quick reply', 'your quick reply');
		suggest('Terminology', 'Stale suggestion', 'words that are not in the text', 'anything');
		suggest('Answer', 'Q3 runs July to September', null, null);
		return json(res, 200, { items });
	}
	json(res, 404, {});
});
const serverUrl = fake ? `http://127.0.0.1:${api.address().port}` : process.env.POSTIA_URL.replace(/\/+$/, '');

const fixture = await readFile(here('fixture.html'));
const site = await listen((req, res) => {
	res.writeHead(200, { 'Content-Type': 'text/html; charset=utf-8' });
	res.end(fixture);
});
const fixtureUrl = `http://localhost:${site.address().port}/mail/compose#thread/42`;

// --- Browser with the extension ------------------------------------------------------------------

// Clicking the toolbar button can't be automated, so this copy is granted the test hosts up front
// instead of through activeTab.
const extensionDir = await mkdtemp(join(tmpdir(), 'postia-ext-'));
await cp(here('../dist/chrome'), extensionDir, { recursive: true });
const manifestPath = join(extensionDir, 'manifest.json');
const manifest = JSON.parse(await readFile(manifestPath, 'utf8'));
const serverHost = new URL(serverUrl);
manifest.host_permissions = ['http://localhost/*', `${serverHost.protocol}//${serverHost.hostname}/*`];
await writeFile(manifestPath, JSON.stringify(manifest, null, 2));

const profileDir = await mkdtemp(join(tmpdir(), 'postia-profile-'));
const context = await chromium.launchPersistentContext(profileDir, {
	channel: 'chromium',
	headless: !process.env.HEADED,
	args: [`--disable-extensions-except=${extensionDir}`, `--load-extension=${extensionDir}`],
});

async function screenshot(page, name) {
	if (process.env.SCREENSHOTS) await page.screenshot({ path: join(process.env.SCREENSHOTS, name), fullPage: true });
}

const pageErrors = [];
function watch(page, name) {
	page.on('pageerror', (error) => pageErrors.push(`${name}: ${error.message}`));
	page.on('console', (message) => {
		// Chrome logs every 4xx response; the bad-token check causes one on purpose.
		if (message.type() === 'error' && !message.text().startsWith('Failed to load resource')) {
			pageErrors.push(`${name}: ${message.text()}`);
		}
	});
	return page;
}

try {
	const worker = context.serviceWorkers()[0] ?? await context.waitForEvent('serviceworker');
	const extensionId = new URL(worker.url()).host;
	const extensionUrl = (path) => `chrome-extension://${extensionId}/${path}`;

	// (On install the extension opens its own settings tab too; this test uses a tab of its own.)
	const options = watch(await context.newPage(), 'options');

	await step('settings page rejects a bad token', async () => {
		await options.goto(extensionUrl('options.html'));
		await options.fill('#serverUrl', serverUrl);
		await options.fill('#token', 'postia_wrong');
		await options.click('#save');
		await options.locator('#result.error').waitFor();
		assert.match(await options.textContent('#result'), /not valid/);
	});

	await step('settings page saves and tests the connection', async () => {
		await options.fill('#token', TOKEN);
		await options.click('#save');
		await options.locator('#result.success').waitFor();
		assert.match(await options.textContent('#result'), /^Connected/);
		await screenshot(options, 'options.png');
		await options.close();
	});

	const mail = watch(await context.newPage(), 'fixture');
	await mail.goto(fixtureUrl);
	const tabId = await worker.evaluate(
		async (url) => (await chrome.tabs.query({})).find((tab) => tab.url?.startsWith(url))?.id,
		fixtureUrl.split('#')[0]);
	assert.ok(tabId, 'found the test page tab');

	// The panel goes in its own window, so the test page stays the active tab of its window, as with a side panel.
	const panelOpened = context.waitForEvent('page', (p) => p.url().includes('panel.html'));
	await worker.evaluate((url) => chrome.windows.create({ url, type: 'popup', width: 420, height: 900 }),
		extensionUrl(`panel.html?tabId=${tabId}`));
	const panel = watch(await panelOpened, 'panel');
	await panel.locator('#mode option[value="Email"]').waitFor({ state: 'attached' });

	await step('panel asks the user to focus a field when nothing is focused', async () => {
		await mail.evaluate(() => {
			document.activeElement?.blur();
			getSelection().removeAllRanges();
		});
		await panel.click('#run');
		await panel.locator('#status.error').waitFor();
		assert.match(await panel.textContent('#status'), /Click into the text/);
	});

	await step('feedback on a textarea, with page context', async () => {
		await mail.focus('#plain');
		await panel.selectOption('#mode', 'Email');
		await panel.fill('#instructions', 'Keep it short\n\n  Is Q3 right?  ');
		await panel.click('#run');
		await panel.locator('.card').first().waitFor({ timeout: 120_000 });
		if (fake) {
			const body = requests.at(-1);
			assert.equal(body.text, 'Hi Sam, I checked teh numbers and they look fine.');
			assert.equal(body.intent, 'Email');
			assert.deepEqual(body.instructions, ['Keep it short', 'Is Q3 right?']);
			assert.deepEqual(body.dismissed, []);
			assert.equal(body.page.url, fixtureUrl);
			assert.equal(body.page.title, 'Re: Q3 numbers - Test Mail');
			assert.match(body.page.text, /Sam wrote: Hi, could you check the Q3 numbers/);
			assert.ok(!body.page.text.includes('I checked teh numbers'), 'the draft is not repeated as page context');
		}
		assert.match(await panel.textContent('#status'), /\d+ suggestions?\./);
		await screenshot(panel, 'panel.png');
	});

	await step('Apply edits the textarea like typing would', async () => {
		await panel.locator('.card', { hasText: 'teh' }).first().getByRole('button', { name: 'Apply' }).click();
		await panel.locator('.card.applied').first().waitFor();
		assert.equal(await mail.inputValue('#plain'), 'Hi Sam, I checked the numbers and they look fine.');
		assert.ok(await mail.evaluate(() => window.plainInputs) > 0, 'the page saw an input event');
	});

	if (fake) {
		await step('Apply on text that is gone says so', async () => {
			const stale = panel.locator('.card', { hasText: 'Stale suggestion' });
			await stale.getByRole('button', { name: 'Apply' }).click();
			await stale.locator('.card-note', { hasText: "isn't in the field any more" }).waitFor();
		});

		await step('Dismiss removes the card', async () => {
			await panel.locator('.card', { hasText: 'Q3 runs July' }).getByRole('button', { name: 'Dismiss' }).click();
			assert.equal(await panel.locator('.card', { hasText: 'Q3 runs July' }).count(), 0);
		});
	}

	await step('feedback on a rich-text editor sends back what was applied and dismissed', async () => {
		await mail.click('#editor p');
		await panel.click('#run');
		await panel.locator('.card').first().waitFor({ timeout: 120_000 });
		if (fake) {
			const body = requests.at(-1);
			assert.equal(body.text.trim(), 'Thanks for the quick reply. I checked teh totals.');
			assert.deepEqual(body.dismissed.map((d) => [d.summary, d.applied]), [
				['Fix the typo', true],
				['Q3 runs July to September', false],
			]);
			assert.ok(!body.page.text.includes('I checked teh totals'), 'the draft is not repeated as page context');
		}
	});

	await step('Apply edits the rich-text editor, across formatting too', async () => {
		await panel.locator('.card', { hasText: 'teh' }).first().getByRole('button', { name: 'Apply' }).click();
		await panel.locator('.card.applied').first().waitFor();
		if (fake) {
			await panel.locator('.card', { hasText: 'Warmer thanks' }).getByRole('button', { name: 'Apply' }).click();
			await panel.locator('.card.applied').nth(1).waitFor();
			assert.equal((await mail.innerText('#editor')).trim(), 'Thanks for your quick reply. I checked the totals.');
		} else {
			assert.match(await mail.innerText('#editor'), /I checked the totals/);
		}
		assert.ok(await mail.evaluate(() => window.editorInputs) > 0, 'the page saw an input event');
	});

	await step('selected page text can be reviewed but not applied', async () => {
		await mail.evaluate(() => {
			document.activeElement?.blur();
			const paragraph = document.querySelector('#thread p');
			getSelection().selectAllChildren(paragraph);
		});
		await panel.click('#run');
		await panel.locator('.card').first().waitFor({ timeout: 120_000 });
		assert.equal(await panel.getByRole('button', { name: 'Apply' }).count(), 0);
		assert.match(await panel.textContent('#status'), /can only be copied/);
		if (fake) assert.match(requests.at(-1).text, /^\s*Sam wrote: Hi, could you check/);
	});

	assert.deepEqual(pageErrors, [], 'no errors in the extension pages or the test page');
	console.log(`\nAll ${steps.length} checks passed${fake ? '' : ` against ${serverUrl}`}.`);
} finally {
	await context.close();
	api?.close();
	site.close();
	await rm(extensionDir, { recursive: true, force: true });
	await rm(profileDir, { recursive: true, force: true }).catch(() => {});
}
