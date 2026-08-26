// Mirrors of backend DTOs (IncidentTimeline.Reconstruction.Dtos / IncidentTimeline.Core.Models).
// Field names/casing match ASP.NET Core's default camelCase System.Text.Json serialization —
// no [JsonPropertyName] overrides exist on the backend, so these are 1:1.

export type AIMode = "confident" | "humble" | "unavailable";

export interface Window {
  start: string;
  end: string;
}

export interface TimelineEventDto {
  timestamp: string;
  source: string;
  service: string;
  type: string;
  message: string;
  anomaly: boolean | null;
}

export interface EventDetailDto {
  id: string | null;
  timestamp: string;
  source: string;
  service: string;
  type: string;
  message: string;
  anomaly: boolean | null;
  ingestedAt: string;
  normalizedAt: string | null;
}

export interface TriggerEventRef {
  eventId?: string | null;
  timestamp: string;
  service: string;
  type: string;
}

export interface RootCauseHypothesis {
  rank: number;
  confidence: string;
  description: string;
  triggerEvent: TriggerEventRef;
}

export interface ReferenceIncident {
  incidentId: string;
  summary: string;
  similarity?: number | null;
}

export interface AIResult {
  mode: AIMode;
  // Confident mode
  summary?: string | null;
  rootCauseHypotheses?: RootCauseHypothesis[] | null;
  truncatedEventCount?: number | null;
  referenceIncidents?: ReferenceIncident[] | null;
  // Humble + unavailable mode
  reason?: string | null;
  missingSignal?: string | null;
  mostAnomalousEvent?: TriggerEventRef | null;
}

export interface IncidentSummaryDto {
  incidentId: string;
  window: Window;
  services: string[];
  eventCount: number;
  anomalyCount: number;
  severity: string | null;
  discoveredBy: string | null;
  createdAt: string;
  updatedAt: string;
  aiMode: AIMode | null;
}

export interface ReconstructResponse {
  incidentId: string;
  window: Window;
  services: string[];
  eventCount: number;
  anomalyCount: number;
  discoveredBy: string | null;
  severity: string | null;
  notes: string | null;
  createdAt: string;
  updatedAt: string;
  ai: AIResult | null;
  timeline: TimelineEventDto[];
}

export interface EventFiltersDto {
  type?: string | null;
  anomaly?: boolean | null;
}

export interface IncidentEventsResult {
  incidentId: string;
  filters: EventFiltersDto;
  eventCount: number;
  events: EventDetailDto[];
}

export interface ConnectorRef {
  type: "mongodb" | "seq";
  collection?: string;
}

export interface PullReconstructRequest {
  incidentId?: string;
  window: Window;
  connector: ConnectorRef;
  services?: string[];
  discoveredBy?: string;
  severity?: string;
  notes?: string;
}
