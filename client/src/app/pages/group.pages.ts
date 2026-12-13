import { Component, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import {
  IonBackButton, IonButton, IonButtons, IonContent, IonFab, IonFabButton, IonHeader, IonIcon, IonInfiniteScroll,
  IonInfiniteScrollContent, IonInput, IonItem, IonItemDivider, IonLabel, IonList, IonListHeader, IonNote, IonRefresher,
  IonRefresherContent, IonSearchbar, IonSegment, IonSegmentButton, IonSelect, IonSelectOption, IonSkeletonText, IonSpinner,
  IonTitle, IonToggle, IonToolbar, InfiniteScrollCustomEvent, RefresherCustomEvent,
} from '@ionic/angular';
import { ApiService } from '../core/api.service';
import { AuthService } from '../core/auth.service';
import { CURRENCIES, GROUP_TYPES, groupIcon, money, monthKey } from '../core/format';
import { AddPerson, Expense, GroupDetail, GroupInviteInfo, GroupType, SplitType } from '../core/models';
import { openWhatsApp, saveTextFile, shareLink, webLink } from '../core/platform';
import { RealtimeService } from '../core/realtime.service';
import { UiService } from '../core/ui.service';
import { AvatarComponent, BalanceComponent, ExpenseItemComponent } from '../shared/shared';
import { liveLoad } from './tabs.pages';

export function groupByMonth(expenses: Expense[]): { month: string; items: Expense[] }[] {
  const out: { month: string; items: Expense[] }[] = [];
  for (const e of expenses) {
    const m = monthKey(e.date);
    const last = out[out.length - 1];
    if (last?.month === m) last.items.push(e);
    else out.push({ month: m, items: [e] });
  }
  return out;
}

const PAGE_IMPORTS = [
  RouterLink, FormsModule, IonHeader, IonToolbar, IonTitle, IonButtons, IonButton, IonBackButton, IonIcon, IonContent,
  IonList, IonItem, IonLabel, IonNote, IonListHeader, IonItemDivider, IonRefresher, IonRefresherContent, IonSkeletonText,
  AvatarComponent, BalanceComponent, ExpenseItemComponent,
];

@Component({
  selector: 'sm-group-detail',
  imports: [...PAGE_IMPORTS, IonSegment, IonSegmentButton, IonFab, IonFabButton, IonInfiniteScroll, IonInfiniteScrollContent, IonSearchbar],
  template: `
    <ion-header>
      <ion-toolbar color="primary">
        <ion-buttons slot="start"><ion-back-button defaultHref="/tabs/groups"></ion-back-button></ion-buttons>
        <ion-title>{{ group()?.name ?? 'Group' }}</ion-title>
        <ion-buttons slot="end">
          <ion-button [routerLink]="['/groups', id, 'settings']" aria-label="Group settings"><ion-icon slot="icon-only" name="settings-outline"></ion-icon></ion-button>
        </ion-buttons>
      </ion-toolbar>
    </ion-header>
    <ion-content>
      <ion-refresher slot="fixed" (ionRefresh)="refresh($event)"><ion-refresher-content></ion-refresher-content></ion-refresher>
      @if (group(); as g) {
        <div class="detail-head">
          <div class="group-icon big"><ion-icon [name]="icon(g.type)"></ion-icon></div>
          <div>
            <h1>{{ g.name }}</h1>
            @if (myDebts().length === 0) {
              <p class="muted">You are all settled up in this group.</p>
            } @else {
              @for (d of myDebts(); track $index) {
                <p [class.pos]="d.to.id === me()" [class.neg]="d.from.id === me()">
                  {{ d.to.id === me() ? d.from.name + ' owes you' : 'You owe ' + d.to.name }} <b>{{ money(d.amount, d.currency) }}</b>
                </p>
              }
            }
          </div>
        </div>
        <div class="action-row">
          <ion-button size="small" color="secondary" [routerLink]="['/settle']" [queryParams]="{ groupId: g.id }">Settle up</ion-button>
          <ion-button size="small" fill="outline" (click)="tab.set('balances')">Balances</ion-button>
          <ion-button size="small" fill="outline" (click)="tab.set('totals')">Totals</ion-button>
          <ion-button size="small" fill="outline" [routerLink]="['/insights']" [queryParams]="{ groupId: g.id }">
            <ion-icon slot="start" name="bar-chart-outline"></ion-icon>Charts</ion-button>
          @if (currencies().length > 1) {
            <ion-button size="small" fill="outline" (click)="convertCurrency()"><ion-icon slot="start" name="swap-horizontal-outline"></ion-icon>Convert</ion-button>
          }
          <ion-button size="small" fill="outline" (click)="exportCsv()">Export</ion-button>
        </div>

        <ion-segment [value]="tab()" (ionChange)="tab.set($any($event.detail.value))">
          <ion-segment-button value="expenses"><ion-label>Expenses</ion-label></ion-segment-button>
          <ion-segment-button value="balances"><ion-label>Balances</ion-label></ion-segment-button>
          <ion-segment-button value="totals"><ion-label>Totals</ion-label></ion-segment-button>
        </ion-segment>

        @switch (tab()) {
          @case ('expenses') {
            <ion-searchbar [value]="search()" (ionInput)="onSearch($any($event.detail.value))" debounce="300" placeholder="Search expenses"></ion-searchbar>
            @if (expenses().length === 0 && !live.loading()) {
              <div class="empty small-empty">
                <ion-icon name="receipt-outline"></ion-icon>
                @if (search()) { <p>No expenses match “{{ search() }}”.</p> }
                @else {
                  <h2>No expenses yet</h2>
                  @if (g.members.length < 2) { <p>Add people to this group to start splitting.</p>
                    <ion-button [routerLink]="['/groups', g.id, 'settings']">Add group members</ion-button> }
                  @else { <ion-button [routerLink]="['/expenses/new']" [queryParams]="{ groupId: g.id }">Add an expense</ion-button> }
                }
              </div>
            }
            <ion-list lines="none">
              @for (m of months(); track m.month) {
                <ion-item-divider sticky>{{ m.month }}</ion-item-divider>
                @for (e of m.items; track e.id) {
                  <ion-item [routerLink]="['/expenses', e.id]" detail="false" class="expense-item">
                    <sm-expense-item [expense]="e" [meId]="me()!" />
                  </ion-item>
                }
              }
            </ion-list>
            <ion-infinite-scroll (ionInfinite)="more($event)" [disabled]="!hasMore()"><ion-infinite-scroll-content></ion-infinite-scroll-content></ion-infinite-scroll>
          }
          @case ('balances') {
            <ion-list lines="full">
              <ion-list-header>Group balances {{ g.simplifyDebts ? '(simplified)' : '' }}</ion-list-header>
              @for (m of g.members; track m.user.id) {
                <ion-item>
                  <sm-avatar slot="start" [name]="m.user.name" [id]="m.user.id" [size]="36" />
                  <ion-label>
                    <h3>{{ m.user.id === me() ? 'You' : m.user.name }} @if (!m.isActive) { <span class="pill">left</span> }</h3>
                    @for (b of m.balance; track b.currency) {
                      <p [class.pos]="b.amount > 0" [class.neg]="b.amount < 0">
                        {{ b.amount > 0 ? 'gets back' : 'owes' }} {{ money(b.amount, b.currency) }} in total
                      </p>
                    } @empty { <p class="muted">settled up</p> }
                  </ion-label>
                </ion-item>
              }
              <ion-list-header>Suggested payments</ion-list-header>
              @for (d of g.debts; track $index) {
                <ion-item [button]="d.from.id === me() || d.to.id === me()" detail="false"
                  (click)="settle(d.from.id, d.to.id, d.amount, d.currency)">
                  <ion-label class="ion-text-wrap">
                    {{ d.from.id === me() ? 'You' : d.from.name }} {{ d.from.id === me() ? 'owe' : 'owes' }}
                    {{ d.to.id === me() ? 'you' : d.to.name }} <b>{{ money(d.amount, d.currency) }}</b>
                  </ion-label>
                  @if (d.from.id === me() || d.to.id === me()) { <ion-note slot="end" color="primary">Settle</ion-note> }
                </ion-item>
              } @empty { <ion-item><ion-label class="muted">Everyone is settled up.</ion-label></ion-item> }
            </ion-list>
          }
          @case ('totals') {
            <ion-list lines="full">
              <ion-list-header>Total group spending</ion-list-header>
              @for (t of g.totalSpent; track t.currency) {
                <ion-item><ion-label>{{ t.currency }}</ion-label><ion-note slot="end"><b>{{ money(t.amount, t.currency) }}</b></ion-note></ion-item>
              } @empty { <ion-item><ion-label class="muted">No spending yet.</ion-label></ion-item> }
              <ion-list-header>Members</ion-list-header>
              <ion-item><ion-label>{{ g.members.length }} people · created {{ created(g.createdAtUtc) }}</ion-label></ion-item>
            </ion-list>
          }
        }
        <ion-fab slot="fixed" vertical="bottom" horizontal="end">
          <ion-fab-button [routerLink]="['/expenses/new']" [queryParams]="{ groupId: g.id }" aria-label="Add expense"><ion-icon name="add"></ion-icon></ion-fab-button>
        </ion-fab>
      } @else if (live.loading()) {
        <div class="ion-padding"><ion-skeleton-text animated style="height:80px"></ion-skeleton-text></div>
      }
    </ion-content>`,
})
export class GroupDetailPage {
  private api = inject(ApiService);
  private auth = inject(AuthService);
  private ui = inject(UiService);
  private router = inject(Router);
  private realtime = inject(RealtimeService);
  id = inject(ActivatedRoute).snapshot.paramMap.get('id')!;
  group = signal<GroupDetail | null>(null);
  expenses = signal<Expense[]>([]);
  hasMore = signal(false);
  search = signal('');
  tab = signal<'expenses' | 'balances' | 'totals'>('expenses');
  page = 1;
  me = computed(() => this.auth.user()?.id);
  months = computed(() => groupByMonth(this.expenses()));
  myDebts = computed(() => (this.group()?.debts ?? []).filter(d => d.from.id === this.me() || d.to.id === this.me()));
  /** Currencies that balances are currently in. */
  currencies = computed(() => [...new Set((this.group()?.debts ?? []).map(d => d.currency))]);
  money = money;
  icon = groupIcon;
  created = (d: string) => new Date(d).toLocaleDateString();

  live = liveLoad(async () => {
    try {
      const [g, e] = await Promise.all([
        this.api.group(this.id),
        this.api.expenses({ groupId: this.id, search: this.search(), page: 1 }),
      ]);
      this.group.set(g);
      this.page = 1;
      this.expenses.set(e.items);
      this.hasMore.set(e.hasMore);
    } catch (err) {
      // Group deleted or you were removed: go back to the list.
      await this.ui.error(err);
      await this.router.navigateByUrl('/tabs/groups', { replaceUrl: true });
    }
  });

  async refresh(e: RefresherCustomEvent) { await this.live.reload(); await e.target.complete(); }

  onSearch(value: string) {
    this.search.set(value ?? '');
    void this.live.reload();
  }

  async more(e: InfiniteScrollCustomEvent) {
    try {
      const res = await this.api.expenses({ groupId: this.id, search: this.search(), page: ++this.page });
      this.expenses.update(x => [...x, ...res.items]);
      this.hasMore.set(res.hasMore);
    } finally {
      await e.target.complete();
    }
  }

  settle(from: string, to: string, amount: number, currency: string) {
    if (from !== this.me() && to !== this.me()) return;
    void this.router.navigate(['/settle'], { queryParams: { groupId: this.id, from, to, amount, currency } });
  }

  /** Pro feature: turns every balance into one currency at today's rate (recorded as a pair of payments). */
  async convertCurrency() {
    const g = this.group();
    if (!g) return;
    const to = await this.ui.choose('Convert all balances to', 'Debts in other currencies are settled and re-added in this one at today\'s exchange rate. Everyone in the group sees the conversion.',
      [...new Set([g.defaultCurrency, this.auth.user()?.defaultCurrency ?? g.defaultCurrency, ...this.currencies()])]);
    if (!to) return;
    try {
      this.group.set(await this.api.convertGroupCurrency(this.id, to));
      this.realtime.notifyLocalChange();
      await this.ui.toast(`Balances converted to ${to}`, 'success');
    } catch (e) {
      await this.ui.error(e);
    }
  }

  async exportCsv() {
    try {
      const blob = await this.api.exportGroup(this.id);
      const name = `${(this.group()?.name ?? 'group').replace(/[^\w-]+/g, '_')}.csv`;
      await saveTextFile(name, await blob.text(), 'text/csv');
    } catch (e) {
      await this.ui.error(e);
    }
  }
}

@Component({
  selector: 'sm-group-create',
  imports: [...PAGE_IMPORTS, IonInput, IonSelect, IonSelectOption, IonToggle, IonSpinner],
  template: `
    <ion-header>
      <ion-toolbar color="primary">
        <ion-buttons slot="start"><ion-back-button defaultHref="/tabs/groups"></ion-back-button></ion-buttons>
        <ion-title>Create a group</ion-title>
        <ion-buttons slot="end"><ion-button (click)="save()" [disabled]="busy() || !name.trim()" strong>Done</ion-button></ion-buttons>
      </ion-toolbar>
    </ion-header>
    <ion-content class="ion-padding">
      <ion-input label="Group name" labelPlacement="stacked" fill="outline" [(ngModel)]="name" maxlength="100"></ion-input>
      <h4>Type</h4>
      <div class="chip-row">
        @for (t of types; track t.value) {
          <button type="button" class="type-chip" [class.active]="type === t.value" (click)="type = t.value">
            <ion-icon [name]="t.icon"></ion-icon> {{ t.label }}
          </button>
        }
      </div>
      <ion-list lines="full">
        <ion-item>
          <ion-select label="Default currency" [(ngModel)]="currency" interface="popover">
            @for (c of currencies; track c) { <ion-select-option [value]="c">{{ c }}</ion-select-option> }
          </ion-select>
        </ion-item>
        <ion-item>
          <ion-toggle [(ngModel)]="simplify">Simplify group debts<br><span class="muted small">Combine debts to reduce the number of payments</span></ion-toggle>
        </ion-item>
        <ion-list-header>Group members</ion-list-header>
        <ion-item><sm-avatar slot="start" [name]="meName()" [size]="32" /><ion-label>{{ meName() }} (you)</ion-label></ion-item>
        @for (m of members(); track m.email) {
          <ion-item>
            <sm-avatar slot="start" [name]="m.name || m.email" [size]="32" />
            <ion-label><h3>{{ m.name || m.email }}</h3><p>{{ m.email }}</p></ion-label>
            <ion-button slot="end" fill="clear" color="medium" (click)="remove(m)"><ion-icon slot="icon-only" name="close"></ion-icon></ion-button>
          </ion-item>
        }
        <ion-item button (click)="addPerson()" detail="false"><ion-icon slot="start" name="person-add-outline" color="primary"></ion-icon><ion-label color="primary">Add a person</ion-label></ion-item>
        @if (friendOptions().length) {
          <ion-item>
            <ion-select label="Add a friend" placeholder="Choose" [ngModel]="null" (ngModelChange)="addFriend($event)" interface="popover">
              @for (f of friendOptions(); track f.id) { <ion-select-option [value]="f">{{ f.name }}</ion-select-option> }
            </ion-select>
          </ion-item>
        }
      </ion-list>
      <ion-button expand="block" class="ion-margin-top" (click)="save()" [disabled]="busy() || !name.trim()">
        @if (busy()) { <ion-spinner name="crescent"></ion-spinner> } @else { Save group }
      </ion-button>
    </ion-content>`,
})
export class GroupCreatePage {
  private api = inject(ApiService);
  private auth = inject(AuthService);
  private ui = inject(UiService);
  private router = inject(Router);
  private realtime = inject(RealtimeService);
  types = GROUP_TYPES;
  currencies = CURRENCIES;
  name = '';
  type: GroupType = 'Trip';
  currency = this.auth.user()?.defaultCurrency ?? 'USD';
  simplify = true;
  members = signal<AddPerson[]>([]);
  friends = signal<{ id: string; name: string; email: string }[]>([]);
  busy = signal(false);
  meName = computed(() => this.auth.user()?.name ?? 'You');
  friendOptions = computed(() => this.friends().filter(f => !this.members().some(m => m.email.toLowerCase() === f.email.toLowerCase())));

  constructor() {
    this.api.friends().then(f => this.friends.set(f.map(x => x.friend).filter(x => !!x.email))).catch(() => {});
  }

  async addPerson() {
    const p = await this.ui.askPerson('Add a group member');
    if (p && !this.members().some(m => m.email.toLowerCase() === p.email.toLowerCase())) this.members.update(m => [...m, p]);
  }

  addFriend(f: { name: string; email: string } | null) {
    if (f) this.members.update(m => [...m, { name: f.name, email: f.email }]);
  }

  remove(p: AddPerson) {
    this.members.update(m => m.filter(x => x !== p));
  }

  async save() {
    if (this.busy()) return;
    this.busy.set(true);
    try {
      const g = await this.api.createGroup({
        name: this.name.trim(), type: this.type, defaultCurrency: this.currency, simplifyDebts: this.simplify, members: this.members(),
      });
      this.realtime.notifyLocalChange();
      await this.router.navigate(['/groups', g.id], { replaceUrl: true });
    } catch (e) {
      await this.ui.error(e);
    } finally {
      this.busy.set(false);
    }
  }
}

@Component({
  selector: 'sm-group-settings',
  imports: [...PAGE_IMPORTS, IonInput, IonSelect, IonSelectOption, IonToggle, IonSegment, IonSegmentButton],
  template: `
    <ion-header>
      <ion-toolbar color="primary">
        <ion-buttons slot="start"><ion-back-button [defaultHref]="'/groups/' + id"></ion-back-button></ion-buttons>
        <ion-title>Group settings</ion-title>
        <ion-buttons slot="end"><ion-button (click)="save()" [disabled]="!dirty()" strong>Save</ion-button></ion-buttons>
      </ion-toolbar>
    </ion-header>
    <ion-content>
      @if (group(); as g) {
        <ion-list lines="full">
          <ion-item><ion-input label="Group name" labelPlacement="stacked" [(ngModel)]="name" (ionInput)="dirty.set(true)" maxlength="100"></ion-input></ion-item>
          <ion-item>
            <ion-select label="Type" [(ngModel)]="type" (ionChange)="dirty.set(true)" interface="popover">
              @for (t of types; track t.value) { <ion-select-option [value]="t.value">{{ t.label }}</ion-select-option> }
            </ion-select>
          </ion-item>
          <ion-item>
            <ion-select label="Default currency" [(ngModel)]="currency" (ionChange)="dirty.set(true)" interface="popover">
              @for (c of currencies; track c) { <ion-select-option [value]="c">{{ c }}</ion-select-option> }
            </ion-select>
          </ion-item>
          <ion-item>
            <ion-toggle [(ngModel)]="simplify" (ionChange)="dirty.set(true)">Simplify group debts<br>
              <span class="muted small">Automatically combines debts to reduce the total number of repayments</span></ion-toggle>
          </ion-item>

          <ion-list-header>Default split</ion-list-header>
          <ion-item lines="none">
            <ion-label class="ion-text-wrap small muted">New expenses in this group start with this split. You can still change it on each expense.</ion-label>
          </ion-item>
          <ion-segment [value]="splitType" (ionChange)="setSplitType($any($event.detail.value))">
            <ion-segment-button value="Equal"><ion-label>Equally</ion-label></ion-segment-button>
            <ion-segment-button value="Percent"><ion-label>%</ion-label></ion-segment-button>
            <ion-segment-button value="Shares"><ion-label>Shares</ion-label></ion-segment-button>
          </ion-segment>
          @if (splitType !== 'Equal') {
            @for (m of activeMembers(); track m.user.id) {
              <ion-item>
                <sm-avatar slot="start" [name]="m.user.name" [id]="m.user.id" [size]="28" />
                <ion-label>{{ m.user.id === me() ? 'You' : m.user.name }}</ion-label>
                <ion-input slot="end" class="num-input" type="number" inputmode="decimal" min="0" step="0.01" placeholder="0"
                  [ngModel]="splitValues[m.user.id]" (ngModelChange)="splitValues[m.user.id] = +$event || 0; dirty.set(true)"
                  [attr.aria-label]="'Default split for ' + m.user.name"></ion-input>
                <span slot="end" class="muted small unit">{{ splitType === 'Percent' ? '%' : 'share(s)' }}</span>
              </ion-item>
            }
            <ion-item lines="none"><ion-note [color]="splitNote().ok ? 'success' : 'danger'">{{ splitNote().text }}</ion-note></ion-item>
          }

          <ion-list-header>Group members</ion-list-header>
          <ion-item button (click)="addMember()" detail="false"><ion-icon slot="start" name="person-add-outline" color="primary"></ion-icon><ion-label color="primary">Add people to group</ion-label></ion-item>
          <ion-item button (click)="shareInvite()" detail="false"><ion-icon slot="start" name="link-outline" color="primary"></ion-icon><ion-label color="primary">Invite via link</ion-label></ion-item>
          <ion-item button (click)="whatsappInvite()" detail="false"><ion-icon slot="start" name="logo-whatsapp" class="whatsapp"></ion-icon><ion-label class="whatsapp">Invite via WhatsApp</ion-label></ion-item>
          @for (m of activeMembers(); track m.user.id) {
            <ion-item>
              <sm-avatar slot="start" [name]="m.user.name" [id]="m.user.id" [size]="36" />
              <ion-label>
                <h3>{{ m.user.id === me() ? 'You' : m.user.name }} @if (m.user.isPlaceholder) { <span class="pill">invited</span> }</h3>
                <p>{{ m.user.email }}</p>
              </ion-label>
              <div slot="end" class="end-balance"><sm-balance [items]="m.balance" owedText="gets back" oweText="owes" /></div>
              @if (m.user.id !== me()) {
                <ion-button slot="end" fill="clear" color="medium" (click)="removeMember(m.user.id, m.user.name)" aria-label="Remove"><ion-icon slot="icon-only" name="close-circle-outline"></ion-icon></ion-button>
              }
            </ion-item>
          }

          <ion-list-header>Advanced</ion-list-header>
          <ion-item button (click)="leave()" detail="false"><ion-icon slot="start" name="exit-outline" color="danger"></ion-icon><ion-label color="danger">Leave group</ion-label></ion-item>
          <ion-item button (click)="remove()" detail="false"><ion-icon slot="start" name="trash-outline" color="danger"></ion-icon><ion-label color="danger">Delete group</ion-label></ion-item>
        </ion-list>
      }
    </ion-content>`,
})
export class GroupSettingsPage {
  private api = inject(ApiService);
  private auth = inject(AuthService);
  private ui = inject(UiService);
  private router = inject(Router);
  private realtime = inject(RealtimeService);
  id = inject(ActivatedRoute).snapshot.paramMap.get('id')!;
  types = GROUP_TYPES;
  currencies = CURRENCIES;
  group = signal<GroupDetail | null>(null);
  dirty = signal(false);
  busy = signal(false);
  name = '';
  type: GroupType = 'Other';
  currency = 'USD';
  simplify = true;
  splitType: SplitType = 'Equal';
  splitValues: Record<string, number> = {};
  me = computed(() => this.auth.user()?.id);
  activeMembers = computed(() => (this.group()?.members ?? []).filter(m => m.isActive));

  live = liveLoad(async () => {
    try {
      this.setGroup(await this.api.group(this.id));
    } catch (e) {
      await this.ui.error(e);
      await this.router.navigateByUrl('/tabs/groups', { replaceUrl: true });
    }
  });

  private setGroup(g: GroupDetail) {
    this.group.set(g);
    if (!this.dirty()) {
      this.name = g.name;
      this.type = g.type;
      this.currency = g.defaultCurrency;
      this.simplify = g.simplifyDebts;
      this.splitType = g.defaultSplitType;
      this.splitValues = {};
      for (const v of g.defaultSplit) this.splitValues[v.userId] = v.value;
    }
  }

  setSplitType(t: SplitType) {
    this.splitType = t;
    this.dirty.set(true);
    // Start percentages as an even split so the user only adjusts.
    if (t === 'Percent' && !Object.values(this.splitValues).some(v => v > 0)) {
      const ids = this.activeMembers().map(m => m.user.id);
      ids.forEach((id, i) => this.splitValues[id] = i === 0 ? 100 - Math.floor(100 / ids.length) * (ids.length - 1) : Math.floor(100 / ids.length));
    }
    if (t === 'Shares' && !Object.values(this.splitValues).some(v => v > 0)) for (const m of this.activeMembers()) this.splitValues[m.user.id] = 1;
  }

  splitNote() {
    const ids = this.activeMembers().map(m => m.user.id);
    const sum = Math.round(ids.reduce((s, id) => s + (this.splitValues[id] || 0), 0) * 100) / 100;
    if (this.splitType === 'Percent') return { ok: Math.abs(sum - 100) < 0.01, text: `${sum}% of 100%` };
    return { ok: sum > 0, text: `${sum} total shares` };
  }

  async save() {
    if (this.busy()) return;
    this.busy.set(true);
    try {
      if (this.splitType !== 'Equal' && !this.splitNote().ok) { await this.ui.toast(this.splitNote().text, 'danger'); return; }
      this.group.set(await this.api.updateGroup(this.id, {
        name: this.name.trim(), type: this.type, defaultCurrency: this.currency, simplifyDebts: this.simplify,
        defaultSplitType: this.splitType,
        defaultSplit: this.activeMembers().map(m => ({ userId: m.user.id, value: this.splitValues[m.user.id] || 0 })).filter(v => v.value > 0),
      }));
      this.dirty.set(false);
      this.realtime.notifyLocalChange();
      await this.ui.toast('Group saved', 'success');
    } catch (e) {
      await this.ui.error(e);
    } finally {
      this.busy.set(false);
    }
  }

  async addMember() {
    const p = await this.ui.askPerson('Add to group');
    if (!p) return;
    try {
      this.setGroup(await this.api.addMember(this.id, p));
      this.realtime.notifyLocalChange();
    } catch (e) {
      await this.ui.error(e);
    }
  }

  async removeMember(userId: string, name: string) {
    if (!(await this.ui.confirm('Remove member', `Remove ${name} from this group?`, 'Remove', true))) return;
    try {
      await this.api.removeMember(this.id, userId);
      this.realtime.notifyLocalChange();
    } catch (e) {
      await this.ui.error(e);
    }
  }

  async shareInvite() {
    const g = this.group();
    if (!g) return;
    const result = await shareLink(`Join ${g.name} on SplitMate`, webLink(`/join/${g.inviteToken}`));
    if (result === 'copied') await this.ui.toast('Invite link copied to clipboard', 'success');
  }

  whatsappInvite() {
    const g = this.group();
    if (!g) return;
    openWhatsApp(`Join my group "${g.name}" on SplitMate so we can split expenses together: ${webLink(`/join/${g.inviteToken}`)}`);
  }

  async leave() {
    if (!(await this.ui.confirm('Leave group', 'Are you sure you want to leave this group?', 'Leave', true))) return;
    try {
      await this.api.leaveGroup(this.id);
      this.realtime.notifyLocalChange();
      await this.router.navigateByUrl('/tabs/groups', { replaceUrl: true });
    } catch (e) {
      await this.ui.error(e);
    }
  }

  async remove() {
    if (!(await this.ui.confirm('Delete group', 'This deletes the group and all of its expenses for everyone. This cannot be undone.', 'Delete', true))) return;
    try {
      await this.api.deleteGroup(this.id);
      this.realtime.notifyLocalChange();
      await this.router.navigateByUrl('/tabs/groups', { replaceUrl: true });
    } catch (e) {
      await this.ui.error(e);
    }
  }
}

@Component({
  selector: 'sm-join',
  imports: [...PAGE_IMPORTS],
  template: `
    <ion-header><ion-toolbar color="primary"><ion-title>Join group</ion-title></ion-toolbar></ion-header>
    <ion-content class="ion-padding">
      @if (info(); as i) {
        <div class="empty">
          <div class="group-icon big"><ion-icon [name]="icon(i.type)"></ion-icon></div>
          <h2>{{ i.name }}</h2>
          <p>{{ i.memberCount }} member{{ i.memberCount === 1 ? '' : 's' }}</p>
          @if (i.alreadyMember) {
            <ion-button [routerLink]="['/groups', i.groupId]">Open group</ion-button>
          } @else {
            <ion-button (click)="join()">Join this group</ion-button>
          }
        </div>
      } @else if (error()) {
        <div class="empty"><ion-icon name="alert-circle-outline"></ion-icon><p>{{ error() }}</p><ion-button routerLink="/tabs/groups">Go to my groups</ion-button></div>
      }
    </ion-content>`,
})
export class JoinGroupPage {
  private api = inject(ApiService);
  private router = inject(Router);
  private ui = inject(UiService);
  private realtime = inject(RealtimeService);
  token = inject(ActivatedRoute).snapshot.paramMap.get('token')!;
  info = signal<GroupInviteInfo | null>(null);
  error = signal('');
  icon = groupIcon;

  constructor() {
    this.api.invite(this.token).then(i => this.info.set(i)).catch(() => this.error.set('This invite link is invalid or has been reset.'));
  }

  async join() {
    try {
      const g = await this.api.joinGroup(this.token);
      this.realtime.notifyLocalChange();
      await this.router.navigate(['/groups', g.id], { replaceUrl: true });
    } catch (e) {
      await this.ui.error(e);
    }
  }
}
