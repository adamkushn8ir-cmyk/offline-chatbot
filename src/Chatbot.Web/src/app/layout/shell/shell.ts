import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { AuthStore } from '../../core/auth/auth.store';
import { ChatStore } from '../../core/chat/chat.store';
import { DatasetStore } from '../../core/datasets/dataset.store';
import { SystemStore } from '../../core/system/system.store';
import { ConnectionBadge } from '../../shared/connection-badge/connection-badge';

/**
 * The signed-in shell: navigation, conversation history and the connection indicator.
 *
 * Loading the stores here rather than in each page means switching between chat and datasets does
 * not re-fetch what is already known, and the conversation list stays current wherever the user is.
 */
@Component({
  selector: 'app-shell',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterOutlet, RouterLink, RouterLinkActive, ConnectionBadge],
  templateUrl: './shell.html',
  styleUrl: './shell.scss',
})
export class Shell {
  private readonly auth = inject(AuthStore);
  private readonly system = inject(SystemStore);
  private readonly router = inject(Router);

  protected readonly chat = inject(ChatStore);
  protected readonly datasets = inject(DatasetStore);

  protected readonly user = this.auth.user;
  protected readonly sidebarOpen = signal(false);

  protected readonly processingCount = computed(() => this.datasets.processing().length);

  constructor() {
    this.system.startPolling();
    void this.chat.loadConversations();
    void this.datasets.load();
  }

  protected toggleSidebar(): void {
    this.sidebarOpen.update((open) => !open);
  }

  protected closeSidebar(): void {
    this.sidebarOpen.set(false);
  }

  protected async startNewConversation(): Promise<void> {
    this.chat.startNewConversation();
    this.closeSidebar();
    await this.router.navigate(['/chat']);
  }

  protected async openConversation(conversationId: string): Promise<void> {
    await this.chat.openConversation(conversationId);
    this.closeSidebar();
    await this.router.navigate(['/chat']);
  }

  protected async deleteConversation(conversationId: string, event: Event): Promise<void> {
    event.stopPropagation();

    if (!confirm('Delete this conversation? Its messages cannot be recovered.')) {
      return;
    }

    await this.chat.deleteConversation(conversationId);
  }

  protected async signOut(): Promise<void> {
    // Every store is cleared before navigating, so nothing from this session can be read by
    // whoever signs in next on the same machine.
    this.system.stopPolling();
    this.datasets.stopAllPolling();
    this.chat.reset();
    this.datasets.clearSelection();

    await this.auth.signOut();
  }
}
