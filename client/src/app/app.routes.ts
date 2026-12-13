import { Routes } from '@angular/router';
import { authGuard, guestGuard } from './core/http';

export const routes: Routes = [
  { path: '', pathMatch: 'full', redirectTo: 'tabs/groups' },
  { path: 'login', canActivate: [guestGuard], loadComponent: () => import('./pages/auth.pages').then(m => m.LoginPage) },
  { path: 'phone', canActivate: [guestGuard], loadComponent: () => import('./pages/auth.pages').then(m => m.PhoneLoginPage) },
  { path: 'register', canActivate: [guestGuard], loadComponent: () => import('./pages/auth.pages').then(m => m.RegisterPage) },
  { path: 'forgot-password', loadComponent: () => import('./pages/auth.pages').then(m => m.ForgotPasswordPage) },
  { path: 'reset-password', loadComponent: () => import('./pages/auth.pages').then(m => m.ResetPasswordPage) },
  {
    path: 'tabs',
    canActivate: [authGuard],
    loadComponent: () => import('./pages/tabs.pages').then(m => m.TabsPage),
    children: [
      { path: 'groups', loadComponent: () => import('./pages/tabs.pages').then(m => m.GroupsPage) },
      { path: 'friends', loadComponent: () => import('./pages/tabs.pages').then(m => m.FriendsPage) },
      { path: 'activity', loadComponent: () => import('./pages/tabs.pages').then(m => m.ActivityPage) },
      { path: 'account', loadComponent: () => import('./pages/tabs.pages').then(m => m.AccountPage) },
      { path: '', pathMatch: 'full', redirectTo: 'groups' },
    ],
  },
  { path: 'groups/new', canActivate: [authGuard], loadComponent: () => import('./pages/group.pages').then(m => m.GroupCreatePage) },
  { path: 'groups/:id', canActivate: [authGuard], loadComponent: () => import('./pages/group.pages').then(m => m.GroupDetailPage) },
  { path: 'groups/:id/settings', canActivate: [authGuard], loadComponent: () => import('./pages/group.pages').then(m => m.GroupSettingsPage) },
  { path: 'join/:token', canActivate: [authGuard], loadComponent: () => import('./pages/group.pages').then(m => m.JoinGroupPage) },
  { path: 'friends/:id', canActivate: [authGuard], loadComponent: () => import('./pages/friend.pages').then(m => m.FriendDetailPage) },
  { path: 'settle', canActivate: [authGuard], loadComponent: () => import('./pages/friend.pages').then(m => m.SettleUpPage) },
  { path: 'payments/:id/edit', canActivate: [authGuard], loadComponent: () => import('./pages/friend.pages').then(m => m.SettleUpPage) },
  { path: 'insights', canActivate: [authGuard], loadComponent: () => import('./pages/pro.pages').then(m => m.InsightsPage) },
  { path: 'search', canActivate: [authGuard], loadComponent: () => import('./pages/pro.pages').then(m => m.SearchPage) },
  { path: 'settings/notifications', canActivate: [authGuard], loadComponent: () => import('./pages/notifications.page').then(m => m.NotificationsPage) },
  { path: 'expenses/new', canActivate: [authGuard], loadComponent: () => import('./pages/expense.pages').then(m => m.ExpenseFormPage) },
  { path: 'expenses/:id', canActivate: [authGuard], loadComponent: () => import('./pages/expense.pages').then(m => m.ExpenseDetailPage) },
  { path: 'expenses/:id/edit', canActivate: [authGuard], loadComponent: () => import('./pages/expense.pages').then(m => m.ExpenseFormPage) },
  { path: '**', redirectTo: 'tabs/groups' },
];
