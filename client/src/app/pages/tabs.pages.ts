import { Component, DestroyRef, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import {
  IonBadge, IonButton, IonButtons, IonContent, IonFab, IonFabButton, IonHeader, IonIcon, IonInfiniteScroll,
  IonInfiniteScrollContent, IonItem, IonLabel, IonList, IonListHeader, IonNote, IonRefresher, IonRefresherContent,
  AlertController, IonSelect, IonSelectOption, IonSkeletonText, IonTabBar, IonTabButton, IonTabs, IonTitle, IonToolbar,
  InfiniteScrollCustomEvent, RefresherCustomEvent,
} from '@ionic/angular';
import { ApiService } from '../core/api.service';
import { AuthService } from '../core/auth.service';
import { CURRENCIES, groupIcon, money, timeAgo } from '../core/format';
import { Activity, Dashboard, FriendSummary, GroupSummary } from '../core/models';
import { PushService } from '../core/push.service';
import { RealtimeService } from '../core/realtime.service';
import { UiService } from '../core/ui.service';
import { AvatarComponent, BalanceComponent } from '../shared/shared';

/** Calls `load` now, whenever real-time changes arrive, and returns a loading flag. */
export function liveLoad(load: () => Promise<void>) {
  const realtime = inject(RealtimeService);
  const destroyRef = inject(DestroyRef);
  const loading = signal(true);
  const run = async () => {
    try { await load(); } finally { loading.set(false); }
  };
  realtime.changes.pipe(takeUntilDestroyed(destroyRef)).subscribe(() => void run());
  void run();
  return { loading, reload: run };
}

@Component({
  selector: 'sm-tabs',
  imports: [IonTabs, IonTabBar, IonTabButton, IonIcon, IonLabel, IonBadge],
  template: `
    <ion-tabs>
      <ion-tab-bar slot="bottom">
        <ion-tab-button tab="groups"><ion-icon name="people-outline"></ion-icon><ion-label>Groups</ion-label></ion-tab-button>
        <ion-tab-button tab="friends"><ion-icon name="person-outline"></ion-icon><ion-label>Friends</ion-label></ion-tab-button>
        <ion-tab-button tab="activity">
          <ion-icon name="pulse-outline"></ion-icon><ion-label>Activity</ion-label>
          @if (realtime.unread() > 0) { <ion-badge color="danger">{{ realtime.unread() > 99 ? '99+' : realtime.unread() }}</ion-badge> }
        </ion-tab-button>
        <ion-tab-button tab="account"><ion-icon name="person-circle-outline"></ion-icon><ion-label>Account</ion-label></ion-tab-button>
      </ion-tab-bar>
    </ion-tabs>`,
})
export class TabsPage {
  realtime = inject(RealtimeService);
}

const LIST_IMPORTS = [
  RouterLink, IonHeader, IonToolbar, IonTitle, IonButtons, IonButton, IonIcon, IonContent, IonList, IonItem, IonLabel,
  IonNote, IonRefresher, IonRefresherContent, IonFab, IonFabButton, IonSkeletonText, IonListHeader,
  AvatarComponent, BalanceComponent,
];

@Component({
  selector: 'sm-dashboard-header',
  imports: [BalanceComponent],
  template: `
    @if (data(); as d) {
      <div class="summary-card">
        <div class="summary-total">
          @if (d.totalBalance.length === 0) { <span>You are all settled up</span> }
          @else {
            <span>Overall, </span><sm-balance [items]="d.totalBalance" />
          }
        </div>
      </div>
    }`,
})
export class DashboardHeaderComponent {
  private api = inject(ApiService);
  data = signal<Dashboard | null>(null);
  constructor() { liveLoad(async () => this.data.set(await this.api.dashboard())); }
}

@Component({
  selector: 'sm-groups',
  imports: [...LIST_IMPORTS, DashboardHeaderComponent],
  template: `
    <ion-header>
      <ion-toolbar color="primary">
        <ion-title>Groups</ion-title>
        <ion-buttons slot="end"><ion-button routerLink="/groups/new"><ion-icon slot="start" name="add"></ion-icon>Create group</ion-button></ion-buttons>
      </ion-toolbar>
    </ion-header>
    <ion-content>
      <ion-refresher slot="fixed" (ionRefresh)="refresh($event)"><ion-refresher-content></ion-refresher-content></ion-refresher>
      <sm-dashboard-header />
      @if (live.loading() && groups().length === 0) {
        <ion-list>@for (i of [1,2,3]; track i) { <ion-item><ion-skeleton-text animated style="height:40px"></ion-skeleton-text></ion-item> }</ion-list>
      } @else if (groups().length === 0) {
        <div class="empty">
          <ion-icon name="people-outline"></ion-icon>
          <h2>No groups yet</h2>
          <p>Create a group for your trip, home or anything you share costs for.</p>
          <ion-button routerLink="/groups/new">Start a new group</ion-button>
        </div>
      } @else {
        <ion-list lines="full">
          @for (g of groups(); track g.id) {
            <ion-item [routerLink]="['/groups', g.id]" detail="false">
              <div slot="start" class="group-icon"><ion-icon [name]="icon(g.type)"></ion-icon></div>
              <ion-label>
                <h2>{{ g.name }}</h2>
                @if (g.myBalance.length === 0) {
                  <p class="muted">settled up</p>
                } @else {
                  @for (d of g.myDebts.slice(0, 3); track $index) {
                    <p class="small" [class.pos]="d.to.id === me()" [class.neg]="d.from.id === me()">
                      {{ d.to.id === me() ? d.from.name + ' owes you ' : 'You owe ' + d.to.name + ' ' }}{{ money(d.amount, d.currency) }}
                    </p>
                  }
                  @if (g.myDebts.length > 3) { <p class="muted small">plus {{ g.myDebts.length - 3 }} more</p> }
                }
              </ion-label>
              <div slot="end" class="end-balance"><sm-balance [items]="g.myBalance" emptyText="" /></div>
            </ion-item>
          }
        </ion-list>
      }
      <ion-fab slot="fixed" vertical="bottom" horizontal="end">
        <ion-fab-button routerLink="/expenses/new"><ion-icon name="receipt-outline"></ion-icon></ion-fab-button>
      </ion-fab>
    </ion-content>`,
})
export class GroupsPage {
  private api = inject(ApiService);
  private auth = inject(AuthService);
  groups = signal<GroupSummary[]>([]);
  me = computed(() => this.auth.user()?.id);
  money = money;
  icon = groupIcon;
  live = liveLoad(async () => this.groups.set(await this.api.groups()));
  async refresh(e: RefresherCustomEvent) { await this.live.reload(); await e.target.complete(); }
}

@Component({
  selector: 'sm-friends',
  imports: [...LIST_IMPORTS, DashboardHeaderComponent],
  template: `
    <ion-header>
      <ion-toolbar color="primary">
        <ion-title>Friends</ion-title>
        <ion-buttons slot="end"><ion-button (click)="add()"><ion-icon slot="start" name="person-add-outline"></ion-icon>Add friend</ion-button></ion-buttons>
      </ion-toolbar>
    </ion-header>
    <ion-content>
      <ion-refresher slot="fixed" (ionRefresh)="refresh($event)"><ion-refresher-content></ion-refresher-content></ion-refresher>
      <sm-dashboard-header />
      @if (live.loading() && friends().length === 0) {
        <ion-list>@for (i of [1,2,3]; track i) { <ion-item><ion-skeleton-text animated style="height:40px"></ion-skeleton-text></ion-item> }</ion-list>
      } @else if (friends().length === 0) {
        <div class="empty">
          <ion-icon name="person-add-outline"></ion-icon>
          <h2>No friends yet</h2>
          <p>Add friends by email to split expenses with them.</p>
          <ion-button (click)="add()">Add a friend</ion-button>
        </div>
      } @else {
        <ion-list lines="full">
          @for (f of friends(); track f.friend.id) {
            <ion-item [routerLink]="['/friends', f.friend.id]" detail="false">
              <sm-avatar slot="start" [name]="f.friend.name" [id]="f.friend.id" />
              <ion-label>
                <h2>{{ f.friend.name }} @if (f.friend.isPlaceholder) { <span class="pill">invited</span> }</h2>
                @if (f.breakdown.length > 1) {
                  @for (b of f.breakdown.slice(0, 3); track $index) {
                    <p class="small" [class.pos]="b.amount > 0" [class.neg]="b.amount < 0">
                      {{ b.amount > 0 ? 'owes you' : 'you owe' }} {{ money(b.amount, b.currency) }} {{ b.groupName ? 'in ' + b.groupName : '(non-group)' }}
                    </p>
                  }
                }
              </ion-label>
              <div slot="end" class="end-balance">
                <sm-balance [items]="f.balance" owedText="owes you" oweText="you owe" emptyText="settled up" />
              </div>
            </ion-item>
          }
        </ion-list>
      }
      <ion-fab slot="fixed" vertical="bottom" horizontal="end">
        <ion-fab-button routerLink="/expenses/new"><ion-icon name="receipt-outline"></ion-icon></ion-fab-button>
      </ion-fab>
    </ion-content>`,
})
export class FriendsPage {
  private api = inject(ApiService);
  private ui = inject(UiService);
  private realtime = inject(RealtimeService);
  friends = signal<FriendSummary[]>([]);
  money = money;
  live = liveLoad(async () => this.friends.set(await this.api.friends()));
  async refresh(e: RefresherCustomEvent) { await this.live.reload(); await e.target.complete(); }

  async add() {
    const person = await this.ui.askPerson('Add a friend');
    if (!person) return;
    try {
      const user = await this.api.addFriend(person);
      await this.ui.toast(user.isPlaceholder ? `Invited ${user.name}` : `${user.name} added as a friend`, 'success');
      this.realtime.notifyLocalChange();
    } catch (e) {
      await this.ui.error(e);
    }
  }
}

@Component({
  selector: 'sm-activity',
  imports: [...LIST_IMPORTS, IonInfiniteScroll, IonInfiniteScrollContent],
  template: `
    <ion-header><ion-toolbar color="primary"><ion-title>Recent activity</ion-title></ion-toolbar></ion-header>
    <ion-content>
      <ion-refresher slot="fixed" (ionRefresh)="refresh($event)"><ion-refresher-content></ion-refresher-content></ion-refresher>
      @if (live.loading() && items().length === 0) {
        <ion-list>@for (i of [1,2,3,4]; track i) { <ion-item><ion-skeleton-text animated style="height:40px"></ion-skeleton-text></ion-item> }</ion-list>
      } @else if (items().length === 0) {
        <div class="empty"><ion-icon name="pulse-outline"></ion-icon><h2>No activity yet</h2><p>Changes to your groups and expenses will show up here.</p></div>
      } @else {
        <ion-list lines="full">
          @for (a of items(); track a.id) {
            <ion-item [button]="!!link(a)" (click)="open(a)" [class.unread]="!a.isRead" detail="false">
              <sm-avatar slot="start" [name]="a.actor.name" [id]="a.actor.id" [size]="36" />
              <ion-label class="ion-text-wrap">
                <p class="activity-text"><b>{{ a.actor.id === me() ? 'You' : a.actor.name }}</b> {{ a.summary }}</p>
                @if (a.impact) {
                  <p class="small" [class.pos]="a.impact > 0" [class.neg]="a.impact < 0">
                    {{ impactText(a) }} {{ money(a.impact, a.currency!) }}
                  </p>
                }
                <p class="muted small">{{ ago(a.createdAtUtc) }}</p>
              </ion-label>
            </ion-item>
          }
        </ion-list>
        <ion-infinite-scroll (ionInfinite)="more($event)" [disabled]="!hasMore()">
          <ion-infinite-scroll-content></ion-infinite-scroll-content>
        </ion-infinite-scroll>
      }
    </ion-content>`,
})
export class ActivityPage {
  private api = inject(ApiService);
  private auth = inject(AuthService);
  private router = inject(Router);
  private realtime = inject(RealtimeService);
  items = signal<Activity[]>([]);
  hasMore = signal(false);
  page = 1;
  me = computed(() => this.auth.user()?.id);
  money = money;
  ago = timeAgo;

  /** Wording for how an activity changed the viewer's balance (impact > 0 = in their favour). */
  impactText(a: Activity): string {
    const up = (a.impact ?? 0) > 0;
    switch (a.type) {
      case 'PaymentAdded':
      case 'PaymentRestored': return up ? 'You paid' : 'You received';
      case 'ExpenseAdded':
      case 'ExpenseRestored': return up ? 'You get back' : 'You owe';
      default: return up ? 'Your balance went up by' : 'Your balance went down by';
    }
  }

  live = liveLoad(async () => {
    const res = await this.api.activity(1);
    this.page = 1;
    this.items.set(res.items);
    this.hasMore.set(res.hasMore);
  });

  ionViewDidEnter() {
    this.api.markActivityRead().then(() => this.realtime.unread.set(0)).catch(() => {});
  }

  async refresh(e: RefresherCustomEvent) { await this.live.reload(); await e.target.complete(); }

  async more(e: InfiniteScrollCustomEvent) {
    try {
      const res = await this.api.activity(++this.page);
      this.items.update(i => [...i, ...res.items]);
      this.hasMore.set(res.hasMore);
    } finally {
      await e.target.complete();
    }
  }

  link(a: Activity): string | null {
    if (a.expenseId && !['GroupDeleted'].includes(a.type)) return `/expenses/${a.expenseId}`;
    if (a.groupId && a.type !== 'GroupDeleted' && a.type !== 'MemberLeft') return `/groups/${a.groupId}`;
    return null;
  }

  open(a: Activity) {
    const url = this.link(a);
    if (url) void this.router.navigateByUrl(url);
  }
}

@Component({
  selector: 'sm-account',
  imports: [...LIST_IMPORTS, FormsModule, IonSelect, IonSelectOption],
  template: `
    <ion-header><ion-toolbar color="primary"><ion-title>Account</ion-title></ion-toolbar></ion-header>
    <ion-content>
      @if (auth.user(); as u) {
        <div class="profile-head">
          <sm-avatar [name]="u.name" [id]="u.id" [size]="72" />
          <h2>{{ u.name }}</h2>
          <p class="muted">{{ u.email }}</p>
        </div>
        <ion-list lines="full" inset="true">
          <ion-list-header>Preferences</ion-list-header>
          <ion-item button (click)="editName()" detail="true"><ion-icon slot="start" name="create-outline"></ion-icon><ion-label>Name</ion-label><ion-note slot="end">{{ u.name }}</ion-note></ion-item>
          <ion-item>
            <ion-icon slot="start" name="cash-outline"></ion-icon>
            <ion-select label="Default currency" [ngModel]="u.defaultCurrency" (ngModelChange)="setCurrency($event)" interface="popover">
              @for (c of currencies; track c) { <ion-select-option [value]="c">{{ c }}</ion-select-option> }
            </ion-select>
          </ion-item>
          <ion-item button (click)="changePassword(u.hasPassword)" detail="true">
            <ion-icon slot="start" name="lock-closed-outline"></ion-icon><ion-label>{{ u.hasPassword ? 'Change password' : 'Set a password' }}</ion-label>
          </ion-item>
          <ion-item button routerLink="/settings/notifications" detail="true">
            <ion-icon slot="start" name="notifications-outline"></ion-icon><ion-label>Notifications</ion-label>
            <ion-note slot="end">Push, email, SMS</ion-note>
          </ion-item>
        </ion-list>
        <ion-list lines="full" inset="true">
          <ion-item button (click)="logout()" detail="false"><ion-icon slot="start" name="log-out-outline" color="danger"></ion-icon><ion-label color="danger">Log out</ion-label></ion-item>
        </ion-list>
        <p class="center muted small">SplitMate · member since {{ since(u.createdAtUtc) }}</p>
      }
    </ion-content>`,
})
export class AccountPage {
  auth = inject(AuthService);
  private api = inject(ApiService);
  private ui = inject(UiService);
  private alertCtrl = inject(AlertController);
  private push = inject(PushService);
  currencies = CURRENCIES;
  since = (d: string) => new Date(d).toLocaleDateString(undefined, { month: 'long', year: 'numeric' });

  async editName() {
    const u = this.auth.user()!;
    const ctrl = this.alertCtrl;
    const alert = await ctrl.create({
      header: 'Your name',
      inputs: [{ name: 'name', value: u.name, placeholder: 'Name' }],
      buttons: [{ text: 'Cancel', role: 'cancel' }, { text: 'Save', role: 'confirm' }],
    });
    await alert.present();
    const { role, data } = await alert.onDidDismiss<{ values: { name: string } }>();
    if (role !== 'confirm' || !data?.values.name.trim()) return;
    await this.save(data.values.name.trim(), u.defaultCurrency);
  }

  setCurrency(c: string) {
    const u = this.auth.user()!;
    if (c !== u.defaultCurrency) void this.save(u.name, c);
  }

  private async save(name: string, currency: string) {
    try {
      this.auth.setUser(await this.api.updateProfile(name, currency));
      await this.ui.toast('Saved', 'success');
    } catch (e) {
      await this.ui.error(e);
    }
  }

  async changePassword(hasPassword: boolean) {
    const ctrl = this.alertCtrl;
    const inputs = [
      ...(hasPassword ? [{ name: 'current', type: 'password' as const, placeholder: 'Current password' }] : []),
      { name: 'next', type: 'password' as const, placeholder: 'New password (8+ characters)' },
    ];
    const alert = await ctrl.create({ header: hasPassword ? 'Change password' : 'Set a password', inputs,
      buttons: [{ text: 'Cancel', role: 'cancel' }, { text: 'Save', role: 'confirm' }] });
    await alert.present();
    const { role, data } = await alert.onDidDismiss<{ values: { current?: string; next: string } }>();
    if (role !== 'confirm') return;
    try {
      await this.api.changePassword(data?.values.current ?? null, data?.values.next ?? '');
      const me = this.auth.user();
      if (me) this.auth.setUser({ ...me, hasPassword: true });
      await this.ui.toast('Password saved', 'success');
    } catch (e) {
      await this.ui.error(e);
    }
  }

  async logout() {
    if (!(await this.ui.confirm('Log out', 'Are you sure you want to log out?', 'Log out'))) return;
    await this.push.forgetDevice(); // this device stops getting this account's notifications
    await this.auth.logout();
  }
}
