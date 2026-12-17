// Firefox names the extension API `browser`, Chrome `chrome`. In Manifest V3 both return promises.
export const ext = globalThis.browser ?? globalThis.chrome;
