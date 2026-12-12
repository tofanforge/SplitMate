import { Component } from '@angular/core';
import { IonApp, IonRouterOutlet } from '@ionic/angular';
import { offline } from './core/offline';

@Component({
  selector: 'app-root',
  imports: [IonApp, IonRouterOutlet],
  template: `<ion-app>
    @if (offline()) { <div class="offline-banner" role="status">You're offline. Showing what was saved on this device; changes need a connection.</div> }
    <ion-router-outlet></ion-router-outlet>
  </ion-app>`,
})
export class App {
  offline = offline;
}
