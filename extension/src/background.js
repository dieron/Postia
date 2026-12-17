// Chrome runs this as a service worker, Firefox as an event page. Keep it a plain script (no imports).
const ext = globalThis.browser ?? globalThis.chrome;

// Clicking the toolbar button (or pressing the shortcut) does two things: it opens the panel, and it
// grants activeTab, which is what lets the panel read and edit this one page until it navigates away.
ext.action.onClicked.addListener((tab) => {
	// Both browsers only allow opening the panel synchronously inside the click.
	if (ext.sidePanel?.open) {
		ext.sidePanel.open({ windowId: tab.windowId }).catch(() => {});
	} else if (ext.sidebarAction?.open) {
		ext.sidebarAction.open().catch(() => {});
	}
	// An already open panel won't notice the new access on its own.
	ext.runtime.sendMessage({ type: 'postia:tab-activated', tabId: tab.id }).catch(() => {});
});

ext.runtime.onInstalled.addListener(async ({ reason }) => {
	if (reason !== 'install') return;
	const { serverUrl } = await ext.storage.local.get({ serverUrl: '' });
	if (!serverUrl) ext.runtime.openOptionsPage();
});
