import { Component, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import {
  IonBackButton, IonButton, IonButtons, IonCheckbox, IonContent, IonFooter, IonHeader, IonIcon, IonInput, IonItem,
  IonLabel, IonList, IonListHeader, IonNote, IonSegment, IonSegmentButton, IonSelect, IonSelectOption, IonSkeletonText,
  IonSpinner, IonTextarea, IonTitle, IonToolbar, NavController,
} from '@ionic/angular';
import { ApiService } from '../core/api.service';
import { AuthService } from '../core/auth.service';
import { CATEGORIES, CURRENCIES, REPEAT_OPTIONS, category, fromDateInput, money, round2, timeAgo, toDateInput } from '../core/format';
import { Activity, Comment, Expense, GroupSummary, RepeatInterval, SaveExpense, SplitType, User } from '../core/models';
import { RealtimeService } from '../core/realtime.service';
import { UiService } from '../core/ui.service';
import { AvatarComponent } from '../shared/shared';
import { liveLoad } from './tabs.pages';

const SPLIT_TYPES: { value: SplitType; label: string; hint: string }[] = [
  { value: 'Equal', label: '=', hint: 'Split equally' },
  { value: 'Exact', label: '1.23', hint: 'Split by exact amounts' },
  { value: 'Percent', label: '%', hint: 'Split by percentages' },
  { value: 'Shares', label: 'Shares', hint: 'Split by shares' },
  { value: 'Adjustment', label: '+/−', hint: 'Split by adjustment' },
];

@Component({
  selector: 'sm-expense-form',
  imports: [
    FormsModule, IonHeader, IonToolbar, IonTitle, IonButtons, IonButton, IonBackButton, IonContent, IonList, IonItem,
    IonLabel, IonListHeader, IonNote, IonInput, IonSelect, IonSelectOption, IonSegment, IonSegmentButton, IonCheckbox,
    IonTextarea, IonSpinner, IonIcon, IonFooter, IonSkeletonText, AvatarComponent,
  ],
  template: `
    <ion-header>
      <ion-toolbar color="primary">
        <ion-buttons slot="start"><ion-back-button defaultHref="/tabs/groups"></ion-back-button></ion-buttons>
        <ion-title>{{ editId ? 'Edit expense' : 'Add an expense' }}</ion-title>
        <ion-buttons slot="end"><ion-button strong (click)="save()" [disabled]="busy() || loading()">Save</ion-button></ion-buttons>
      </ion-toolbar>
    </ion-header>
    <ion-content>
      @if (loading()) {
        <div class="ion-padding"><ion-skeleton-text animated style="height:120px"></ion-skeleton-text></div>
      } @else {
        <ion-list lines="full">
          <ion-item>
            <ion-select label="Group" [ngModel]="groupId()" (ngModelChange)="setGroup($event)" interface="popover">
              <ion-select-option [value]="null">No group (friends only)</ion-select-option>
              @for (g of groups(); track g.id) { <ion-select-option [value]="g.id">{{ g.name }}</ion-select-option> }
            </ion-select>
          </ion-item>
          @if (!groupId()) {
            <ion-item lines="none">
              <ion-label class="ion-text-wrap">
                <p class="small muted">With you and:</p>
                <div class="chip-row">
                  @for (p of people(); track p.id) {
                    @if (p.id !== me().id) {
                      <span class="person-chip"><sm-avatar [name]="p.name" [id]="p.id" [size]="22" /> {{ p.name }}
                        <button type="button" (click)="removePerson(p.id)" aria-label="Remove">×</button></span>
                    }
                  }
                </div>
              </ion-label>
            </ion-item>
            @if (friendChoices().length) {
              <ion-item>
                <ion-select label="Add a friend" placeholder="Choose" [ngModel]="null" (ngModelChange)="addPerson($event)" interface="popover">
                  @for (f of friendChoices(); track f.id) { <ion-select-option [value]="f">{{ f.name }}</ion-select-option> }
                </ion-select>
              </ion-item>
            }
          }
          <ion-item button detail="false" (click)="addSomeoneNew()" [disabled]="busy()">
            <ion-icon slot="start" name="person-add-outline" color="primary"></ion-icon>
            <ion-label color="primary">{{ groupId() ? 'Add someone to this group' : 'Add someone new' }}</ion-label>
          </ion-item>

          <ion-item>
            <ion-icon slot="start" [name]="cat().icon" [style.color]="cat().color"></ion-icon>
            <ion-input label="Description" labelPlacement="stacked" [(ngModel)]="description" maxlength="200" placeholder="Enter a description"></ion-input>
          </ion-item>
          <ion-item>
            <ion-select slot="start" [(ngModel)]="currency" interface="popover" aria-label="Currency" class="currency-select">
              @for (c of currencies; track c) { <ion-select-option [value]="c">{{ c }}</ion-select-option> }
            </ion-select>
            <ion-input label="Amount" labelPlacement="stacked" type="number" inputmode="decimal" min="0" step="0.01" [(ngModel)]="amount" placeholder="0.00"></ion-input>
          </ion-item>
        </ion-list>

        <ion-list lines="full">
          <ion-list-header>Paid by</ion-list-header>
          <ion-item>
            <ion-select label="Who paid?" [(ngModel)]="payerMode" interface="popover">
              @for (p of people(); track p.id) { <ion-select-option [value]="p.id">{{ p.id === me().id ? 'You' : p.name }}</ion-select-option> }
              <ion-select-option value="multiple">Multiple people</ion-select-option>
            </ion-select>
          </ion-item>
          @if (payerMode === 'multiple') {
            @for (p of people(); track p.id) {
              <ion-item>
                <sm-avatar slot="start" [name]="p.name" [id]="p.id" [size]="28" />
                <ion-label>{{ p.id === me().id ? 'You' : p.name }}</ion-label>
                <ion-input slot="end" class="num-input" type="number" inputmode="decimal" min="0" step="0.01" placeholder="0.00"
                  [ngModel]="paid[p.id]" (ngModelChange)="paid[p.id] = num($event)" aria-label="Amount paid"></ion-input>
              </ion-item>
            }
            <ion-item lines="none"><ion-note [color]="paidLeft() === 0 ? 'success' : 'danger'">
              {{ money(paidTotal(), currency) }} of {{ money(amount || 0, currency) }} · {{ money(paidLeft(), currency) }} {{ paidLeft() < 0 ? 'over' : 'left' }}
            </ion-note></ion-item>
          }
        </ion-list>

        <ion-list lines="full">
          <ion-list-header>Split</ion-list-header>
          <ion-segment [value]="splitType" (ionChange)="splitType = $any($event.detail.value)">
            @for (t of splitTypes; track t.value) { <ion-segment-button [value]="t.value" [title]="t.hint"><ion-label>{{ t.label }}</ion-label></ion-segment-button> }
          </ion-segment>
          <p class="small muted ion-padding-horizontal">{{ hint() }}</p>
          @for (p of people(); track p.id) {
            <ion-item>
              <sm-avatar slot="start" [name]="p.name" [id]="p.id" [size]="28" />
              @if (splitType === 'Equal') {
                <ion-checkbox [(ngModel)]="included[p.id]" justify="space-between">
                  {{ p.id === me().id ? 'You' : p.name }}
                  <span class="muted small">{{ included[p.id] ? money(equalShare(), currency) : '' }}</span>
                </ion-checkbox>
              } @else {
                <ion-label>{{ p.id === me().id ? 'You' : p.name }}
                  @if (splitType === 'Percent' || splitType === 'Shares' || splitType === 'Adjustment') {
                    <p class="muted small">{{ money(preview(p.id), currency) }}</p>
                  }
                </ion-label>
                <ion-input slot="end" class="num-input" type="number" inputmode="decimal" step="0.01" [placeholder]="splitType === 'Shares' ? '0' : '0.00'"
                  [ngModel]="values[p.id]" (ngModelChange)="values[p.id] = num($event)" [attr.aria-label]="'Value for ' + p.name"></ion-input>
                <span slot="end" class="muted small unit">{{ unit() }}</span>
              }
            </ion-item>
          }
          <ion-item lines="none"><ion-note [color]="splitOk() ? 'success' : 'danger'">{{ splitStatus() }}</ion-note></ion-item>
        </ion-list>

        <ion-list lines="full">
          <ion-list-header>Details</ion-list-header>
          <ion-item>
            <ion-select label="Category" [(ngModel)]="categoryKey" interface="action-sheet">
              @for (c of categories; track c.key) { <ion-select-option [value]="c.key">{{ c.group === 'Uncategorized' ? c.label : c.group + ' · ' + c.label }}</ion-select-option> }
            </ion-select>
          </ion-item>
          <ion-item><ion-input label="Date" type="date" [(ngModel)]="date"></ion-input></ion-item>
          <ion-item>
            <ion-select label="Repeat" [(ngModel)]="repeat" interface="popover">
              @for (r of repeats; track r.value) { <ion-select-option [value]="r.value">{{ r.label }}</ion-select-option> }
            </ion-select>
          </ion-item>
          <ion-item><ion-textarea label="Notes" labelPlacement="stacked" [(ngModel)]="notes" autoGrow="true" maxlength="2000" placeholder="Optional"></ion-textarea></ion-item>
        </ion-list>
      }
    </ion-content>
    <ion-footer>
      <ion-toolbar>
        <ion-button expand="block" class="ion-margin-horizontal" (click)="save()" [disabled]="busy() || loading()">
          @if (busy()) { <ion-spinner name="crescent"></ion-spinner> } @else { Save expense }
        </ion-button>
      </ion-toolbar>
    </ion-footer>`,
})
export class ExpenseFormPage {
  private api = inject(ApiService);
  private auth = inject(AuthService);
  private ui = inject(UiService);
  private nav = inject(NavController);
  private realtime = inject(RealtimeService);
  private route = inject(ActivatedRoute);

  editId = this.route.snapshot.paramMap.get('id');
  private fromGroupId = this.route.snapshot.queryParamMap.get('groupId');
  private fromFriendId = this.route.snapshot.queryParamMap.get('friendId');

  currencies = CURRENCIES;
  categories = CATEGORIES;
  repeats = REPEAT_OPTIONS;
  splitTypes = SPLIT_TYPES;
  money = money;

  loading = signal(true);
  busy = signal(false);
  groups = signal<GroupSummary[]>([]);
  friends = signal<User[]>([]);
  groupId = signal<string | null>(null);
  people = signal<User[]>([]);

  description = '';
  amount: number | null = null;
  currency = this.auth.user()?.defaultCurrency ?? 'USD';
  categoryKey = 'general';
  date = toDateInput(new Date());
  repeat: RepeatInterval = 'None';
  notes = '';
  payerMode = this.auth.user()?.id ?? '';
  paid: Record<string, number> = {};
  splitType: SplitType = 'Equal';
  included: Record<string, boolean> = {};
  values: Record<string, number> = {};

  me = computed<User>(() => {
    const u = this.auth.user()!;
    return { id: u.id, name: u.name, email: u.email, isPlaceholder: false };
  });
  friendChoices = computed(() => this.friends().filter(f => !this.people().some(p => p.id === f.id)));
  cat = () => category(this.categoryKey);

  constructor() { void this.init(); }

  private async init() {
    try {
      const [groups, friends] = await Promise.all([this.api.groups(), this.api.friends()]);
      this.groups.set(groups);
      this.friends.set(friends.map(f => f.friend));

      if (this.editId) {
        await this.loadExpense(await this.api.expense(this.editId));
      } else if (this.fromGroupId) {
        await this.setGroup(this.fromGroupId);
      } else {
        this.people.set([this.me(), ...this.friends().filter(f => f.id === this.fromFriendId)]);
        this.includeAll();
      }
    } catch (e) {
      await this.ui.error(e);
    } finally {
      this.loading.set(false);
    }
  }

  private async loadExpense(e: Expense) {
    if (e.isPayment) throw new Error('Payments cannot be edited here.');
    this.groupId.set(e.groupId);
    if (e.groupId) {
      const g = await this.api.group(e.groupId);
      const members = g.members.filter(m => m.isActive).map(m => m.user);
      // Keep anyone in the expense even if they've since left the group.
      for (const s of e.shares) if (!members.some(m => m.id === s.user.id)) members.push(s.user);
      this.people.set(members);
    } else {
      const people = e.shares.map(s => s.user);
      if (!people.some(p => p.id === this.me().id)) people.unshift(this.me());
      this.people.set(people);
    }
    this.description = e.description;
    this.amount = e.amount;
    this.currency = e.currency;
    this.categoryKey = e.category;
    this.date = toDateInput(e.date);
    this.repeat = e.repeat;
    this.notes = e.notes ?? '';
    this.splitType = e.splitType;

    const payers = e.shares.filter(s => s.paidShare > 0);
    this.payerMode = payers.length === 1 ? payers[0].user.id : 'multiple';
    for (const s of e.shares) {
      this.paid[s.user.id] = s.paidShare;
      this.included[s.user.id] = s.owedShare > 0;
      this.values[s.user.id] = e.splitType === 'Exact' ? s.owedShare : (s.splitValue ?? s.owedShare);
    }
  }

  async setGroup(id: string | null) {
    this.groupId.set(id);
    if (id) {
      try {
        const g = await this.api.group(id);
        this.currency = g.defaultCurrency;
        this.people.set(g.members.filter(m => m.isActive).map(m => m.user));
      } catch (e) {
        await this.ui.error(e);
      }
    } else {
      this.people.set([this.me()]);
    }
    if (!this.people().some(p => p.id === this.payerMode)) this.payerMode = this.me().id;
    this.includeAll();
  }

  addPerson(u: User | null) {
    if (!u || this.people().some(p => p.id === u.id)) return;
    this.people.update(p => [...p, u]);
    this.included[u.id] = true;
  }

  /** Adds a person who isn't in the group / friend list yet (they get an invite email) and includes them in the split. */
  async addSomeoneNew() {
    const groupId = this.groupId();
    const person = await this.ui.askPerson(groupId ? 'Add to this group' : 'Add someone new');
    if (!person) return;
    this.busy.set(true);
    try {
      const email = person.email.toLowerCase();
      let added: User | undefined;
      if (groupId) {
        const g = await this.api.addMember(groupId, { email: person.email, name: person.name || null });
        added = g.members.map(m => m.user).find(u => u.email?.toLowerCase() === email);
      } else {
        added = await this.api.addFriend({ email: person.email, name: person.name || null });
        this.friends.update(f => (f.some(x => x.id === added!.id) ? f : [...f, added!]));
      }
      if (!added) throw new Error('Could not add that person.');
      this.addPerson(added);
      this.realtime.notifyLocalChange();
      await this.ui.toast(`${added.name} added to the split`, 'success');
    } catch (e) {
      await this.ui.error(e);
    } finally {
      this.busy.set(false);
    }
  }

  removePerson(id: string) {
    this.people.update(p => p.filter(x => x.id !== id));
    delete this.included[id];
    delete this.values[id];
    delete this.paid[id];
    if (this.payerMode === id) this.payerMode = this.me().id;
  }

  private includeAll() {
    this.included = {};
    for (const p of this.people()) this.included[p.id] = true;
  }

  num(v: unknown): number {
    const n = typeof v === 'number' ? v : parseFloat(String(v ?? ''));
    return Number.isFinite(n) ? n : 0;
  }

  // ----- live split maths (mirrors the server's validation) -----

  private total() { return round2(this.amount || 0); }
  paidTotal() { return round2(this.people().reduce((s, p) => s + (this.paid[p.id] || 0), 0)); }
  paidLeft() { return round2(this.total() - this.paidTotal()); }
  private includedIds() { return this.people().filter(p => this.included[p.id]).map(p => p.id); }
  equalShare() { const n = this.includedIds().length; return n ? this.total() / n : 0; }
  private sumValues() { return round2(this.people().reduce((s, p) => s + (this.values[p.id] || 0), 0)); }

  unit() {
    return { Equal: '', Exact: this.currency, Percent: '%', Shares: 'share(s)', Adjustment: this.currency }[this.splitType];
  }

  hint() { return SPLIT_TYPES.find(t => t.value === this.splitType)!.hint; }

  preview(id: string): number {
    const v = this.values[id] || 0;
    switch (this.splitType) {
      case 'Percent': return (this.total() * v) / 100;
      case 'Shares': { const t = this.sumValues(); return t > 0 ? (this.total() * v) / t : 0; }
      case 'Adjustment': { const n = this.people().length; return n ? (this.total() - this.sumValues()) / n + v : 0; }
      default: return v;
    }
  }

  splitOk(): boolean {
    if (this.total() <= 0) return false;
    switch (this.splitType) {
      case 'Equal': return this.includedIds().length > 0;
      case 'Exact': return this.sumValues() === this.total();
      case 'Percent': return Math.abs(this.sumValues() - 100) <= 0.01;
      case 'Shares': return this.sumValues() > 0;
      case 'Adjustment': return this.sumValues() <= this.total() && this.people().every(p => this.preview(p.id) >= 0);
    }
  }

  splitStatus(): string {
    if (this.total() <= 0) return 'Enter an amount';
    switch (this.splitType) {
      case 'Equal': {
        const n = this.includedIds().length;
        return n ? `${money(this.equalShare(), this.currency)}/person (${n} ${n === 1 ? 'person' : 'people'})` : 'Select at least one person';
      }
      case 'Exact': {
        const left = round2(this.total() - this.sumValues());
        return `${money(this.sumValues(), this.currency)} of ${money(this.total(), this.currency)} · ${money(left, this.currency)} ${left < 0 ? 'over' : 'left'}`;
      }
      case 'Percent': {
        const left = round2(100 - this.sumValues());
        return `${this.sumValues()}% of 100% · ${Math.abs(left)}% ${left < 0 ? 'over' : 'left'}`;
      }
      case 'Shares': return `${this.sumValues()} total shares`;
      case 'Adjustment': return this.splitOk() ? 'Remaining amount is split equally after adjustments' : 'Adjustments are too large';
    }
  }

  async save() {
    if (this.busy()) return;
    const description = this.description.trim();
    if (!description) { await this.ui.toast('Enter a description', 'danger'); return; }
    if (this.total() <= 0) { await this.ui.toast('Enter an amount', 'danger'); return; }
    if (this.payerMode === 'multiple' && this.paidLeft() !== 0) { await this.ui.toast("The amounts paid don't add up to the total", 'danger'); return; }
    if (!this.splitOk()) { await this.ui.toast(this.splitStatus(), 'danger'); return; }

    const ids = this.people().map(p => p.id);
    const body: SaveExpense = {
      groupId: this.groupId(),
      description,
      amount: this.total(),
      currency: this.currency,
      category: this.categoryKey,
      date: fromDateInput(this.date),
      splitType: this.splitType,
      payers: this.payerMode === 'multiple'
        ? ids.filter(id => (this.paid[id] || 0) > 0).map(id => ({ userId: id, value: this.paid[id] }))
        : [{ userId: this.payerMode, value: this.total() }],
      splits: this.splitType === 'Equal'
        ? this.includedIds().map(id => ({ userId: id, value: 0 }))
        : this.splitType === 'Adjustment'
          ? ids.map(id => ({ userId: id, value: this.values[id] || 0 }))
          : ids.filter(id => (this.values[id] || 0) > 0).map(id => ({ userId: id, value: this.values[id] })),
      notes: this.notes.trim() || null,
      repeat: this.repeat,
    };

    this.busy.set(true);
    try {
      const saved = this.editId ? await this.api.updateExpense(this.editId, body) : await this.api.createExpense(body);
      this.realtime.notifyLocalChange();
      await this.ui.toast(this.editId ? 'Expense updated' : 'Expense added', 'success');
      const back = this.editId ? `/expenses/${saved.id}`
        : saved.groupId ? `/groups/${saved.groupId}`
        : this.fromFriendId ? `/friends/${this.fromFriendId}` : '/tabs/friends';
      await this.nav.navigateBack(back);
    } catch (e) {
      await this.ui.error(e);
    } finally {
      this.busy.set(false);
    }
  }
}

@Component({
  selector: 'sm-expense-detail',
  imports: [
    FormsModule, RouterLink, IonHeader, IonToolbar, IonTitle, IonButtons, IonButton, IonBackButton, IonContent, IonList,
    IonItem, IonLabel, IonListHeader, IonIcon, IonTextarea, IonFooter, IonSkeletonText, AvatarComponent,
  ],
  template: `
    <ion-header>
      <ion-toolbar color="primary">
        <ion-buttons slot="start"><ion-back-button defaultHref="/tabs/activity"></ion-back-button></ion-buttons>
        <ion-title>{{ e()?.isPayment ? 'Payment' : 'Expense details' }}</ion-title>
        <ion-buttons slot="end">
          @if (e(); as x) {
            @if (x.isDeleted) {
              <ion-button (click)="restore()">Restore</ion-button>
            } @else {
              <ion-button [routerLink]="editLink(x)" aria-label="Edit"><ion-icon slot="icon-only" name="create-outline"></ion-icon></ion-button>
              <ion-button (click)="remove()" aria-label="Delete"><ion-icon slot="icon-only" name="trash-outline"></ion-icon></ion-button>
            }
          }
        </ion-buttons>
      </ion-toolbar>
    </ion-header>
    <ion-content>
      @if (e(); as x) {
        @if (x.isDeleted) { <div class="deleted-banner">This {{ x.isPayment ? 'payment' : 'expense' }} was deleted. Restore it to count it again.</div> }
        <div class="detail-head">
          <div class="cat-icon big" [style.background]="x.isPayment ? '#5b6ee1' : cat().color"><ion-icon [name]="x.isPayment ? 'cash-outline' : cat().icon"></ion-icon></div>
          <div>
            <h1>{{ x.description }}</h1>
            <div class="amount-big">{{ money(x.amount, x.currency) }}</div>
            <p class="muted small">Added by {{ name(x.createdBy) }} on {{ when(x.createdAtUtc) }}</p>
            @if (x.updatedAtUtc !== x.createdAtUtc) { <p class="muted small">Last updated by {{ name(x.updatedBy) }} on {{ when(x.updatedAtUtc) }}</p> }
            <p class="muted small">{{ dateText(x.date) }}{{ x.groupName ? ' · ' + x.groupName : '' }}{{ x.repeat !== 'None' ? ' · repeats ' + x.repeat.toLowerCase() : '' }}</p>
          </div>
        </div>
        <ion-list lines="none">
          @for (s of x.shares; track s.user.id) {
            <ion-item>
              <sm-avatar slot="start" [name]="s.user.name" [id]="s.user.id" [size]="32" />
              <ion-label class="ion-text-wrap">
                @if (x.isPayment) {
                  {{ name(s.user) }} {{ s.paidShare > 0 ? 'paid ' + money(s.paidShare, x.currency) : 'received ' + money(s.owedShare, x.currency) }}
                } @else if (s.paidShare > 0) {
                  <b>{{ name(s.user) }}</b> paid {{ money(s.paidShare, x.currency) }} and {{ s.user.id === me() ? 'owe' : 'owes' }} {{ money(s.owedShare, x.currency) }}
                } @else {
                  {{ name(s.user) }} {{ s.user.id === me() ? 'owe' : 'owes' }} {{ money(s.owedShare, x.currency) }}
                }
              </ion-label>
            </ion-item>
          }
        </ion-list>
        @if (x.notes) { <div class="notes"><b>Notes</b><p>{{ x.notes }}</p></div> }
        @if (!x.isDeleted) {
          <div class="ion-padding-horizontal">
            <ion-button expand="block" fill="outline" [routerLink]="editLink(x)">
              <ion-icon slot="start" name="create-outline"></ion-icon>
              {{ x.isPayment ? 'Edit payment' : 'Edit amount, people or split' }}
            </ion-button>
          </div>
        }
        <ion-list lines="full">
          <ion-list-header>Comments</ion-list-header>
          @for (c of comments(); track c.id) {
            <ion-item>
              <sm-avatar slot="start" [name]="c.user.name" [id]="c.user.id" [size]="28" />
              <ion-label class="ion-text-wrap">
                <p><b>{{ name(c.user) }}</b> <span class="muted small">{{ ago(c.createdAtUtc) }}</span></p>
                <p class="comment-text">{{ c.content }}</p>
              </ion-label>
              @if (c.user.id === me()) {
                <ion-button slot="end" fill="clear" color="medium" (click)="deleteComment(c)" aria-label="Delete comment"><ion-icon slot="icon-only" name="close"></ion-icon></ion-button>
              }
            </ion-item>
          } @empty { <ion-item><ion-label class="muted">No comments yet.</ion-label></ion-item> }
        </ion-list>
        @if (history().length) {
          <ion-list lines="full">
            <ion-list-header>History</ion-list-header>
            @for (h of history(); track h.id) {
              <ion-item>
                <sm-avatar slot="start" [name]="h.actor.name" [id]="h.actor.id" [size]="28" />
                <ion-label class="ion-text-wrap">
                  <p><b>{{ name(h.actor) }}</b> {{ h.summary }}</p>
                  <p class="muted small">{{ ago(h.createdAtUtc) }}</p>
                </ion-label>
              </ion-item>
            }
          </ion-list>
        }
      } @else if (live.loading()) {
        <div class="ion-padding"><ion-skeleton-text animated style="height:120px"></ion-skeleton-text></div>
      }
    </ion-content>
    @if (e()) {
      <ion-footer>
        <ion-toolbar>
          <div class="comment-box">
            <ion-textarea [(ngModel)]="comment" placeholder="Add a comment" autoGrow="true" rows="1" maxlength="2000"></ion-textarea>
            <ion-button (click)="addComment()" [disabled]="!comment.trim()">Post</ion-button>
          </div>
        </ion-toolbar>
      </ion-footer>
    }`,
})
export class ExpenseDetailPage {
  private api = inject(ApiService);
  private auth = inject(AuthService);
  private ui = inject(UiService);
  private nav = inject(NavController);
  private realtime = inject(RealtimeService);
  id = inject(ActivatedRoute).snapshot.paramMap.get('id')!;
  e = signal<Expense | null>(null);
  comments = signal<Comment[]>([]);
  history = signal<Activity[]>([]);
  comment = '';
  me = computed(() => this.auth.user()?.id);
  cat = computed(() => category(this.e()?.category ?? 'general'));
  money = money;
  ago = timeAgo;
  when = (d: string) => new Date(d).toLocaleDateString(undefined, { day: 'numeric', month: 'short', year: 'numeric' });
  dateText = (d: string) => new Date(d).toLocaleDateString(undefined, { weekday: 'short', day: 'numeric', month: 'long', year: 'numeric' });
  name = (u: User) => (u.id === this.me() ? 'You' : u.name);
  editLink = (x: Expense) => (x.isPayment ? ['/payments', x.id, 'edit'] : ['/expenses', x.id, 'edit']);

  live = liveLoad(async () => {
    try {
      const [e, c, h] = await Promise.all([this.api.expense(this.id), this.api.comments(this.id), this.api.expenseHistory(this.id)]);
      this.e.set(e);
      this.comments.set(c);
      this.history.set(h);
    } catch (err) {
      await this.ui.error(err);
      await this.nav.navigateBack('/tabs/activity');
    }
  });

  async remove() {
    const x = this.e()!;
    if (!(await this.ui.confirm(`Delete ${x.isPayment ? 'payment' : 'expense'}`, 'This will be removed for everyone involved. You can restore it later.', 'Delete', true))) return;
    try {
      await this.api.deleteExpense(this.id);
      this.realtime.notifyLocalChange();
      await this.ui.toast('Deleted');
      await this.nav.navigateBack(x.groupId ? `/groups/${x.groupId}` : '/tabs/friends');
    } catch (e) {
      await this.ui.error(e);
    }
  }

  async restore() {
    try {
      this.e.set(await this.api.restoreExpense(this.id));
      this.history.set(await this.api.expenseHistory(this.id));
      this.realtime.notifyLocalChange();
      await this.ui.toast('Restored', 'success');
    } catch (e) {
      await this.ui.error(e);
    }
  }

  async addComment() {
    const text = this.comment.trim();
    if (!text) return;
    try {
      const c = await this.api.addComment(this.id, text);
      this.comments.update(list => [...list, c]);
      this.comment = '';
    } catch (e) {
      await this.ui.error(e);
    }
  }

  async deleteComment(c: Comment) {
    try {
      await this.api.deleteComment(this.id, c.id);
      this.comments.update(list => list.filter(x => x.id !== c.id));
    } catch (e) {
      await this.ui.error(e);
    }
  }
}
