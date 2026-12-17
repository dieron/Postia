import { ext } from './lib/browser.js';
import { callApi, isInsecureServer, normalizeServerUrl, PostiaError, serverPermission } from './lib/api.js';
import { loadSettings, saveSettings } from './lib/settings.js';

const form = document.getElementById('form');
const serverInput = document.getElementById('serverUrl');
const tokenInput = document.getElementById('token');
const tokensLink = document.getElementById('tokensLink');
const insecure = document.getElementById('insecure');
const saveButton = document.getElementById('save');
const result = document.getElementById('result');

let saved = await loadSettings();
serverInput.value = saved.serverUrl;
tokenInput.value = saved.token;
updateHints();
showShortcut();

serverInput.addEventListener('input', updateHints);
form.addEventListener('submit', (event) => {
	event.preventDefault();
	save();
});

function updateHints() {
	const url = normalizeServerUrl(serverInput.value);
	tokensLink.href = url ? `${url}/settings/api-tokens` : '#';
	insecure.hidden = !url || !isInsecureServer(url);
}

async function showShortcut() {
	const commands = await ext.commands?.getAll?.().catch(() => []) ?? [];
	// Empty when the suggested keys were taken, or the user removed the shortcut.
	const shortcut = commands.find((c) => c.name === '_execute_action')?.shortcut;
	document.getElementById('shortcut').textContent = shortcut ?? '';
	document.getElementById('shortcutHint').hidden = !shortcut;
}

function save() {
	const serverUrl = normalizeServerUrl(serverInput.value);
	const token = tokenInput.value.trim();
	if (!serverUrl) {
		show('Enter the address of your Postia server, like https://postia.example.com.', 'error');
		serverInput.focus();
		return;
	}

	// Ask before anything else is awaited: browsers only show the prompt while the click is still "fresh".
	const permission = ext.permissions.request({ origins: [serverPermission(serverUrl)] });

	saveButton.disabled = true;
	show('Connecting…');
	permission
		.then(async (granted) => {
			if (!granted) {
				show(`The extension needs your permission to talk to ${new URL(serverUrl).host}. Choose Save and test again and allow it.`, 'error');
				return;
			}

			const previous = saved.serverUrl;
			await saveSettings({ serverUrl, token });
			saved = await loadSettings();
			serverInput.value = serverUrl;

			// Don't keep access to a server that's no longer used.
			if (previous && serverPermission(previous) !== serverPermission(serverUrl)) {
				await ext.permissions.remove({ origins: [serverPermission(previous)] }).catch(() => {});
			}

			const me = await callApi(saved, '/api/v1/me');
			if (!me.authEnabled) {
				show('Connected. This server has sign-in turned off, so it accepts requests without a token.', 'success');
			} else {
				show(`Connected as ${me.email} with the token "${me.tokenName}".`, 'success');
			}
		})
		.catch((error) => {
			show(error instanceof PostiaError ? error.message : `Something went wrong: ${error.message}`, 'error');
		})
		.finally(() => {
			saveButton.disabled = false;
		});
}

function show(message, kind = '') {
	result.textContent = message;
	result.className = kind;
}
