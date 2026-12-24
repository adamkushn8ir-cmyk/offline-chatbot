/**
 * TypeScript mirrors of the API contracts in `Chatbot.Api/Contracts`.
 *
 * These are hand-written rather than generated so that the shapes stay readable, but they are
 * the single place the wire format is described: no component parses a raw response. Enum values
 * are string unions matching the server's `JsonStringEnumConverter` output, which means a renamed
 * server-side enum value becomes a compile error here instead of a silent runtime mismatch.
 */

export type ChatMode = 'General' | 'Dataset' | 'Offline';

/**
 * What the client asks for, as opposed to `ChatMode`, which records what happened.
 *
 * `Auto` is the default because the user should not have to tell the application where their own
 * information lives. `General` is how they ask a question that merely shares vocabulary with
 * something they imported, and `Dataset` is how they insist their data be searched.
 */
export type ChatModePreference = 'Auto' | 'General' | 'Dataset';

export type RoutingReason =
  | 'UserSelected'
  | 'Matched'
  | 'GeneralRequested'
  | 'NoDatasetsAvailable'
  | 'NoRelevantDataset'
  | 'Continued';

export type AnswerOrigin = 'GeneralKnowledge' | 'ImportedData' | 'Both';

export type MessageRole = 'System' | 'User' | 'Assistant';

export type DatasetProcessingStatus = 'Uploaded' | 'Processing' | 'Ready' | 'Failed';

export type DatasetContentKind = 'Records' | 'Documents' | 'Mixed';

export type SourceFileType = 'Csv' | 'Json' | 'Text' | 'Markdown' | 'Pdf' | 'Docx' | 'Xlsx';

/** The one error shape every failed request returns. */
export interface ApiErrorResponse {
  readonly code: string;
  readonly message: string;
  readonly errors: Readonly<Record<string, readonly string[]>> | null;
  readonly traceId: string;
}

export interface AuthenticationResponse {
  readonly userId: string;
  readonly email: string;
  readonly displayName: string;
  readonly accessToken: string;
  readonly expiresAt: string;
}

export interface CurrentUser {
  readonly userId: string;
  readonly email: string;
  readonly displayName: string;
}

export interface RegisterRequest {
  readonly email: string;
  readonly password: string;
  readonly displayName?: string;
}

export interface LoginRequest {
  readonly email: string;
  readonly password: string;
}

/**
 * Provenance for one retrieved passage.
 *
 * Rendered verbatim from the server. The client never constructs a citation, which is what makes
 * a fabricated source impossible on this side of the wire too.
 */
export interface Citation {
  readonly datasetId: string;
  readonly datasetName: string;
  readonly documentId: string;
  readonly chunkId: string;
  readonly sourceFile: string;
  readonly pageNumber?: number;
  readonly rowNumber?: number;
  readonly sectionTitle?: string;
  readonly excerpt: string;
  /** Pre-rendered label, e.g. `sales.csv - Row 143`. */
  readonly display: string;
}

export interface SendMessageRequest {
  readonly message: string;
  /** Datasets chosen by hand. Empty means "work out where to look", not "use nothing". */
  readonly datasetIds: readonly string[];
  readonly conversationId?: string;
  readonly mode: ChatModePreference;
}

/** One dataset the server weighed when deciding where to look, chosen or not. */
export interface ConsideredDataset {
  readonly datasetId: string;
  readonly datasetName: string;
  /** Roughly the share of the question this dataset accounted for, 0 to 1. */
  readonly score: number;
  readonly selected: boolean;
  /** The words from the question this dataset recognised, as the user typed them. */
  readonly matchedTerms: readonly string[];
}

/**
 * How the search scope was arrived at.
 *
 * Reported on every answer, including the ones that searched nothing, so a user whose question
 * went to the wrong file - or to no file - can see what was considered and correct it.
 */
export interface Routing {
  readonly reason: RoutingReason;
  readonly considered: readonly ConsideredDataset[];
}

export interface ChatResponse {
  readonly conversationId: string;
  readonly conversationTitle: string;
  readonly messageId: string;
  readonly content: string;
  readonly modelUsed: string;
  readonly mode: ChatMode;
  readonly origin: AnswerOrigin;
  readonly isOnline: boolean;
  readonly citations: readonly Citation[];
  readonly routing: Routing;
  readonly createdAt: string;
  /** Questions that could be asked next and would certainly be answered. */
  readonly suggestions: readonly string[];
}

export interface ConversationListItem {
  readonly id: string;
  readonly title: string;
  readonly createdAt: string;
  readonly updatedAt: string;
  readonly messageCount: number;
  readonly activeDatasetIds: readonly string[];
}

export interface ConversationMessage {
  readonly id: string;
  readonly role: MessageRole;
  readonly content: string;
  readonly createdAt: string;
  readonly modelUsed?: string;
  readonly mode?: ChatMode;
  readonly origin?: AnswerOrigin;
  readonly citations: readonly Citation[];
}

export interface ConversationDetail {
  readonly id: string;
  readonly title: string;
  readonly createdAt: string;
  readonly updatedAt: string;
  readonly activeDatasetIds: readonly string[];
  readonly messages: readonly ConversationMessage[];
}

export interface PagedResult<T> {
  readonly items: readonly T[];
  readonly total: number;
  readonly skip: number;
  readonly take: number;
}

export interface Dataset {
  readonly id: string;
  readonly name: string;
  readonly description?: string;
  readonly originalFileName: string;
  readonly fileType: SourceFileType;
  readonly fileSizeBytes: number;
  readonly contentKind: DatasetContentKind;
  readonly processingStatus: DatasetProcessingStatus;
  readonly recordCount: number;
  readonly documentCount: number;
  readonly chunkCount: number;
  readonly failureReason?: string;
  readonly isQueryable: boolean;
  readonly createdAt: string;
  readonly updatedAt: string;
}

export interface DatasetStatus {
  readonly id: string;
  readonly processingStatus: DatasetProcessingStatus;
  readonly recordCount: number;
  readonly documentCount: number;
  readonly chunkCount: number;
  readonly failureReason?: string;
  readonly isQueryable: boolean;
  readonly updatedAt: string;
}

export interface DatasetImportResult {
  readonly datasetId: string;
  readonly status: DatasetProcessingStatus;
  readonly message: string;
}

/**
 * Connectivity and the limits the UI enforces before a request is sent.
 *
 * `isOnline` and `internetReachable` differ when no online provider is configured: the network is
 * up but the application is deliberately offline-only. The UI distinguishes the two so it can
 * describe the state accurately rather than implying a fault.
 */
export interface SystemStatus {
  readonly isOnline: boolean;
  readonly internetReachable: boolean;
  readonly supportedFileExtensions: readonly string[];
  readonly maxUploadSizeInBytes: number;
  readonly maxMessageLength: number;
}
