/** Only same-site paths: "//evil.com" and "/\\evil.com" are other sites to a browser, so they go home instead. */
export function safeReturnTo(value: string | null): string {
  return value && value.startsWith('/') && !value.startsWith('//') && !value.includes('\\') && ![...value].some((c) => c.charCodeAt(0) < 32) ? value : '/';
}
