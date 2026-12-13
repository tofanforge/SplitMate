import { Component, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import {
  IonBackButton, IonButton, IonButtons, IonContent, IonFab, IonFabButton, IonHeader, IonIcon, IonInfiniteScroll,
  IonInfiniteScrollContent, IonInput, IonItem, IonItemDivider, IonLabel, IonList, IonListHeader, IonNote, IonRefresher,
  IonRefresherContent, IonSelect, IonSelectOption, IonSkeletonText, IonSpinner, IonTitle, IonToolbar,
  InfiniteScrollCustomEvent, NavController, RefresherCustomEvent,
} from '@ionic/angular';
import { ApiService } from '../core/api.service';
import { AuthService } from '../core/auth.service';
import { CURRENCIES, fromDateInput, money, toDateInput } from '../core/format';
import { Expense, FriendDetail, User } from '../core/models';
import { RealtimeService } from '../core/realtime.service';
import { UiService } from '../core/ui.service';
import { inviteMessage, openAppLink, openWhatsApp, upiLink, webLink } from '../core/platform';
import { AvatarComponent, BalanceComponent, ExpenseItemComponent } from '../shared/shared';
import { groupByMonth } from './group.pages';
import { liveLoad } from './tabs.pages';

@Component({
  selector: 'sm-friend-detail',
  imports: [
    RouterLink, IonHeader, IonToolbar, IonTitle, IonButtons, IonButton, IonBackButton, IonIcon, IonContent, IonList, IonItem,
    IonLabel, IonItemDivider, IonRefresher, IonRefresherContent, IonFab, IonFabButton, IonInfiniteScroll,
    IonInfiniteScrollContent, IonSkeletonText, AvatarComponent, ExpenseItemComponent,
  ],
  template: `
    <ion-header>
      <ion-toolbar color="primary">
        <ion-buttons slot="start"><ion-back-button defaultHref="/tabs/friends"></ion-back-button></ion-buttons>
        <ion-title>{{ detail()?.summary?.friend?.name ?? 'Friend' }}</ion-title>
        <ion-buttons slot="end"><ion-button (click)="removeFriend()" aria-label="Remove friend"><ion-icon slot="icon-only" name="person-remove-outline"></ion-icon></ion-button></ion-buttons>
      </ion-toolbar>
    </ion-header>
    <ion-content>
      <ion-refresher slot="fixed" (ionRefresh)="refresh($event)"><ion-refresher-content></ion-refresher-content></ion-refresher>
      @if (detail(); as d) {
        <div class="detail-head">
          <sm-avatar [name]="d.summary.friend.name" [id]="d.summary.friend.id" [size]="64" />
          <div>
            <h1>{{ d.summary.friend.name }}</h1>
            <p class="muted small">{{ d.summary.friend.email }} @if (d.summary.friend.isPlaceholder) { · hasn't joined yet }</p>
            @for (b of d.summary.balance; track b.currency) {
              <p [class.pos]="b.amount > 0" [class.neg]="b.amount < 0">
                {{ b.amount > 0 ? d.summary.friend.name + ' owes you' : 'You owe ' + d.summary.friend.name }} <b>{{ money(b.amount, b.currency) }}</b>
              </p>
            } @empty { <p class="muted">You are all settled up.</p> }
            @if (d.summary.breakdown.length > 1) {
              @for (b of d.summary.breakdown; track $index) {
                <p class="small muted">{{ b.amount > 0 ? 'Owes you' : 'You owe' }} {{ money(b.amount, b.currency) }} {{ b.groupName ? 'in ' + b.groupName : 'in non-group expenses' }}</p>
              }
            }
          </div>
        </div>
        <div class="action-row">
          <ion-button size="small" color="secondary" [routerLink]="['/settle']" [queryParams]="{ friendId: d.summary.friend.id }">Settle up</ion-button>
          @if (owesMe()) { <ion-button size="small" fill="outline" (click)="remind()">Remind</ion-button> }
          @if (owesMe()) { <ion-button size="small" fill="outline" class="whatsapp" (click)="whatsappRemind()"><ion-icon slot="start" name="logo-whatsapp"></ion-icon>Remind</ion-button> }
          @if (d.summary.friend.isPlaceholder) { <ion-button size="small" fill="outline" class="whatsapp" (click)="whatsappInvite()"><ion-icon slot="start" name="logo-whatsapp"></ion-icon>Invite</ion-button> }
          @if (d.summary.breakdown.length > 1) { <ion-button size="small" fill="outline" (click)="settleAll()">Settle all</ion-button> }
        </div>
        @if (d.sharedGroups.length) {
          <p class="ion-padding-horizontal small muted">Shared groups:
            @for (g of d.sharedGroups; track g.id; let last = $last) { <a [routerLink]="['/groups', g.id]">{{ g.name }}</a>{{ last ? '' : ', ' }} }
          </p>
        }
        <ion-list lines="none">
          @for (m of months(); track m.month) {
            <ion-item-divider sticky>{{ m.month }}</ion-item-divider>
            @for (e of m.items; track e.id) {
              <ion-item [routerLink]="['/expenses', e.id]" detail="false" class="expense-item">
                <sm-expense-item [expense]="e" [meId]="me()!" [showGroup]="true" />
              </ion-item>
            }
          } @empty {
            <div class="empty small-empty"><p>No shared expenses yet.</p></div>
          }
        </ion-list>
        <ion-infinite-scroll (ionInfinite)="more($event)" [disabled]="!hasMore()"><ion-infinite-scroll-content></ion-infinite-scroll-content></ion-infinite-scroll>
        <ion-fab slot="fixed" vertical="bottom" horizontal="end">
          <ion-fab-button [routerLink]="['/expenses/new']" [queryParams]="{ friendId: d.summary.friend.id }" aria-label="Add expense"><ion-icon name="add"></ion-icon></ion-fab-button>
        </ion-fab>
      } @else if (live.loading()) {
        <div class="ion-padding"><ion-skeleton-text animated style="height:80px"></ion-skeleton-text></div>
      }
    </ion-content>`,
})
export class FriendDetailPage {
  private api = inject(ApiService);
  private auth = inject(AuthService);
  private ui = inject(UiService);
  private router = inject(Router);
  private realtime = inject(RealtimeService);
  id = inject(ActivatedRoute).snapshot.paramMap.get('id')!;
  detail = signal<FriendDetail | null>(null);
  expenses = signal<Expense[]>([]);
  hasMore = signal(false);
  page = 1;
  me = computed(() => this.auth.user()?.id);
  months = computed(() => groupByMonth(this.expenses()));
  owesMe = computed(() => (this.detail()?.summary.balance ?? []).some(b => b.amount > 0));
  money = money;

  live = liveLoad(async () => {
    try {
      const [d, e] = await Promise.all([this.api.friend(this.id), this.api.expenses({ friendId: this.id, page: 1 })]);
      this.detail.set(d);
      this.page = 1;
      this.expenses.set(e.items);
      this.hasMore.set(e.hasMore);
    } catch (err) {
      await this.ui.error(err);
      await this.router.navigateByUrl('/tabs/friends', { replaceUrl: true });
    }
  });

  async refresh(e: RefresherCustomEvent) { await this.live.reload(); await e.target.complete(); }

  async more(e: InfiniteScrollCustomEvent) {
    try {
      const res = await this.api.expenses({ friendId: this.id, page: ++this.page });
      this.expenses.update(x => [...x, ...res.items]);
      this.hasMore.set(res.hasMore);
    } finally {
      await e.target.complete();
    }
  }

  /** Opens WhatsApp with a friendly reminder of what this friend owes. */
  whatsappRemind() {
    const d = this.detail();
    if (!d) return;
    const owed = d.summary.balance.filter(b => b.amount > 0).map(b => money(b.amount, b.currency)).join(' + ');
    openWhatsApp(`Hi ${d.summary.friend.name}, just a friendly reminder: you owe me ${owed} on SplitMate. Details: ${webLink('/tabs/friends')}`);
  }

  /** Invites a friend who hasn't joined SplitMate yet. */
  whatsappInvite() {
    const d = this.detail();
    if (!d) return;
    openWhatsApp(inviteMessage(d.summary.friend.name));
  }

  async remind() {
    try {
      await this.api.remind(this.id);
      await this.ui.toast('Reminder sent', 'success');
    } catch (e) {
      await this.ui.error(e);
    }
  }

  async settleAll() {
    if (!(await this.ui.confirm('Settle all balances', 'Record payments to settle every balance with this friend, in all groups?', 'Settle all'))) return;
    try {
      await this.api.settleAll(this.id);
      this.realtime.notifyLocalChange();
      await this.ui.toast('All settled up', 'success');
    } catch (e) {
      await this.ui.error(e);
    }
  }

  async removeFriend() {
    const name = this.detail()?.summary.friend.name ?? 'this friend';
    if (!(await this.ui.confirm('Remove friend', `Remove ${name} from your friends?`, 'Remove', true))) return;
    try {
      await this.api.removeFriend(this.id);
      this.realtime.notifyLocalChange();
      await this.router.navigateByUrl('/tabs/friends', { replaceUrl: true });
    } catch (e) {
      await this.ui.error(e);
    }
  }
}

interface Suggestion { groupId: string | null; groupName: string | null; from: User; to: User; amount: number; currency: string; }

@Component({
  selector: 'sm-settle',
  imports: [
    FormsModule, IonHeader, IonToolbar, IonTitle, IonButtons, IonButton, IonBackButton, IonContent, IonList, IonItem,
    IonLabel, IonListHeader, IonNote, IonInput, IonSelect, IonSelectOption, IonSpinner, IonIcon, AvatarComponent, BalanceComponent,
  ],
  template: `
    <ion-header>
      <ion-toolbar color="primary">
        <ion-buttons slot="start"><ion-back-button defaultHref="/tabs/groups"></ion-back-button></ion-buttons>
        <ion-title>{{ editId ? 'Edit payment' : 'Settle up' }}</ion-title>
        <ion-buttons slot="end"><ion-button strong (click)="save()" [disabled]="busy()">Save</ion-button></ion-buttons>
      </ion-toolbar>
    </ion-header>
    <ion-content>
      @if (!editId && suggestions().length) {
        <ion-list lines="full">
          <ion-list-header>Choose a balance to settle</ion-list-header>
          @for (s of suggestions(); track $index) {
            <ion-item button detail="false" (click)="pick(s)">
              <sm-avatar slot="start" [name]="other(s).name" [id]="other(s).id" [size]="36" />
              <ion-label>
                <h3>{{ s.from.id === me() ? 'You owe ' + s.to.name : s.from.name + ' owes you' }}</h3>
                <p class="muted small">{{ s.groupName ? 'in ' + s.groupName : 'non-group' }}</p>
              </ion-label>
              <ion-note slot="end" [class.pos]="s.to.id === me()" [class.neg]="s.from.id === me()"><b>{{ money(s.amount, s.currency) }}</b></ion-note>
            </ion-item>
          }
        </ion-list>
      }
      <ion-list lines="full">
        <ion-list-header>{{ editId ? 'Payment details' : 'Record a payment' }}</ion-list-header>
        <ion-item>
          <ion-select label="Payer" [(ngModel)]="fromId" interface="popover">
            @for (p of people(); track p.id) { <ion-select-option [value]="p.id">{{ p.id === me() ? 'You' : p.name }}</ion-select-option> }
          </ion-select>
        </ion-item>
        <ion-item>
          <ion-select label="Recipient" [(ngModel)]="toId" interface="popover">
            @for (p of people(); track p.id) { <ion-select-option [value]="p.id">{{ p.id === me() ? 'You' : p.name }}</ion-select-option> }
          </ion-select>
        </ion-item>
        <ion-item>
          <ion-input label="Amount" type="number" inputmode="decimal" min="0" step="0.01" [(ngModel)]="amount"></ion-input>
          <ion-select slot="end" [(ngModel)]="currency" interface="popover" aria-label="Currency">
            @for (c of currencies; track c) { <ion-select-option [value]="c">{{ c }}</ion-select-option> }
          </ion-select>
        </ion-item>
        <ion-item><ion-input label="Date" type="date" [(ngModel)]="date"></ion-input></ion-item>
        <ion-item><ion-input label="Note" placeholder="Optional" [(ngModel)]="notes" maxlength="500"></ion-input></ion-item>
      </ion-list>
      @if (!editId && upiPayee(); as payee) {
        <div class="upi-card">
          <div><b>Pay {{ payee.name }} with UPI</b><span class="muted small">{{ payee.upiId }} · opens Google Pay, PhonePe, Paytm or any UPI app</span></div>
          <ion-button (click)="payUpi(payee)" [disabled]="!amount"><ion-icon slot="start" name="phone-portrait-outline"></ion-icon>Pay {{ amount ? money(amount, 'INR') : '' }}</ion-button>
        </div>
      } @else if (!editId && fromId === me() && currency === 'INR' && toId) {
        <p class="muted small ion-padding-horizontal">Tip: when {{ nameOf(toId) }} adds a UPI ID in their account, you can pay them from here in one tap.</p>
      }
      <div class="ion-padding">
        <ion-button expand="block" (click)="save()" [disabled]="busy()">
          @if (busy()) { <ion-spinner name="crescent"></ion-spinner> } @else { {{ editId ? 'Save changes' : 'Record payment' }} }
        </ion-button>
        <p class="muted small center">This records a payment you made outside SplitMate (cash, bank transfer, UPI…). No money is moved.</p>
      </div>
    </ion-content>`,
})
export class SettleUpPage {
  private api = inject(ApiService);
  private auth = inject(AuthService);
  private ui = inject(UiService);
  private router = inject(Router);
  private realtime = inject(RealtimeService);
  private nav = inject(NavController);
  private route = inject(ActivatedRoute).snapshot;
  private q = this.route.queryParamMap;
  /** Set when editing an existing payment (/payments/:id/edit). */
  editId = this.route.paramMap.get('id');
  groupId = this.q.get('groupId');
  friendId = this.q.get('friendId');
  currencies = CURRENCIES;
  suggestions = signal<Suggestion[]>([]);
  people = signal<User[]>([]);
  me = computed(() => this.auth.user()?.id);
  fromId = this.q.get('from') ?? '';
  toId = this.q.get('to') ?? '';
  amount: number | null = this.q.get('amount') ? Number(this.q.get('amount')) : null;
  currency = this.q.get('currency') ?? this.auth.user()?.defaultCurrency ?? 'USD';
  date = toDateInput(new Date());
  notes = '';
  busy = signal(false);
  money = money;
  other = (s: Suggestion) => (s.from.id === this.me() ? s.to : s.from);
  nameOf = (id: string) => this.people().find(p => p.id === id)?.name ?? 'they';

  /** The person you're paying, when you're the payer, it's in INR and they have a UPI ID. */
  upiPayee() {
    if (this.fromId !== this.me() || this.currency !== 'INR') return null;
    const to = this.people().find(p => p.id === this.toId);
    return to?.upiId ? to : null;
  }

  async payUpi(payee: User) {
    if (!this.amount || !payee.upiId) return;
    openAppLink(upiLink(payee.upiId, payee.name, this.amount, 'SplitMate settle up'));
    // Back from the UPI app: offer to record it so balances update.
    setTimeout(async () => {
      if (await this.ui.confirm('Did the payment go through?', `Record ${money(this.amount!, 'INR')} paid to ${payee.name} in SplitMate?`, 'Record payment')) {
        await this.save();
      }
    }, 1500);
  }

  constructor() { void this.load(); }

  private async load() {
    const me = this.auth.user()!;
    const meUser: User = { id: me.id, name: me.name, email: me.email, isPlaceholder: false };
    try {
      if (this.editId) {
        await this.loadPayment(this.editId, meUser);
        return;
      }
      if (this.groupId) {
        const g = await this.api.group(this.groupId);
        this.people.set(g.members.map(m => m.user));
        this.suggestions.set(g.debts.filter(d => d.from.id === me.id || d.to.id === me.id)
          .map(d => ({ ...d, groupName: g.name })));
        if (!this.q.get('currency')) this.currency = g.defaultCurrency;
      } else if (this.friendId) {
        const f = await this.api.friend(this.friendId);
        const friend = f.summary.friend;
        this.people.set([meUser, friend]);
        this.suggestions.set(f.summary.breakdown.map(b => ({
          groupId: b.groupId, groupName: b.groupName, currency: b.currency, amount: Math.abs(b.amount),
          from: b.amount > 0 ? friend : meUser, to: b.amount > 0 ? meUser : friend,
        })));
      } else {
        const friends = await this.api.friends();
        this.people.set([meUser, ...friends.map(f => f.friend)]);
        this.suggestions.set(friends.flatMap(f => f.breakdown.map(b => ({
          groupId: b.groupId, groupName: b.groupName, currency: b.currency, amount: Math.abs(b.amount),
          from: b.amount > 0 ? f.friend : meUser, to: b.amount > 0 ? meUser : f.friend,
        }))));
      }
      if (!this.fromId && !this.toId && this.suggestions().length === 1) this.pick(this.suggestions()[0]);
      if (!this.fromId) this.fromId = me.id;
      if (!this.toId) this.toId = this.people().find(p => p.id !== this.fromId)?.id ?? '';
    } catch (e) {
      await this.ui.error(e);
    }
  }

  private async loadPayment(id: string, meUser: User) {
    const p = await this.api.expense(id);
    if (!p.isPayment) throw new Error('This is an expense, not a payment.');
    const from = p.shares.find(s => s.paidShare > 0)!.user;
    const to = p.shares.find(s => s.owedShare > 0)!.user;
    if (p.groupId) {
      const g = await this.api.group(p.groupId);
      const people = g.members.map(m => m.user);
      for (const u of [from, to]) if (!people.some(x => x.id === u.id)) people.push(u);
      this.people.set(people);
    } else {
      this.people.set([meUser, ...[from, to].filter(u => u.id !== meUser.id)]);
    }
    this.paymentGroupId = p.groupId;
    this.fromId = from.id;
    this.toId = to.id;
    this.amount = p.amount;
    this.currency = p.currency;
    this.date = toDateInput(p.date);
    this.notes = p.notes ?? '';
  }

  private paymentGroupId: string | null = null;

  pick(s: Suggestion) {
    this.fromId = s.from.id;
    this.toId = s.to.id;
    this.amount = s.amount;
    this.currency = s.currency;
    this.pickedGroupId = s.groupId;
  }

  private pickedGroupId: string | null | undefined;

  async save() {
    if (this.busy()) return;
    if (!this.amount || this.amount <= 0) { await this.ui.toast('Enter an amount', 'danger'); return; }
    if (!this.fromId || !this.toId || this.fromId === this.toId) { await this.ui.toast('Choose two different people', 'danger'); return; }
    this.busy.set(true);
    try {
      if (this.editId) {
        await this.api.updatePayment(this.editId, {
          groupId: this.paymentGroupId, fromUserId: this.fromId, toUserId: this.toId, amount: this.amount,
          currency: this.currency, date: fromDateInput(this.date), notes: this.notes || null,
        });
        this.realtime.notifyLocalChange();
        await this.ui.toast('Payment updated', 'success');
        await this.nav.navigateBack(`/expenses/${this.editId}`);
        return;
      }
      await this.api.createPayment({
        groupId: this.groupId ?? (this.pickedGroupId === undefined ? null : this.pickedGroupId),
        fromUserId: this.fromId, toUserId: this.toId, amount: this.amount, currency: this.currency,
        date: fromDateInput(this.date), notes: this.notes || null,
      });
      this.realtime.notifyLocalChange();
      await this.ui.toast('Payment recorded', 'success');
      await this.nav.navigateBack(this.groupId ? `/groups/${this.groupId}` : this.friendId ? `/friends/${this.friendId}` : '/tabs/friends');
    } catch (e) {
      await this.ui.error(e);
    } finally {
      this.busy.set(false);
    }
  }
}
