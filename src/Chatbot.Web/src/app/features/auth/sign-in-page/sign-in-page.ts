import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router } from '@angular/router';
import { ApiError } from '../../../core/api/api-error';
import { AuthStore } from '../../../core/auth/auth.store';

/** Matches the server's rule, so the message appears before a round-trip rather than after. */
const MINIMUM_PASSWORD_LENGTH = 12;

/**
 * Sign-in and registration.
 *
 * One screen with two modes rather than two routes: the fields are nearly identical and a single
 * form keeps what the user typed when they realise they meant the other one.
 */
@Component({
  selector: 'app-sign-in-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormsModule],
  templateUrl: './sign-in-page.html',
  styleUrl: './sign-in-page.scss',
})
export class SignInPage {
  private readonly auth = inject(AuthStore);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);

  protected readonly registering = signal(false);
  protected readonly submitting = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly fieldErrors = signal<Readonly<Record<string, readonly string[]>>>({});

  protected email = '';
  protected password = '';
  protected displayName = '';

  protected readonly minimumPasswordLength = MINIMUM_PASSWORD_LENGTH;

  protected toggleMode(): void {
    this.registering.update((value) => !value);
    this.error.set(null);
    this.fieldErrors.set({});
  }

  protected errorsFor(field: string): readonly string[] {
    const errors = this.fieldErrors();
    const capitalised = field.charAt(0).toUpperCase() + field.slice(1);

    return errors[field] ?? errors[capitalised] ?? [];
  }

  protected async submit(): Promise<void> {
    if (this.submitting()) {
      return;
    }

    this.submitting.set(true);
    this.error.set(null);
    this.fieldErrors.set({});

    try {
      if (this.registering()) {
        await this.auth.register({
          email: this.email,
          password: this.password,
          ...(this.displayName.trim().length > 0 ? { displayName: this.displayName.trim() } : {}),
        });
      } else {
        await this.auth.login({ email: this.email, password: this.password });
      }

      // The password is dropped from memory as soon as it has been used. It is never stored,
      // logged, or included in any error the UI shows.
      this.password = '';

      const returnUrl = this.route.snapshot.queryParamMap.get('returnUrl') ?? '/chat';
      await this.router.navigateByUrl(returnUrl);
    } catch (error) {
      const apiError = error instanceof ApiError ? error : null;

      this.error.set(apiError?.message ?? 'Something went wrong. Please try again.');
      this.fieldErrors.set(apiError?.fieldErrors ?? {});
    } finally {
      this.submitting.set(false);
    }
  }
}
