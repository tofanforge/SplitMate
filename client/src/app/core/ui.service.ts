import { Injectable, inject } from '@angular/core';
import { AlertController, ToastController } from '@ionic/angular';
import { errorMessage } from './http';

@Injectable({ providedIn: 'root' })
export class UiService {
  private toasts = inject(ToastController);
  private alerts = inject(AlertController);

  async toast(message: string, color: 'success' | 'danger' | 'dark' = 'dark') {
    const t = await this.toasts.create({ message, duration: 2500, position: 'bottom', color });
    await t.present();
  }

  error(err: unknown) {
    return this.toast(errorMessage(err), 'danger');
  }

  async confirm(header: string, message: string, confirmText = 'OK', destructive = false): Promise<boolean> {
    const alert = await this.alerts.create({
      header,
      message,
      buttons: [
        { text: 'Cancel', role: 'cancel' },
        { text: confirmText, role: 'confirm', cssClass: destructive ? 'alert-danger' : '' },
      ],
    });
    await alert.present();
    const { role } = await alert.onDidDismiss();
    return role === 'confirm';
  }

  /** Asks for a person's name and email (used for adding friends / group members). */
  async askPerson(header: string): Promise<{ name: string; email: string } | null> {
    const alert = await this.alerts.create({
      header,
      inputs: [
        { name: 'name', type: 'text', placeholder: 'Name (optional)' },
        { name: 'email', type: 'email', placeholder: 'Email address' },
      ],
      buttons: [{ text: 'Cancel', role: 'cancel' }, { text: 'Add', role: 'confirm' }],
    });
    await alert.present();
    const { role, data } = await alert.onDidDismiss<{ values: { name: string; email: string } }>();
    if (role !== 'confirm' || !data?.values?.email?.trim()) return null;
    return { name: data.values.name?.trim() ?? '', email: data.values.email.trim() };
  }
}
