/** Maps a test card number to the simulator's token — the API never receives card numbers. */
export function tokenizeTestCard(card: string): string {
  const digits = card.replace(/\D/g, '');
  const map: Record<string, string> = { '4242424242424242': 'tok_4242', '4000000000000002': 'tok_0002', '4000000000009995': 'tok_9995', '4000000000000119': 'tok_0119', '4000000000000259': 'tok_0259' };
  return map[digits] ?? 'tok_invalid';
}
