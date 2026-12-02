import { useEffect, useRef } from "react";
import { descriptionText, sanitizeDescriptionHtml } from "./descriptionSanitizer";

function runCommand(command, value = null) {
  document.execCommand(command, false, value);
}

export default function ProductDescriptionEditor({ value, onChange, maxLength = 4000 }) {
  const editorRef = useRef(null);

  useEffect(() => {
    if (!editorRef.current) return;
    const currentSanitized = sanitizeDescriptionHtml(editorRef.current.innerHTML);
    if (currentSanitized !== (value || "")) {
      editorRef.current.innerHTML = sanitizeDescriptionHtml(value || "");
    }
  }, [value]);

  const emit = () => {
    const sanitized = sanitizeDescriptionHtml(editorRef.current?.innerHTML || "");
    onChange(sanitized.slice(0, maxLength));
  };

  const format = (command, commandValue = null) => {
    editorRef.current?.focus();
    runCommand(command, commandValue);
    emit();
  };

  const handlePaste = (event) => {
    const html = event.clipboardData?.getData("text/html");
    const text = event.clipboardData?.getData("text/plain") || "";
    event.preventDefault();
    if (html) {
      runCommand("insertHTML", sanitizeDescriptionHtml(html));
    } else {
      runCommand("insertText", text);
    }
    emit();
  };

  return (
    <div className="admin-rich-text">
      <div className="admin-rich-text__toolbar" role="toolbar" aria-label="Description formatting">
        <button type="button" onMouseDown={(event) => event.preventDefault()} onClick={() => format("bold")} aria-label="Bold"><strong>B</strong></button>
        <button type="button" onMouseDown={(event) => event.preventDefault()} onClick={() => format("italic")} aria-label="Italic"><em>I</em></button>
        <button type="button" onMouseDown={(event) => event.preventDefault()} onClick={() => format("underline")} aria-label="Underline"><u>U</u></button>
        <button type="button" onMouseDown={(event) => event.preventDefault()} onClick={() => format("insertUnorderedList")} aria-label="Bulleted list">• List</button>
        <button type="button" onMouseDown={(event) => event.preventDefault()} onClick={() => format("insertOrderedList")} aria-label="Numbered list">1. List</button>
        <button type="button" onMouseDown={(event) => event.preventDefault()} onClick={() => format("formatBlock", "<p>")} aria-label="Paragraph">Paragraph</button>
        <button type="button" onMouseDown={(event) => event.preventDefault()} onClick={() => format("formatBlock", "<h2>")} aria-label="Heading">Heading</button>
        <button type="button" onMouseDown={(event) => event.preventDefault()} onClick={() => format("removeFormat")} aria-label="Clear formatting">Clear</button>
      </div>
      <div
        ref={editorRef}
        className="admin-rich-text__editor"
        contentEditable
        suppressContentEditableWarning
        role="textbox"
        aria-multiline="true"
        aria-label="Product description"
        data-placeholder="Describe the product. Formatting is preserved safely."
        onInput={emit}
        onBlur={emit}
        onPaste={handlePaste}
      />
      <small>{descriptionText(value).length}/{maxLength} text characters</small>
    </div>
  );
}
