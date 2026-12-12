import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { clsx } from 'clsx';
import { ShieldAlert, ShieldCheck } from 'lucide-react';
import { useState } from 'react';
import { Link } from 'react-router';
import { api, ApiError, toQuery } from '@/api/client';
import type { FraudAlert, FraudQueueSummary, Paged, ResolveFraudAlertRequest } from '@/api/types';
import { Badge, EmptyState, ErrorState, PageHeader, Pagination, Skeleton } from '@/components/ui';
import { dateTime } from '@/lib/format';
import { toast } from '@/lib/toast';

/** Plain-language names for the rule codes the API raises. Unknown codes fall back to the code itself. */
export const RULES: Record<string, string> = {
  OFF_PLATFORM_PAYMENT: 'Off-platform payment request',
  OFF_PLATFORM_CONTACT: 'Contact sharing before booking',
  RISKY_FIRST_BOOKING: 'Risky first booking',
  DUPLICATE_LISTING_PHOTO: 'Copied listing photo',
  REPEATED_PAYMENT_FAILURES: 'Repeated payment failures',
  BOOKING_VELOCITY: 'Booking velocity',
  RAPID_CANCELLATIONS: 'Rapid cancellations',
  MULTIPLE_ACCOUNTS_SAME_IP: 'Many accounts, one IP',
};

const STATUSES = [['open', 'Open'], ['resolved', 'Resolved'], ['all', 'All']] as const;
type Status = (typeof STATUSES)[number][0];

const PAGE_SIZE = 20;

function riskTone(score: number) {
  return score >= 70 ? 'red' : score >= 50 ? 'amber' : 'slate';
}

function SubjectLink({ alert }: { alert: FraudAlert }) {
  if (alert.subjectType === 'Property') return <Link className="font-medium text-brand-700 hover:underline" to={`/property/${alert.subjectId}`}>View listing</Link>;
  if (alert.subjectType === 'Reservation') return <Link className="font-medium text-brand-700 hover:underline" to={`/admin/reservations`}>Reservation {alert.subjectId.slice(0, 8)}</Link>;
  if (alert.subjectType === 'Conversation') return <span className="text-slate-500">Conversation {alert.subjectId.slice(0, 8)}</span>;
  return null;
}

function AlertCard({ alert }: { alert: FraudAlert }) {
  const qc = useQueryClient();
  const [note, setNote] = useState('');
  const resolve = useMutation({
    mutationFn: (body: ResolveFraudAlertRequest) => api<FraudAlert>(`/admin/fraud-alerts/${alert.id}/resolve`, { method: 'POST', body }),
    onSuccess: (_, body) => {
      toast.success(body.outcome === 'Dismissed' ? 'Alert dismissed.' : body.action === 'suspend_user' ? 'Confirmed — account suspended.'
        : body.action === 'suspend_listing' ? 'Confirmed — listing suspended.' : 'Alert confirmed.');
      qc.invalidateQueries({ queryKey: ['admin', 'trust'] });
      qc.invalidateQueries({ queryKey: ['admin', 'dashboard'] });
    },
    onError: (e) => toast.error(e instanceof ApiError ? e.message : 'Could not update the alert.'),
  });
  const act = (outcome: 'Confirmed' | 'Dismissed', action?: string) => resolve.mutate({ outcome, note: note.trim() || null, action: action ?? null });
  const pending = alert.outcome === 'Pending';

  return (
    <li className="card p-5" aria-label={RULES[alert.ruleCode] ?? alert.ruleCode}>
      <div className="flex flex-wrap items-start justify-between gap-3">
        <div className="min-w-0">
          <div className="flex flex-wrap items-center gap-2">
            <h2 className="font-semibold">{RULES[alert.ruleCode] ?? alert.ruleCode}</h2>
            <Badge tone={riskTone(alert.score)}>Risk {alert.score}</Badge>
            {!pending && <Badge tone={alert.outcome === 'Confirmed' ? 'red' : 'green'}>{alert.outcome}</Badge>}
          </div>
          <p className="mt-1 text-xs text-slate-500">
            {dateTime(alert.createdAt)}
            {alert.subjectType !== 'User' && <> · <SubjectLink alert={alert} /></>}
            {alert.userName && <> · {alert.userName} <span className="text-slate-500">({alert.userEmail})</span></>}
            {alert.userStatus === 'Suspended' && <> · <Badge tone="red">Suspended</Badge></>}
          </p>
        </div>
      </div>
      <p className="mt-3 text-sm break-words text-slate-700">{alert.details}</p>

      {pending ? (
        <div className="mt-4 space-y-3">
          <label className="block text-xs font-medium text-slate-600">
            Review note (optional)
            <input className="input mt-1" maxLength={500} value={note} onChange={(e) => setNote(e.target.value)} placeholder="What you checked and why" />
          </label>
          <div className="flex flex-wrap gap-2">
            <button className="btn-secondary !py-1.5 text-xs" disabled={resolve.isPending} onClick={() => act('Dismissed')}>Dismiss</button>
            <button className="btn-secondary !py-1.5 text-xs" disabled={resolve.isPending} onClick={() => act('Confirmed')}>Confirm</button>
            {alert.userId && alert.userStatus !== 'Suspended' && (
              <button className="btn-danger !py-1.5 text-xs" disabled={resolve.isPending} onClick={() => act('Confirmed', 'suspend_user')}>Confirm &amp; suspend user</button>
            )}
            {alert.subjectType === 'Property' && (
              <button className="btn-danger !py-1.5 text-xs" disabled={resolve.isPending} onClick={() => act('Confirmed', 'suspend_listing')}>Confirm &amp; suspend listing</button>
            )}
          </div>
        </div>
      ) : (
        <p className="mt-3 text-xs text-slate-500">
          Reviewed by {alert.resolvedByName ?? 'an admin'}{alert.resolvedAt && ` · ${dateTime(alert.resolvedAt)}`}
          {alert.resolutionNote && <> — “{alert.resolutionNote}”</>}
        </p>
      )}
    </li>
  );
}

/** Trust & safety review queue: every fraud/scam rule queues alerts here; a person confirms or dismisses each one. */
export function AdminTrustPage() {
  const [status, setStatus] = useState<Status>('open');
  const [rule, setRule] = useState('');
  const [page, setPage] = useState(1);
  const summary = useQuery({ queryKey: ['admin', 'trust', 'summary'], queryFn: () => api<FraudQueueSummary>('/admin/fraud-alerts/summary') });
  const params = { status, rule: rule || undefined, page, pageSize: PAGE_SIZE };
  const alerts = useQuery({
    queryKey: ['admin', 'trust', 'alerts', params],
    queryFn: () => api<Paged<FraudAlert>>(`/admin/fraud-alerts${toQuery(params)}`),
    placeholderData: keepPreviousData,
  });

  return (
    <>
      <PageHeader title="Trust & safety" subtitle="Risky bookings, scam messages and copied listings, queued for review. Rules never block anyone on their own." />

      {summary.data && (
        <div className="mb-6 flex flex-wrap gap-2" aria-label="Queue summary">
          <span className="rounded-full bg-slate-100 px-3 py-1 text-sm"><strong>{summary.data.open}</strong> open</span>
          <span className="rounded-full bg-red-50 px-3 py-1 text-sm text-red-700"><strong>{summary.data.highRisk}</strong> high risk</span>
          <span className="rounded-full bg-emerald-50 px-3 py-1 text-sm text-emerald-700"><strong>{summary.data.resolvedLast7Days}</strong> reviewed this week</span>
        </div>
      )}

      <div className="mb-4 flex flex-wrap items-center gap-3">
        <div className="inline-flex rounded-lg border border-slate-200 p-0.5" role="group" aria-label="Status">
          {STATUSES.map(([value, label]) => (
            <button key={value} type="button" aria-pressed={status === value} onClick={() => { setStatus(value); setPage(1); }}
              className={clsx('rounded-md px-3 py-1 text-sm', status === value ? 'bg-brand-700 text-white' : 'text-slate-600 hover:bg-slate-50')}>
              {label}
            </button>
          ))}
        </div>
        <select className="input !w-auto" aria-label="Rule" value={rule} onChange={(e) => { setRule(e.target.value); setPage(1); }}>
          <option value="">All rules</option>
          {Object.entries(RULES).map(([code, label]) => (
            <option key={code} value={code}>
              {label}{summary.data && ` (${summary.data.openByRule.find((r) => r.ruleCode === code)?.count ?? 0} open)`}
            </option>
          ))}
        </select>
      </div>

      {alerts.isLoading ? <div className="space-y-3"><Skeleton className="h-36" /><Skeleton className="h-36" /></div>
        : alerts.isError ? <ErrorState error={alerts.error} onRetry={() => alerts.refetch()} />
        : alerts.data!.items.length === 0 ? (
          <EmptyState icon={status === 'open' ? <ShieldCheck className="h-7 w-7" /> : <ShieldAlert className="h-7 w-7" />}
            title={status === 'open' ? 'Nothing to review' : 'No alerts'}
            description={status === 'open' ? 'New alerts appear here as the trust rules flag them.' : 'Try another status or rule.'} />
        ) : (
          <>
            <ul className="space-y-3">{alerts.data!.items.map((a) => <AlertCard key={a.id} alert={a} />)}</ul>
            <Pagination page={page} totalPages={Math.ceil(alerts.data!.totalCount / PAGE_SIZE)} onChange={setPage} />
          </>
        )}
    </>
  );
}
