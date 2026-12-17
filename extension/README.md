# Postia browser extension

Gets feedback from your Postia server on whatever you're writing in Chrome or Firefox: an email, a LinkedIn post, a comment. It runs the same agents as Postia's editor, through Postia's [HTTP API](../README.md#http-api).

1. Click into the text you're writing (or select text on a page).
2. Click the Postia toolbar button, or press **Alt+Shift+P**. The Postia side panel opens.
3. Pick the writing mode, add instructions if you like, and choose **Get feedback**.
4. On each suggestion, choose **Apply** to make the change in the page, **Copy**, or **Dismiss**. Applied and dismissed suggestions aren't suggested again for the same draft.

With **Include text from the page** on, the panel also sends the page's address, title and the text around your field (for example, the email you're replying to), up to 8,000 characters. The panel remembers the writing mode you use on each site, and guesses one for well-known sites (Gmail and Outlook: Email, LinkedIn and X: Social Media Post, Slack: Short Message, and so on).

## Install it for yourself

Build it first (Node 18 or later, no packages needed):

```powershell
cd extension
node build.mjs
```

This writes `dist/chrome` and `dist/firefox`.

**Chrome** (and other Chromium browsers with the side panel API): open `chrome://extensions`, turn on **Developer mode**, choose **Load unpacked** and pick `extension/dist/chrome`. It stays installed across restarts. After a rebuild, choose the reload button on the extension's card.

**Firefox** (140 or later): open `about:debugging#/runtime/this-firefox`, choose **Load Temporary Add-on…** and pick `extension/dist/firefox/manifest.json`. Temporary add-ons are removed when Firefox closes. To keep it, sign it as an unlisted add-on with your [addons.mozilla.org](https://addons.mozilla.org/developers/) account (it isn't published, you just get a signed file to install):

```powershell
npx web-ext sign --source-dir dist/firefox --channel unlisted --api-key <your JWT issuer> --api-secret <your JWT secret>
```

On first install the extension opens its settings. Enter the address you open Postia at, and an API token: in Postia, sign in and choose **API tokens** in the header. If your server has sign-in turned off, leave the token empty. **Save and test** asks the browser for permission to talk to that one address, then checks the connection.

## Permissions

| Permission | Why |
| --- | --- |
| `activeTab`, `scripting` | Read the text you're writing and apply suggestions, only on the tab where you clicked the toolbar button or pressed the shortcut, and only until that tab navigates away. |
| `storage` | Keep the server address, token and preferences on this device. |
| `sidePanel` (Chrome) | Show the panel next to the page. Firefox uses its sidebar instead. |
| Your Postia server's address | Requested in the settings page, for that address only. Install time asks for no site access. |

The extension sends nothing until you choose **Get feedback**, and then only to your Postia server, which passes it to the language model it's configured with. The token is never sent anywhere else, and the browser's Postia sign-in cookie is never used. The Firefox build declares this in `data_collection_permissions` (website content and personal communications).

## What works where

- **Text fields and text areas**: read and edited directly. Apply goes through the browser's own editing command where it can, so the page's editor sees a normal edit and, in most editors, Ctrl+Z undoes it.
- **Rich-text editors** built on `contenteditable` (most mail, social and comment editors): the same, as long as the text to replace sits within one paragraph. When it can't be found, for example because you've edited it since, the suggestion is copied to the clipboard instead.
- **Selected text** on any page: reviewed, but suggestions can only be copied.
- **Not readable**: editors inside a frame from another site, editors that draw their own text (Google Docs), and browser pages such as settings and extension stores.
- If you switch tabs or the page navigates, click the toolbar button again on the page you want to review.

## Development

```
extension/
  build.mjs           builds dist/chrome and dist/firefox (manifests differ: side panel vs. sidebar, service worker vs. event page)
  src/
    background.js     opens the panel when the toolbar button is clicked
    panel.*           the side panel / sidebar
    options.*         the settings page
    lib/api.js        Postia API client
    lib/page-scripts.js  the two functions injected into the page: captureDraft and applySuggestion
  test/
    e2e.mjs           end-to-end test in Chromium
    fixture.html      the test page (a mail thread with a text area and a rich-text editor)
```

`lib/page-scripts.js` functions are serialized and run in the page, so each must be self-contained.

The end-to-end test loads `dist/chrome` into Playwright's Chromium against a fake Postia API and drives the settings page and the panel (opened in its own window as `panel.html?tabId=…`, since clicking the toolbar can't be automated):

```powershell
npm install
npx playwright-core install chromium
npm test
```

- `POSTIA_URL` and `POSTIA_TOKEN` run it against a real Postia server instead. The server's model must then suggest replacing "teh" with "the" in the test text.
- `PLAYWRIGHT_CORE` points at a `playwright-core` folder installed elsewhere.
- `HEADED=1` shows the browser, and `SCREENSHOTS=<folder>` saves pictures of the settings page and the panel.

The test can't cover the toolbar button and the access it grants (the test copy of the extension is granted the test hosts up front instead), or Firefox. To check Firefox by hand, load the temporary add-on, point it at a Postia server, and try it in a mail or social site's editor.
