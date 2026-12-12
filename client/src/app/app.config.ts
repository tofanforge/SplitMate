import { provideHttpClient, withInterceptors } from '@angular/common/http';
import {
  ApplicationConfig,
  inject,
  provideAppInitializer,
  provideBrowserGlobalErrorListeners,
  isDevMode,
} from '@angular/core';
import { RouteReuseStrategy, provideRouter, withComponentInputBinding } from '@angular/router';
import { IonicRouteStrategy, provideIonicAngular } from '@ionic/angular';
import { routes } from './app.routes';
import { AuthService } from './core/auth.service';
import { authInterceptor } from './core/http';
import { offlineInterceptor } from './core/offline';
import { RealtimeService } from './core/realtime.service';
import { provideServiceWorker } from '@angular/service-worker';
import { initNativeShell, isPackagedApp } from './core/platform';

export const appConfig: ApplicationConfig = {
  providers: [
    provideBrowserGlobalErrorListeners(),
    provideIonicAngular({ mode: 'md' }),
    { provide: RouteReuseStrategy, useClass: IonicRouteStrategy },
    provideRouter(routes, withComponentInputBinding()),
    provideHttpClient(withInterceptors([offlineInterceptor, authInterceptor])),
    provideAppInitializer(() => {
      inject(RealtimeService); // starts the live connection once signed in
      void initNativeShell();
      return inject(AuthService).init();
    }),
    // Offline caching + "install app" for the browser version. Packaged apps already ship their files.
    provideServiceWorker('ngsw-worker.js', {
      enabled: !isDevMode() && !isPackagedApp,
      registrationStrategy: 'registerWhenStable:30000',
    }),
  ],
};
