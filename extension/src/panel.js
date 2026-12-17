import { ext } from './lib/browser.js';
import { callApi, PostiaError } from './lib/api.js';
import { applySuggestion, captureDraft } from './lib/page-scripts.js';
import { loadSettings, onSettingsChanged, saveSettings } from './lib/settings.js';

// The panel works on the active tab of its window. Opened as panel.html?tabId=N (in a tab or window
// of its own, as the tests do) it works on that tab instead.
const pinnedTabId = Number(new URLSearchParams(location.search).get('tabId')) || null;

// A first guess at the writing mode for well-known sites. Once you pick a mode on a site, that wins.
const SITE_MODES = [
	[/(^|\.)(mail\.google\.com|outlook\.live\.com|outlook\.office\.com|outlook\.office365\.com|mail\.yahoo\.com|mail\.proton\.me|app\.fastmail\.com)$/, 'Email'],
	[/(^|\.)(linkedin\.com|x\.com|twitter\.com|facebook\.com|threads\.net|threads\.com|bsky\.app|instagram\.com|mastodon\.social)$/, 'SocialMediaPost'],
	[/(^|\.)(slack\.com|teams\.microsoft\.com|teams\.live\.com|discord\.com|web\.whatsapp\.com|messenger\.com|web\.telegram\.org)$/, 'ShortMessage'],
	[/(^|\.)(stackoverflow\.com|stackexchange\.com|superuser\.com|serverfault\.com|quora\.com)$/, 'Answer'],
	[/(^|\.)(medium\.com|substack\.com|wordpress\.com|ghost\.io|dev\.to|hashnode\.com|hashnode\.dev|blogger\.com)$/, 'BlogPost'],
];

const TYPE_LABELS = {
	FactCheck: 'Fact check',
	Style: 'Style',
	Structure: 'Structure',
	Terminology: 'Terminology',
	General: 'Suggestion',
	Answer: 'Answer',
};

const $ = (id) => document.getElementById(id);
const els = {
	setup: $('setup'),
	compose: $('compose'),
	target: $('target'),
	mode: $('mode'),
	instructions: $('instructions'),
	includePage: $('includePage'),
	run: $('run'),
	cancel: $('cancel'),
	status: $('status'),
	results: $('results'),
};

let settings = await loadSettings();
let intents = [];
let shortcut = '';
let items = [];
// What the author dismissed or applied for the current draft; sent back so it isn't suggested again.
let dismissed = [];
let draftKey = null;
// Where the last feedback came from, so Apply edits the same field.
let source = null;
let controller = null;
let shownHost = null;

els.includePage.checked = settings.includePage;
$('openSettings').addEventListener('click', () => ext.runtime.openOptionsPage());
$('setupButton').addEventListener('click', () => ext.runtime.openOptionsPage());
els.run.addEventListener('click', run);
els.cancel.addEventListener('click', () => controller?.abort());
els.includePage.addEventListener('change', () => saveSettings({ includePage: els.includePage.checked }));

onSettingsChanged(async (changes) => {
	settings = await loadSettings();
	if (changes.serverUrl || changes.token) await connect();
});

if (!pinnedTabId) {
	ext.tabs.onActivated.addListener(showTarget);
	ext.tabs.onUpdated.addListener((tabId, change) => {
		if (change.url || change.status === 'complete') showTarget();
	});
	ext.runtime.onMessage.addListener((message) => {
		if (message?.type === 'postia:tab-activated') showTarget();
	});
}

shortcut = await currentShortcut();
await connect();

async function connect() {
	const configured = Boolean(settings.serverUrl);
	els.setup.hidden = configured;
	els.compose.hidden = !configured;
	if (!configured) return;

	try {
		intents = await callApi(settings, '/api/v1/intents');
		setStatus('');
	} catch (error) {
		intents = [];
		showError(error);
	}
	fillModes();
	shownHost = null;
	await showTarget();
}

function fillModes() {
	const options = intents.length ? intents : [{ intent: 'BlogPost', label: 'Blog Post', description: '' }];
	els.mode.replaceChildren(...options.map(({ intent, label, description }) => {
		const option = new Option(label, intent);
		option.title = description;
		return option;
	}));
	selectMode(settings.lastMode);
}

function selectMode(intent) {
	if (intent && [...els.mode.options].some((o) => o.value === intent)) els.mode.value = intent;
}

function modeForHost(host) {
	return settings.modeBySite[host]
		?? SITE_MODES.find(([pattern]) => pattern.test(host))?.[1]
		?? settings.lastMode;
}

async function targetTab() {
	if (pinnedTabId) return ext.tabs.get(pinnedTabId);
	const [tab] = await ext.tabs.query({ active: true, currentWindow: true });
	return tab;
}

// The URL is only visible once the toolbar button was clicked on the tab, which is also when we can read it.
async function showTarget() {
	const tab = await targetTab().catch(() => null);
	const host = hostOf(tab?.url);
	if (host) {
		els.target.replaceChildren('Page: ', strong(host));
		// Only when the site changes, so a tab loading in the background doesn't undo the mode you just picked.
		if (host !== shownHost) selectMode(modeForHost(host));
		shownHost = host;
	} else {
		els.target.textContent = `To review what you're writing, click the Postia toolbar button${shortcut ? ` (or press ${shortcut})` : ''} on that page.`;
	}
}

async function run() {
	if (controller) return;
	clearResults();

	const tab = await targetTab().catch(() => null);
	if (!tab) {
		setStatus('There is no page to review.', 'error');
		return;
	}

	let capture;
	try {
		const [injection] = await ext.scripting.executeScript({
			target: { tabId: tab.id },
			func: captureDraft,
			args: [els.includePage.checked],
		});
		capture = injection?.result;
	} catch {
		setStatus(cantReadPage(tab), 'error');
		return;
	}

	if (!capture?.ok) {
		setStatus(capture?.reason === 'empty'
			? 'The field you are in is empty.'
			: "Click into the text you're writing (or select text on the page), then try again.", 'error');
		return;
	}

	// Dismissed suggestions belong to one draft; a different page starts afresh.
	const key = draftKeyOf(capture.url);
	if (key !== draftKey) {
		draftKey = key;
		dismissed = [];
	}

	const host = hostOf(capture.url);
	const mode = els.mode.value;
	await saveSettings({ lastMode: mode, modeBySite: { ...settings.modeBySite, [host]: mode } });

	const body = {
		text: capture.text,
		intent: mode,
		instructions: els.instructions.value.split('\n').map((line) => line.trim()).filter(Boolean),
		dismissed,
	};
	if (els.includePage.checked) body.page = { url: capture.url, title: capture.title, text: capture.pageText };

	controller = new AbortController();
	setBusy(true);
	const what = capture.kind === 'selection' ? 'selected characters' : 'characters';
	setStatus(`Reviewing ${capture.text.length.toLocaleString()} ${what} from ${host}…`, 'busy');
	try {
		const data = await callApi(settings, '/api/v1/feedback', { method: 'POST', body, signal: controller.signal });
		source = { tabId: tab.id, editable: capture.editable };
		items = data.items.map((item) => ({ ...item, state: 'new' }));
		render();
		setStatus(items.length
			? `${items.length} suggestion${items.length === 1 ? '' : 's'}.${capture.editable ? '' : ' Selected text can only be copied, not edited.'}`
			: 'No suggestions. It reads well.', items.length ? '' : 'success');
	} catch (error) {
		if (error.name === 'AbortError') setStatus('Cancelled.');
		else showError(error);
	} finally {
		controller = null;
		setBusy(false);
	}
}

function render() {
	els.results.replaceChildren(...items.filter((item) => item.state !== 'dismissed').map(card));
}

function card(item) {
	const article = el('article', `card type-${item.type.toLowerCase()}${item.state === 'applied' ? ' applied' : ''}`);

	const head = el('div', 'card-head');
	head.append(el('span', 'badge', TYPE_LABELS[item.type] ?? item.type));
	const importance = el('span', 'importance');
	importance.style.setProperty('--importance', `${Math.round(item.importance * 100)}%`);
	importance.title = `Importance ${Math.round(item.importance * 100)}%`;
	head.append(importance);
	article.append(head, el('p', 'summary', item.summary));
	if (item.details) article.append(el('p', 'details', item.details));

	const hasChange = Boolean(item.originalText && item.replacementText);
	if (hasChange) {
		const change = el('div', 'change');
		change.append(el('del', '', item.originalText), el('ins', '', item.replacementText));
		article.append(change);
	}

	const actions = el('div', 'card-actions');
	const note = el('p', 'card-note');
	if (item.state === 'applied') {
		note.textContent = 'Applied.';
	} else {
		if (hasChange && source?.editable) {
			actions.append(button('Apply', 'primary', () => apply(item, note)));
		}
		const copyText = hasChange ? item.replacementText : [item.summary, item.details].filter(Boolean).join('\n\n');
		actions.append(button('Copy', 'secondary', async () => {
			note.textContent = await copy(copyText) ? 'Copied.' : "Couldn't copy. Select the text above instead.";
		}));
		actions.append(button('Dismiss', 'secondary', () => dismiss(item)));
	}
	article.append(actions, note);
	return article;
}

async function apply(item, note) {
	let result;
	try {
		const [injection] = await ext.scripting.executeScript({
			target: { tabId: source.tabId },
			func: applySuggestion,
			args: [item.originalText, item.replacementText],
		});
		result = injection?.result;
	} catch {
		result = { ok: false, reason: 'no-access' };
	}

	if (result?.ok) {
		item.state = 'applied';
		dismissed.push({ type: item.type, summary: item.summary, details: item.details, applied: true });
		render();
		return;
	}

	const copied = await copy(item.replacementText);
	const why = {
		'not-found': "That text isn't in the field any more.",
		gone: 'The text field is gone.',
		'no-access': 'Postia lost access to the page, probably because it navigated.',
	}[result?.reason] ?? "Couldn't change the field.";
	note.textContent = `${why} ${copied ? 'The suggestion was copied instead.' : 'Copy the suggestion from the card instead.'}`;
}

function dismiss(item) {
	item.state = 'dismissed';
	dismissed.push({ type: item.type, summary: item.summary, details: item.details, applied: false });
	render();
}

async function copy(text) {
	try {
		await navigator.clipboard.writeText(text);
		return true;
	} catch {
		return false;
	}
}

function showError(error) {
	if (!(error instanceof PostiaError)) {
		setStatus(`Something went wrong: ${error.message}`, 'error');
		return;
	}
	setStatus(error.message, 'error');
	if (error.kind === 'auth' || error.kind === 'setup' || error.kind === 'network') {
		els.status.append(button('Open settings', 'secondary', () => ext.runtime.openOptionsPage()));
	}
}

function cantReadPage(tab) {
	if (/^(chrome|edge|about|moz-extension|chrome-extension|view-source):/.test(tab.url ?? '')
		|| /^https:\/\/(chromewebstore\.google\.com|addons\.mozilla\.org)\//.test(tab.url ?? '')) {
		return "Browsers don't let extensions read this page.";
	}
	return `Postia can't read this page yet. Click the Postia toolbar button${shortcut ? ` (or press ${shortcut})` : ''} while you're on it, then try again.`;
}

async function currentShortcut() {
	const commands = await ext.commands?.getAll?.().catch(() => []) ?? [];
	return commands.find((c) => c.name === '_execute_action')?.shortcut ?? '';
}

function setBusy(busy) {
	els.run.disabled = busy;
	els.cancel.hidden = !busy;
}

function setStatus(message, kind = '') {
	els.status.textContent = message;
	els.status.className = `status ${kind}`.trim();
}

function clearResults() {
	items = [];
	render();
	setStatus('');
}

function hostOf(url) {
	try {
		const parsed = new URL(url);
		return parsed.protocol.startsWith('http') ? parsed.hostname : null;
	} catch {
		return null;
	}
}

// Same page and same view (Gmail and other web apps switch drafts in the #fragment), ignoring the query.
function draftKeyOf(url) {
	const parsed = new URL(url);
	return `${parsed.origin}${parsed.pathname}${parsed.hash}`;
}

function el(tag, className, text) {
	const node = document.createElement(tag);
	if (className) node.className = className;
	if (text !== undefined) node.textContent = text;
	return node;
}

function strong(text) {
	return el('strong', '', text);
}

function button(label, className, onClick) {
	const node = el('button', className, label);
	node.type = 'button';
	node.addEventListener('click', onClick);
	return node;
}
