let editorInstance = null;
let debounceTimer = null;

export function initEasyMDE(textareaId, initialValue, dotNetRef) {
  if (editorInstance) {
    editorInstance.toTextArea();
    editorInstance = null;
  }

  const textarea = document.getElementById(textareaId);
  if (!textarea) return;

  editorInstance = new EasyMDE({
    element: textarea,
    initialValue: initialValue || "",
    spellChecker: false,
    autofocus: true,
    status: false,
    placeholder: "Start writing your post...",
    toolbar: [
      "bold",
      "italic",
      "heading",
      "|",
      "quote",
      "unordered-list",
      "ordered-list",
      "|",
      "link",
      "image",
      "code",
      "|",
      "preview",
      "side-by-side",
      "fullscreen",
      "|",
      "guide",
    ],
    minHeight: "100%",
  });

  editorInstance.codemirror.on("change", () => {
    clearTimeout(debounceTimer);
    debounceTimer = setTimeout(() => {
      const value = editorInstance.value();
      dotNetRef.invokeMethodAsync("OnEditorChanged", value);
    }, 1500);
  });
}

export function destroyEasyMDE() {
  clearTimeout(debounceTimer);
  if (editorInstance) {
    editorInstance.toTextArea();
    editorInstance = null;
  }
}

export function getValue() {
  return editorInstance ? editorInstance.value() : "";
}

export function setValue(content) {
  if (editorInstance) {
    editorInstance.value(content);
  }
}

export function applyReplacement(originalText, replacementText) {
  if (!editorInstance) return false;
  const cm = editorInstance.codemirror;
  const content = cm.getValue();
  const idx = content.indexOf(originalText);
  if (idx === -1) return false;
  const from = cm.posFromIndex(idx);
  const to = cm.posFromIndex(idx + originalText.length);
  cm.replaceRange(replacementText, from, to);
  return true;
}
