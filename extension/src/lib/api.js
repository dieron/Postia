// Talks to Postia's /api/v1 endpoints. See the "HTTP API" section of the repository README.

export class PostiaError extends Error {
	/** @param {'setup'|'network'|'auth'|'rate'|'invalid'|'server'} kind */
	constructor(message, kind, retryAfterSeconds = null) {
		super(message);
		this.kind = kind;
		this.retryAfterSeconds = retryAfterSeconds;
	}
}

/** Turns what the user typed into "https://host[/path]" without a trailing slash, or null. */
export function normalizeServerUrl(input) {
	let value = (input ?? '').trim();
	if (!value) return null;
	if (!/^[a-z][a-z0-9+.-]*:\/\//i.test(value)) value = `https://${value}`;
	let url;
	try {
		url = new URL(value);
	} catch {
		return null;
	}
	if (url.protocol !== 'https:' && url.protocol !== 'http:') return null;
	return `${url.origin}${url.pathname}`.replace(/\/+$/, '');
}

/** The host permission pattern the extension needs to call this server. */
export function serverPermission(serverUrl) {
	return `${new URL(serverUrl).origin}/*`;
}

/** True when the token would cross the network unencrypted. */
export function isInsecureServer(serverUrl) {
	const url = new URL(serverUrl);
	return url.protocol === 'http:' && !['localhost', '127.0.0.1', '[::1]'].includes(url.hostname);
}

export async function callApi(settings, path, { method = 'GET', body, signal } = {}) {
	if (!settings.serverUrl) {
		throw new PostiaError('Connect the extension to your Postia server first.', 'setup');
	}

	const headers = { Accept: 'application/json' };
	if (settings.token) headers.Authorization = `Bearer ${settings.token}`;
	if (body !== undefined) headers['Content-Type'] = 'application/json';

	let response;
	try {
		response = await fetch(settings.serverUrl + path, {
			method,
			headers,
			body: body === undefined ? undefined : JSON.stringify(body),
			signal,
			// The API only accepts tokens; never send the browser's Postia sign-in cookie.
			credentials: 'omit',
		});
	} catch (error) {
		if (error.name === 'AbortError') throw error;
		throw new PostiaError(
			`Can't reach ${settings.serverUrl}. Check the address in the extension settings and that the server is running.`,
			'network');
	}

	const data = await response.json().catch(() => null);
	if (response.ok) {
		if (data === null) throw new PostiaError(`${settings.serverUrl} answered, but not like a Postia server.`, 'server');
		return data;
	}

	switch (response.status) {
		case 401:
			throw new PostiaError(
				data?.detail ?? 'The server rejected the API token.',
				'auth');
		case 404:
			throw new PostiaError(
				`${settings.serverUrl} has no Postia API. Check the address, and that the server runs a Postia version with the API.`,
				'server');
		case 429: {
			const retryAfter = Number(response.headers.get('Retry-After')) || null;
			throw new PostiaError(
				`Too many requests. ${data?.detail ?? ''} Try again${retryAfter ? ` in ${retryAfter} seconds` : ' in a minute'}.`.replace(/\s+/g, ' '),
				'rate',
				retryAfter);
		}
		case 400: {
			const problems = Object.values(data?.errors ?? {}).flat();
			throw new PostiaError(problems.length ? problems.join(' ') : (data?.title ?? 'The server refused the request.'), 'invalid');
		}
		case 413:
			throw new PostiaError('That is too much text to send in one go.', 'invalid');
		default:
			throw new PostiaError(
				`The Postia server had a problem (${response.status}${data?.title ? `: ${data.title}` : ''}).`,
				'server');
	}
}
