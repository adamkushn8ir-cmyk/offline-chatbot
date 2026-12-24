import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { toApiError } from './api-error';
import type {
  AuthenticationResponse,
  ChatResponse,
  ConversationDetail,
  ConversationListItem,
  CurrentUser,
  Dataset,
  DatasetImportResult,
  DatasetStatus,
  LoginRequest,
  PagedResult,
  RegisterRequest,
  SendMessageRequest,
  SystemStatus,
} from './api.models';

/**
 * The only place in the application that performs HTTP.
 *
 * Every method returns a promise of a typed response or rejects with an `ApiError`, so no caller
 * ever handles an `HttpErrorResponse`. URLs are relative: the dev server and the production
 * reverse proxy both route `/api` to the backend, which keeps the origin out of the bundle and
 * means there is no build-time configuration to get wrong.
 */
@Injectable({ providedIn: 'root' })
export class ApiClient {
  private readonly http = inject(HttpClient);
  private readonly baseUrl = '/api';

  register(request: RegisterRequest): Promise<AuthenticationResponse> {
    return this.post<AuthenticationResponse>('/auth/register', request);
  }

  login(request: LoginRequest): Promise<AuthenticationResponse> {
    return this.post<AuthenticationResponse>('/auth/login', request);
  }

  currentUser(): Promise<CurrentUser> {
    return this.get<CurrentUser>('/auth/me');
  }

  systemStatus(): Promise<SystemStatus> {
    return this.get<SystemStatus>('/system/status');
  }

  sendMessage(request: SendMessageRequest): Promise<ChatResponse> {
    return this.post<ChatResponse>('/chat', request);
  }

  listConversations(skip: number, take: number): Promise<PagedResult<ConversationListItem>> {
    return this.get<PagedResult<ConversationListItem>>(`/conversations?skip=${skip}&take=${take}`);
  }

  getConversation(conversationId: string): Promise<ConversationDetail> {
    return this.get<ConversationDetail>(`/conversations/${conversationId}`);
  }

  renameConversation(conversationId: string, title: string): Promise<ConversationListItem> {
    return this.put<ConversationListItem>(`/conversations/${conversationId}`, { title });
  }

  deleteConversation(conversationId: string): Promise<void> {
    return this.delete(`/conversations/${conversationId}`);
  }

  listDatasets(): Promise<readonly Dataset[]> {
    return this.get<readonly Dataset[]>('/datasets');
  }

  getDatasetStatus(datasetId: string): Promise<DatasetStatus> {
    return this.get<DatasetStatus>(`/datasets/${datasetId}/status`);
  }

  updateDataset(datasetId: string, name: string, description: string | null): Promise<Dataset> {
    return this.put<Dataset>(`/datasets/${datasetId}`, { name, description });
  }

  deleteDataset(datasetId: string): Promise<void> {
    return this.delete(`/datasets/${datasetId}`);
  }

  /**
   * Uploads a file for import.
   *
   * The file is sent as multipart form data with no `Content-Type` header set by hand: the
   * browser has to generate the multipart boundary, and supplying the header ourselves would
   * omit it and produce a body the server cannot parse.
   */
  async uploadDataset(
    file: File,
    name: string | null,
    description: string | null,
  ): Promise<DatasetImportResult> {
    const form = new FormData();
    form.append('file', file, file.name);

    if (name !== null && name.trim().length > 0) {
      form.append('name', name.trim());
    }

    if (description !== null && description.trim().length > 0) {
      form.append('description', description.trim());
    }

    try {
      return await firstValueFrom(
        this.http.post<DatasetImportResult>(`${this.baseUrl}/datasets`, form),
      );
    } catch (error) {
      throw toApiError(error);
    }
  }

  private async get<T>(path: string): Promise<T> {
    try {
      return await firstValueFrom(this.http.get<T>(`${this.baseUrl}${path}`));
    } catch (error) {
      throw toApiError(error);
    }
  }

  private async post<T>(path: string, body: unknown): Promise<T> {
    try {
      return await firstValueFrom(this.http.post<T>(`${this.baseUrl}${path}`, body));
    } catch (error) {
      throw toApiError(error);
    }
  }

  private async put<T>(path: string, body: unknown): Promise<T> {
    try {
      return await firstValueFrom(this.http.put<T>(`${this.baseUrl}${path}`, body));
    } catch (error) {
      throw toApiError(error);
    }
  }

  private async delete(path: string): Promise<void> {
    try {
      await firstValueFrom(this.http.delete(`${this.baseUrl}${path}`));
    } catch (error) {
      throw toApiError(error);
    }
  }
}
