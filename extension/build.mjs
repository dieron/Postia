// Builds dist/chrome and dist/firefox from src/, each with its own manifest.
// No dependencies: `node build.mjs`.
import { cp, mkdir, readFile, rm, writeFile } from 'node:fs/promises';

const root = new URL('./', import.meta.url);
const { version } = JSON.parse(await readFile(new URL('package.json', root), 'utf8'));

const icons = { 16: 'icons/icon-16.png', 32: 'icons/icon-32.png', 48: 'icons/icon-48.png', 128: 'icons/icon-128.png' };

const base = {
	manifest_version: 3,
	name: 'Postia',
	version,
	description: "Get feedback from your Postia server on whatever you're writing: emails, posts, replies.",
	icons,
	action: { default_title: 'Postia: review what I am writing here', default_icon: icons },
	// activeTab: the page is only readable after you click the toolbar button (or press the shortcut) on it.
	// The Postia server's address is requested at runtime, in the settings page.
	permissions: ['activeTab', 'scripting', 'storage'],
	optional_host_permissions: ['https://*/*', 'http://*/*'],
	options_ui: { page: 'options.html', open_in_tab: true },
	commands: {
		_execute_action: {
			suggested_key: { default: 'Alt+Shift+P' },
			description: 'Open Postia for the current page',
		},
	},
};

const targets = {
	chrome: {
		...base,
		minimum_chrome_version: '116',
		background: { service_worker: 'background.js' },
		permissions: [...base.permissions, 'sidePanel'],
		side_panel: { default_path: 'panel.html' },
	},
	firefox: {
		...base,
		background: { scripts: ['background.js'] },
		sidebar_action: {
			default_panel: 'panel.html',
			default_title: 'Postia',
			default_icon: icons,
			open_at_install: false,
		},
		browser_specific_settings: {
			gecko: {
				id: '{2edbea4d-d40f-4750-a64a-ff3c43dc7839}',
				strict_min_version: '140.0',
				// The text you write and the page around it go to your Postia server (and on to its LLM).
				data_collection_permissions: { required: ['websiteContent', 'personalCommunications'] },
			},
		},
	},
};

const only = process.argv[2];
for (const [name, manifest] of Object.entries(targets)) {
	if (only && only !== name) continue;
	const out = new URL(`dist/${name}/`, root);
	await rm(out, { recursive: true, force: true });
	await mkdir(out, { recursive: true });
	await cp(new URL('src/', root), out, { recursive: true });
	await writeFile(new URL('manifest.json', out), JSON.stringify(manifest, null, 2) + '\n');
	console.log(`Built ${name}: ${decodeURIComponent(out.pathname).replace(/^\/([A-Za-z]:)/, '$1')}`);
}
