import { Component, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import {
  AlertController, InfiniteScrollCustomEvent, IonBackButton, IonButton, IonButtons, IonContent, IonHeader, IonIcon,
  IonInfiniteScroll, IonInfiniteScrollContent, IonItem, IonItemDivider, IonLabel, IonList, IonListHeader, IonNote,
  IonSearchbar, IonSegment, IonSegmentButton, IonSelect, IonSelectOption, IonSkeletonText, IonTitle, IonToggle, IonToolbar,
} from '@ionic/angular';
import { ApiService } from '../core/api.service';
import { AuthService } from '../core/auth.service';
import { CATEGORIES, CURRENCIES, category, money, toDateInput } from '../core/format';
import { Budget, Expense, ExpenseSearch, Stats } from '../core/models';
import { UiService } from '../core/ui.service';
import { ExpenseItemComponent } from '../shared/shared';
import { groupByMonth } from './group.pages';
import { liveLoad } from './tabs.pages';

type Period = 'month' | '3m' | '12m' | 'all';

const PERIODS: { value: Period; label: string }[] = [
  { value: 'month', label: 'Month' },
  { value: '3m', label: '3 mo' },
  { value: '12m', label: '12 mo' },
  { value: 'all', label: 'All' },
];

function periodStart(p: Period): string | null {
  const now = new Date();
  switch (p) {
    case 'month': return toDateInput(new Date(now.getFullYear(), now.getMonth(), 1));
    case '3m': return toDateInput(new Date(now.getFullYear(), now.getMonth() - 2, 1));
    case '12m': return toDateInput(new Date(now.getFullYear(), now.getMonth() - 11, 1));
    case 'all': return '2000-01-01';
  }
}

const monthLabel = (key: string, long = false) => {
  const [y, m] = key.split('-').map(Number);
  return new Date(y, m - 1, 1).toLocaleDateString(undefined, long ? { month: 'long', year: 'numeric' } : { month: 'short' });
};

/** Fills gaps so the month chart shows every month in the period, including the ones with no spending. */
function fillMonths(points: { key: string; amount: number }[], from: string | null): { key: string; amount: number }[] {
  if (!points.length) return [];
  const first = from && from > '2000-01-01' ? from.slice(0, 7) : points[0].key;
  const now = new Date();
  const out: { key: string; amount: number }[] = [];
  let [y, m] = first.split('-').map(Number);
  while (y < now.getFullYear() || (y === now.getFullYear() && m <= now.getMonth() + 1)) {
    const key = `${y}-${String(m).padStart(2, '0')}`;
    out.push({ key, amount: points.find(p => p.key === key)?.amount ?? 0 });
    if (++m > 12) { m = 1; y++; }
  }
  return out.slice(-24);
}

@Component({
  selector: 'sm-insights',
  imports: [
    FormsModule, RouterLink, IonHeader, IonToolbar, IonTitle, IonButtons, IonButton, IonBackButton, IonContent, IonIcon,
    IonSegment, IonSegmentButton, IonLabel, IonToggle, IonSkeletonText, IonList, IonItem, IonListHeader, IonNote,
  ],
  template: `
    <ion-header>
      <ion-toolbar color="primary">
        <ion-buttons slot="start"><ion-back-button [defaultHref]="groupId ? '/groups/' + groupId : '/tabs/groups'"></ion-back-button></ion-buttons>
        <ion-title>{{ groupId ? 'Group charts' : 'Insights' }}</ion-title>
      </ion-toolbar>
    </ion-header>
    <ion-content class="viz-root">
      <div class="filter-row">
        <ion-segment [value]="period()" (ionChange)="setPeriod($any($event.detail.value))">
          @for (p of periods; track p.value) { <ion-segment-button [value]="p.value"><ion-label>{{ p.label }}</ion-label></ion-segment-button> }
        </ion-segment>
        <ion-toggle class="convert-toggle" [checked]="convert()" (ionChange)="setConvert($event.detail.checked)" labelPlacement="end">
          Show everything in {{ myCurrency }}
        </ion-toggle>
      </div>

      @if (loading()) {
        <div class="ion-padding"><ion-skeleton-text animated style="height:160px"></ion-skeleton-text></div>
      } @else if (!stats().length || stats()[0].expenseCount === 0) {
        <div class="empty"><ion-icon name="bar-chart-outline"></ion-icon><h2>Nothing to chart yet</h2>
          <p>Add expenses and your spending by category and month will show up here.</p></div>
      } @else {
        @if (stats().length > 1) {
          <ion-segment class="currency-seg" [value]="currencyIndex()" (ionChange)="currencyIndex.set(+$any($event.detail.value))" scrollable>
            @for (s of stats(); track s.currency; let i = $index) { <ion-segment-button [value]="i"><ion-label>{{ s.currency }}</ion-label></ion-segment-button> }
          </ion-segment>
        }
        @if (current(); as s) {
          <div class="stat-tiles">
            <div class="stat-tile hero">
              <span>{{ groupId ? 'Your share' : 'You spent' }}</span>
              <b>{{ money(s.myShare, s.currency) }}</b>
              <small>{{ s.expenseCount }} expense{{ s.expenseCount === 1 ? '' : 's' }}</small>
            </div>
            <div class="stat-tile"><span>You paid</span><b>{{ money(s.myPaid, s.currency) }}</b></div>
            <div class="stat-tile"><span>{{ groupId ? 'Group total' : 'Total cost' }}</span><b>{{ money(s.total, s.currency) }}</b></div>
          </div>
          @if (s.converted) {
            <p class="muted small ion-padding-horizontal">Converted to {{ s.currency }} at today's exchange rates.
              @if (s.missingRates.length) { No rate for {{ s.missingRates.join(', ') }}, so those are left out. }</p>
          }

          @if (months().length > 1) {
            <section class="viz-card">
              <header><h3>Your spending by month</h3>
                <button type="button" class="link-btn" (click)="showTable.set(!showTable())">{{ showTable() ? 'Chart' : 'Table' }}</button></header>
              @if (showTable()) {
                <table class="viz-table">
                  <thead><tr><th>Month</th><th>Your share</th></tr></thead>
                  <tbody>@for (m of months(); track m.key) { <tr><td>{{ monthLabel(m.key, true) }}</td><td>{{ money(m.amount, s.currency) }}</td></tr> }</tbody>
                </table>
              } @else {
                <div class="col-chart" role="img" [attr.aria-label]="'Monthly spending. Highest ' + money(maxMonth(), s.currency)">
                  <div class="col-plot">
                  <div class="col-grid"><span>{{ money(maxMonth(), s.currency) }}</span><span></span></div>
                  <div class="cols">
                    @for (m of months(); track m.key) {
                      <button type="button" class="col" [class.active]="selected() === m.key" (click)="selected.set(m.key)"
                        (mouseenter)="selected.set(m.key)" [attr.aria-label]="monthLabel(m.key, true) + ': ' + money(m.amount, s.currency)">
                        <span class="bar" [style.height.%]="pct(m.amount, maxMonth())"></span>
                        <span class="tick">{{ monthLabel(m.key) }}</span>
                      </button>
                    }
                  </div>
                  </div>
                  @if (selectedMonth(); as m) {
                    <p class="viz-readout"><b>{{ money(m.amount, s.currency) }}</b> in {{ monthLabel(m.key, true) }}
                      @if (average() > 0) { <span class="muted">· monthly average {{ money(average(), s.currency) }}</span> }</p>
                  }
                </div>
              }
            </section>
          }

          <section class="viz-card">
            <header><h3>By category</h3><span class="muted small">your share</span></header>
            @for (c of s.byCategory; track c.key) {
              <a class="rank-row" [routerLink]="['/search']" [queryParams]="{ category: c.key, groupId: groupId }">
                <span class="cat-icon sm" [style.background]="cat(c.key).color"><ion-icon [name]="cat(c.key).icon"></ion-icon></span>
                <span class="rank-main">
                  <span class="rank-label"><span>{{ catLabel(c.key) }}</span><b>{{ money(c.amount, s.currency) }}</b></span>
                  <span class="rank-track"><span class="rank-bar" [style.width.%]="pct(c.amount, s.byCategory[0].amount)"></span></span>
                </span>
                <span class="rank-pct muted small">{{ share(c.amount, s.myShare) }}</span>
              </a>
            }
          </section>

          @if (!groupId && s.byGroup.length > 1) {
            <section class="viz-card">
              <header><h3>By group</h3><span class="muted small">your share</span></header>
              @for (g of s.byGroup; track g.key) {
                <div class="rank-row">
                  <span class="rank-main">
                    <span class="rank-label"><span>{{ g.key || 'Non-group expenses' }}</span><b>{{ money(g.amount, s.currency) }}</b></span>
                    <span class="rank-track"><span class="rank-bar" [style.width.%]="pct(g.amount, s.byGroup[0].amount)"></span></span>
                  </span>
                  <span class="rank-pct muted small">{{ share(g.amount, s.myShare) }}</span>
                </div>
              }
            </section>
          }
        }
      }

      @if (!groupId) {
        <ion-list lines="full" class="budgets">
          <ion-list-header>
            <ion-label>Monthly budgets</ion-label>
            <ion-button (click)="editBudget()">Add</ion-button>
          </ion-list-header>
          @for (b of budgets(); track b.id) {
            <ion-item button detail="false" (click)="editBudget(b)">
              <ion-label class="ion-text-wrap">
                <div class="rank-label"><span>{{ b.category === 'all' ? 'All spending' : catLabel(b.category) }}</span>
                  <b>{{ money(b.spent, b.currency) }} <span class="muted">of {{ money(b.amount, b.currency) }}</span></b></div>
                <span class="rank-track"><span class="rank-bar" [class]="'status-' + status(b)" [style.width.%]="Math.min(100, b.percent)"></span></span>
                <p class="small status-text">
                  <ion-icon [name]="statusIcon(b)"></ion-icon>
                  {{ b.percent >= 100 ? 'Over budget by ' + money(b.spent - b.amount, b.currency)
                    : money(b.amount - b.spent, b.currency) + ' left · ' + b.percent + '% used' }}
                </p>
              </ion-label>
            </ion-item>
          } @empty {
            <ion-item><ion-label class="ion-text-wrap muted small">Set a monthly limit for all your spending or one category. You'll get a notification at 80% and 100%.</ion-label></ion-item>
          }
        </ion-list>
      }
    </ion-content>`,
})
export class InsightsPage {
  private api = inject(ApiService);
  private auth = inject(AuthService);
  private ui = inject(UiService);
  private alerts = inject(AlertController);
  groupId = inject(ActivatedRoute).snapshot.queryParamMap.get('groupId');
  myCurrency = this.auth.user()?.defaultCurrency ?? 'USD';
  periods = PERIODS;
  period = signal<Period>((localStorage.getItem('sm.insights.period') as Period) || '12m');
  convert = signal(localStorage.getItem('sm.insights.convert') !== 'false');
  stats = signal<Stats[]>([]);
  budgets = signal<Budget[]>([]);
  loading = signal(true);
  currencyIndex = signal(0);
  showTable = signal(false);
  selected = signal<string | null>(null);
  money = money;
  monthLabel = monthLabel;
  cat = category;
  Math = Math;

  current = computed(() => this.stats()[Math.min(this.currencyIndex(), this.stats().length - 1)] ?? null);
  months = computed(() => fillMonths(this.current()?.byMonth ?? [], periodStart(this.period())));
  maxMonth = computed(() => Math.max(0, ...this.months().map(m => m.amount)));
  average = computed(() => { const m = this.months(); return m.length ? m.reduce((s, x) => s + x.amount, 0) / m.length : 0; });
  selectedMonth = computed(() => {
    const m = this.months();
    return m.find(x => x.key === this.selected()) ?? m[m.length - 1] ?? null;
  });

  live = liveLoad(() => this.load());

  private async load() {
    this.loading.set(true);
    try {
      const [stats, budgets] = await Promise.all([
        this.api.stats({ groupId: this.groupId, from: periodStart(this.period()), convertTo: this.convert() ? this.myCurrency : null }),
        this.groupId ? Promise.resolve([]) : this.api.budgets(),
      ]);
      this.stats.set(stats);
      this.budgets.set(budgets);
      this.currencyIndex.set(0);
      this.selected.set(null);
    } catch (e) {
      await this.ui.error(e);
    } finally {
      this.loading.set(false);
    }
  }

  setPeriod(p: Period) { this.period.set(p); localStorage.setItem('sm.insights.period', p); void this.load(); }
  setConvert(on: boolean) { this.convert.set(on); localStorage.setItem('sm.insights.convert', String(on)); void this.load(); }

  pct(v: number, max: number) { return max > 0 && v > 0 ? Math.max(1.5, (v / max) * 100) : 0; }
  share(v: number, total: number) { return total > 0 ? `${Math.round((v / total) * 100)}%` : ''; }
  catLabel(key: string) { const c = category(key); return c.group === 'Uncategorized' || c.label !== 'Other' ? c.label : `${c.group} (other)`; }
  status(b: Budget) { return b.percent >= 100 ? 'critical' : b.percent >= 80 ? 'warning' : 'good'; }
  statusIcon(b: Budget) { return b.percent >= 100 ? 'alert-circle-outline' : b.percent >= 80 ? 'warning-outline' : 'checkmark-circle-outline'; }

  async editBudget(b?: Budget) {
    const options = [{ key: 'all', label: 'All spending' }, ...CATEGORIES.filter(c => c.key !== 'general').map(c => ({ key: c.key, label: this.catLabel(c.key) }))];
    const pick = await this.alerts.create({
      header: b ? 'Edit budget' : 'New monthly budget',
      inputs: options.map(o => ({ type: 'radio' as const, label: o.label, value: o.key, checked: (b?.category ?? 'all') === o.key })),
      buttons: [
        ...(b ? [{ text: 'Delete', role: 'destructive' }] : []),
        { text: 'Cancel', role: 'cancel' }, { text: 'Next', role: 'confirm' },
      ],
    });
    await pick.present();
    const chosen = await pick.onDidDismiss<string>();
    if (chosen.role === 'destructive' && b) {
      try { await this.api.deleteBudget(b.id); await this.load(); } catch (e) { await this.ui.error(e); }
      return;
    }
    if (chosen.role !== 'confirm' || !chosen.data) return;

    const amount = await this.alerts.create({
      header: `Monthly limit (${b?.currency ?? this.myCurrency})`,
      inputs: [{ name: 'amount', type: 'number', min: 1, value: b?.amount ?? '', placeholder: 'e.g. 10000' }],
      buttons: [{ text: 'Cancel', role: 'cancel' }, { text: 'Save', role: 'confirm' }],
    });
    await amount.present();
    const res = await amount.onDidDismiss<{ values: { amount: string } }>();
    if (res.role !== 'confirm') return;
    try {
      await this.api.saveBudget({ category: chosen.data, currency: b?.currency ?? this.myCurrency, amount: Number(res.data?.values.amount) }, b?.id);
      await this.load();
      await this.ui.toast('Budget saved', 'success');
    } catch (e) {
      await this.ui.error(e);
    }
  }
}

@Component({
  selector: 'sm-search',
  imports: [
    FormsModule, RouterLink, IonHeader, IonToolbar, IonTitle, IonButtons, IonBackButton, IonContent, IonSearchbar, IonList,
    IonItem, IonItemDivider, IonLabel, IonSelect, IonSelectOption, IonInfiniteScroll, IonInfiniteScrollContent, IonIcon,
    IonSkeletonText, ExpenseItemComponent,
  ],
  template: `
    <ion-header>
      <ion-toolbar color="primary">
        <ion-buttons slot="start"><ion-back-button defaultHref="/tabs/groups"></ion-back-button></ion-buttons>
        <ion-title>Search</ion-title>
      </ion-toolbar>
      <ion-toolbar color="primary">
        <ion-searchbar [value]="q.search" (ionInput)="setSearch($any($event.detail.value))" debounce="300"
          placeholder="Description, note, item or group" [autofocus]="true"></ion-searchbar>
      </ion-toolbar>
    </ion-header>
    <ion-content>
      <div class="filter-row chips">
        <ion-select [ngModel]="q.category ?? ''" (ngModelChange)="setFilter('category', $event || undefined)" interface="action-sheet" aria-label="Category"
          [selectedText]="q.category ? catLabel(q.category) : 'Any category'">
          <ion-select-option value="">Any category</ion-select-option>
          @for (c of categories; track c.key) { <ion-select-option [value]="c.key">{{ c.group === 'Uncategorized' ? c.label : c.group + ' · ' + c.label }}</ion-select-option> }
        </ion-select>
        <ion-select [ngModel]="range" (ngModelChange)="setRange($event)" interface="popover" aria-label="Date range">
          <ion-select-option value="">Any time</ion-select-option>
          <ion-select-option value="30">Last 30 days</ion-select-option>
          <ion-select-option value="90">Last 90 days</ion-select-option>
          <ion-select-option value="365">Last year</ion-select-option>
        </ion-select>
        <ion-select [ngModel]="kind" (ngModelChange)="setKind($event)" interface="popover" aria-label="Type">
          <ion-select-option value="">Expenses & payments</ion-select-option>
          <ion-select-option value="expenses">Expenses only</ion-select-option>
          <ion-select-option value="payments">Payments only</ion-select-option>
        </ion-select>
      </div>
      @if (loading() && !items().length) {
        <ion-list>@for (i of [1,2,3]; track i) { <ion-item><ion-skeleton-text animated style="height:40px"></ion-skeleton-text></ion-item> }</ion-list>
      } @else if (!items().length) {
        <div class="empty small-empty"><ion-icon name="search-outline"></ion-icon>
          <p>{{ hasQuery() ? 'Nothing matches. Try another word or remove a filter.' : 'Search every expense across your groups and friends.' }}</p></div>
      } @else {
        <ion-list lines="none">
          @for (m of months(); track m.month) {
            <ion-item-divider sticky>{{ m.month }}</ion-item-divider>
            @for (e of m.items; track e.id) {
              <ion-item [routerLink]="['/expenses', e.id]" detail="false" class="expense-item"><sm-expense-item [expense]="e" [meId]="me()!" [showGroup]="true" /></ion-item>
            }
          }
        </ion-list>
        <ion-infinite-scroll (ionInfinite)="more($event)" [disabled]="!hasMore()"><ion-infinite-scroll-content></ion-infinite-scroll-content></ion-infinite-scroll>
      }
    </ion-content>`,
})
export class SearchPage {
  private api = inject(ApiService);
  private auth = inject(AuthService);
  private ui = inject(UiService);
  private params = inject(ActivatedRoute).snapshot.queryParamMap;
  categories = CATEGORIES;
  q: ExpenseSearch = { search: '', category: this.params.get('category') ?? undefined, groupId: this.params.get('groupId') ?? undefined };
  range = '';
  kind = '';
  items = signal<Expense[]>([]);
  hasMore = signal(false);
  loading = signal(false);
  page = 1;
  me = computed(() => this.auth.user()?.id);
  months = computed(() => groupByMonth(this.items()));
  hasQuery = () => !!(this.q.search || this.q.category || this.q.from || this.q.payments !== undefined || this.q.groupId);
  catLabel = (k: string) => category(k).label;
  private seq = 0;

  constructor() { if (this.hasQuery()) void this.run(); }

  setSearch(v: string) { this.q.search = (v ?? '').trim(); void this.run(); }
  setFilter(key: 'category', v: string | undefined) { this.q[key] = v; void this.run(); }
  setRange(days: string) {
    this.range = days;
    this.q.from = days ? toDateInput(new Date(Date.now() - Number(days) * 86_400_000)) : undefined;
    void this.run();
  }
  setKind(kind: string) {
    this.kind = kind;
    this.q.payments = kind === 'payments' ? true : kind === 'expenses' ? false : undefined;
    void this.run();
  }

  private async run() {
    const seq = ++this.seq;
    if (!this.hasQuery()) { this.items.set([]); this.hasMore.set(false); return; }
    this.loading.set(true);
    try {
      const res = await this.api.expenses({ ...this.q, page: 1 });
      if (seq !== this.seq) return; // a newer search started
      this.page = 1;
      this.items.set(res.items);
      this.hasMore.set(res.hasMore);
    } catch (e) {
      await this.ui.error(e);
    } finally {
      if (seq === this.seq) this.loading.set(false);
    }
  }

  async more(e: InfiniteScrollCustomEvent) {
    try {
      const res = await this.api.expenses({ ...this.q, page: ++this.page });
      this.items.update(x => [...x, ...res.items]);
      this.hasMore.set(res.hasMore);
    } finally {
      await e.target.complete();
    }
  }
}
