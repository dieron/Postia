// Functions the panel injects into the page with scripting.executeScript.
// The browser serializes each function on its own, so each must be self-contained:
// no imports, no outside variables, helpers declared inside.
// They run in the extension's isolated world, so the page's scripts can't see what they keep
// on globalThis, and successive injections into the same page share it.

/**
 * Finds what the author is writing: the focused text field or editor, else the selected text.
 * Remembers the field so applySuggestion can edit it later.
 */
export function captureDraft(includePage) {
	const PAGE_TEXT_LIMIT = 8000;
	// Climb from the field until the surrounding text (minus the draft) is at least this long:
	// in a mail reply that's usually the thread, under a social post the post itself.
	const CONTEXT_MIN = 1500;
	const TEXT_INPUT_TYPES = ['text', 'search', 'email', 'url'];

	function deepActiveElement() {
		let el = document.activeElement;
		for (;;) {
			if (!el) return null;
			if (el.shadowRoot?.activeElement) {
				el = el.shadowRoot.activeElement;
				continue;
			}
			if (el.tagName === 'IFRAME' || el.tagName === 'FRAME') {
				let inner = null;
				try {
					inner = el.contentDocument;
				} catch {
					// Cross-origin frame: its content isn't ours to read.
				}
				if (!inner?.activeElement) return null;
				el = inner.activeElement;
				continue;
			}
			return el;
		}
	}

	function editableField(el) {
		if (!el) return null;
		if (el.tagName === 'TEXTAREA') return { el, kind: 'textarea' };
		if (el.tagName === 'INPUT' && TEXT_INPUT_TYPES.includes((el.type || 'text').toLowerCase())) {
			return { el, kind: 'input' };
		}
		if (el.isContentEditable || el.ownerDocument.designMode === 'on') {
			// Use the editing host, not whichever paragraph inside it has the caret.
			let host = el;
			while (host.parentElement?.isContentEditable) host = host.parentElement;
			return { el: host, kind: 'contenteditable' };
		}
		return null;
	}

	function fieldText(field) {
		return field.kind === 'contenteditable' ? field.el.innerText : field.el.value;
	}

	// The element's parent, stepping out of same-origin frames when we reach the top of one.
	function parentOf(node) {
		if (node.parentElement) return node.parentElement;
		try {
			return node.ownerDocument.defaultView.frameElement ?? null;
		} catch {
			return null;
		}
	}

	function surroundingText(start, draft) {
		let node = start;
		let text = '';
		while (node) {
			const parent = parentOf(node);
			if (!parent) break;
			node = parent;
			text = node.innerText ?? '';
			if (text.length - draft.length >= CONTEXT_MIN || node === document.body) break;
		}
		if (draft && text.includes(draft)) text = text.replace(draft, ' ');
		text = text.replace(/\n{3,}/g, '\n\n').trim();
		return text.length > PAGE_TEXT_LIMIT ? text.slice(0, PAGE_TEXT_LIMIT) : text;
	}

	const active = deepActiveElement();
	const field = editableField(active);
	let text = '';
	let origin = active;
	let kind;

	if (field) {
		text = fieldText(field);
		kind = field.kind;
		origin = field.el;
	} else {
		const doc = active?.ownerDocument ?? document;
		const selection = doc.getSelection();
		text = selection?.toString() ?? '';
		kind = 'selection';
		origin = selection?.anchorNode?.parentElement ?? null;
	}

	if (!text.trim()) {
		globalThis.__postiaTarget = null;
		return { ok: false, reason: field ? 'empty' : 'nothing-focused' };
	}

	globalThis.__postiaTarget = field;
	return {
		ok: true,
		kind,
		editable: Boolean(field),
		text,
		url: location.href,
		title: document.title,
		pageText: includePage && origin ? surroundingText(origin, text) : '',
	};
}

/**
 * Replaces the first occurrence of originalText in the field captureDraft found.
 * Uses the browser's own editing command where possible, so the page's editor sees a normal edit
 * (and Ctrl+Z undoes it).
 */
export function applySuggestion(originalText, replacementText) {
	// Finds needle in haystack, first exactly, then ignoring differences in whitespace.
	// Returns [start, end) in haystack, or null.
	function locate(haystack, needle) {
		const exact = haystack.indexOf(needle);
		if (exact >= 0) return [exact, exact + needle.length];

		const target = needle.replace(/[\s ]+/g, ' ').trim();
		if (!target) return null;
		let normalized = '';
		const positions = [];
		for (let i = 0; i < haystack.length; i++) {
			const isSpace = /[\s ]/.test(haystack[i]);
			if (isSpace && normalized.endsWith(' ')) continue;
			normalized += isSpace ? ' ' : haystack[i];
			positions.push(i);
		}
		const at = normalized.indexOf(target);
		return at < 0 ? null : [positions[at], positions[at + target.length - 1] + 1];
	}

	function insertText(doc, text) {
		try {
			return doc.execCommand('insertText', false, text);
		} catch {
			return false;
		}
	}

	function nativeValueSetter(el) {
		for (let proto = Object.getPrototypeOf(el); proto; proto = Object.getPrototypeOf(proto)) {
			const descriptor = Object.getOwnPropertyDescriptor(proto, 'value');
			if (descriptor?.set) return descriptor.set;
		}
		return null;
	}

	const target = globalThis.__postiaTarget;
	if (!target?.el?.isConnected) return { ok: false, reason: 'gone' };

	const { el, kind } = target;
	const doc = el.ownerDocument;
	const win = doc.defaultView;

	if (kind === 'textarea' || kind === 'input') {
		const before = el.value;
		const span = locate(before, originalText);
		if (!span) return { ok: false, reason: 'not-found' };
		const expected = before.slice(0, span[0]) + replacementText + before.slice(span[1]);

		el.focus();
		el.setSelectionRange(span[0], span[1]);
		if (!insertText(doc, replacementText) || el.value !== expected) {
			// Fall back to setting the value. Going through the native setter and firing "input"
			// lets frameworks that track the value themselves (React and friends) notice.
			nativeValueSetter(el)?.call(el, expected);
			el.dispatchEvent(new win.Event('input', { bubbles: true }));
		}
		const caret = span[0] + replacementText.length;
		el.setSelectionRange(caret, caret);
		return { ok: true };
	}

	// contenteditable: map the match back onto the text nodes it spans.
	const walker = doc.createTreeWalker(el, 4 /* NodeFilter.SHOW_TEXT */);
	const nodes = [];
	let all = '';
	for (let node = walker.nextNode(); node; node = walker.nextNode()) {
		nodes.push({ node, start: all.length });
		all += node.data;
	}
	const span = locate(all, originalText);
	if (!span) return { ok: false, reason: 'not-found' };

	function pointAt(index) {
		let i = nodes.length - 1;
		while (i > 0 && nodes[i].start > index) i--;
		return { node: nodes[i].node, offset: index - nodes[i].start };
	}
	const start = pointAt(span[0]);
	const last = pointAt(span[1] - 1);
	const range = doc.createRange();
	range.setStart(start.node, start.offset);
	range.setEnd(last.node, last.offset + 1);

	el.focus();
	const selection = win.getSelection();
	selection.removeAllRanges();
	selection.addRange(range);
	if (!insertText(doc, replacementText)) {
		range.deleteContents();
		range.insertNode(doc.createTextNode(replacementText));
		selection.collapseToEnd();
		el.dispatchEvent(new win.InputEvent('input', { bubbles: true, inputType: 'insertText', data: replacementText }));
	}
	return { ok: true };
}
