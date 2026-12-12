import { differenceInCalendarDays, format, parseISO } from 'date-fns';

/** "Today", "Tomorrow", "Yesterday" or "Mon 14 Dec". */
export function dayLabel(iso: string, today = new Date()) {
  const diff = differenceInCalendarDays(parseISO(iso), today);
  if (diff === 0) return 'Today';
  if (diff === 1) return 'Tomorrow';
  if (diff === -1) return 'Yesterday';
  return format(parseISO(iso), 'EEE d MMM');
}

/** 150 → "2.5 h", 60 → "1 h", 45 → "45 min". */
export function duration(minutes: number) {
  if (minutes < 60) return `${minutes} min`;
  const hours = minutes / 60;
  return `${Number.isInteger(hours) ? hours : hours.toFixed(1)} h`;
}

/** What the cleaner has to work with: from checkout until the next guests arrive. */
export function windowLabel(t: { date: string; checkOutTime: string; nextCheckIn?: string | null; nextCheckInTime: string; nextGuests?: number | null; sameDay: boolean }) {
  const guests = t.nextGuests ? ` (${t.nextGuests} ${t.nextGuests === 1 ? 'guest' : 'guests'})` : '';
  if (t.sameDay) return `From ${t.checkOutTime} · done by ${t.nextCheckIn ? t.nextCheckInTime : ''} — next guests arrive the same day${guests}`;
  if (t.nextCheckIn) return `From ${t.checkOutTime} · next guests arrive ${dayLabel(t.nextCheckIn)}${guests}`;
  return `From ${t.checkOutTime} · no arrival booked yet`;
}
