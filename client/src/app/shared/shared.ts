import { Component, computed, input } from '@angular/core';
import { IonIcon } from '@ionic/angular';
import { avatarColor, category, initials, money, shortDate } from '../core/format';
import { CurrencyAmount, Expense } from '../core/models';

@Component({
  selector: 'sm-avatar',
  template: `<span class="avatar" [style.background]="color()" [style.width.px]="size()" [style.height.px]="size()"
    [style.font-size.px]="size() * 0.4">{{ text() }}</span>`,
})
export class AvatarComponent {
  readonly name = input.required<string>();
  readonly id = input<string>('');
  readonly size = input(40);
  protected text = computed(() => initials(this.name()));
  protected color = computed(() => avatarColor(this.id() || this.name()));
}

/**
 * Shows "you are owed $x" / "you owe $x" / "settled up" for a list of per-currency balances
 * (positive = owed to the viewer).
 */
@Component({
  selector: 'sm-balance',
  template: `
    @if (items().length === 0) {
      <span class="muted">{{ emptyText() }}</span>
    } @else {
      @for (b of items(); track b.currency) {
        <div [class.pos]="b.amount > 0" [class.neg]="b.amount < 0" class="balance-line">
          <span class="balance-label">{{ b.amount > 0 ? owedText() : oweText() }}</span>
          <strong>{{ fmt(b) }}</strong>
        </div>
      }
    }`,
})
export class BalanceComponent {
  readonly items = input.required<CurrencyAmount[]>();
  readonly owedText = input('you are owed');
  readonly oweText = input('you owe');
  readonly emptyText = input('settled up');
  protected fmt = (b: CurrencyAmount) => money(b.amount, b.currency);
}

@Component({
  selector: 'sm-expense-item',
  imports: [IonIcon],
  template: `
    @let e = expense();
    <div class="expense-row" [class.deleted]="e.isDeleted">
      <div class="date-col"><span>{{ date().month }}</span><b>{{ date().day }}</b></div>
      @if (e.isPayment) {
        <div class="cat-icon" style="background:#5b6ee1"><ion-icon name="cash-outline"></ion-icon></div>
      } @else {
        <div class="cat-icon" [style.background]="cat().color"><ion-icon [name]="cat().icon"></ion-icon></div>
      }
      <div class="expense-main">
        <div class="expense-title">{{ e.isPayment ? paymentText() : e.description }}</div>
        <div class="muted small">
          @if (!e.isPayment) { {{ payerText() }} } @else { {{ money(e.amount, e.currency) }} }
          @if (showGroup() && e.groupName) { · {{ e.groupName }} }
          @if (e.commentCount) { · <ion-icon name="chatbubble-outline"></ion-icon> {{ e.commentCount }} }
          @if (e.attachments.length) { · <ion-icon name="image-outline" aria-label="Has receipt photo"></ion-icon> }
          @if (e.items.length) { · {{ e.items.length }} items }
        </div>
      </div>
      <div class="expense-net">
        @if (e.isDeleted) {
          <span class="muted small">deleted</span>
        } @else if (e.isPayment) {
          @if (e.myNet !== 0) { <span [class.pos]="e.myNet > 0" [class.neg]="e.myNet < 0" class="small">{{ e.myNet > 0 ? 'you paid' : 'you received' }}<br><b>{{ money(e.myNet, e.currency) }}</b></span> }
        } @else if (e.myNet > 0) {
          <span class="pos small">you lent<br><b>{{ money(e.myNet, e.currency) }}</b></span>
        } @else if (e.myNet < 0) {
          <span class="neg small">you borrowed<br><b>{{ money(e.myNet, e.currency) }}</b></span>
        } @else {
          <span class="muted small">{{ involved() ? 'no balance' : 'not involved' }}</span>
        }
      </div>
    </div>`,
})
export class ExpenseItemComponent {
  readonly expense = input.required<Expense>();
  readonly meId = input.required<string>();
  readonly showGroup = input(false);
  protected money = money;
  protected date = computed(() => shortDate(this.expense().date));
  protected cat = computed(() => category(this.expense().category));
  protected involved = computed(() => this.expense().shares.some(s => s.user.id === this.meId()));
  protected payerText = computed(() => {
    const e = this.expense();
    const payers = e.shares.filter(s => s.paidShare > 0);
    const name = (id: string, n: string) => (id === this.meId() ? 'you' : n);
    if (payers.length === 1) return `${name(payers[0].user.id, payers[0].user.name)} paid ${money(e.amount, e.currency)}`;
    return `${payers.length} people paid ${money(e.amount, e.currency)}`;
  });
  protected paymentText = computed(() => {
    const e = this.expense();
    const from = e.shares.find(s => s.paidShare > 0)?.user;
    const to = e.shares.find(s => s.owedShare > 0)?.user;
    const n = (u?: { id: string; name: string }) => (u ? (u.id === this.meId() ? 'You' : u.name) : '?');
    const text = `${n(from)} paid ${n(to) === 'You' ? 'you' : n(to)}`;
    return e.description && e.description !== 'Payment' ? `${e.description}: ${text.charAt(0).toLowerCase() + text.slice(1)}` : text;
  });
}
