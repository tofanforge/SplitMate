export type GroupType = 'Home' | 'Trip' | 'Couple' | 'Other';
export type SplitType = 'Equal' | 'Exact' | 'Percent' | 'Shares' | 'Adjustment';
export type RepeatInterval = 'None' | 'Daily' | 'Weekly' | 'Fortnightly' | 'Monthly' | 'Yearly';
export type ActivityType =
  | 'ExpenseAdded' | 'ExpenseUpdated' | 'ExpenseDeleted' | 'ExpenseRestored'
  | 'PaymentAdded' | 'PaymentUpdated' | 'PaymentDeleted' | 'PaymentRestored'
  | 'CommentAdded' | 'GroupCreated' | 'GroupUpdated' | 'GroupDeleted'
  | 'MemberAdded' | 'MemberRemoved' | 'MemberLeft' | 'FriendAdded' | 'FriendRemoved' | 'Reminder';

export interface User { id: string; name: string; email: string; isPlaceholder: boolean; }
export interface Me { id: string; name: string; email: string; defaultCurrency: string; hasPassword: boolean; createdAtUtc: string; }
export interface AuthResponse { accessToken: string; accessTokenExpiresAtUtc: string; refreshToken: string; user: Me; }
export interface PublicConfig { googleClientId: string | null; emailEnabled: boolean; }

export interface CurrencyAmount { currency: string; amount: number; }
export interface Debt { groupId: string | null; currency: string; from: User; to: User; amount: number; }
export interface Dashboard { totalBalance: CurrencyAmount[]; youOwe: CurrencyAmount[]; youAreOwed: CurrencyAmount[]; }

export interface FriendBalanceItem { groupId: string | null; groupName: string | null; currency: string; amount: number; }
export interface FriendSummary { friend: User; balance: CurrencyAmount[]; breakdown: FriendBalanceItem[]; }
export interface SharedGroup { id: string; name: string; type: GroupType; }
export interface FriendDetail { summary: FriendSummary; sharedGroups: SharedGroup[]; }

export interface GroupSummary {
  id: string; name: string; type: GroupType; defaultCurrency: string; memberCount: number;
  myBalance: CurrencyAmount[]; myDebts: Debt[]; updatedAtUtc: string;
}
export interface GroupMember { user: User; isActive: boolean; balance: CurrencyAmount[]; }
export interface GroupDetail {
  id: string; name: string; type: GroupType; defaultCurrency: string; simplifyDebts: boolean; inviteToken: string;
  createdById: string; createdAtUtc: string; members: GroupMember[]; debts: Debt[]; totalSpent: CurrencyAmount[];
}
export interface GroupInviteInfo { groupId: string; name: string; type: GroupType; memberCount: number; alreadyMember: boolean; }
export interface AddPerson { email: string; name?: string | null; }

export interface ExpenseShare { user: User; paidShare: number; owedShare: number; splitValue: number | null; }
export interface Expense {
  id: string; groupId: string | null; groupName: string | null; description: string; amount: number; currency: string;
  category: string; date: string; splitType: SplitType; notes: string | null; isPayment: boolean; repeat: RepeatInterval;
  createdBy: User; createdAtUtc: string; updatedBy: User; updatedAtUtc: string; isDeleted: boolean;
  shares: ExpenseShare[]; myNet: number; commentCount: number;
}
export interface SplitInput { userId: string; value: number; }
export interface SaveExpense {
  groupId: string | null; description: string; amount: number; currency: string; category: string; date: string;
  splitType: SplitType; payers: SplitInput[]; splits: SplitInput[]; notes: string | null; repeat: RepeatInterval;
}
export interface PaymentRequest {
  groupId: string | null; fromUserId: string; toUserId: string; amount: number; currency: string; date?: string | null; notes?: string | null;
}
export interface Paged<T> { items: T[]; page: number; pageSize: number; hasMore: boolean; }
export interface Comment { id: string; expenseId: string; user: User; content: string; createdAtUtc: string; }

export interface Activity {
  id: string; type: ActivityType; actor: User; summary: string; groupId: string | null; expenseId: string | null;
  impact: number | null; currency: string | null; isRead: boolean; createdAtUtc: string;
}
export interface RealtimeEvent { kind: string; groupId: string | null; expenseId: string | null; activity: Activity | null; }

export type NotificationCategory = 'ExpenseAdded' | 'ExpenseChanged' | 'Payments' | 'Comments' | 'Groups' | 'Reminders';
export interface NotificationSettings {
  email: NotificationCategory[]; push: NotificationCategory[]; sms: NotificationCategory[];
  phoneNumber: string | null; phoneVerified: boolean;
  emailEnabled: boolean; pushEnabled: boolean; pushPublicKey: string | null; pushDevices: number; smsEnabled: boolean;
}
