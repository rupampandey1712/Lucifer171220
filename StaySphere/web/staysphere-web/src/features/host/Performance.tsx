import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { clsx } from 'clsx';
import { ArrowDownRight, ArrowUpRight, BarChart3, Download, Lightbulb, Minus, Plus } from 'lucide-react';
import { useState } from 'react';
import { Link } from 'react-router';
import { Area, AreaChart, Bar, CartesianGrid, ComposedChart, Line, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts';
import { format, parseISO } from 'date-fns';
import { api, toQuery } from '@/api/client';
import type { HostPerformance, ListingPerformance, PerformanceKpis } from '@/api/types';
import { DataTable, EmptyState, ErrorState, PageHeader, Skeleton } from '@/components/ui';
import { money, prettyDate } from '@/lib/format';

const PERIODS = [30, 90, 365] as const;
type Period = (typeof PERIODS)[number];

const pct = (v: number, digits = 0) => `${(v * 100).toFixed(digits)}%`;

/** Relative change; null when there's nothing to compare with. */
function change(current: number, previous: number): number | null {
  if (previous === 0) return current === 0 ? 0 : null;
  return (current - previous) / Math.abs(previous);
}

function Delta({ current, previous, lowerIsBetter = false, points = false }: { current: number; previous: number; lowerIsBetter?: boolean; points?: boolean }) {
  // Rates (occupancy, conversion…) compare in percentage points; amounts and counts in percent.
  const diff = points ? current - previous : change(current, previous);
  if (diff === null) return <span className="text-xs text-slate-500">new this period</span>;
  if (Math.abs(diff) < 0.005) return <span className="inline-flex items-center gap-0.5 text-xs text-slate-500"><Minus className="h-3 w-3" aria-hidden /> no change</span>;
  const up = diff > 0;
  const good = up !== lowerIsBetter;
  const Icon = up ? ArrowUpRight : ArrowDownRight;
  const label = points ? `${Math.abs(diff * 100).toFixed(1)} pts` : pct(Math.abs(diff));
  return (
    <span className={clsx('inline-flex items-center gap-0.5 text-xs font-medium', good ? 'text-emerald-700' : 'text-red-600')}>
      <Icon className="h-3 w-3" aria-hidden /> <span className="sr-only">{up ? 'up' : 'down'}</span>{label}
    </span>
  );
}

function Kpi({ label, value, current, previous, lowerIsBetter, points }: {
  label: string; value: string; current: number; previous: number; lowerIsBetter?: boolean; points?: boolean;
}) {
  return (
    <div className="card p-4" role="group" aria-label={label}>
      <div className="text-sm text-slate-500">{label}</div>
      <div className="mt-1 text-2xl font-bold tracking-tight">{value}</div>
      <div className="mt-1"><Delta current={current} previous={previous} lowerIsBetter={lowerIsBetter} points={points} /> <span className="text-xs text-slate-500">vs previous</span></div>
    </div>
  );
}

function KpiGrid({ c, p, currency }: { c: PerformanceKpis; p: PerformanceKpis; currency: string }) {
  return (
    <div className="grid gap-4 sm:grid-cols-2 lg:grid-cols-4">
      <Kpi label="Revenue" value={money(c.revenue, currency, true)} current={c.revenue} previous={p.revenue} />
      <Kpi label="Occupancy" value={pct(c.occupancy)} current={c.occupancy} previous={p.occupancy} points />
      <Kpi label="Avg nightly rate" value={money(c.averageDailyRate, currency, true)} current={c.averageDailyRate} previous={p.averageDailyRate} />
      <Kpi label="Revenue per available night" value={money(c.revPar, currency, true)} current={c.revPar} previous={p.revPar} />
      <Kpi label="Bookings" value={String(c.bookings)} current={c.bookings} previous={p.bookings} />
      <Kpi label="Views" value={c.views.toLocaleString()} current={c.views} previous={p.views} />
      <Kpi label="View-to-booking" value={pct(c.conversion, 1)} current={c.conversion} previous={p.conversion} points />
      <Kpi label="Cancellation rate" value={pct(c.cancellationRate)} current={c.cancellationRate} previous={p.cancellationRate} lowerIsBetter points />
    </div>
  );
}

function Funnel({ k }: { k: PerformanceKpis }) {
  const steps = [['Viewed the listing', k.views], ['Checked a price', k.priceChecks], ['Booked', k.bookings]] as const;
  const top = Math.max(1, k.views);
  return (
    <section className="card p-5" aria-label="Booking funnel">
      <h2 className="font-semibold">Booking funnel</h2>
      <p className="mb-4 text-xs text-slate-500">Distinct visitors per day. A low price-check rate points at photos and title; a low booking rate at price or reviews.</p>
      <ol className="space-y-3">
        {steps.map(([label, value], i) => (
          <li key={label}>
            <div className="mb-1 flex justify-between text-sm"><span>{label}</span><span className="font-medium">{value.toLocaleString()}{i > 0 && k.views > 0 && <span className="ml-1 text-xs text-slate-500">({pct(value / k.views, 1)})</span>}</span></div>
            <div className="h-2.5 rounded-full bg-slate-100"><div className="h-2.5 rounded-full bg-brand-600" style={{ width: `${Math.max(value > 0 ? 2 : 0, (value / top) * 100)}%` }} /></div>
          </li>
        ))}
      </ol>
    </section>
  );
}

function minutesLabel(m: number) {
  return m < 60 ? `${Math.max(1, Math.round(m))} min` : m < 48 * 60 ? `${Math.round(m / 60)} h` : `${Math.round(m / 1440)} days`;
}

function Responsiveness({ r }: { r: HostPerformance['responsiveness'] }) {
  return (
    <section className="card p-5" aria-label="Responsiveness">
      <h2 className="mb-3 font-semibold">Responsiveness</h2>
      <dl className="grid grid-cols-3 gap-3 text-center">
        <div><dt className="text-xs text-slate-500">Replied within a day</dt><dd className="text-xl font-bold">{r.responseRate == null ? '—' : pct(r.responseRate)}</dd></div>
        <div><dt className="text-xs text-slate-500">Typical reply time</dt><dd className="text-xl font-bold">{r.medianResponseMinutes == null ? '—' : minutesLabel(r.medianResponseMinutes)}</dd></div>
        <div><dt className="text-xs text-slate-500">Requests accepted</dt><dd className="text-xl font-bold">{r.acceptanceRate == null ? '—' : pct(r.acceptanceRate)}</dd></div>
      </dl>
      <p className="mt-3 text-xs text-slate-500">{r.inquiries} guest message{r.inquiries === 1 ? '' : 's'} waiting for a reply · {r.requests} booking request{r.requests === 1 ? '' : 's'}</p>
    </section>
  );
}

const CATEGORIES = [['cleanliness', 'Cleanliness'], ['accuracy', 'Accuracy'], ['communication', 'Communication'], ['location', 'Location'], ['checkIn', 'Check-in'], ['value', 'Value']] as const;

function Reviews({ r }: { r: HostPerformance['reviews'] }) {
  return (
    <section className="card p-5" aria-label="Review scores">
      <h2 className="mb-3 font-semibold">Review scores</h2>
      {!r ? <p className="text-sm text-slate-500">No reviews in this period yet.</p> : (
        <>
          <p className="mb-3 text-sm"><span className="text-2xl font-bold">{r.overall.toFixed(2)}</span> <span className="text-slate-500">overall · {r.count} review{r.count === 1 ? '' : 's'}</span></p>
          <ul className="space-y-2">
            {CATEGORIES.map(([key, label]) => (
              <li key={key} className="grid grid-cols-[7rem_1fr_2.5rem] items-center gap-2 text-sm">
                <span className="text-slate-600">{label}</span>
                <span className="h-2 rounded-full bg-slate-100"><span className={clsx('block h-2 rounded-full', r[key] < 4.5 ? 'bg-amber-500' : 'bg-brand-600')} style={{ width: `${(r[key] / 5) * 100}%` }} /></span>
                <span className="text-right font-medium">{r[key].toFixed(1)}</span>
              </li>
            ))}
          </ul>
        </>
      )}
    </section>
  );
}

function VsMarket({ value, market }: { value: string; market?: string | null }) {
  return <span>{value}{market && <span className="block text-xs text-slate-500">market {market}</span>}</span>;
}

function exportCsv(report: HostPerformance) {
  const header = ['Listing', 'Status', 'Views', 'Price checks', 'Bookings', 'Conversion', 'Occupancy', `Avg nightly (${report.currency})`, `Revenue (${report.currency})`, 'Rating', 'Market occupancy', `Market nightly (${report.currency})`];
  const cell = (v: string | number | null | undefined) => {
    const s = v == null ? '' : String(v);
    // Quote everything, and neutralise leading formula characters so a spreadsheet never evaluates a title.
    return `"${(/^[=+\-@]/.test(s) ? `'${s}` : s).replace(/"/g, '""')}"`;
  };
  const rows = report.listings.map((l) => [l.title, l.status, l.views, l.priceChecks, l.bookings, l.conversion, l.occupancy, l.averageDailyRate, l.revenue,
    l.reviewCount ? l.rating : '', l.market?.occupancy ?? '', l.market?.averageDailyRate ?? '']);
  const csv = [header, ...rows].map((r) => r.map(cell).join(',')).join('\r\n');
  const url = URL.createObjectURL(new Blob([csv], { type: 'text/csv;charset=utf-8' }));
  const a = document.createElement('a');
  a.href = url;
  a.download = `staysphere-performance-${report.from}-to-${report.to}.csv`;
  a.click();
  URL.revokeObjectURL(url);
}

/** Host performance: KPIs vs the previous period, trends, funnel, market comparison, responsiveness, reviews and tips. */
export function HostPerformancePage() {
  const [days, setDays] = useState<Period>(30);
  const [propertyId, setPropertyId] = useState('');
  const params = { days, propertyId: propertyId || undefined };
  const report = useQuery({
    queryKey: ['host', 'performance', params],
    queryFn: () => api<HostPerformance>(`/host/performance${toQuery(params)}`),
    placeholderData: keepPreviousData,
  });
  // The listing picker always offers every listing, whatever is selected.
  const all = useQuery({ queryKey: ['host', 'performance', { days: 30 }], queryFn: () => api<HostPerformance>('/host/performance?days=30'), enabled: !!propertyId });
  const options = (propertyId ? all.data : report.data)?.listings ?? [];

  const r = report.data;
  const bucketLabel = (d: string) => format(parseISO(d), 'd MMM');

  return (
    <>
      <PageHeader
        title="Performance"
        subtitle={r ? `${prettyDate(r.from)} – ${prettyDate(r.to)}, compared with the ${r.days} days before` : 'How your listings are doing'}
        actions={r && r.listings.length > 0 && (
          <button type="button" className="btn-secondary" onClick={() => exportCsv(r)}><Download className="h-4 w-4" /> Export CSV</button>
        )}
      />

      <div className="mb-6 flex flex-wrap items-center gap-3">
        <div className="inline-flex rounded-lg border border-slate-200 p-0.5" role="group" aria-label="Period">
          {PERIODS.map((p) => (
            <button key={p} type="button" aria-pressed={days === p} onClick={() => setDays(p)}
              className={clsx('rounded-md px-3 py-1 text-sm', days === p ? 'bg-brand-700 text-white' : 'text-slate-600 hover:bg-slate-50')}>
              {p === 365 ? '12 months' : `${p} days`}
            </button>
          ))}
        </div>
        {options.length > 1 || propertyId ? (
          <select className="input !w-auto max-w-xs" aria-label="Listing" value={propertyId} onChange={(e) => setPropertyId(e.target.value)}>
            <option value="">All listings</option>
            {options.map((l) => <option key={l.propertyId} value={l.propertyId}>{l.title}</option>)}
          </select>
        ) : null}
      </div>

      {report.isLoading ? (
        <div className="grid gap-4 sm:grid-cols-2 lg:grid-cols-4">{Array.from({ length: 8 }, (_, i) => <Skeleton key={i} className="h-28" />)}</div>
      ) : report.isError ? (
        <ErrorState error={report.error} onRetry={() => report.refetch()} />
      ) : r!.listings.length === 0 ? (
        <EmptyState icon={<BarChart3 className="h-7 w-7" />} title="No listings yet" description="Publish a listing to see views, bookings and occupancy here."
          action={<Link to="/host/properties/new" className="btn-primary"><Plus className="h-4 w-4" /> Create a listing</Link>} />
      ) : (
        <div className={clsx('space-y-6', report.isFetching && 'opacity-70 transition-opacity')} aria-busy={report.isFetching}>
          <KpiGrid c={r!.current} p={r!.previous} currency={r!.currency} />

          {r!.tips.length > 0 && (
            <section aria-label="Suggestions" className="rounded-2xl bg-amber-50 p-5 ring-1 ring-amber-200">
              <h2 className="mb-3 flex items-center gap-2 font-semibold text-amber-900"><Lightbulb className="h-4 w-4" aria-hidden /> Suggestions</h2>
              <ul className="space-y-3">
                {r!.tips.map((t) => (
                  <li key={`${t.code}-${t.propertyId ?? 'all'}`} className="text-sm">
                    <p className="font-medium text-amber-950">{t.title}</p>
                    <p className="text-amber-900">{t.detail} {t.link && <Link to={t.link} className="font-medium underline">Take a look</Link>}</p>
                  </li>
                ))}
              </ul>
            </section>
          )}

          <div className="grid gap-6 lg:grid-cols-2">
            <section className="card p-5">
              <h2 className="mb-4 font-semibold">Revenue and booked nights{r!.bucketDays === 7 && <span className="ml-1 text-xs font-normal text-slate-500">(weekly)</span>}</h2>
              <div className="h-64" role="img" aria-label={`Revenue and booked nights over the last ${r!.days} days`}>
                <ResponsiveContainer>
                  <ComposedChart data={r!.series.map((s) => ({ d: bucketLabel(s.date), revenue: s.revenue, nights: s.bookedNights }))}>
                    <CartesianGrid strokeDasharray="3 3" vertical={false} />
                    <XAxis dataKey="d" fontSize={11} minTickGap={24} />
                    <YAxis yAxisId="r" fontSize={11} />
                    <YAxis yAxisId="n" orientation="right" allowDecimals={false} fontSize={11} />
                    <Tooltip formatter={(v, name) => (name === 'revenue' ? money(Number(v), r!.currency) : `${v} nights`)} />
                    <Bar yAxisId="r" dataKey="revenue" fill="#0f766e" radius={[4, 4, 0, 0]} />
                    <Line yAxisId="n" dataKey="nights" stroke="#f43f5e" strokeWidth={2} dot={false} />
                  </ComposedChart>
                </ResponsiveContainer>
              </div>
            </section>
            <section className="card p-5">
              <h2 className="mb-4 font-semibold">Listing views</h2>
              <div className="h-64" role="img" aria-label={`Listing views over the last ${r!.days} days`}>
                <ResponsiveContainer>
                  <AreaChart data={r!.series.map((s) => ({ d: bucketLabel(s.date), views: s.views }))}>
                    <CartesianGrid strokeDasharray="3 3" vertical={false} />
                    <XAxis dataKey="d" fontSize={11} minTickGap={24} />
                    <YAxis allowDecimals={false} fontSize={11} />
                    <Tooltip />
                    <Area dataKey="views" stroke="#0f766e" fill="#ccfbf1" strokeWidth={2} />
                  </AreaChart>
                </ResponsiveContainer>
              </div>
            </section>
          </div>

          <div className="grid gap-6 lg:grid-cols-3">
            <Funnel k={r!.current} />
            <Responsiveness r={r!.responsiveness} />
            <Reviews r={r!.reviews} />
          </div>

          <section className="card flex flex-wrap items-center gap-x-8 gap-y-2 p-5" aria-label="On the books">
            <h2 className="font-semibold">On the books · next 30 days</h2>
            <p className="text-sm"><span className="text-xl font-bold">{r!.nightsBookedNext30Days}</span> nights booked</p>
            <p className="text-sm"><span className="text-xl font-bold">{money(r!.revenueNext30Days, r!.currency, true)}</span> expected revenue</p>
            <p className="text-sm text-slate-500">Avg lead time {r!.current.averageLeadDays} days · avg stay {r!.current.averageStayNights} nights</p>
          </section>

          <section>
            <h2 className="mb-1 font-semibold">Listings</h2>
            <p className="mb-3 text-xs text-slate-500">Market: similar listings (same city and type) from other hosts over the same period, shown when there are at least 3.</p>
            <DataTable<ListingPerformance> rows={r!.listings} rowKey={(l) => l.propertyId} columns={[
              { header: 'Listing', cell: (l) => <Link to={`/property/${l.propertyId}`} className="font-medium hover:underline">{l.title}</Link> },
              { header: 'Views', cell: (l) => l.views.toLocaleString() },
              { header: 'Bookings', cell: (l) => l.bookings },
              { header: 'Conversion', cell: (l) => pct(l.conversion, 1) },
              { header: 'Occupancy', cell: (l) => <VsMarket value={pct(l.occupancy)} market={l.market ? pct(l.market.occupancy) : null} /> },
              { header: 'Avg nightly', cell: (l) => <VsMarket value={money(l.averageDailyRate, r!.currency, true)} market={l.market?.averageDailyRate != null ? money(l.market.averageDailyRate, r!.currency, true) : null} /> },
              { header: 'Revenue', cell: (l) => money(l.revenue, r!.currency, true) },
              { header: 'Rating', cell: (l) => (l.reviewCount ? l.rating.toFixed(2) : '—') },
            ]} />
          </section>
        </div>
      )}
    </>
  );
}
