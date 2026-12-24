import type { Routes } from '@angular/router';
import { anonymousOnlyGuard, authGuard } from './core/auth/auth.guard';

/**
 * Routes.
 *
 * Feature pages are lazily loaded so the sign-in screen ships without the chat, dataset and
 * settings code. The guards are a navigation convenience only: the server authorises every
 * request independently, and nothing here decides what data a user can reach.
 */
export const routes: Routes = [
  {
    path: 'sign-in',
    canActivate: [anonymousOnlyGuard],
    title: 'Sign in · Personal data chat',
    loadComponent: () =>
      import('./features/auth/sign-in-page/sign-in-page').then((m) => m.SignInPage),
  },
  {
    path: '',
    canActivate: [authGuard],
    loadComponent: () => import('./layout/shell/shell').then((m) => m.Shell),
    children: [
      {
        path: 'chat',
        title: 'Chat · Personal data chat',
        loadComponent: () =>
          import('./features/chat/chat-page/chat-page').then((m) => m.ChatPage),
      },
      {
        path: 'datasets',
        title: 'Your data · Personal data chat',
        loadComponent: () =>
          import('./features/datasets/datasets-page/datasets-page').then((m) => m.DatasetsPage),
      },
      {
        path: 'settings',
        title: 'Settings · Personal data chat',
        loadComponent: () =>
          import('./features/settings/settings-page/settings-page').then((m) => m.SettingsPage),
      },
      { path: '', pathMatch: 'full', redirectTo: 'chat' },
    ],
  },
  { path: '**', redirectTo: '' },
];
