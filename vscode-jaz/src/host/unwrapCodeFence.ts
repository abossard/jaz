const openFencePattern = /^(`{3,})[^`\r\n]*$/;
const closeFencePattern = /^[ \t]*(`{3,})[ \t]*$/;

export function unwrapCodeFence(response: string): string {
  const trimmed = response.trim();
  const firstBreak = trimmed.search(/\r?\n/);
  if (firstBreak < 0) {
    return response;
  }

  const firstLine = trimmed.slice(0, firstBreak);
  const openMatch = openFencePattern.exec(firstLine);
  if (!openMatch) {
    return response;
  }

  const fenceLength = openMatch[1]!.length;
  const firstBreakEnd = trimmed[firstBreak] === "\r" && trimmed[firstBreak + 1] === "\n"
    ? firstBreak + 2
    : firstBreak + 1;

  const lastNewline = trimmed.lastIndexOf("\n");
  if (lastNewline < firstBreak) {
    return response;
  }

  const lastLine = trimmed.slice(lastNewline + 1);
  const closeMatch = closeFencePattern.exec(lastLine);
  if (!closeMatch || closeMatch[1]!.length < fenceLength) {
    return response;
  }

  const lastBreakStart = lastNewline > 0 && trimmed[lastNewline - 1] === "\r"
    ? lastNewline - 1
    : lastNewline;
  if (firstBreakEnd > lastBreakStart) {
    return "";
  }

  const body = trimmed.slice(firstBreakEnd, lastBreakStart);
  const innerLines = body.split(/\r?\n/);
  for (const line of innerLines) {
    const innerClose = closeFencePattern.exec(line);
    if (innerClose && innerClose[1]!.length >= fenceLength) {
      return response;
    }
  }

  return body;
}
