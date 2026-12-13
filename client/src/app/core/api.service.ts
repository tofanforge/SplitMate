import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { API_URL } from './config';
import {
  Activity, AddPerson, Attachment, Budget, NotificationCategory, NotificationSettings, Comment, Dashboard, Expense, ExpenseSearch,
  FriendDetail, FriendSummary, GroupDetail, GroupInviteInfo, GroupSummary, GroupType, Me, Paged, PaymentRequest, Rates, SaveExpense,
  ServerFeatures, SplitInput, SplitType, Stats, User,
} from './models';

/** Thin typed wrapper over the Nuvoro REST API. All methods return promises. */
@Injectable({ providedIn: 'root' })
export class ApiService {
  private http = inject(HttpClient);

  private get<T>(path: string, params?: Record<string, string | number | boolean | null | undefined>) {
    let httpParams = new HttpParams();
    for (const [k, v] of Object.entries(params ?? {})) if (v !== null && v !== undefined && v !== '') httpParams = httpParams.set(k, String(v));
    return firstValueFrom(this.http.get<T>(`${API_URL}${path}`, { params: httpParams }));
  }
  private post<T>(path: string, body: unknown = {}) { return firstValueFrom(this.http.post<T>(`${API_URL}${path}`, body)); }
  private put<T>(path: string, body: unknown) { return firstValueFrom(this.http.put<T>(`${API_URL}${path}`, body)); }
  private delete(path: string) { return firstValueFrom(this.http.delete<void>(`${API_URL}${path}`)); }
  private deleteReturning<T>(path: string) { return firstValueFrom(this.http.delete<T>(`${API_URL}${path}`)); }

  // Auth / account
  forgotPassword(email: string) { return this.post<void>('/api/auth/forgot-password', { email }); }
  resetPassword(email: string, token: string, newPassword: string) { return this.post<void>('/api/auth/reset-password', { email, token, newPassword }); }
  updateProfile(name: string, defaultCurrency: string, upiId?: string | null) {
    return this.put<Me>('/api/auth/me', { name, defaultCurrency, upiId: upiId ?? null });
  }
  changePassword(currentPassword: string | null, newPassword: string) { return this.post<void>('/api/auth/me/password', { currentPassword, newPassword }); }

  // Dashboard & activity
  dashboard() { return this.get<Dashboard>('/api/dashboard'); }
  activity(page = 1) { return this.get<Paged<Activity>>('/api/activity', { page, pageSize: 30 }); }
  unreadCount() { return this.get<number>('/api/activity/unread-count'); }
  markActivityRead() { return this.post<void>('/api/activity/mark-read'); }

  // Friends
  friends() { return this.get<FriendSummary[]>('/api/friends'); }
  friend(id: string) { return this.get<FriendDetail>(`/api/friends/${id}`); }
  addFriend(person: AddPerson) { return this.post<User>('/api/friends', person); }
  removeFriend(id: string) { return this.delete(`/api/friends/${id}`); }
  settleAll(id: string) { return this.post<Expense[]>(`/api/friends/${id}/settle-all`); }
  remind(id: string) { return this.post<void>(`/api/friends/${id}/remind`); }

  // Groups
  groups() { return this.get<GroupSummary[]>('/api/groups'); }
  group(id: string) { return this.get<GroupDetail>(`/api/groups/${id}`); }
  createGroup(body: { name: string; type: GroupType; defaultCurrency: string; simplifyDebts: boolean; members: AddPerson[] }) {
    return this.post<GroupDetail>('/api/groups', body);
  }
  updateGroup(id: string, body: {
    name: string; type: GroupType; defaultCurrency: string; simplifyDebts: boolean;
    defaultSplitType?: SplitType; defaultSplit?: SplitInput[];
  }) {
    return this.put<GroupDetail>(`/api/groups/${id}`, body);
  }
  deleteGroup(id: string) { return this.delete(`/api/groups/${id}`); }
  addMember(id: string, person: AddPerson) { return this.post<GroupDetail>(`/api/groups/${id}/members`, person); }
  removeMember(id: string, userId: string) { return this.delete(`/api/groups/${id}/members/${userId}`); }
  leaveGroup(id: string) { return this.post<void>(`/api/groups/${id}/leave`); }
  regenerateInvite(id: string) { return this.post<{ inviteToken: string }>(`/api/groups/${id}/invite/regenerate`); }
  invite(token: string) { return this.get<GroupInviteInfo>(`/api/groups/invites/${token}`); }
  joinGroup(token: string) { return this.post<GroupDetail>(`/api/groups/invites/${token}/join`); }
  convertGroupCurrency(id: string, toCurrency: string) { return this.post<GroupDetail>(`/api/groups/${id}/convert-currency`, { toCurrency }); }
  exportGroup(id: string) { return firstValueFrom(this.http.get(`${API_URL}/api/groups/${id}/export`, { responseType: 'blob' })); }

  // Expenses & payments
  expenses(q: ExpenseSearch) {
    return this.get<Paged<Expense>>('/api/expenses', { ...q, pageSize: 30 });
  }
  expense(id: string) { return this.get<Expense>(`/api/expenses/${id}`); }
  createExpense(body: SaveExpense) { return this.post<Expense>('/api/expenses', body); }
  updateExpense(id: string, body: SaveExpense) { return this.put<Expense>(`/api/expenses/${id}`, body); }
  deleteExpense(id: string) { return this.delete(`/api/expenses/${id}`); }
  restoreExpense(id: string) { return this.post<Expense>(`/api/expenses/${id}/restore`); }
  createPayment(body: PaymentRequest) { return this.post<Expense>('/api/payments', body); }
  updatePayment(id: string, body: PaymentRequest) { return this.put<Expense>(`/api/payments/${id}`, body); }
  expenseHistory(id: string) { return this.get<Activity[]>(`/api/expenses/${id}/history`); }
  comments(id: string) { return this.get<Comment[]>(`/api/expenses/${id}/comments`); }
  addComment(id: string, content: string) { return this.post<Comment>(`/api/expenses/${id}/comments`, { content }); }
  deleteComment(id: string, commentId: string) { return this.delete(`/api/expenses/${id}/comments/${commentId}`); }
  addAttachment(id: string, file: Blob, fileName: string) {
    const form = new FormData();
    form.append('file', file, fileName);
    return this.post<Attachment>(`/api/expenses/${id}/attachments`, form);
  }
  deleteAttachment(id: string, attachmentId: string) { return this.delete(`/api/expenses/${id}/attachments/${attachmentId}`); }

  // Insights, currencies & budgets
  stats(q: { groupId?: string | null; from?: string | null; to?: string | null; convertTo?: string | null }) {
    return this.get<Stats[]>('/api/stats', q);
  }
  rates(base: string) { return this.get<Rates>('/api/rates', { base }); }
  features() { return this.get<ServerFeatures>('/api/features'); }
  budgets() { return this.get<Budget[]>('/api/budgets'); }
  saveBudget(body: { category: string; currency: string; amount: number }, id?: string) {
    return id ? this.put<Budget>(`/api/budgets/${id}`, body) : this.post<Budget>('/api/budgets', body);
  }
  deleteBudget(id: string) { return this.delete(`/api/budgets/${id}`); }

  // Notifications
  notificationSettings() { return this.get<NotificationSettings>('/api/me/notifications'); }
  updateNotificationSettings(body: { email?: NotificationCategory[]; push?: NotificationCategory[]; sms?: NotificationCategory[] }) {
    return this.put<NotificationSettings>('/api/me/notifications', body);
  }
  sendPhoneCode(phoneNumber: string) { return this.post<void>('/api/me/notifications/phone', { phoneNumber }); }
  verifyPhone(phoneNumber: string, code: string) {
    return this.post<NotificationSettings>('/api/me/notifications/phone/verify', { phoneNumber, code });
  }
  removePhone() { return this.deleteReturning<NotificationSettings>('/api/me/notifications/phone'); }
  addPushSubscription(sub: { endpoint: string; p256dh: string; auth: string }) {
    return this.post<void>('/api/me/notifications/push-subscriptions', sub);
  }
  addAppPushToken(token: string, platform: string) { return this.post<void>('/api/me/notifications/app-push-tokens', { token, platform }); }
  removePushSubscription(endpoint: string) { return this.post<void>('/api/me/notifications/push-subscriptions/remove', { endpoint }); }
  sendTestNotification() { return this.post<{ channels: number }>('/api/me/notifications/test'); }
}
