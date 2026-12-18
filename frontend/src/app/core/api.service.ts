import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import {
  Ace, AnalysisInfo, Annotation, AppUser, KaggleOverview, TrainingRun, Institution, PublicInstitution, PermissionItem, RolePermissions, GroupComparison, RaterAgreement, VisitPrediction, FeatureDefinition, Outcome, Participant, Protocol, Recording, Role, Stimulus, Summary, Visit, Revision, ReplaceResult, Corrections, Readiness } from './models';

@Injectable({ providedIn: 'root' })
export class ApiService {
  private http = inject(HttpClient);

  summary() { return this.http.get<Summary>('/api/Dashboard/summary'); }

  participants(skip = 0, take = 200) { return this.http.get<Participant[]>('/api/Participants', { params: { skip, take } }); }
  participant(id: string) { return this.http.get<Participant>(`/api/Participants/${id}`); }
  createParticipant(b: object) { return this.http.post<{ id: string }>('/api/Participants', b); }
  setConsent(id: string, given: boolean, consentVersion?: string) { return this.http.post<void>(`/api/Participants/${id}/consent`, { given, consentVersion }); }
  eraseParticipant(id: string) { return this.http.delete<void>(`/api/Participants/${id}`); }

  visits(participantId: string) { return this.http.get<Visit[]>(`/api/StudyVisits/by-participant/${participantId}`); }
  createVisit(b: object) { return this.http.post<{ id: string }>('/api/StudyVisits', b); }

  recordings(visitId?: string) {
    return this.http.get<Recording[]>('/api/SpeechRecordings', { params: visitId ? new HttpParams().set('visitId', visitId) : {} });
  }
  recording(id: string) { return this.http.get<Recording>(`/api/SpeechRecordings/${id}`); }
  upload(form: FormData) { return this.http.post<{ id: string }>('/api/SpeechRecordings/upload', form); }
  analyze(id: string) { return this.http.post<{ id: string; status: number }>(`/api/SpeechRecordings/${id}/analyze`, {}); }
  analysis(id: string) { return this.http.get<AnalysisInfo>(`/api/SpeechRecordings/${id}/analysis`); }
  deleteRecording(id: string) { return this.http.delete<void>(`/api/SpeechRecordings/${id}`); }
  audio(id: string) { return this.http.get(`/api/SpeechRecordings/${id}/audio`, { responseType: 'blob' }); }

  annotations(recordingId: string) { return this.http.get<Annotation[]>(`/api/TherapistAnnotations/by-recording/${recordingId}`); }
  createAnnotation(b: object) { return this.http.post<{ id: string }>('/api/TherapistAnnotations', b); }
  saveTranscript(id: string, text: string, reanalyze = false) { return this.http.put<Recording>(`/api/SpeechRecordings/${id}/transcript`, { text, reanalyze }); }
  segment(id: string, start: number, end: number, apply: boolean) { return this.http.post<{ text: string; words: number; applied: boolean }>(`/api/Transcripts/${id}/segment`, { start, end, apply }); }
  revisions(id: string) { return this.http.get<Revision[]>(`/api/Transcripts/${id}/revisions`); }
  restoreRevision(id: string, rev: string) { return this.http.post<unknown>(`/api/Transcripts/${id}/revisions/${rev}/restore`, {}); }
  replaceText(b: { find: string; replace: string; wholeWord: boolean; matchCase: boolean; apply: boolean; reanalyze: boolean }) { return this.http.post<ReplaceResult>('/api/Transcripts/replace', b); }
  corrections() { return this.http.get<Corrections>('/api/Transcripts/corrections'); }
  readiness() { return this.http.get<Readiness>('/api/Training/readiness'); }
  sttDataset() { return this.http.get('/api/Training/stt-dataset', { responseType: 'blob' }); }
  saveDoctorSegments(id: string, segments: { start: number; end: number }[], reanalyze: boolean, expectedSpeakers?: number) { return this.http.put<Recording>(`/api/SpeechRecordings/${id}/doctor-segments`, { segments, reanalyze, expectedSpeakers }); }
  aphasiaRating(recordingId: string) { return this.http.get<{ type: number } | null>(`/api/AphasiaRatings/by-recording/${recordingId}`); }
  rateAphasia(recordingId: string, type: number, raterIndex: number) { return this.http.put<{ type: number }>(`/api/AphasiaRatings/by-recording/${recordingId}`, { type, raterIndex }); }
  deleteAnnotation(id: string) { return this.http.delete<void>(`/api/TherapistAnnotations/${id}`); }

  protocols() { return this.http.get<Protocol[]>('/api/ResearchProtocols'); }
  createProtocol(b: object) { return this.http.post<{ id: string }>('/api/ResearchProtocols', b); }
  stimuli(protocolId?: string) { return this.http.get<Stimulus[]>('/api/Stimuli', { params: protocolId ? new HttpParams().set('protocolId', protocolId) : {} }); }
  createStimulus(b: object) { return this.http.post<{ id: string }>('/api/Stimuli', b); }
  features() { return this.http.get<FeatureDefinition[]>('/api/FeatureDefinitions'); }

  aces(participantId: string) { return this.http.get<Ace[]>(`/api/AceAssessments/by-participant/${participantId}`); }
  createAce(b: object) { return this.http.post<{ id: string }>('/api/AceAssessments', b); }
  outcomes(participantId: string) { return this.http.get<Outcome[]>(`/api/ClinicalOutcomes/by-participant/${participantId}`); }
  createOutcome(b: object) { return this.http.post<{ id: string }>('/api/ClinicalOutcomes', b); }

  association(speechFeature: string, cognitiveScore: string) {
    return this.http.get<{ n: number; pearson: number | null; spearman: number | null }>('/api/Analysis/association', { params: { speechFeature, cognitiveScore } });
  }
  longitudinal(participantId: string, featureName: string) {
    return this.http.get<any>(`/api/Analysis/longitudinal/${participantId}`, { params: { featureName } });
  }
  setEligibility(id: string, b: object) { return this.http.post<{ eligible: boolean }>(`/api/Participants/${id}/eligibility`, b); }
  setEthics(id: string, b: object) { return this.http.post<void>(`/api/ResearchProtocols/${id}/ethics`, b); }
  groupComparison(by: string) { return this.http.get<GroupComparison>('/api/Analysis/group-comparison', { params: { by } }); }
  raterAgreement() { return this.http.get<RaterAgreement>('/api/Analysis/rater-agreement'); }
  predictVisit(visitId: string) { return this.http.get<VisitPrediction>(`/api/Predictions/visit/${visitId}`); }
  trainingCsv() { return this.http.get('/api/Export/training-set.csv', { responseType: 'blob' }); }

  kaggleAccounts() { return this.http.get<KaggleOverview>('/api/KaggleAccounts'); }
  trainingRuns() { return this.http.get<TrainingRun[]>('/api/Training'); }
  startTraining(target = 'conversion') { return this.http.post<{ id: string }>(`/api/Training?target=${target}`, {}); }
  addKaggleAccount(username: string, apiKey: string) { return this.http.post<{ id: string }>('/api/KaggleAccounts', { username, apiKey }); }
  connectKaggle(id: string) { return this.http.post<void>(`/api/KaggleAccounts/${id}/connect`, {}); }
  deleteKaggle(id: string) { return this.http.delete<void>(`/api/KaggleAccounts/${id}`); }
  setKaggleEnabled(id: string, enabled: boolean) { return this.http.put<void>(`/api/KaggleAccounts/${id}/enabled`, { enabled }); }
  scheduleKaggle(id: string, resumeAtUtc: string | null) { return this.http.put<void>(`/api/KaggleAccounts/${id}/schedule`, { resumeAtUtc }); }
  stopKaggle(id: string) { return this.http.post<void>(`/api/KaggleAccounts/${id}/stop`, {}); }

  institutions() { return this.http.get<Institution[]>('/api/Institutions'); }
  createInstitution(b: object) { return this.http.post<{ id: string }>('/api/Institutions', b); }
  updateInstitution(id: string, b: object) { return this.http.put<void>(`/api/Institutions/${id}`, b); }
  publicInstitutions() { return this.http.get<PublicInstitution[]>('/api/Customers/public'); }
  permissionCatalog() { return this.http.get<PermissionItem[]>('/api/Roles/permission-catalog'); }
  rolePermissions(id: string) { return this.http.get<RolePermissions>(`/api/Roles/${id}/permissions`); }
  setRolePermissions(id: string, codes: string[]) { return this.http.put<void>(`/api/Roles/${id}/permissions`, { codes }); }

  users(page = 0, size = 50) { return this.http.get<{ users: AppUser[]; totalUsersCount: number }>('/api/Users/GetAllUsers', { params: { page, size } }); }
  createUser(b: object) { return this.http.post<any>('/api/Users/CreateUser', b); }
  assignRoles(userId: string, roles: string[]) { return this.http.post<any>('/api/Users/AssignRoleToUser', { userId, roles }); }
  deleteUser(id: string) { return this.http.delete<any>(`/api/Users/DeleteUser/${id}`); }
  roles(page = 0, size = 100) { return this.http.get<{ datas: Role[]; totalCount: number }>('/api/Roles/GetRoles', { params: { page, size } }); }
  createRole(name: string) { return this.http.post<any>('/api/Roles/CreateRole', { name }); }
  deleteRole(id: string) { return this.http.delete<any>(`/api/Roles/DeleteRole/${id}`); }
}
