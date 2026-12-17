import { ext } from './browser.js';

// Kept in storage.local, not storage.sync: the token should stay on this device.
const DEFAULTS = {
	serverUrl: '',
	token: '',
	includePage: true,
	lastMode: 'BlogPost',
	modeBySite: {},
};

export async function loadSettings() {
	return ext.storage.local.get(DEFAULTS);
}

export async function saveSettings(patch) {
	await ext.storage.local.set(patch);
}

export function onSettingsChanged(callback) {
	ext.storage.onChanged.addListener((changes, area) => {
		if (area === 'local') callback(changes);
	});
}
