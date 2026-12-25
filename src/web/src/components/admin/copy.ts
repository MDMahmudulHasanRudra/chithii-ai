/**
 * Copies text and reports whether it worked. navigator.clipboard is missing on plain http
 * (except on localhost), so fall back to a hidden text area and execCommand.
 */
export async function copyText(text: string): Promise<boolean> {
  if (navigator.clipboard) {
    try {
      await navigator.clipboard.writeText(text);
      return true;
    } catch {
      /* blocked by permissions: try the fallback */
    }
  }

  // Everything outside an open modal dialog is inert, so the text area has to live inside it.
  const host = document.querySelector("dialog[open]") ?? document.body;
  const focused = document.activeElement;
  const area = document.createElement("textarea");
  area.value = text;
  area.readOnly = true;
  area.style.position = "fixed";
  area.style.opacity = "0";
  host.appendChild(area);
  area.select();

  let copied = false;
  try {
    copied = document.execCommand("copy");
  } catch {
    copied = false;
  }

  area.remove();
  if (focused instanceof HTMLElement) focused.focus();
  return copied;
}
